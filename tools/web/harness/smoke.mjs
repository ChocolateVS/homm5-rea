// Headless smoke test of the web build: serves <dist>, opens it in a headless Chromium (never a visible window),
// feeds it the local game install through the page's folder picker, and screenshots each scenario.
//   node smoke.mjs <dist> --install "<game folder>" [--out DIR] [--only menu,duel,adventure,endturn,saves,determinism,remember,persist,decoded,audio,lobby,lobby-wss,lobby-online,online,online-e2e,perf-menu,perf-map,perf-endturn,perf-combat,perf-combat-revisit,soak-map] [--soak s] [--soak-snapshot] [--server H5.Server.dll] [--timeout s]
//                         [--map-arg --adventure=<map>] [--duel-arg --combat-vs-ai=1,2] [--det-arg --determinism-check=trace] [--gpu] [--coi] [--init extra-init-script.js]
//                         [--record-shaders web/game/H5Reborn.web/wwwroot/h5shaders.json]
// --pick-delay <s>: seconds between the page being ready and the folder being picked.
// --record-shaders: records every WebGL program the game links in the scenarios run (menu,duel,adventure make a good
// list) and writes the page's shader warm-up list (wwwroot/h5shaders.js; docs/WEB_BUILD.md, Shaders).
// --browser firefox: Playwright's Firefox ($FIREFOX, else `npx playwright-core install firefox`); default Chromium
// ($CHROMIUM, else the playwright cache: npx playwright-core install chromium).
// Exit code 0 only if every scenario reached its marker without a page error; 3 = environment failure (the headless
// browser has no WebGL 2 with any flag set, browsers.mjs; results.json `environment`); 1 = anything else.
import { browserType, launchOptions, launchWithWebGL2, probeWebGL2, WEBGL2_MISSING } from './browsers.mjs';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { serve, selfSignedCert } from './serve.mjs';

const argv = process.argv.slice(2);
const opt = (k, d) => { const i = argv.indexOf(k); return i >= 0 ? argv[i + 1] : d; };
const dist = path.resolve(argv[0] && !argv[0].startsWith('--') ? argv[0] : '../../../web/dist');
const install = opt('--install', process.env.H5_GAME_DIR);
const outDir = path.resolve(opt('--out', path.join(dist, '..', 'smoke')));
const timeoutS = Number(opt('--timeout', '600'));
if (!install) { console.error('--install <game folder> (or H5_GAME_DIR) is required'); process.exit(2); }

