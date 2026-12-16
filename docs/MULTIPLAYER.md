# H5Reborn multiplayer

The original game found LAN games with broadcast packets and used Ubisoft's (now dead)
servers for internet play. H5Reborn replaces both with:

| How players connect | Works where | Notes |
|---|---|---|
| **LAN discovery** | same network | Games appear automatically in the original *Servers list* window. |
| **Join by address** | LAN, VPN, port-forwarded internet | Type `192.168.1.20`, `host:27615`, `[ipv6]:27615`, or `wss://games.example.com`. |
| **Online lobby + join code** | anywhere on the internet | A host lists its game on a master server; others pick it from the list or type the 6-letter code. NAT hole punching, falling back to a relay. |
| **Dedicated server** (`h5server`) | anywhere | Optional; same protocol, can also list itself online. |

Any player can host from inside the game. Gameplay is always authoritative on the host:
the server applies every command (taking the player's side from the connection, never
from the client) and every client keeps a lockstep replica whose state hash is checked
after each update (see `src/H5.Duel/DuelSession.cs`).

## Architecture

```
            ┌─────────────── one port (default 27615) ───────────────┐
 client ──► │ TCP  : native frames  ─┐                               │
 browser ─► │ TCP  : WebSocket (HTTP upgrade, wss via proxy) ─┼─► LobbyServer ─► game sessions (duel, …)
 internet ► │ UDP  : reliable channels (direct / punched / relayed) ─┘  │
            └────────────────────────────────────────────────────────┘
                     ▲ LAN beacon (UDP 27616)        ▲ master registration (UDP) + HTTP heartbeat
```

* **Transport-agnostic protocol** – every message is one frame on an `IFrameChannel`
  (`src/H5.Net/Transport`): `TcpFrameChannel` (4-byte length prefix),
  `WebSocketFrameChannel` (one binary message per frame) and `ReliableUdpChannel`
  (fragmentation, cumulative + selective acks, RTT-based retransmit, keepalive).
  `LobbyServer.AttachChannel` adopts any of them, so desktop, browser and NAT-traversed
  players share the same lobby and game.
* **Port sharing** – `PortSharing` peeks at each TCP connection: `GET ` means a WebSocket
  upgrade, anything else is a native client. Hosts and `h5server` therefore need a single
  TCP port (plus UDP on the same number).
* **Reconnects** – `Welcome` carries a resume token. If a connection drops during a game the
  server holds the seat for 90 s (`ReconnectGrace`); `NetClient` redials with the same
  connector and the server replays the missed `GameUpdate`s (or the whole game if the client
  lost its state). Commands that were in flight are simply re-issued by the player. A redial that drops
  or gets no answer within 10 s is retried until `ReconnectWindow` (75 s) runs out; when the server no longer
  holds the seat (grace expired, game over, server restarted) it answers with a new player id and the client
  reports the disconnect instead of waiting. A connection on which nothing arrives for `IdleTimeout` (60 s; the
  client pings every 3 s) is treated as dead, so a host that vanished without closing the socket also starts a
  reconnect. The server answers pings without taking its lock, so a long computer turn on the host never looks
  like a dead connection.
* **Version/data checks** – `Hello` carries the protocol version and a fingerprint of the
  game archives and mods; mismatches are refused with an explanatory message box.

### LAN discovery (`src/H5.Net/Discovery`)
Browsers probe UDP 27616 on the IPv4 limited broadcast, every interface's directed
broadcast, the multicast group `239.255.27.15` and the IPv6 link-local group `ff02::2715`
(per interface). Hosts answer each probe with a unicast JSON reply (name, port, players,
open rooms, protocol version, data fingerprint). This works on multi-homed PCs, Wi-Fi +
Ethernet bridges and IPv6-only links, unlike the original single broadcast.

### Online lobbies (`src/H5.Master`, `src/H5.Net/Master`)
The master server never sees game rules or state; games are hosted by players.

* **HTTP API** (JSON): `GET /api/info`, `GET /api/lobbies?fingerprint=&protocol=`,
  `GET /api/lobbies/code/{code}`, `POST /api/lobbies` (returns id, join code and a secret
  host token), `PUT /api/lobbies/{id}` heartbeat and `DELETE /api/lobbies/{id}` (both need
  the `X-Host-Token` header). Lobbies expire 45 s after the last heartbeat.
* **UDP rendezvous** (same socket as the relay, port 27621): the host sends `register`
  every 2.5 s from its game socket, which records its public endpoint and keeps its NAT
  mapping open. A joiner sends `join` (code or id); the master answers with the host's
  public + LAN endpoints and tells the host the joiner's endpoints. Both sides punch; the
  joiner connects to whichever endpoint answers.
* **Relay fallback** – if no punch succeeds within ~3 s (symmetric NATs, strict firewalls),
  both sides wrap datagrams in relay envelopes addressed to the master, which forwards them
  (per-session bandwidth cap). The reliable channel is identical either way.
* **WebSocket bridge** – `wss://master/ws/join?code=ABC123`: the master opens a reliable UDP
  channel to the host (the host already accepts packets from the master) and splices it to
  the WebSocket. This is how browser players, or desktops behind UDP-blocking firewalls,
  join desktop-hosted games.
