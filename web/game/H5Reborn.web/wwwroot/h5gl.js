// WebGL calls that make the page wait for the GPU process, answered without the wait when the answer is known
// (docs/WEB_BUILD.md, Frame rate). Loaded before the engine; `?noglmemo` turns it off.
//
// checkFramebufferStatus: Godot's Compatibility renderer checks its 3D back buffer's framebuffer in every frame that
// needs it (RenderSceneBuffersGLES3::check_backbuffer; the adventure map does). In WebGL the call is a synchronous round
// trip to the GPU process that waits for every command queued before it: a browser CPU profile of the adventure map had
// 12-18 % of the page's time in it. A framebuffer's completeness only changes when an attachment changes or an attached
// image gets new storage, so a "complete" answer is remembered until a call that could change it is made on that context:
// attaching anything to any framebuffer, deleting a framebuffer or an attached texture / renderbuffer, or new storage
// (texImage*, texStorage*, renderbufferStorage*, ...) for a texture or renderbuffer that has ever been attached. Other
// uploads (Godot re-uploads every skeleton's bone texture each frame) keep the answer. Only "complete" is remembered
// (Godot does nothing but log on other answers). Nothing drawn changes.
(() => {
  if (typeof WebGL2RenderingContext === 'undefined' || new URLSearchParams(location.search).has('noglmemo')) return;
  const P = WebGL2RenderingContext.prototype;
  const counts = { asked: 0, answered: 0 };
  const FRAMEBUFFER = 0x8D40, DRAW = 0x8CA9, READ = 0x8CA8, COMPLETE = 0x8CD5, TEXTURE0 = 0x84C0;
  const CUBE = 0x8513, CUBE_X = 0x8515, CUBE_LAST = 0x851A;
  // Per context: the epoch, bound framebuffers, active unit, bound textures (unit -> target -> texture), the bound
  // renderbuffer, the images ever attached, and framebuffer -> the epoch it was last found complete at.
  const state = new WeakMap();
  const st = (gl) => {
    let s = state.get(gl);
    if (!s) state.set(gl, s = { epoch: 0, draw: null, read: null, unit: 0, tex: [], rb: null, attached: new WeakSet(),
      complete: new WeakMap(), complete0: -1 });
    return s;
  };
  const wrap = (name, before) => {
    const f = P[name];
    if (typeof f !== 'function') return;
    P[name] = function () { before(st(this), arguments); return f.apply(this, arguments); };
  };
  wrap('bindFramebuffer', (s, [t, fb]) => {
    if (t === FRAMEBUFFER) s.draw = s.read = fb; else if (t === DRAW) s.draw = fb; else if (t === READ) s.read = fb;
  });
  wrap('activeTexture', (s, [u]) => { s.unit = u - TEXTURE0; });
  wrap('bindTexture', (s, [t, tex]) => { (s.tex[s.unit] ??= {})[t] = tex; });
  wrap('bindRenderbuffer', (s, [, rb]) => { s.rb = rb; });
  const boundTex = (s, t) => s.tex[s.unit]?.[t >= CUBE_X && t <= CUBE_LAST ? CUBE : t];
  // Attaching: a new epoch, and the image is remembered as attached.
  wrap('framebufferTexture2D', (s, a) => { s.epoch++; if (a[3]) s.attached.add(a[3]); });
  wrap('framebufferTextureLayer', (s, a) => { s.epoch++; if (a[2]) s.attached.add(a[2]); });
  wrap('framebufferRenderbuffer', (s, a) => { s.epoch++; if (a[3]) s.attached.add(a[3]); });
  wrap('deleteFramebuffer', (s) => { s.epoch++; });
  for (const name of ['deleteTexture', 'deleteRenderbuffer']) wrap(name, (s, [o]) => { if (o && s.attached.has(o)) s.epoch++; });
  // New storage for the bound texture / renderbuffer: a new epoch only if that image was ever attached.
  for (const name of ['texImage2D', 'texImage3D', 'texStorage2D', 'texStorage3D', 'compressedTexImage2D', 'compressedTexImage3D', 'copyTexImage2D'])
    wrap(name, (s, [t]) => { const tex = boundTex(s, t); if (!tex || s.attached.has(tex)) s.epoch++; });
  for (const name of ['renderbufferStorage', 'renderbufferStorageMultisample'])
    wrap(name, (s) => { if (!s.rb || s.attached.has(s.rb)) s.epoch++; });
  // Extensions that attach images (multiview, multisampled render-to-texture) do it through their own objects.
  const getExt = P.getExtension;
  P.getExtension = function (name) {
    const ext = getExt.call(this, name), gl = this;
    if (ext && !ext.h5glWrapped)
      for (const k of ['framebufferTextureMultiviewOVR', 'framebufferTextureMultisampleMultiviewOVR', 'framebufferTexture2DMultisampleEXT', 'renderbufferStorageMultisampleEXT']) {
        const f = ext[k];
        if (typeof f !== 'function') continue;
        ext[k] = function () { st(gl).epoch++; return f.apply(ext, arguments); };
        ext.h5glWrapped = true;
      }
    return ext;
  };
  const check = P.checkFramebufferStatus;
  P.checkFramebufferStatus = function (target) {
    const s = st(this);
    counts.asked++;
    const fb = target === READ ? s.read : s.draw;
    if (fb ? s.complete.get(fb) === s.epoch : s.complete0 === s.epoch) { counts.answered++; return COMPLETE; }
    const r = check.call(this, target);
    if (r === COMPLETE) { if (fb) s.complete.set(fb, s.epoch); else s.complete0 = s.epoch; }
    return r;
  };
  // h5gl.stats(): how many checks were made and how many were answered from memory (smoke.mjs results.json glMemo).
  globalThis.h5gl = { stats: () => ({ ...counts }) };
})();
