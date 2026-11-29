# Remote desktop — the contract the Windows agent must implement

This describes how the Windows service starts and reports a **remote desktop** session so a signed-in parent can
view and control a kid's PC from the console at `app.familyscreenwarden.com`.

The screen-capture/input **helper** that the service runs is **Apex's agent** (the owner authorized this reuse). The
server speaks **the same wire protocol as Apex RMM** between helper and viewer, so the bundled helper and the reused
viewer work against the Warden server without changes. The service's only new jobs are: receive the start instruction,
launch the helper with the right arguments, keep the quiet indicator up, and report when it ends.

> **Build correction (stage two).** An earlier draft of this doc said to build the helper from `apex-rmm/desktop` with
> `desktop/build.ps1`. **That is wrong and was not done.** `apex-rmm/desktop` is Apex's WebView2 *dashboard viewer* — it
> does not capture the screen. The screen-capture/input code is the `internal/agent/desktop` package, whose only entry
> point is the **`cmd/apex-agent`** binary run as `apex-agent desktop --url … --session … --token …` (see
> `cmd/apex-agent/main.go` → `desktop.Run`). CI therefore builds **`./cmd/apex-agent`** (root module, `go.mod` go 1.24,
> **CGO not required** — capture/injection go through lazy system DLLs + `purego`), for windows/amd64, renamed to
> **`ScreenWardenRemoteHelper.exe`**. Pinned commit: **`241a48357fc149571be7dde2af24a27696a42b5f`**
> (`hardynetworks/apex-rmm`, branch `main`). `SIGNING.md`/`desktop/build.ps1` describe the *viewer* release and do not
> apply to this binary; the helper is signed only when the rest of the Windows build is (currently unsigned — see
> `.github/workflows/windows.yml`).

The service does **not** need to understand the frame/input protocol — the helper does. The service only wires the
helper to the relay.

---

## 1. Receiving the start instruction (existing sync channel)

The service already polls `POST /api/warden/sync` with its device bearer token. When a parent starts a session, the
**sync answer** carries a new field `remote` (it is `null` the rest of the time):

```jsonc
{
  // …the usual sync answer…
  "remote": {
    "sessionId":    "a1b2…",                               // the session id (a UUID)
    "url":          "wss://app.familyscreenwarden.com/api/remote/host",  // the relay host socket (no query)
    "token":        "Yd8…",                                // single-use secret for THIS session (URL-safe)
    "mode":         "control",                             // "control" or "view" (see §4)
    "showIndicator": true                                  // ALWAYS true — see §3
  },
  "fastSync": true                                         // set while a session is waiting, so you pick it up fast
}
```

- The server sets `fastSync: true` while a start is pending, so the service should already be polling every ~2
  seconds and will see `remote` within a couple of seconds of the parent pressing the button.
- `remote` is **re-sent on every sync until the helper connects** (a lost answer must not strand the session). The
  service must therefore **ignore a `remote` whose `sessionId` it is already handling** (a session already launched
  or running). Treat `sessionId` as the dedupe key.
- There is **no** separate command queue and no new endpoint for this — it rides the existing sync answer.

## 2. Launching the helper

For each new `sessionId`, run the bundled helper (`ScreenWardenRemoteHelper.exe`, the pinned `cmd/apex-agent` build).
The service runs it as `ScreenWardenRemoteHelper.exe desktop --url <url> --session <id> --token <token>`. The helper
dials the relay itself; the service only passes it the server URL, the session id and the token. The `desktop`
subcommand takes these to `func Run(server, session, token string)` (see
`apex-rmm/internal/agent/desktop/session.go`): it appends `?session=<id>&token=<token>` to the server URL and opens
the WebSocket. So the service launches the helper with:

- **server/URL** = `remote.url` (e.g. `wss://app.familyscreenwarden.com/api/remote/host`)
- **session** = `remote.sessionId`
- **token** = `remote.token`

The resulting connection is:

```
wss://app.familyscreenwarden.com/api/remote/host?session=<sessionId>&token=<token>
```