* **WebRTC signalling** – `wss://master/ws/signal?code=…` relays `rtc_offer` /
  `rtc_answer` / `rtc_ice` between a browser joiner and the host. Desktop hosts currently
  answer `rtc_unsupported`, so browsers fall back to the bridge. (See *Decisions*.)
* **Router port mapping** – when a player publishes online, the host tries NAT-PMP and then
  UPnP IGD to forward its port (so direct connections work even without punching). This is a
  per-player setting (`MapRouterPorts`, default on) and is removed again when the game closes.
* **Abuse limits** – per-IP HTTP rate limiting (120/min, 10 lobby creations/min), per-IP UDP
  rendezvous limit, max lobbies per IP, relay bandwidth cap per session, idle expiry. No
  secrets are stored in the repository; everything is configured by environment variables.

## Hosting an online game (players)

1. Someone runs a master server (see below) — or you use a friend's.
2. In the game: **Multi Player → Local Network → Connect...**, enter the master's address in
   *Online server* (e.g. `https://heroes.example.com`). It is remembered.
3. To host: tick **Host this game** and **List online (join code)**, press *Host*, then
   *Create* a duel room. The join code is shown in the player panel. Alternatively host first
   and tick *List online* in the *Create Game* dialog.
4. To join: pick the game in the servers list, or type its 6-letter code in *Connect...*.

Without any master you can still play on a LAN (automatic) or by typing the host's IP
address (the host forwards TCP+UDP 27615, or both use a VPN such as Tailscale/ZeroTier).

## Running the master server (operators)

The master is a small ASP.NET Core app (`h5master`). It needs **one TCP port for HTTP /
WebSockets and one UDP port** for rendezvous and relay; UDP cannot go through an HTTP
reverse proxy, so it must reach the server directly.

### Docker + automatic TLS (recommended)
```
git clone <this repo> && cd H5Reborn/deploy/master
# edit Caddyfile: replace heroes.example.com with your DNS name
docker compose up -d --build
```
Open **80/tcp, 443/tcp and 27621/udp** in the server's firewall. Players use
`https://heroes.example.com` as their online server; browsers connect to
`wss://heroes.example.com/ws/...`.

### Without Docker
```
dotnet publish src/H5.Master -c Release -o /opt/h5master
H5_MASTER_URLS=http://127.0.0.1:27620 H5_MASTER_UDP_PORT=27621 dotnet /opt/h5master/h5master.dll
```
Put nginx/Caddy in front for TLS. nginx needs WebSocket upgrade headers:
```
location / {
    proxy_pass http://127.0.0.1:27620;
    proxy_http_version 1.1;
    proxy_set_header Upgrade $http_upgrade;
    proxy_set_header Connection "upgrade";
    proxy_set_header X-Forwarded-For $remote_addr;
    proxy_read_timeout 1h;
}
```
(Run it as a systemd service with `Restart=always`.)

### Environment variables
| Variable | Default | Meaning |
|---|---|---|
| `H5_MASTER_URLS` | `http://0.0.0.0:27620` | HTTP/WebSocket listen URLs (`;`-separated) |
| `H5_MASTER_UDP_PORT` | `27621` | UDP rendezvous/relay port (advertised to clients via `/api/info`) |
| `H5_MASTER_UDP_BIND` | `0.0.0.0` | UDP bind address |
| `H5_MASTER_MAX_LOBBIES` | `2000` | Total listed games |
| `H5_MASTER_MAX_LOBBIES_PER_IP` | `4` | Games one address may list |
| `H5_MASTER_RELAY_KBPS` | `512` | Relay bandwidth cap per session |
| `H5_MASTER_MAX_RELAYS` | `2000` | Concurrent relay sessions |
| `H5_MASTER_REQUESTS_PER_MINUTE` | `120` | HTTP requests per IP per minute |
| `H5_MASTER_MOTD` | – | Message of the day (returned by `/api/info`) |

Behind a proxy the client derives the UDP endpoint from the master URL's host name and the
advertised UDP port, so the DNS name must resolve to the machine receiving UDP.

### Pointing clients at a master
* Desktop: *Connect...* dialog → *Online server* (stored in `user://net_settings.json`), or
  the `H5_MASTER` environment variable, or `--master=URL` on the command line.
* Dedicated server: `h5server --public https://heroes.example.com [--map-ports]` or `H5_MASTER`.
* Browser build (future): the same setting; it uses the `wss://…/ws/join` bridge (and WebRTC
  once implemented).

## Dedicated server
```
h5server [--port 27615] [--name "My server"] [--bind ADDR] [--no-lan] [--public MASTER_URL] [--map-ports]
```
Needs a local copy of the game data (for rules and the data fingerprint). Forward TCP+UDP on
its port, or list it on a master.


## Online (hosted server)