// Scenario = page query (the game's dev args) + a log line that means "on screen" + seconds to render before the shot.
const SCENARIOS = {
  menu: { query: '?args=--skip-intro', marker: /\[H5\] web: main menu/, settle: 8 },
  duel: { query: '?args=' + encodeURIComponent(opt('--duel-arg', '--combat-vs-ai=1,2')), marker: /\[H5\] combat arena:/, settle: 30 },
  adventure: { query: '?args=' + encodeURIComponent(opt('--map-arg', '--adventure=A2M1')), marker: /\[H5\] web: adventure on screen/, settle: 15 },
  // End the first turn on a map with computer players: every computer turn must run and the human get the next day.
  endturn: { query: '?args=' + encodeURIComponent(opt('--map-arg', '--adventure=A2M1') + ' --adventure-close-boxes --save-dev=endturn,endturn,endturn'),
    marker: /\[H5\] web: adventure on screen/, then: [/computer turn/, /adventure day [2-9]\d* player \d+ human turn/], settle: 5 },
  // Saves in the browser's user:// (GodotSaveStorage: temporary file + rename): --save-roundtrip saves to a slot, saves
  // again over it, loads it back and compares the state hash; no temporary file may stay (game/src/Save/SaveHotkeys.cs).
  saves: { query: '?nocache&args=' + encodeURIComponent(opt('--map-arg', '--adventure=A2M1') + ' --adventure-close-boxes --save-roundtrip'),
    marker: /\[H5\] web: adventure on screen/, then: [/\[H5\] save-roundtrip: (ok|FAILED|STATE-DIFFERS)/], fail: /\[H5\] save-roundtrip: (FAILED|STATE-DIFFERS)/, settle: 2 },
  // Engine results must be bit-identical to the desktop build (network games mix both): the seeded AI duels of
  // H5.Combat.DeterminismSuite against the hashes recorded on desktop. --det-arg '--determinism-check=trace' logs every
  // command's state hash (diff against a desktop log of the same run).
  determinism: { query: '?args=' + encodeURIComponent(opt('--det-arg', '--determinism-check')), marker: /\[H5\] determinism: done/, settle: 0,
    after: async (page, log) => {
      const done = log.map((l) => /\[H5\] determinism: done (\d+)\/(\d+) match/.exec(l)).find(Boolean);
      return { result: done && done[2] !== '0' && done[1] === done[2] ? 'ok' : 'mismatch', determinism: log.filter((l) => /determinism: /.test(l)).map((l) => l.replace(/^\[[^\]]*\] /, '')) };
    } },
};
// Performance scenarios (perf-menu, perf-map, perf-endturn, perf-combat): the same pages, plus numbers in results.json
// `perf`: start-up times (s after the page was opened), frame-time windows (`frames`: count, fps, p50/p95/p99/max ms,
// frames over 50 / 100 ms; measured on the page's requestAnimationFrame, i.e. what the player sees), the map's load stages
// (`load`, ms) and memory (wasm heap peak, the game's GC heap and video memory). perf-map: 5 s idle, a hero walk (two
// clicks on one map point, --walk-at: plot, go), a camera pan (arrow keys). perf-endturn: the computer players' turns
// (`--frame-stats`: the game's own line too). perf-combat: an AI-vs-AI duel (--autoplay --frame-stats) from arena to end.
const frameRound = (x) => (x == null ? null : Math.round(x * 10) / 10);
async function frameStats(page, from, to) {
  const [flat, busyFlat] = await page.evaluate(() => [globalThis.h5FrameLog || [], globalThis.h5BusyLog || []]);
  const cut = (f) => { const d = []; for (let i = 0; i < f.length; i += 2) if (f[i] > from && f[i] <= to) d.push(f[i + 1]); return d; };
  const d = cut(flat), busy = cut(busyFlat);
  const total = d.reduce((a, b) => a + b, 0), busyTotal = busy.reduce((a, b) => a + b, 0);
  d.sort((a, b) => a - b); busy.sort((a, b) => a - b);
  const q = (a, f) => (a.length ? a[Math.min(a.length - 1, Math.floor(f * a.length))] : null);
  return { seconds: +((to - from) / 1000).toFixed(1), frames: d.length, fps: total ? frameRound((1000 * d.length) / total) : 0,
    p50: frameRound(q(d, 0.5)), p95: frameRound(q(d, 0.95)), p99: frameRound(q(d, 0.99)), max: frameRound(d[d.length - 1]),
    over50: d.filter((x) => x > 50).length, over100: d.filter((x) => x > 100).length,
    // The page's own work per frame (ms): mean, median, 95th percentile.
    busyMean: busy.length ? frameRound(busyTotal / busy.length) : null, busyP50: frameRound(q(busy, 0.5)), busyP95: frameRound(q(busy, 0.95)) };
}
const wallAt = (wall, re, from = 0) => wall.find(([t, l]) => t >= from && re.test(l))?.[0];
const sinceOpen = (t, t0) => (t == null ? null : +((t - t0) / 1000).toFixed(1));
// Start-up marks, memory and load stages from the page's log.
function perfCommon(wall, t0) {
  const lines = wall.map(([, l]) => l);
  const startup = {};
  for (const [k, re] of [['picked', /^picked /], ['engineStarted', /\[H5\] web: engine started/], ['firstFrame', /2dog: first frame/],
    ['mainMenu', /\[H5\] web: main menu on screen/], ['adventure', /\[H5\] web: adventure on screen/], ['combat', /\[H5\] combat arena:/],
    ['shadersWarmed', /\[H5\] web: shaders warmed/]]) { const t = sinceOpen(wallAt(wall, re), t0); if (t != null) startup[k] = t; }
  const load = {};
  for (const l of lines) { const m = /\[H5\] load: ([a-z][\w +-]*?) (\d+) ms/.exec(l); if (m && !/^frame \d/.test(m[1])) load[m[1]] = (load[m[1]] || 0) + Number(m[2]); }
  const stats = lines.filter((l) => /\[H5\] web: stats /.test(l)).pop();
  const num = (k) => { const m = stats && new RegExp(`${k}=([\\d.]+)`).exec(stats); return m ? Number(m[1]) : null; };
  const decoded = lines.map((l) => /decoded cache: (\d+) of (\d+) entries/.exec(l)).find(Boolean);
  return { startup, load, memory: { gcMB: num('gcMB'), vramMB: num('vramMB'), fileReads: num('reads'), fileReadMB: num('readMB') },
    ...(decoded ? { decodedHits: `${decoded[1]}/${decoded[2]}` } : {}) };
}
// --walk-at x,y: the page point clicked twice for the hero walk (default: grass north-east of the A2M1 start town).
const WALK_AT = opt('--walk-at', '1150,230').split(',').map(Number);
const PERF_MAP = opt('--map-arg', '--adventure=A2M1') + ' --adventure-close-boxes';
const PERF_SCENARIOS = {
  'perf-menu': { query: '?args=--skip-intro', marker: /\[H5\] web: main menu on screen/, settle: 1,
    after: async (page, log, stamp, { t0, wall }) => {
      const a = Date.now(); await page.waitForTimeout(5000);
      return { perf: { ...perfCommon(wall, t0), menuIdle: await frameStats(page, a, Date.now()) } };
    } },
  'perf-map': { query: '?args=' + encodeURIComponent(PERF_MAP), marker: /\[H5\] web: adventure on screen/, settle: 3,
    after: async (page, log, stamp, { t0, wall }) => {
      let a = Date.now(); await page.waitForTimeout(5000);
      const idle = await frameStats(page, a, Date.now());
      // Hero walk: the start camera looks at the human's hero; a click plots a route, a second click on it sends him.
      await page.mouse.click(WALK_AT[0], WALK_AT[1]); await page.waitForTimeout(600);
      await page.mouse.click(WALK_AT[0], WALK_AT[1]); log.push(`[${stamp()}] perf: walk clicks`);
      a = Date.now(); await page.waitForTimeout(5000);
      const walk = await frameStats(page, a, Date.now());
      await page.screenshot({ path: path.join(outDir, 'perf-map-walk.png') });
      // Camera pan: arrow keys (camera_forward / strafe), 2.5 s each way.
      a = Date.now();
      for (const k of ['ArrowRight', 'ArrowDown', 'ArrowLeft', 'ArrowUp']) { await page.keyboard.down(k); await page.waitForTimeout(2500); await page.keyboard.up(k); }
      const pan = await frameStats(page, a, Date.now());
      log.push(`[${stamp()}] perf: pan done`);
      return { perf: { ...perfCommon(wall, t0), idle, walk, pan } };
    } },
  'perf-endturn': { query: '?args=' + encodeURIComponent(PERF_MAP + ' --frame-stats --save-dev=endturn,endturn,endturn'),
    marker: /\[H5\] web: adventure on screen/, then: [/computer turn/, /adventure day [2-9]\d* player \d+ human turn/], settle: 2,
    after: async (page, log, stamp, { t0, wall }) => {
      const a = wallAt(wall, /web: adventure day \d+ player \d+ computer turn/), b = wallAt(wall, /adventure day [2-9]\d* player \d+ human turn/, a);
      const game = wall.map(([, l]) => l).filter((l) => /computer turns frame stats/.test(l)).pop();
      return { perf: { ...perfCommon(wall, t0), computerTurns: await frameStats(page, a, b), gameFrameStats: game?.replace(/^.*frame stats: /, '') } };
    } },
  'perf-combat': { query: '?args=' + encodeURIComponent(opt('--duel-arg', '--combat-vs-ai=1,2') + ' --combat-seed=5 --autoplay --frame-stats'),
    marker: /\[H5\] combat arena:/, then: [/\[H5\] combat finished/], settle: 1,
    after: async (page, log, stamp, { t0, wall }) => {
      const a = wallAt(wall, /\[H5\] combat arena:/), b = wallAt(wall, /\[H5\] combat finished/, a);
      const lines = wall.map(([, l]) => l);
      return { perf: { ...perfCommon(wall, t0), battle: await frameStats(page, a, b),
        gameFrameStats: lines.filter((l) => /\[H5\] frame stats/.test(l)).pop()?.replace(/^.*frame stats /, ''),
        finished: lines.find((l) => /combat finished/.test(l))?.replace(/^.*combat finished: /, '') } };
    } },
  // soak-map: a long-running tab (leak check): the adventure map under --adventure-autoplay (moves, battles, end
  // turns) for --soak seconds (default 300); results.json `soak` samples the wasm heap (linear memory, never shrinks)
  // and the JS heap every 30 s; `soakGrowthMB` is the wasm heap's growth after the first sample.
  'soak-map': { query: '?args=' + encodeURIComponent(PERF_MAP + ' --adventure-autoplay'), marker: /\[H5\] web: adventure on screen/, settle: 1,
    after: async (page, log, stamp) => {
      const secs = Number(opt('--soak', '300')), soak = [];
      const mb = (b) => (b ? Math.round(b / 1048576) : null);
      // Chromium: the JS heap is also read after a forced collection (CDP), so garbage not yet collected is not counted
      // as growth (`jsLiveMB`); --soak-snapshot also diffs two heap snapshots (after the first sample and at the end) by
      // constructor and logs the 25 biggest growths (`soakHeapGrowth`).
      const cdp = KIND === 'firefox' ? null : await page.context().newCDPSession(page);
      const live = async () => { if (!cdp) return null; await cdp.send('HeapProfiler.collectGarbage'); return (await cdp.send('Runtime.getHeapUsage')).usedSize; };
      const snapshot = async () => {
        const chunks = [];
        const on = (e) => chunks.push(e.chunk);
        cdp.on('HeapProfiler.addHeapSnapshotChunk', on);
        await cdp.send('HeapProfiler.takeHeapSnapshot', { reportProgress: false });
        cdp.off('HeapProfiler.addHeapSnapshotChunk', on);
        const snap = JSON.parse(chunks.join('')), meta = snap.snapshot.meta, f = meta.node_fields.length;
        const iType = meta.node_fields.indexOf('type'), iName = meta.node_fields.indexOf('name'), iSize = meta.node_fields.indexOf('self_size');
        const types = meta.node_types[iType], by = new Map();
        const label = (i) => `${types[snap.nodes[i + iType]]}:${String(snap.strings[snap.nodes[i + iName]]).slice(0, 60)}`;
        for (let i = 0; i < snap.nodes.length; i += f) {
          const key = label(i);
          const v = by.get(key) || [0, 0]; v[0]++; v[1] += snap.nodes[i + iSize]; by.set(key, v);
        }
        // The retainer chains (5 levels) of the five biggest array buffers' backing stores (>= 4 MB).
        const big = [];
        for (let i = 0; i < snap.nodes.length; i += f) if (snap.nodes[i + iSize] >= 4 << 20) big.push(i);
        big.sort((a, b) => snap.nodes[b + iSize] - snap.nodes[a + iSize]);
        const ef = meta.edge_fields.length, eType = meta.edge_fields.indexOf('type'), eName = meta.edge_fields.indexOf('name_or_index'),
          eTo = meta.edge_fields.indexOf('to_node'), iEdges = meta.node_fields.indexOf('edge_count'), etypes = meta.edge_types[eType];
        const ret = new Map();   // to -> [[from, edge label]]
        let want = new Set(big.slice(0, 5));
        const chains = [];
        for (let level = 0; level < 5 && want.size; level++) {
          for (let i = 0, e = 0; i < snap.nodes.length; i += f) {
            for (let k = 0; k < snap.nodes[i + iEdges]; k++, e += ef) {
              const to = snap.edges[e + eTo];
              if (!want.has(to) || etypes[snap.edges[e + eType]] === 'weak') continue;
              const t = etypes[snap.edges[e + eType]], n = snap.edges[e + eName];
              const name = t === 'element' || t === 'hidden' ? `[${n}]` : String(snap.strings[n]);
              if (!ret.has(to)) ret.set(to, []);
              if (ret.get(to).length < 3) ret.get(to).push([i, name]);
            }
          }
          const next = new Set();
          for (const t of want) for (const [from] of ret.get(t) || []) next.add(from);
          want = next;
        }
        const walk = (n, depth, out) => { if (depth > 5) return; for (const [from, name] of (ret.get(n) || []).slice(0, 2)) { out.push(`${'  '.repeat(depth)}<- .${name} of ${label(from)}`); walk(from, depth + 1, out); } };
        for (const b of big.slice(0, 5)) { const out = [`${label(b)} ${Math.round(snap.nodes[b + iSize] / 1048576)} MB`]; walk(b, 1, out); chains.push(out.join(' | ')); }
        by.chains = chains;
        // Emscripten's in-memory file system (MEMFS): its files by size (FSNode name -> contents -> buffer -> store).
        const edgesOf = new Int32Array(snap.nodes.length / f + 1);
        for (let i = 0, e = 0, n = 0; i < snap.nodes.length; i += f, n++) { edgesOf[n] = e; e += snap.nodes[i + iEdges] * ef; }
        const prop = (i, want) => { for (let k = 0, e = edgesOf[i / f]; k < snap.nodes[i + iEdges]; k++, e += ef) {
          const t = etypes[snap.edges[e + eType]]; if ((t === 'property' || t === 'internal') && snap.strings[snap.edges[e + eName]] === want) return snap.edges[e + eTo]; } return -1; };
        const files = [];
        for (let i = 0; i < snap.nodes.length; i += f) {
          if (label(i) !== 'object:FSNode') continue;
          const c = prop(i, 'contents'), b = c >= 0 ? prop(c, 'buffer') : -1, st = b >= 0 ? prop(b, 'backing_store') : -1;
          if (st < 0) continue;
          const nm = prop(i, 'name'), par = prop(i, 'parent'), pn = par >= 0 ? prop(par, 'name') : -1;
          files.push([snap.nodes[st + iSize], `${pn >= 0 ? snap.strings[snap.nodes[pn + iName]] : '?'}/${nm >= 0 ? snap.strings[snap.nodes[nm + iName]] : '?'}`]);
        }
        files.sort((a, b) => b[0] - a[0]);
        by.files = [`${files.length} files, ${Math.round(files.reduce((a, x) => a + x[0], 0) / 1048576)} MB`, ...files.slice(0, 12).map(([sz, n]) => `${n} ${(sz / 1048576).toFixed(1)} MB`)];
        return by;
      };
      const snapOn = cdp && argv.includes('--soak-snapshot');
      let first = null;
      for (let t = 0; t < secs; t += 30) {
        await page.waitForTimeout(Math.min(30, secs - t) * 1000);
        const m = await page.evaluate(() => ({ wasm: globalThis.h5WasmHeapBytes?.(), js: performance.memory?.usedJSHeapSize }));
        const jsLive = await live();
        soak.push({ s: Math.min(t + 30, secs), wasmMB: mb(m.wasm), jsMB: mb(m.js), jsLiveMB: mb(jsLive) });
        log.push(`[${stamp()}] soak: ${soak.at(-1).s} s wasm ${soak.at(-1).wasmMB} MB js ${soak.at(-1).jsMB} MB js live ${soak.at(-1).jsLiveMB} MB`);
        if (snapOn && !first) first = await snapshot();
      }
      let soakHeapGrowth = null;
      if (snapOn) {
        const last = await snapshot();
        soakHeapGrowth = [...last].map(([k, [n, sz]]) => { const [n0, s0] = first.get(k) || [0, 0]; return { k, count: n - n0, kb: Math.round((sz - s0) / 1024) }; })
          .sort((a, b) => b.kb - a.kb).slice(0, 25);
        for (const g of soakHeapGrowth) log.push(`[${stamp()}] soak heap growth: ${g.k} +${g.count} objects +${g.kb} KB`);
        for (const c of last.chains) log.push(`[${stamp()}] soak big buffer: ${c}`);
        log.push(`[${stamp()}] soak memfs at start: ${first.files[0]}; at end: ${last.files.join(', ')}`);
      }
      return { soak, soakGrowthMB: soak.length > 1 && soak[0].wasmMB != null ? soak.at(-1).wasmMB - soak[0].wasmMB : null, soakHeapGrowth };
    } },
};
Object.assign(SCENARIOS, PERF_SCENARIOS);
const only = opt('--only', 'menu,duel,adventure').split(',');