Handshake details (already implemented by Apex's helper — listed so the agent team can verify):

- **No WebSocket subprotocol** is used. Standard WSS upgrade.
- **Auth is the `token` query parameter only.** It is a per-session secret the server minted; it is **not** the
  device's long-term token. The server refuses the upgrade (HTTP 401) if the token is wrong, the session is
  unknown/ended, or a host has **already** connected for that session (the token is single-use).
- The helper runs in the interactive user session (so it can capture the screen and inject input), exactly as it
  does for Apex. On Windows that means launching it in the active console session, elevated as Apex expects.
- **First message:** the helper sends its `hello` JSON (`{"t":"hello","os":"windows","displays":[…],…}`). Then the
  viewer replies with its `opt` settings and the helper streams H.264 (or JPEG tiles) and relays clipboard/file
  messages, all per Apex's protocol. The relay passes these through opaquely.

## 3. The quiet indicator is mandatory and non-defeatable

`showIndicator` is **always `true`**. There is no server flag, account setting, or message that can turn it off.
Whenever a remote session is running, the agent **must** show the quiet indicator:

- a **tray icon** that stays visible for the whole session, and
- a **start toast** when the session begins.

This is a hard requirement. The service must show it regardless of the `remote` payload (the field is always true;
treat its absence or any other value as "show it anyway"). A build that can suppress the indicator is non-compliant.

## 4. View vs control

`mode` is `"view"` or `"control"`. The **server relay enforces** the mode: in `view` mode it drops every input
message (mouse, keyboard, file drops) from the parent before it reaches the helper, and the parent can switch
between view and control from the toolbar during the session. The helper does not need to do anything special —
it simply will not receive input while the session is in view mode. (The indicator is shown in both modes.)

## 5. Reporting the end of a session

The session ends when **either** socket closes. The service reports the end simply by **closing the helper's
WebSocket** (or letting the helper exit, which closes it). The server then records `ended_at`/`ended_reason` and
closes the viewer. Specifically:

- Parent pressed **End** / closed the viewer → the server closes the host socket → the helper exits → the service
  removes the tray icon.
- The PC-side helper exits (user logged off, crash, service stop) → the host socket closes → the server ends the
  session and tells the viewer.
- The service should treat a closed helper socket as "session over": remove the indicator and forget the
  `sessionId`. No explicit end message is required on the sync channel. (Sending the usual sync is fine; once the
  session has ended the server simply stops advertising it in `remote`.)

The session also has server-side safety limits: the helper has ~90 s to connect after the parent starts, and a
single session is capped at 2 hours; after that the server closes both sockets.

---

## Still open

- **The real helper has not been run end-to-end here.** This environment has no Windows helper and no Go/.NET
  toolchain; the server relay and protocol were validated against a Node **stub helper**
  (`server/test/stub-helper.mjs`) that streams solid-fill + JPEG tile frames. Real H.264, clipboard/file transfer and
  input injection still need the real helper build on a real Windows PC to confirm against this relay. Nothing in the
  service/CI changes was run; the Go build succeeding, the helper↔relay handshake, capture, injection, the indicator
  and signing are all unverified until CI and a real PC run.
- **Bundling the helper** is now done in CI (`.github/workflows/windows.yml`): it checks out `hardynetworks/apex-rmm`
  at the pinned SHA, builds `./cmd/apex-agent` for windows/amd64 into `out\ScreenWardenRemoteHelper.exe`, and the Inno
  Setup installer (which copies all of `out\`) bundles it. The helper downloads OpenH264 from Cisco at runtime as Apex
  does (falling back to JPEG tiles if that fails); nothing extra is bundled for it.
- **Launching in the interactive session** is implemented: `Sessions.LaunchInSession` starts the helper as the
  signed-in user on `winsta0\default` (the same path `Sessions.LaunchUi` uses for the screen program), via
  `RemoteDesktop`/`KidWorker`. The service runs as SYSTEM; the helper runs as the kid so it can see the kid's desktop.
  Capturing the UAC secure desktop / lock screen (which Apex gets by running the helper as SYSTEM in the session) is
  **not** done here — a view-only limitation to confirm on a real PC.
- Apex's protocol also offers a **direct WebRTC path** (`rtc-offer`/`rtc-answer`) for lower latency. The Warden
  relay currently carries everything over the relay only; the viewer advertises relay-only, so WebRTC is not used.
  Adding a TURN/STUN path later would not change this contract.