A permanent `h5server` runs on the LAN server (docker container `h5reborn-server`, next to the web build; a second one,
`h5reborn-server-stock`, on the stock 3.1 data), so players
can play duels, triple duels and adventure maps against each other without anyone hosting. Every room on it is created
by a player (the creator is the room's host: it picks the map / settings and presses start); the server runs the
authoritative session headless.

### Contract for the client (Multiplayer → Online)
| | |
|---|---|
| **Server URL (LAN / WireGuard)** | `wss://h5reborn.int.rowansserver.com/play/` (trailing `/` matters) |
| **Server URL (internet)** | `wss://h5reborn.rowansserver.com/play/` — outside the LAN Caddy asks for HTTP basic auth: a browser page opened from that origin already carries the credentials; a desktop client puts them in the URL, `wss://user:password@h5reborn.rowansserver.com/play/` (`WebSocketFrameChannel` sends them as an `Authorization: Basic` header) |
| **Desktop on the LAN** | also `192.168.178.124:27615` (native TCP; UDP on the same port) |
| **Stock 3.1 players** | `wss://h5reborn.int.rowansserver.com/play-stock/` (`wss://h5reborn.rowansserver.com/play-stock/`), LAN `192.168.178.124:27625` — the same server on the unmodded Tribes of the East 3.1 data. A client can offer the one whose data matches (MMH 5.5 install → `/play/`, stock → `/play-stock/`; `GameInstall.IsMmh55`), or try `/play/` and fall back on `data_mismatch` |
| Transport | `WebSocketFrameChannel.ConnectAsync(uri)` — one binary WebSocket message per frame (desktop and browser alike); `NetClient.ConnectAsync(connector, name, fingerprint)` |
| Protocol | the normal lobby protocol (`src/H5.Net/Protocol.cs`, version `ProtocolInfo.Version`): `Hello` → `Welcome` (keep the resume token), `ListRooms` → `RoomList`, `CreateRoom` / `JoinRoom` / `SetPlayerOptions` / `SetReady` / `StartGame` / `GameCommand`, exactly as with a desktop host |
| Room modes | `duel` (2 players, options `{"preset":N}`), `triple` (2 players, options `{"triple":[{"preset","random"}×3]}`), `adventure` (1–8 players, settings = `AdvNetSettings` JSON: a map id from the map catalogue — the paks' maps, MMH55's SP / ARMG maps, the user's `Maps/*.h5m` that were copied to the server (`user:<file name>`) — or `"rmg":{…}` for a random map; setup rows go through `SetupRequest` as on a desktop host) |
| User maps | for a `user:<name>` map the creator also sends its file: settings field `userMapData` = base64 of the `.h5m` (≤ 5 MB) in `CreateRoom` (or `SetRoomSettings`). The server keeps it and the room's settings come back with `userMapHash` instead (send that unchanged in later `SetRoomSettings`); the game start carries the bytes to every player, so the others need not have the map. Without it, a user map the server does not have is refused (`settings`: "…send it with the room (userMapData)") |
| Data check | `/play/` runs the user's **MMH 5.5** data (same `data/*.pak`, `UserMODs`, `UserCampaigns` as `G:/HoMM 5 - Tribes of the East (5.5)`; fingerprint `E8D03855E6D7720C`), `/play-stock/` the stock 3.1 install (`6039F252EBFDF9CD`); a client with other data gets `ErrorMsg("data_mismatch")` right after `Hello`. A browser that picked the same install matches (checked by `smoke.mjs --only lobby-online`) |
| Errors | `ErrorMsg(code, text)`: `version`, `data_mismatch`, `mode`, `settings` (e.g. a map the server does not have), `room`, `password`, `start` |
| Saves | the server keeps them: see "Saving network games" below (`ListSaves` / `GetSave` / `DeleteSave`, a load room is `CreateRoom` with settings `{"load":"<id>"}`) |

The client needs nothing else: no master server, no join code. Refreshing the room list is `ListRooms` on the open
connection; the client's 3 s pings keep the connection alive through Caddy / nginx (1 h idle timeout).

### In the game (Multi Player → Online)
* **Online** sits in the MultiPlayer panel's free row (between Local Network and Back) and sends the exe's `ubi_com`
  message. It skips the ubi.com login and connects straight to the server (`LobbyService.ConnectOnlineAsync`):
  the browser build uses the page's own origin (`location.origin`, so `https://…/` becomes `wss://…/play/`);
  the desktop build uses the **Online server** of *Profile* (user://net_settings.json `OnlineServer`, default
  `https://h5reborn.int.rowansserver.com`). An address without a path gets the instance matching the player's data:
  `/play/` for an MMH 5.5 install, `/play-stock/` for stock 3.1 (`GameInstall.IsMmh55`); `http(s)` becomes `ws(s)`.
  A `data_mismatch` answer is shown as a message box naming the server's data and the player's.
* **Login**: when the server answers HTTP 401 (desktop, public URL behind basic auth) the lobby asks for a user name and
  password; they are stored only in user://net_settings.json (`OnlineUser` / `OnlinePassword`) and put in the URL's
  user info, which `WebSocketFrameChannel` sends as an `Authorization: Basic` header (a refused login, HTTP 401, raises
  `UnauthorizedAccessException`). Credentials written in the server address (`https://user:password@host`) work too.
  Nothing is built in.
* **Channel** (the stock *Available Channels* window, `UI/MPChangeChannel`) picks the mode whose rooms are listed:
  *Standard* (`adventure`: scenario, random map; listed on the stock `UI/Lobby` "Standard mode" lobby), *Chess Mode*
  (`duel`) and *3x3 Mode* (`triple`, both on `UI/MPDMLobby`). It opens when Online is entered; the lobby's menu is the
  data's ubi.com menu (Join / Create / Profile / Channel / Exit). *Create* opens the channel's create screen
  (adventure set-up, or the Create Game dialog with the 3x3 box fixed); *Join* joins the selected room. Creating an
  adventure room on a `user:` map sends the map file with it (`userMapData`, base64 of the player's `Maps/<file>`).
* Test switches: `--goto=online` (open the Online lobby), `--online-server=URL` (instead of the setting / page origin),
  `--online-mode=duel|triple|adventure` (channel picked up front), with the lobby's `--create-room=NAME`,
  `--join-first`, `--preset=N`, `--ready`, `--autostart` and the battle's `--autoplay`.
  `--shot=PATH@seconds` (repeatable) saves screenshots without quitting.

### Online end-to-end checks (two game instances, through the screens)
`tools/online-e2e/e2e.sh [--target stock|mmh55] [--server URL] [--timeout S] [--map REGEX] CASE OUT` runs two real game
instances (off-screen and silent through the hidden-desktop launcher, each with its own user folder `OUT/<name>.appdata`
and `--name=`) against the online server and drives both through the screens like players: real synthetic clicks and
keys on the controls, waits on what is shown (`--ui-script=FILE`, game/src/Dev/UiScript.cs; commands in its header). The
scripts are `tools/online-e2e/scripts/CASE.A.txt` (the creating player) and `CASE.B.txt` (the joining one). Each prints
`[UISCRIPT] hash …` lines at its check points: the shared state (a duel's end state; an adventure's day and desync flag,
the battle state at a battle's end, the server's `loaded=` hash of a resumed game). Both sides' lines, in order, must be
equal; an adventure's own view hash differs per player (fog) and is printed apart (`[UISCRIPT] view …`), checked against
the server's on every update (`desync=`). One side failing stops the other. On the shared PC wrap the run in
`/g/H5Reborn-locks/heavy.sh` (one slot for the pair). `tools/online-e2e/web.sh DIST INSTALL CASE OUT` is the same with B
as the web build in headless Chromium (tools/web/harness/smoke.mjs `online-e2e`): the page's fresh profile first
confirms its name box, a battle's `ended` wait is raised to 3000 s (a software-rendered page plays the battle at its own
pace, 20-30 min for a duel) and a failed page stops the desktop side. Each desktop instance runs with its own user data
folder OUT/NAME.appdata (`H5_USERDATA`, tools/hidden-desktop/run.sh), never the user's profile.

The two start heroes rarely meet on the shipped maps: on the 2-player maps and random maps the way between them is
guarded by neutral stacks stronger than a starting army (`chase` attacks a guard only when the pathfinder's mode 3 says
the army is at least as strong, and may still lose), and the campaign maps whose heroes start side by side put both
human players in one team. The `pvp` case therefore starts the room with the test setting `DevStartAdjacent`
(`--dev-start-adjacent`, added by e2e.sh for that case: the server places B's first hero next to A's and reveals the map
around it), so the two players' heroes meet on day 1; `duel` / `triple` cover the duel screens.
`--server local[:PORT]` runs the case against this checkout's own dedicated server (`src/H5.Server`, built if needed,
127.0.0.1, port 27745 by default, the target's install, saves in `OUT/server-saves`), started and stopped by e2e.sh.

| Case | Flow |
|---|---|
| `duel` | A: Multi Player → Online → Chess Mode channel → Create → Create Game → picks a hero; B: the same channel → A's room in the list → Join; leaves (Cancel) and joins again; picks a hero → Ready; A: Start Game; both: tactics ended, auto combat to the end |
| `triple` | the same on the 3x3 Mode channel (one battle of three armies a side) |
| `hostleave` | A creates, B joins, A leaves the wait screen: B is back in the lobby with "The host has canceled the game" |
| `adventure` (`--map REGEX`) | Standard channel → Create → the network set-up screen: the map row matching REGEX (a user map is uploaded with the room) → Create → the wait screen; B joins and is Ready; A readies its own row (its state arrow) and starts; both walk their heroes at each other (`chase`: the way to the other hero through the explored map, neutral guards fought on auto combat) until they meet; the battle on auto combat; back on the map |
| `adventure-rmg` | the same with Generate a Map (Map Size Tiny, Monster Level Weak and Number of Players Two fixed by their rows' check boxes) |
| `adventure3` | `adventure` on a map with a third player slot: the host turns that row to a computer player (its state arrow) before readying |
| `load` | `adventure` (by days, no chase) until day 2; A orders a save (Esc → Save) and both play to day 3 and leave (Esc → Main Menu); A: Create → Load → the server's list → the save; B joins (its saved seat by name); the resumed state is the saved one (`loaded=`) on both |
| `pvp` | `adventure` with `--dev-start-adjacent` (run with `--map '^2 player hard'` or another two-player map): both chase, the battle between the two players on auto combat on both sides, its result and the map afterwards equal on both (hash lines, no desync); then `load`'s save on day 2 (`@A@ pvp`), both to day 3, leave, A resumes it and B takes its seat: the resumed state equal on both. E.g. `tools/online-e2e/e2e.sh --server local --map '^2 player hard' pvp OUT` |
| `ally` | (MMH 5.5, `--map '^The Suspicion'`: Maps/Scenario/A1C1M2, two allied humans) A turns the third row to a computer and starts; A walks Freyda onto B's allied Laszlo: the meeting (side-by-side hero screen) opens for A, is closed;; A gives one creature to Laszlo (`trade`: a split onto the ally, through the session), the update shows it; both play to day 2 without desync |
| `login401` | one instance against `tools/online-e2e/auth401.py PORT LOG` (`--server http://127.0.0.1:PORT`): the login dialog comes up, takes a user name and password, retries (the endpoint logs the user name it got), is refused, asks again |

`e2e.sh` runs as many instances as the case has scripts (`CASE.C.txt` / `CASE.D.txt`: a third / fourth player, `@C@` /
`@D@` in the scripts); the hash lines of a player that leaves early must be a prefix of the others'.

### Netplay soak (many days, 2 and 3 real clients)
`tools/dev/netplay.sh [--target stock|mmh55|both] [--cases LIST] [--days N] OUT` plays network adventure games for many
days with real game clients (each through the hidden-desktop launcher) against this checkout's own `h5server`
(`--server local:PORT`), one heavy.sh slot per case, on both data sets by default, and prints a PASS/FAIL line per case.
A case passes when every client's script ran to its end, the clients' `hash` lines agree, no client desynced (each
client's view is checked against the server's hash of it on every update; a mismatch fails the soak at once) and no
client or server log has an exception or an engine `ERROR:` line.

The clients play with the UI script command `soak DAY [T] [STALL]` (game/src/Dev/UiScript.cs): on each of its turns the
player's bot (`SimpleAdventureBot.PlayNetworkTurnSteps`: builds, hires, picks up the garrison, walks at treasures, mines,
dwellings, weak neutrals and enemy towns) sends one command at a time through the screen's own session (the host's answer
arrives and plays before the next), boxes are answered with their OK / Yes (level-ups, also ones gained in another
player's turn, questions, notices), End Turn is the E key, and every battle the player is in (neutrals, the other player,
a defence in another player's turn) is fought on auto combat. It fails when a day lasts longer than STALL seconds
(default 600), when End Turn is refused six times in a row (the refusal is named), or on a desync. Other commands used:
`chat TEXT` (enter_chat, the text, Enter; the others `wait` for it), `netdrop` (the client's transport is closed as a
network failure would: it must redial and resume its seat within 120 s, `NetClient.DropTransportForTest`).

| Case | Flow |
|---|---|
| `soak2` (`H5_NETPLAY_MAP2`, default `^Duel`) | 2 players: soak to day 3, chat both ways, B's connection dropped on its turn and resumed, soak to day 4, A orders a save, soak to day N, both leave, A resumes the save from the server's list, B takes its seat, soak 2 more days |
| `soak3` (`H5_NETPLAY_MAP3`, default `^Trefoil`) | 3 players: soak to day 2, chat, C leaves the running game on day 3, A and B soak to day N |
| `pvp`, `ally` | the e2e cases above (the battle between the two players with save + resume; allied heroes meeting, MMH 5.5 only) |

Logs and screenshots per case in `OUT/<target>-<case>/` (`e2e.out`, one log per client, `server.log`). A full run (both
data sets, 8 days) takes a few hours; `--cases soak2 --days 4 --target mmh55` is a quick check. The headless soak
(tests/H5.AdvNet.Tests/Soak, `SoakTests`: the same server code, bots on bare replicas, drops, resyncs, saves, server
restarts) is the automated variant in the test suite.

### Deployment (operators)
* **Where**: `ssh server`, `/opt/containers/config/apps/h5reborn-web` (docker compose project of the web build, its own
  git repo). Services `h5reborn-server` (MMH 5.5, port 27615) and `h5reborn-server-stock` (stock 3.1, port 27625), one
  image `h5reborn-server:latest` built from `deploy/server/Dockerfile` (`dotnet publish src/H5.Server`, runtime
  `mcr.microsoft.com/dotnet/runtime:8.0`, `h5server --game-dir /gamedata --no-lan`). nginx (`h5reborn-web`) forwards
  `location /play/` and `/play-stock/` to them over the compose network `game`, so Caddy's TLS and the public name's
  basic auth apply; the ports are also published on the LAN (TCP + UDP).
* **Update / redeploy** after a change to the server code (from this repository, any machine with `ssh server`):
  `deploy/server/deploy.sh` (sources of `HEAD`; `deploy.sh <rev>` another commit, `deploy.sh --dirty` the working tree).
  It sends `src/`, `Directory.Build.props` and `deploy/server/` to the app folder's `server-src/` (git-ignored), builds
  the image there and recreates both containers (running adventure games are autosaved first; the players resume them from the save list). `server-src/REVISION` says what is deployed.
  Protocol changes (`ProtocolInfo.Version`) need the web build (`site/`) and the players' desktop builds updated too.
* **Game data**: `deploy/server/sync-gamedata.sh` (MMH 5.5, default `G:/HoMM 5 - Tribes of the East (5.5)` →
  `gamedata/`) and `deploy/server/sync-gamedata.sh "G:/HoMM 5 - Tribes of the East" gamedata-stock`. They copy only what
  the server reads — `data/*.pak`, `UserMODs/*.h5u|zip`, `UserCampaigns/*.h5c` (all of them: they make up the
  fingerprint), `Maps/*.h5m`, `DuelPresets/*.h5p` — into git-ignored, mode-750 folders outside `site/`, mounted
  read-only. Re-run after the install changes (a new MMH55 version, new user maps), then
  `docker compose restart h5reborn-server` on the server. Never commit game data.
* **Saves**: `server-saves/` (MMH 5.5) and `server-saves-stock/` in the app folder (git-ignored, mounted at `/saves`,
  `H5_SAVE_DIR=/saves`): one `<id>.sav` per save (the normal network save format). Keep them across redeploys; deleting
  a file removes the save. `stop_grace_period: 30s` lets the server write the running games' autosaves when it stops.
* **Logs**: `docker logs -f h5reborn-server` (rooms created / started / ended, connections). `docker compose ps` for state.
* **Check it end to end** (from a LAN PC with the same installs; skips when the server is unreachable):
  ```
  H5_ONLINE=1 H5_GAME_DIR="G:/HoMM 5 - Tribes of the East (5.5)" dotnet test tests/H5.AdvNet.Tests --filter FullyQualifiedName~OnlineServerTests --logger "console;verbosity=detailed"
  H5_ONLINE=1 H5_ONLINE_WSS=wss://h5reborn.int.rowansserver.com/play-stock/ H5_ONLINE_TCP=192.168.178.124:27625 dotnet test tests/H5.AdvNet.Tests --filter FullyQualifiedName~OnlineServerTests
  node tools/web/harness/smoke.mjs <any dir> --install "G:/HoMM 5 - Tribes of the East (5.5)" --only lobby-online
  ```
  The tests connect one client over the `wss://` route (Caddy → nginx → server) and one over native TCP to the LAN port,
  play a duel and a triple duel to the end (state hashes must agree), an adventure map (A2M1, two humans side by side,
  5 days: every update's hash checked, a copy corrupted and resynced, a connection cut and resumed) and start a game on
  an uploaded user map. `SaveRestartResumeOnTheHostedServer` orders a save on day 3 (the server keeps it, the file is fetched with
  `GetSave`), restarts the container while the game runs (`H5_ONLINE_RESTART`, default
  `ssh server docker restart h5reborn-server`; `none` = the players leave instead), reconnects, finds the save and the
  game's autosave in `ListSaves` and resumes the game: the resumed state's hash must be the saved one. In-process, the
  same flow runs in `SoakServerSaveTests.ServerSaveResumedAfterLeaving` / `SoakServerRestartTests.ServerRestartResumesTheRunningGame`. The smoke scenario opens the deployed page in headless Chromium, picks the install and joins
  `/play/` (the browser's data fingerprint must match the server's).

## Decisions

* **Reliable UDP instead of QUIC.** `System.Net.Quic` cannot run on a socket we already
  hole-punched, cannot be wrapped in the relay envelope, and needs TLS certificates on every
  player's PC. Turn-based traffic is tiny, so a simple fixed-window reliable channel
  (`ReliableUdpChannel`) is sufficient and keeps punching, relaying and bridging on one socket.
* **Master is optional and stateless.** Hosts stay authoritative; the master only lists,
  introduces and relays. Restarting it drops listings (hosts re-publish) but not running games
  on direct paths.
* **WebSockets on the game port.** Browsers can't open raw TCP/UDP, and wss through a reverse
  proxy is the standard way to reach them, so every host and server accepts WebSocket clients
  on its normal port, and the master bridges WebSocket joiners to desktop hosts.
* **WebRTC via Godot, not a .NET library.** Godot's web export exposes the browser's native
  `WebRTCPeerConnection`, and desktop Godot has the official webrtc-native extension. The
  mature .NET stack (SIPSorcery) would add a large dependency with a modified licence. So the
  master implements signalling now (`/ws/signal`, `RvMessage` rtc_*), `IRtcAnswerer` is the
  host-side hook, and the DataChannel adapter will live in the Godot layer when the web build
  starts. Until then browsers use the bridge, which already lets them play with desktop hosts.
* **No threads required on the client path.** `NetClient` is driven by `Poll()` from the game
  loop; reconnects are async continuations, not threads; `WebSocketFrameChannel` uses only
  async I/O; `UdpHost.Bind(..., manualPump: true)` replaces its receive/timer tasks with a
  `Pump()` call per frame. Desktop-only pieces (TCP channel, LAN discovery, hosting) may use
  background tasks because a browser can't use those sockets anyway.
* **Adventure-map multiplayer** plugs in the same way as duels: implement
  `IGameSessionFactory`/`IGameSession` for an `H5.Adventure` session (authoritative engine +
  lockstep replica with state hash, like `DuelSession`/`DuelReplica`) and register it in
  `LobbyService.HostAsync` and `SessionFactories.All`. Transport, lobby, reconnect/replay and
  online listing need no changes.
* **Concurrent adventure battles** (simultaneous turns, `docs/rules/SIMULTANEOUS.md` §8): the
  host runs several interactive battles at once; battle commands go to the battle of the
  sender's side, each participant gets only its own battle's updates, and a reconnecting
  client rebuilds a running battle from the replayed updates.

## Saving network games
Any player can save from the in-game menu: the host announces the order to everybody and writes the save into
its own profile when the turn has passed (no battle running). To continue, the host opens *Multi Player →
Create game → Load*, picks the save and creates the room; the other players join and take the saved human
slots (a player gets the slot saved under its name when it picks none). The game starts once every saved human
slot is taken.

### On a dedicated server (`h5server --save-dir PATH`, env `H5_SAVE_DIR`; the hosted server has one)
In the exe the save is a world command every machine executes (`CMPSaveWorldCmd`, vtable 00e487a0, created by
`CMPSaveInterfaceCommand` 00824ce0 with a new GUID and the name; execute 008256a0 writes it into that machine's own list,
as `name`, or `name_2`, `name_3`, … when the list already has the name: 00825830 / 00825a80, format `_%d` at 00e48904);
the reload is the host's (`CHostLoadCommand` 00825530 sends the world to the clients, `CClientLoadCommand`), so a
client never needs the file. On a dedicated server the game runs on the server, so:

* **Ordering** is unchanged (any player, `{"$t":"save","name":…}`, written when the turn has passed). The server keeps
  the file in its store and the `saved` notice carries its id: `{"saved":name,"id":"s…"}`.
* **Every player's copy**: the desktop client fetches the file (`GetSave("adventure", id)` → `SaveData(mode, id, data)`,
  `data` = base64 of the `.sav`) and writes it into its profile's network save list under the exe's unique name
  (`game/src/AdvNet/ServerSaveCopies.cs`, hooked from `AdvNetGame`), so it can also reload it later as a host of its own.
* **Daily network autosave** (the room's autosave option, `AdvNetSettings.Autosave`): issued once a day by whoever
  runs the game, not ordered by the players (their clients' own turn autosave does nothing in a network game). In the
  exe the network branch of 007f9e10 picks "Autosave 1..3" (rotating) and sends one `CMPSaveWorldCmd` with the
  autosave flag (008236d0, DL = 1 at 007fa0e2): no "save was ordered" announce, every machine writes it under exactly
  that name (no `_N`), and shows ID_SAVE_COMPLETE as for any save. So the players get `{"saved":"Autosave n","auto":n}`
  (no `ordered` notice; `+ "id"` on a dedicated server): the client shows "Save completed" as after its single-player
  autosave and keeps one network copy per name, replacing the older one (3 rotating copies, not a growing list).
  A player's own host writes it into its profile through `SaveSink`. Which machine triggers it in the exe (every
  machine's 007f9e10 call or only the host's) is not traced.
* **Recovery autosave**: the server keeps one rolling autosave per running game (`auto-<gameId>`, name "Autosave"): at the first
  quiet moment of each day (no battle, choice or computer turn), when every player has left the game (where they
  stopped) and when the server shuts down (SIGTERM / Ctrl+C: `LobbyServer.PersistSessions`, if no battle is open — else
  the day's autosave stays). It is deleted when the game is won or lost. It keeps every player of the game's start in
  its human slots. So a redeploy or restart does not lose a game: the players resume its autosave.
* **Resuming** (any player; the creator becomes the room's host as with a host's own reload): `CreateRoom(name,
  "adventure", n, password, {"load":"<id>"})`. The server replaces the settings with the save's own (map, options,
  `loadSlots` = the saved human slots, `load` = `"server:<id>"`); joining needs a saved player's name (`not_in_save`,
  as for a host's reload), each player gets its saved slot by name, the start needs every saved human slot taken.
  `GameStarted.Setup.loaded = {"hash": state hash, "gameId"}`: the resumed state (equal to the list entry's `hash`).
  A user map game carries its `.h5m` in the save (part `usermap.h5m`), so it resumes after a restart too.

Messages (additive, protocol version unchanged; a server older than this answers `ListSaves` with nothing):

| Client → server | Server → client |
|---|---|
| `ListSaves(mode)` | `SaveList(mode, saves)`: newest first, one object per save: `id`, `name`, `auto` (the server's autosave of a game), `map` (map id or `"rmg"`), `mapName`, `mapSize`, `day`, `difficulty`, `savedUtc` (ISO 8601), `hash` (state hash), `players` (`[{mapPlayer, name}]`, the saved human slots), `mine` (the asking player's name is among them). Saves made on other game data are not listed. A host that keeps no saves answers an empty list. |
| `GetSave(mode, id)` | `SaveData(mode, id, data)` — or `data` null and `error` |
| `DeleteSave(mode, id)` | a fresh `SaveList`, or `ErrorMsg("save", …)` (only a player named in the save may delete it) |

The store keeps the newest 400 ordered saves and 100 autosaves. A client that wants the server's saves in its own load
list (the Online screen's "Load" on the create screen, `CLoadScreen<SLanSaveHeaderInfo>`) shows `SaveList` entries,
e.g. its own first (`mine`).

## Multiplayer soak
`tests/H5.AdvNet.Tests/Soak` plays whole network games headlessly: one `LobbyServer` on loopback (the dedicated
server's code path), 2-4 `NetClient`s (one of them over WebSocket, as the browser joins) each keeping an
`AdventureNetReplica`, and bots that only use their replica (move, attack neutrals, build, hire, trade at the market,
meet their own heroes and swap troops / artifacts, fight their battles, answer choices and level-ups). During the run
one client's connection is cut (it resumes with its token) and a save is ordered, written, every player leaves and
the game is reloaded from it. After **every** update each replica's hash and its whole view (canonical JSON) are
compared with what the host computed for that side at that sequence number; gaps, server exceptions and hangs
(no progress for `H5_SOAK_STALL` seconds, default 120) fail the run.
```
dotnet test tests/H5.AdvNet.Tests --filter FullyQualifiedName~Soak            # short run (A2M1, 2 players, PEST)
H5_SOAK="A1M2:4:14,A2M1:3:12:adj,A2M2:4:10:simul,A1M9:3:8:seq" H5_TARGET=stock   dotnet test tests/H5.AdvNet.Tests --filter FullyQualifiedName~Soak.SoakTests.Configured   --logger "console;verbosity=detailed"
```
`H5_SOAK` items are `map:players:days[:mode...]`; modes: `pest` (default: simultaneous turns, PEST policy),
`simul` (stock break policy), `seq`, `ghost`, `quick` (quick combat), `adj` (two humans start side by side, so
human-versus-human battles run beside the neutral ones), `scripts` (MMH55 `ScriptsOnEveryMap`: the host runs the
scripts on maps without a map script too), `fast` (hash check only). Besides the views, every update compares each
client's map objects and blocked tiles with the host's (`MapSync.Fingerprint`), and on day 2 the first client's copy
is corrupted on purpose (view, a map object, a blocked tile) and must be repaired by an in-place resync. `H5_SOAK_SEED` picks the bots'
seed; `H5_TARGET=stock|mmh55` the data set. `H5_SOAK_SERVER=host:port` plays on a running dedicated server instead
(`h5server --port 27715 --bind 127.0.0.1 --no-lan`, same `H5_TARGET`): the replicas' hash checks still run, the
per-update view comparison and the save / reload step need the in-process server. The report lists each client's update count and the commands its bot sent,
battles and the most that ran at once.

### Map changes and resync
* **Map changes** (`src/H5.AdvNet/MapSync.cs`): the host's static map changes after the load (random towns and
  dwellings resolved at the start, map scripts creating / moving / rotating / removing objects and replacing dwellings,
  spawned monsters). Each update carries `"mapEdits"`: per changed object the fields that differ from what the clients
  have (whole objects for new ones) and the tiles whose blocked flags changed; the first delta is against the map as
  loaded, which every client loads too. The Godot client redraws the map objects afterwards (as after a local script).
* **Resync** (`AdvNetCommands.Resync`, `{"$t":"resync"}`): a client whose copy desynced asks for the whole state again
  without reconnecting; the host's next update for it carries the full view (a reset patch), the map against the map
  as loaded (`"reset"`) and the running battle's state, marked `"resync"`. The Godot client asks once per desync and
  shows "getting the whole state from the host again" on the combat screen. The exe has no such path: its checksum
  test only runs with the console variables `mp_check_crc` / `mp_check_object_crc` (off by default, 007cb230) and then
  only logs "Multiplayer get out of sync", optionally lists the differing objects and writes one `async_N_M.sav`
  (007c9410).

## Network triple duel
The Create Game dialog's `triple_heroes` box (the exe's `duel_triple_heroes_default`, remembered in
`user://net_settings.json`) creates a room of mode `triple` (`H5.Duel.TripleDuelSessionFactory`, also on `h5server`).
Each player arranges its own page of three heroes on UI/MPDMWait (`TripleDuelWaitScreen`: host page
`tripleView_host`, guest page `tripleView_client`), sent as its player options `{"triple":[{"preset","random"}×3]}`;
the host's start builds the battle of the three pairs as the hot seat does.

## Tests
`tests/H5.Net.Tests` (plus `tests/H5.Tests`):
reliable UDP under 20 % loss with a 400 KB frame, thread-free manual pump, LAN discovery,
native + WebSocket clients on one port, master listing/join codes, a full duel over a
hole-punched path, a full duel over the relay with simulated symmetric NATs, a full duel with
a WebSocket (browser-style) joiner through the master bridge, WebRTC signalling fallback,
reconnect mid-duel with replay, and UPnP AddPortMapping against a fake router.