// Browser: Chromium (default) or --browser firefox (Playwright's Firefox build). Default renderer: SwiftShader (software
// WebGL 2; works on any machine and server, slow for 3D scenes). --gpu: the machine's GPU through ANGLE (still headless,
// no window), falling back to SwiftShader when that browser has no WebGL 2 (browsers.mjs).
const GPU = argv.includes('--gpu');
const KIND = opt('--browser', 'chromium');
const BT = browserType(KIND);
let env = await launchWithWebGL2(KIND, { gpu: GPU });
const environment = { browser: KIND, attempts: [...env.attempts] };
if (!env.browser) envFailure('no flag set gave this headless browser WebGL 2');
let LAUNCH = launchOptions(KIND, env.set);
environment.flags = env.set.name; environment.renderer = env.renderer;

// Every further browser (persistent profiles, the audio and lobby browsers) is opened through these: they wait until its
// GPU process gives WebGL 2 (a fresh browser's first context often fails, browsers.mjs), else it is an environment failure.
async function persistent(profile) {
  const ctx = await BT.launchPersistentContext(profile, { ...LAUNCH, viewport: { width: 1280, height: 720 } });
  if (!(await probeWebGL2(ctx)).ok) { await ctx.close(); envFailure('a new browser profile got no WebGL 2'); }
  return ctx;
}
// One visit in a persistent profile: a page that finds no WebGL 2 is an environment failure, so the visit is made again
// in a newly opened browser on the same profile (twice at most). Returns the context (the caller closes it) and page.
async function visit(profile, name, scenario, before) {
  for (let attempt = 0; ; attempt++) {
    const ctx = await persistent(profile);
    const page = ctx.pages()[0] || await ctx.newPage();
    await before?.(page);
    await run(name, page, scenario);
    if (results[name].result !== 'env:webgl2-missing' || attempt >= 2) return { ctx, page };
    console.log(`${name}: the page found no WebGL 2 (environment) - reopening the browser and visiting again`);
    (environment.retries ??= []).push(name);
    await ctx.close();
  }
}
async function launch(opts) {
  const b = await BT.launch(opts);
  if (!(await probeWebGL2(b)).ok) { await b.close(); envFailure('a new browser got no WebGL 2'); }
  return b;
}

// The machine, not the build: results.json says so and the exit code is 3 (1 = a real page failure).
function envFailure(why) {
  fs.mkdirSync(outDir, { recursive: true });
  const r = { environment: { ...environment, failure: 'WebGL2 missing', detail: why } };
  fs.writeFileSync(path.join(outDir, 'results.json'), JSON.stringify(r, null, 2));
  console.log(`ENVIRONMENT FAILURE (not a page failure): ${why}. Tried: ` +
    environment.attempts.map((a) => `${a.flags}=${a.webgl2 ? 'webgl2' : a.error ? 'error' : 'no webgl2'}`).join(', ') +
    '. The GPU is not available to headless browsers on this machine right now; rerun later or on another machine.');
  process.exit(3);
}

fs.mkdirSync(outDir, { recursive: true });
// --coi: serve with COOP/COEP like the deployment (Caddy on the LAN server); the build must work with and without.
const server = await serve(dist, 0, { coi: argv.includes('--coi') });
const base = `http://127.0.0.1:${server.address().port}/`;
const results = {};

async function run(name, page, { pick = true, query, marker, then = [], settle, after, fail, base: pageBase = base }) {
  const t0 = Date.now();
  const log = [], wall = [];   // wall: [Date.now(), text] of every console line (perf scenarios)
  const stamp = () => ((Date.now() - t0) / 1000).toFixed(1).padStart(6);
  // marker, then each `then` pattern in order (a log line after the previous one).
  const seq = [marker, ...then];
  let step = 0, hit; const reached = new Promise((r) => (hit = r));
  const errors = [];
  page.on('console', (m) => {
    const t = m.text(); log.push(`[${stamp()}] ${t}`); wall.push([Date.now(), t]);
    if (step < seq.length && seq[step].test(t)) { log.push(`[${stamp()}] -- step ${step + 1}/${seq.length} reached`); if (step === 0 && seq.length > 1) page.evaluate(() => globalThis.h5ResetFrameGap?.()).catch(() => {}); if (++step === seq.length) hit(t); }
    // A headless page's pointer sits at (0,0) - the screen corner, where the adventure map edge-scrolls. Park it in
    // the middle of the canvas as soon as the engine runs (a real player's mouse is wherever they put it).
    if (/\[H5\] web: engine started/.test(t)) page.mouse.move(640, 360).catch(() => {});
  });
  page.on('pageerror', (e) => { errors.push(e.message); log.push(`[${stamp()}] PAGEERROR ${e.message}`); });
  // The browser lost WebGL 2 (headless GPU process unavailable): an environment failure, reported at once.
  let envHit; const envMissing = new Promise((r) => (envHit = r));
  page.on('console', (m) => { if (WEBGL2_MISSING.test(m.text())) envHit('env:webgl2-missing'); });
  // Longest gap between two animation frames: how long the page was frozen by one synchronous piece of work.
  // Every gap over 400 ms is kept (page time it ended, length) for results.json `longFrames`.
  // Every frame's length is also kept with its end time on the wall clock (Date.now(): the same clock as this script's,
  // so perf scenarios can cut windows by log lines; frameStats below).
  // h5BusyLog: how long each frame's requestAnimationFrame callbacks ran (Godot's whole main-loop iteration runs in one):
  // the page's own work per frame, less disturbed by other programs on the machine than the frame-to-frame time.
  // Callbacks of one frame share its timestamp: their times are added up and logged when the next frame starts.
  await page.addInitScript(() => { const raf = globalThis.requestAnimationFrame; globalThis.h5BusyLog = []; let frameT = null, sum = 0;
    globalThis.requestAnimationFrame = (cb) => raf((t) => {
      if (t !== frameT) { if (frameT !== null) globalThis.h5BusyLog.push(Date.now(), sum); frameT = t; sum = 0; }
      const a = performance.now(); try { cb(t); } finally { sum += performance.now() - a; } }); });
  await page.addInitScript(() => { let last = 0; globalThis.h5MaxFrameGapMs = 0; globalThis.h5LongFrames = []; globalThis.h5FrameLog = [];
    const f = (t) => { if (last) { globalThis.h5FrameLog.push(Date.now(), t - last); globalThis.h5MaxFrameGapMs = Math.max(globalThis.h5MaxFrameGapMs, t - last); if (t - last > 400) globalThis.h5LongFrames.push([Math.round(t / 100) / 10, Math.round(t - last)]); } last = t; requestAnimationFrame(f); };
    requestAnimationFrame(f); globalThis.h5ResetFrameGap = () => { globalThis.h5MaxFrameGapMs = 0; }; });
  // --init <file.js>: an extra script that runs before the page's own (instrumentation for experiments).
  if (opt('--init')) await page.addInitScript({ path: path.resolve(opt('--init')) });
  if (opt('--record-shaders')) await page.addInitScript(() => { globalThis.H5_RECORD_SHADERS = true; });
  // --query <a&b>: extra page flags for every scenario (e.g. noshaderwarm, nodecoded).
  const extraQ = opt('--query');
  // The browser itself sometimes gives up on the first navigation of a new context on a loaded machine (net::ERR_ABORTED
  // with no request ever reaching the local server, or no connection at all): the page never ran, so it is opened again
  // (twice at most). A navigation that still fails is this scenario's error in results.json, not a crash of the harness.
  const url = pageBase + (extraQ ? query.replace('?', '?' + extraQ + '&') : query);
  for (let attempt = 0; ; attempt++) {
    try { await page.goto(url); break; } catch (e) {
      const why = String(e.message).split('\n')[0];
      if (attempt < 2 && /net::ERR_(ABORTED|CONNECTION_|TIMED_OUT|EMPTY_RESPONSE)|Timeout .* exceeded/.test(why)) {
        log.push(`[${stamp()}] navigation failed (${why}) - opening the page again`); console.log(`${name}: navigation failed (${why}) - opening the page again`);
        (environment.navRetries ??= []).push(name); continue;
      }
      results[name] = { result: 'error', error: why, seconds: +((Date.now() - t0) / 1000).toFixed(1) };
      fs.writeFileSync(path.join(outDir, `${name}.log`), log.join('\n') + '\n');
      console.log(`${name}: error: ${why}`);
      return;
    }
  }
  // Memory timeline: the wasm heap (linear memory, never shrinks) every 2 s, next to the game's log lines.
  let peakMB = 0;
  const memTimer = setInterval(() => page.evaluate(() => globalThis.h5WasmHeapBytes?.()).then((b) => {
    const mb = b && Math.round(b / 2 ** 20);
    if (mb && mb !== peakMB) { peakMB = Math.max(peakMB, mb); log.push(`[${stamp()}] [mem] wasm heap ${mb} MB`); }
  }).catch(() => {}), 2000);
  if (pick) {
    await page.waitForSelector('#h5-dir', { state: 'attached', timeout: 60000 });
    // --pick-delay <s>: wait like a player choosing the folder (the page warms shaders meanwhile, h5shaders.js).
    if (opt('--pick-delay')) await page.waitForTimeout(Number(opt('--pick-delay')) * 1000);
    await page.setInputFiles('#h5-dir', install);
    log.push(`[${stamp()}] picked ${install}`); wall.push([Date.now(), `picked ${install}`]);
  }
  let res = await Promise.race([reached.then(() => 'ok'), envMissing, new Promise((r) => setTimeout(() => r('timeout'), timeoutS * 1000))]);
  // fail: a log line that makes a scenario which reached its markers a failed one (the game's own check said no).
  if (res === 'ok' && fail && log.some((l) => fail.test(l))) res = 'failed';
  if (res === 'ok') await page.waitForTimeout(settle * 1000);
  const extra = res === 'ok' && after ? await after(page, log, stamp, { t0, wall }) : undefined;
  if (opt('--record-shaders')) recordShaders(await page.evaluate(() => globalThis.h5shaders?.recorded()).catch(() => null), name);
  clearInterval(memTimer);
  const shot = path.join(outDir, `${name}.png`);
  await page.screenshot({ path: shot });
  const fps = await page.evaluate(() => new Promise((r) => { let n = 0; const s = performance.now();
    const f = () => { n++; if (performance.now() - s < 3000) requestAnimationFrame(f); else r(n / ((performance.now() - s) / 1000)); };
    requestAnimationFrame(f); }));
  const mem = await page.evaluate(() => ({ js: performance.memory?.usedJSHeapSize, wasm: globalThis.h5WasmHeapBytes?.(), gap: globalThis.h5MaxFrameGapMs, long: globalThis.h5LongFrames }));
  const shaderWarm = await page.evaluate(() => globalThis.h5shaders?.status()).catch(() => null);
  const glMemo = await page.evaluate(() => globalThis.h5gl?.stats()).catch(() => null);
  results[name] = { ...(glMemo ? { glMemo } : {}), result: res, seconds: +((Date.now() - t0) / 1000).toFixed(1), screenshot: shot, pageErrors: errors.length, wasmPeakMB: peakMB || undefined,
    rafFps: Math.round(fps * 10) / 10, maxFrameGapMs: Math.round(mem.gap), longFrames: (mem.long || []).slice(0, 40), ...(extra || {}), wasmHeapMB: mem.wasm && Math.round(mem.wasm / 2 ** 20), jsHeapMB: mem.js && Math.round(mem.js / 2 ** 20), ...(shaderWarm ? { shaderWarm } : {}) };
  fs.writeFileSync(path.join(outDir, `${name}.log`), log.join('\n') + '\n');
  if (extra?.result && extra.result !== 'ok') results[name].result = extra.result;
  console.log(`${name}: ${results[name].result} in ${results[name].seconds}s -> ${shot}`);
}

// --record-shaders: programs in first-linked order over all scenarios, then encoded with a shared line table.
const shaderRec = { exts: new Set(), programs: [], seen: new Set() };
function recordShaders(r, name) {
  if (!r) return;
  r.exts.forEach((e) => shaderRec.exts.add(e));
  let added = 0;
  for (const p of r.programs) { const k = JSON.stringify(p); if (!shaderRec.seen.has(k)) { shaderRec.seen.add(k); shaderRec.programs.push(p); added++; } }
  console.log(`shaders: ${name}: ${r.programs.length} programs, ${added} new (${shaderRec.programs.length} in all)`);
}
async function writeShaderList(file) {
  const lines = [], lineIdx = new Map(), shaders = [], shaderIdx = new Map();
  const runs = (text) => {
    const out = [];
    for (const l of text.split(String.fromCharCode(10))) {
      let i = lineIdx.get(l);
      if (i === undefined) { i = lines.length; lines.push(l); lineIdx.set(l, i); }
      if (out.length && out[out.length - 2] + out[out.length - 1] === i) out[out.length - 1]++; else out.push(i, 1);
    }
    return out;
  };
  const programs = shaderRec.programs.map((p) => {
    const s = p.shaders.map(([t, text]) => { let i = shaderIdx.get(text); if (i === undefined) { i = shaders.length; shaders.push(runs(text)); shaderIdx.set(text, i); } return [t, i]; });
    return p.tf ? { s, tf: p.tf } : { s };
  });
  const body = { exts: [...shaderRec.exts].sort(), lines, shaders, programs };
  const id = (await import('node:crypto')).createHash('sha256').update(JSON.stringify(body)).digest('hex').slice(0, 16);
  fs.writeFileSync(file, JSON.stringify({ v: 1, id, ...body }));
  console.log(`shaders: wrote ${programs.length} programs, ${shaders.length} shaders, ${lines.length} lines -> ${file}`);
}

let browser = env.browser;
for (const name of only.filter((n) => SCENARIOS[n])) {
  // A scenario whose page found no WebGL 2 runs again in a freshly probed browser (the next flag set when this one
  // no longer has it); twice at most.
  for (let attempt = 0; ; attempt++) {
    const ctx = await browser.newContext({ viewport: { width: 1280, height: 720 } });
    const page = await ctx.newPage();
    try { await run(name, page, SCENARIOS[name]); } catch (e) { results[name] = { result: 'error', error: String(e) }; console.log(name, e); }
    await ctx.close();
    if (results[name].result !== 'env:webgl2-missing' || attempt >= 2) break;
    console.log(`${name}: the page found no WebGL 2 (environment) - relaunching the browser and running it again`);
    await browser.close();
    env = await launchWithWebGL2(KIND, { gpu: GPU, from: env.index });
    environment.attempts.push(...env.attempts);
    if (!env.browser) envFailure(`the page lost WebGL 2 during "${name}" and no flag set got it back`);
    browser = env.browser; LAUNCH = launchOptions(KIND, env.set); environment.flags = env.set.name; environment.renderer = env.renderer;
    (environment.retries ??= []).push(name);
  }
}
await browser.close();

if (only.includes('remember')) {
  // "Remember" flow: the first visit picks and copies the files to OPFS (persistent profile); the second visit must
  // start the game without any picking.
  const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'h5web-'));
  try {
    let copied;
    let { ctx } = await visit(profile, 'remember-first', SCENARIOS.menu,
      (page) => { copied = new Promise((r) => page.on('console', (m) => { if (/H5DATA_OPFS_CACHED/.test(m.text())) r(); })); });
    await Promise.race([copied, new Promise((r) => setTimeout(r, timeoutS * 1000))]);
    await ctx.close();
    ({ ctx } = await visit(profile, 'remember-second', { ...SCENARIOS.menu, pick: false }));
    await ctx.close();
  } finally { fs.rmSync(profile, { recursive: true, force: true }); }
}
if (only.includes('decoded')) {
  // Decoded-asset cache (IndexedDB, h5cache.js): the same map twice in one browser profile. The second visit must find
  // the characters' skeletons and clips stored by the first and build the objects faster; results.json gets both visits'
  // object-pass and character-template times.
  const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'h5web-'));
  const q = { ...SCENARIOS.adventure, query: SCENARIOS.adventure.query.replace('?', '?nocache&'), settle: 5 };
  const loadTimes = (name) => {
    const log = fs.readFileSync(path.join(outDir, `${name}.log`), 'utf8');
    const ms = (re) => { const m = log.match(re); return m ? Number(m[1]) : null; };
    const hit = log.match(/decoded cache: (\d+) of (\d+) entries/);
    return { objectsMs: ms(/load: objects (\d+) ms/), chTemplateMs: ms(/ch template=(\d+)ms/), cacheHits: hit ? `${hit[1]}/${hit[2]}` : null };
  };
  try {
    for (const name of ['decoded-first', 'decoded-second']) {
      const { ctx, page } = await visit(profile, name, q);
      // Let the background IndexedDB writes finish before the browser closes.
      if (name === 'decoded-first') await page.waitForTimeout(5000);
      await ctx.close();
      Object.assign(results[name], loadTimes(name));
    }
    const second = results['decoded-second'];
    if (second.result === 'ok' && !(second.cacheHits && !second.cacheHits.startsWith('0/'))) second.result = 'no cache hits';
  } finally { fs.rmSync(profile, { recursive: true, force: true }); }
}
if (only.includes('perf-combat-revisit')) {
  // Entering a battle with the characters already in the decoded store: the same duel twice in one browser profile.
  // results.json: each visit's build time (arena line -> "Combat started", one frame on the desktop path) and decoded hits.
  const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'h5web-'));
  const q = { query: '?nocache&args=' + encodeURIComponent(opt('--duel-arg', '--combat-vs-ai=1,2') + ' --combat-seed=5'),
    marker: /\[combat\] Combat started/, settle: 5 };
  try {
    for (const name of ['combat-first', 'combat-second']) {
      const { ctx } = await visit(profile, name, q);
      await ctx.close();
      const log = fs.readFileSync(path.join(outDir, `${name}.log`), 'utf8');
      const at = (re) => { for (const l of log.split('\n')) { const m = /^\[\s*([\d.]+)\] (.*)$/.exec(l); if (m && re.test(m[2])) return Number(m[1]); } return null; };
      const hits = log.match(/decoded cache hits=(\d+) misses=(\d+)/);
      const arena = at(/^\[H5\] combat arena/), started = at(/^\[combat\] Combat started/);
      Object.assign(results[name], { buildSeconds: arena != null && started != null ? +(started - arena).toFixed(1) : null,
        decodedHits: hits ? `${hits[1]}/${Number(hits[1]) + Number(hits[2])}` : null });
    }
  } finally { fs.rmSync(profile, { recursive: true, force: true }); }
}
if (only.includes('audio')) {
  // Sound: a browser with the normal autoplay policy (sound only after a user gesture). The menu music must be
  // silent before the first key press and audible after it; the intro movies (played without --skip-intro) must run.
  const b = await launch(KIND === 'firefox' ? { ...LAUNCH, firefoxUserPrefs: { ...LAUNCH.firefoxUserPrefs, 'media.autoplay.default': 1 } }
    : { ...LAUNCH, args: LAUNCH.args.filter((a) => !a.startsWith('--autoplay-policy')) });
  const sample = (pg) => pg.evaluate(async () => { let peak = 0;
    for (let i = 0; i < 30; i++) { peak = Math.max(peak, globalThis.h5audio?.level() ?? 0); await new Promise((r) => setTimeout(r, 100)); }
    return { peak, states: globalThis.h5audio?.states() }; });
  try {
    let ctx = await b.newContext({ viewport: { width: 1280, height: 720 } });
    let page = await ctx.newPage();
    await run('audio', page, { query: '?nocache&audiotest&args=' + encodeURIComponent(opt('--audio-arg', '--skip-intro')), marker: /\[H5\] web: main menu on screen/, settle: 4,
      after: async (pg, log, stamp) => {
        const before = await sample(pg);
        await pg.keyboard.press('Shift');
        log.push(`[${stamp()}] pressed Shift`);
        await pg.waitForTimeout(1500);
        const after = await sample(pg);
        const ok = after.states?.includes('running') && after.peak > 0.001;
        return { result: ok ? 'ok' : 'silent', beforeGesture: before, afterGesture: after };
      } });
    await ctx.close();
    ctx = await b.newContext({ viewport: { width: 1280, height: 720 } });
    page = await ctx.newPage();
    await run('intro', page, { query: '?nocache&audiotest', marker: /\[H5\] web: video playing .*logo/, settle: 1,
      after: async (pg) => { await pg.keyboard.press('Shift'); await pg.waitForTimeout(1500); return { afterGesture: await sample(pg) }; } });
    await ctx.close();
  } finally { await b.close(); }
}
// Multiplayer: a desktop dedicated server (H5.Server, --server <H5.Server.dll>) on this machine; the browser joins its
// WebSocket port with the game's own --connect (same as typing the address in the lobby). "Connected to" means the server
// accepted the browser's hello, including the game-data fingerprint check.
//   lobby:     the page over http, ws://127.0.0.1:<port>/ straight to the server.
//   lobby-wss: the page over https (self-signed, like the LAN server's Caddy `tls internal`) and wss:// through that web
//              server's WebSocket proxy (/h5host/ -> the server, prefix stripped): the setup docs/WEB_BUILD.md describes.
async function withServer(name, fn) {
  const dll = opt('--server');
  if (!dll) { results[name] = { result: 'error', error: '--server <path to H5.Server.dll> is required for the ' + name + ' scenario' }; return; }
  const { spawn } = await import('node:child_process');
  const port = 20000 + Math.floor(Math.random() * 20000);
  const srv = spawn('dotnet', [dll, '--port', String(port), '--bind', '127.0.0.1', '--no-lan', '--game-dir', install, '--name', 'smoke server']);
  const srvLog = [];
  const ready = new Promise((r) => { const on = (d) => { srvLog.push(String(d)); if (/fingerprint/.test(String(d))) r(); }; srv.stdout.on('data', on); srv.stderr.on('data', on); });
  try {
    await Promise.race([ready, new Promise((r) => setTimeout(r, 60000))]);
    await fn(port);
  } finally { srv.kill(); fs.writeFileSync(path.join(outDir, `${name}-server.log`), srvLog.join('')); }
}
const LOBBY_MARKER = /\[H5\] web: lobby: Connected to smoke server/;
if (only.includes('lobby')) {
  await withServer('lobby', async (port) => {
    const b = await launch(LAUNCH);
    const ctx = await b.newContext({ viewport: { width: 1280, height: 720 } });
    const page = await ctx.newPage();
    await run('lobby', page, { query: '?nocache&args=' + encodeURIComponent(`--goto=create --connect=ws://127.0.0.1:${port}/`), marker: LOBBY_MARKER, settle: 3 });
    await ctx.close(); await b.close();
  });
}
if (only.includes('lobby-wss')) {
  await withServer('lobby-wss', async (port) => {
    const tlsServer = await serve(dist, 0, { coi: argv.includes('--coi'), tls: selfSignedCert(), proxy: { '/h5host/': `127.0.0.1:${port}` } });
    const tlsBase = `https://127.0.0.1:${tlsServer.address().port}/`;
    const b = await launch(KIND === 'firefox' ? LAUNCH : { ...LAUNCH, args: [...LAUNCH.args, '--ignore-certificate-errors'] });
    try {
      const ctx = await b.newContext({ viewport: { width: 1280, height: 720 }, ignoreHTTPSErrors: true });
      const page = await ctx.newPage();
      await run('lobby-wss', page, { base: tlsBase, marker: LOBBY_MARKER, settle: 3,
        query: '?nocache&args=' + encodeURIComponent(`--goto=create --connect=wss://127.0.0.1:${tlsServer.address().port}/h5host/`) });
      await ctx.close();
    } finally { await b.close(); tlsServer.close(); }
  });
}
// lobby-online: the DEPLOYED page (--online-site, default https://h5reborn.int.rowansserver.com/) joins the hosted
// h5server through its wss:// route (--online-server, default <site>/play/; docs/MULTIPLAYER.md "Online (hosted
// server)"). Reaching "Connected" means the browser's data fingerprint (from the picked --install) matched the server's.
if (only.includes('lobby-online')) {
  const site = opt('--online-site', 'https://h5reborn.int.rowansserver.com/');
  const wss = opt('--online-server', site.replace(/^http/, 'ws') + 'play/');
  const b = await launch(LAUNCH);
  try {
    const ctx = await b.newContext({ viewport: { width: 1280, height: 720 } });
    const page = await ctx.newPage();
    await run('lobby-online', page, { base: site, marker: /\[H5\] web: lobby: Connected to /, settle: 3,
      query: '?nocache&args=' + encodeURIComponent(`--goto=create --connect=${wss}`) });
    await ctx.close();
  } finally { await b.close(); }
}
// online: Multi Player → Online in the browser build. The page over https with the hosted server's proxy path
// (/play/ -> the server, as on the LAN server, docs/MULTIPLAYER.md "Online (hosted server)"); no address is given: the
// game must derive wss://<page origin>/play/ itself, connect and list the server's rooms (Chess Mode channel).
if (only.includes('online')) {
  await withServer('online', async (port) => {
    const tlsServer = await serve(dist, 0, { coi: argv.includes('--coi'), tls: selfSignedCert(), proxy: { '/play/': `127.0.0.1:${port}` } });
    const tlsBase = `https://127.0.0.1:${tlsServer.address().port}/`;
    const b = await launch(KIND === 'firefox' ? LAUNCH : { ...LAUNCH, args: [...LAUNCH.args, '--ignore-certificate-errors'] });
    try {
      const ctx = await b.newContext({ viewport: { width: 1280, height: 720 }, ignoreHTTPSErrors: true });
      const page = await ctx.newPage();
      await run('online', page, { base: tlsBase, marker: LOBBY_MARKER, settle: 3,
        query: '?nocache&args=' + encodeURIComponent('--goto=online --online-mode=duel') });
      await ctx.close();
    } finally { await b.close(); tlsServer.close(); }
  });
}
// online-e2e: the browser build as a player on the online server, driven through the screens by a UI script
// (game/src/Dev/UiScript.cs; docs/MULTIPLAYER.md "Online end-to-end checks"): --e2e-script FILE (served next to the page),
// --online-server URL (default the hosted LAN server), --e2e-name NAME. Typically the joining side of a duel that a
// desktop instance creates (tools/online-e2e/scripts/duel.B.txt with @A@ replaced by the creator's name). Passes when the
// script reaches its end ("[UISCRIPT] done"); its last "[UISCRIPT] hash" line is in results.json `hash`.
if (only.includes('online-e2e')) {
  const script = opt('--e2e-script');
  if (!script) { console.error('online-e2e needs --e2e-script FILE'); process.exit(2); }
  fs.mkdirSync(path.join(dist, 'e2e'), { recursive: true });
  fs.copyFileSync(script, path.join(dist, 'e2e', 'script.txt'));
  const server = opt('--online-server', 'https://h5reborn.int.rowansserver.com');
  const args = `--skip-intro --name=${opt('--e2e-name', 'e2eWeb')} --online-server=${server} --ui-script=e2e/script.txt`;
  const b = await launch(LAUNCH);
  try {
    const ctx = await b.newContext({ viewport: { width: 1280, height: 720 } });
    const page = await ctx.newPage();
    await run('online-e2e', page, { marker: /\[UISCRIPT\] (done|FAIL)/, settle: 1, query: '?nocache&args=' + encodeURIComponent(args),
      after: async (pg, log) => {
        const fail = log.find((l) => /\[UISCRIPT\] FAIL/.test(l));
        const hash = log.map((l) => /\[UISCRIPT\] hash (.*)/.exec(l)).filter(Boolean).map((m) => m[1]).pop();
        return { result: fail ? 'script-failed' : 'ok', hash, ...(fail ? { failure: fail } : {}) };
      } });
    await ctx.close();
  } finally { await b.close(); }
}
if (only.includes('persist')) {
  // user:// in IndexedDB: visit 1 quicksaves on an adventure map; visit 2 (same browser profile) must list the save,
  // export it as a zip and import it back under a new name (applied on the reload of visit 3).
  const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'h5web-'));
  try {
    let { ctx, page } = await visit(profile, 'persist-save', { query: '?nocache&args=' + encodeURIComponent(opt('--map-arg', '--adventure=A2M1') + ' --save-dev=quicksave'),
      marker: /\[H5\] web: adventure on screen/, then: [/\[H5\] saved "/, /user data changed/], settle: 2 });
    await ctx.close();
    ({ ctx, page } = await visit(profile, 'persist-reload', { query: '?nocache&args=--skip-intro', marker: /\[H5\] web: user data .*saves\/[^,]+\.sav/, then: [/\[H5\] web: main menu on screen/], settle: 2,
      after: async (pg) => {
        const r = await pg.evaluate(async () => {
          const files = await h5saves.listUserFiles();
          const sav = files.find((f) => /saves\/[^/]+\.sav$/.test(f.name));
          if (!sav) return { result: 'no-save-in-idb', files: files.map((f) => f.name) };
          const zipped = h5saves.zip([{ name: sav.name.replace(/[^/]+\.sav$/, 'imported-copy.sav'), data: sav.data }]);
          const back = await h5saves.unzip(await zipped.arrayBuffer());
          await h5saves.stageImport([new File([zipped], 'export.zip')]);
          return { result: back.length === 1 && back[0].data.length === sav.data.length ? 'ok' : 'zip-roundtrip-failed', idbFiles: files.length, saveBytes: sav.data.length };
        });
        return r;
      } }));
    page = ctx.pages()[0];
    await run('persist-import', page, { pick: true, query: '?nocache&args=--skip-intro', marker: /H5SAVES_IMPORTED 1/, then: [/\[H5\] web: user data .*imported-copy\.sav/], settle: 1 });
    await ctx.close();
  } finally { fs.rmSync(profile, { recursive: true, force: true }); }
}
server.close();
fs.writeFileSync(path.join(outDir, 'results.json'), JSON.stringify({ ...results, environment }, null, 2));
if (opt('--record-shaders')) await writeShaderList(path.resolve(opt('--record-shaders')));
console.log(JSON.stringify({ ...results, environment }, null, 2));
// One line per perf window (also in results.json): fps, p50 / p95 / max frame ms, frames over 100 ms.
for (const [name, r] of Object.entries(results)) {
  if (!r.perf) continue;
  console.log(`PERF ${name}: start-up ${JSON.stringify(r.perf.startup)} wasm peak ${r.wasmPeakMB} MB gc ${r.perf.memory.gcMB} MB vram ${r.perf.memory.vramMB} MB`);
  for (const [w, f] of Object.entries(r.perf)) if (f && typeof f === 'object' && 'frames' in f)
    console.log(`PERF ${name} ${w}: ${f.frames} frames / ${f.seconds}s, ${f.fps} fps, p50 ${f.p50} p95 ${f.p95} p99 ${f.p99} max ${f.max} ms, >100 ms: ${f.over100}; work/frame mean ${f.busyMean} p50 ${f.busyP50} p95 ${f.busyP95} ms`);
}
// 0 = all ok; 3 = only environment failures (no WebGL 2 in this browser); 1 = a real failure.
const all = Object.values(results);
const real = all.filter((r) => !(r.result === 'ok' && !r.pageErrors) && !String(r.result).startsWith('env:'));
if (!real.length && all.some((r) => String(r.result).startsWith('env:'))) console.log('ENVIRONMENT FAILURE (not a page failure): the page found no WebGL 2 in this headless browser.');
process.exit(real.length ? 1 : all.some((r) => String(r.result).startsWith('env:')) ? 3 : 0);
