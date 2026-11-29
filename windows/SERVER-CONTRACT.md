# What the Windows app needs from the server

Family Screen Warden for Windows talks to the server only through `src/Core/WardenApi.cs`. This file lists every
request it makes, what it sends, what it reads from the answer, and when. It is written from the app's code, for
whoever keeps the server: if the server and this file disagree, one of them has to change.

"Source" below means the earlier in-house PC app this one was ported from.

## Read this first: where the app differs from the source

Everything not listed here is as in the source: same methods, same JSON bodies, same field names, same answers.

| # | Difference | Detail |
| --- | --- | --- |
| 1 | **Path prefix** | Every route is under `/api/warden/` (the source's Windows prefix is gone). Sub-paths are unchanged: `pair`, `setup/check`, `setup/pair`, `sync`, `request`, `redeem`, `launcher`, `launcher/act`, `pin`, `download`. |
| 2 | **Update address** | `update.url` in the sync answer is expected to be `/api/warden/download?v=<version>` (a path on this server) or a full address. The app does not build this address itself; it uses what the server sends. |
| 3 | **Publish route and credentials** | CI posts the installer to `POST <WARDEN_SERVER_URL>/internal/windows/publish` on the Warden server itself, with `PUBLISH_TOKEN` (the source posted to a separate account server with a different token). One extra header: `X-FSW-Upload: 1`. See "Publishing a new version". |
| 4 | **Installer file name** | `FamilyScreenWarden-Setup.exe`. A setup link's download must be named `FamilyScreenWarden-Setup [<server host> <CODE>].exe`: the app reads the host and the code from the text in the square brackets. See "The installer download". |
| 5 | **The game is gone** | The app no longer sends the game's state in `live` (sync), the game's per-kid switch in `setup/pair` `kids[]`, or the launcher actions that fetched the game, switched its hero (`hero`) and cheered (`cheer`). It no longer reads the game's switch in `launcher` (sync and `setup/check`), or `hero`, `family`, `feed`, `friends`, `weekMinutes` in the launcher answer. A server that still sends any of them is fine: unknown fields are ignored. Nothing is downloaded from any game site, and no 3D model files are fetched from the server. |
| 6 | **`observeOnly` in `setup/pair`** | The setup wizard has a new switch, "Only watch for the first day" (on by default on a new PC). When it is on, the app sends `"observeOnly": true` in `setup/pair`; when it is off the field is left out. The field was already part of the source's `setup/pair` input, but the source's wizard never sent it. Expected meaning: `true` = the PC starts in watch-only mode (the sync answer may then say `watchOnly: true`); absent = not watch-only (the sync answer says `watchOnly: null` or `false`). |
| 7 | **`machineId`** | Still a 32-character lower-case hex string, but worked out with a different salt, so the same PC gets a different id than under the source. Only matters if data were ever carried over. |
| 8 | **Chat list may be absent** | `chat` in the launcher answer is read as "missing or a list". Missing (or `null`): the launcher hides the family chat. A list (even empty): the chat shows. The source's server always sent a list. |
| 9 | **Layout and theme names** | The launcher has one look. `layout` (`bright`, `gamer`, `glass`) is kept and sent back unchanged, never chosen. `theme` (`galaxy`, `ocean`, `jungle`, `sunset`) now means an accent colour: green, periwinkle, teal, coral. Same convention as the Android app. |

Not a wire difference, but new on the Windows side: the app's status now carries the day's whole allowance for the
launcher's meter. It comes from `allowance.generalMinutes` in the sync answer, which the source already sent.

## General rules

- Base address: what the grown-up typed in setup, or what the installer's file name carried. Default
  `https://app.familyscreenwarden.com`. No trailing slash; `https://` is added when no scheme was typed.
- Every call except the two downloads is `POST` with `Content-Type: application/json; charset=utf-8` and a JSON body
  (`{}` when there is nothing to send). Fields that are null are left out of the body.
- Auth: after pairing, `Authorization: Bearer <token>`. The token is per kid on a PC (each kid's Windows account is
  its own "computer" on the server). `pair`, `setup/check` and `setup/pair` carry no token: the code is the proof.
- Answers: JSON, camelCase. Field names are matched without regard to case; unknown fields are ignored.
- Errors: any non-2xx status. The app shows the `error` string from a JSON body `{ "error": "…" }` if there is one.
  A 4xx or 5xx counts as "the server answered"; a timeout (20 seconds) or no connection counts as "offline", and the
  app keeps working from the last rules it saved.
- Timestamps are ISO 8601 with an offset or `Z`.

## Endpoints

### `POST /api/warden/setup/check` (no auth)

When: the setup wizard, when the grown-up presses "Check the code".

Body: `{ "code": "ABCD-2345" }`

Answer:

```json
{ "family": "The Rivera family", "name": "Kids PC", "oneKid": false, "minutesLeft": 27,
  "kids": [ { "id": "<uuid>", "name": "Ben", "color": "#5b7cfa", "avatar": null,
    "launcher": { "enabled": true, "layout": "bright", "theme": "galaxy", "lookLocked": false },
    "lockdown": { "taskManager": true, "settings": true, "store": true, "commandLine": true },
    "safeSearch": { "search": true, "youTube": true },
    "bedtime": { "schoolOn": false, "schoolTime": "20:30", "otherOn": false, "otherTime": "21:30" } } ] }
```

`oneKid: true` means the code was made for one kid (only that kid is offered). `color` and `avatar` are read but not
shown. A wrong or expired code: any 4xx with `error`.

### `POST /api/warden/setup/pair` (no auth)

When: the wizard's last step, "Set up this PC". Also when the wizard is run again on the same PC.

Body:

```json
{ "code": "ABCD-2345", "machineId": "<32 hex>", "pcName": "Kids PC", "version": "1.0.12",
  "kids": [ { "memberId": "<kid id>", "windowsUser": "ben",
    "launcher": { "enabled": true, "layout": "bright", "theme": "galaxy", "lookLocked": false },
    "bedtime": { "schoolOn": true, "schoolTime": "20:30", "otherOn": true, "otherTime": "21:30" } } ],
  "safety": { "safeSearch": true, "youtubeRestrict": true, "taskManager": true, "settings": true, "store": true, "commandLine": true },
  "observeOnly": true }
```

`observeOnly` is only present when it is `true` (difference 6). One entry in `kids` per kid's Windows account.

Answer: `{ "kids": [ { "memberId", "name", "windowsUser", "computerId", "token", "secret" } ] }`. The app keeps
`token` (the bearer token) and `secret` (base64; used to check emergency codes offline) encrypted on the PC, one pair
per kid. Kids that were on this PC before and are not in the answer are dropped from it.

### `POST /api/warden/pair` (no auth)

When: only the console setup for one kid (`ScreenWarden.exe setup --server … --code … --user …`), not the wizard.

Body: `{ "code": "ABCD-2345", "version": "1.0.12" }`

Answer: `{ "token", "secret", "computerId", "name", "member": { "id", "name" }, "resetHour": 4, "warnMinutes": [10, 5] }`.
`resetHour` and `warnMinutes` are read and not used.

### `POST /api/warden/sync` (bearer)

When: at start-up, then every 20 seconds per kid. Faster in four cases: every 2 seconds while the last answer said
`fastSync: true`; every 4 seconds during a turn-off countdown; every 10 seconds while a request is waiting for a
grown-up's answer or the first try was offline; and right away after an emergency code is used, a folder listing is
ready, an install changes state, or a turn-off starts.

Body (every field except `version` and `unlocksUsed` may be missing):

```json
{ "version": "1.0.12",
  "unlocksUsed": [3],
  "usage": { "day": "2026-11-28", "generalSeconds": 1840, "appSeconds": { "minecraft": 600 } },
  "installed": [ { "name": "Minecraft Launcher", "exe": "minecraftlauncher.exe", "publisher": "Mojang" } ],
  "blocked": [ { "exe": "steam.exe", "path": "C:\\…\\steam.exe", "name": "Steam", "at": "2026-11-28T16:02:11.0000000+00:00" } ],
  "blockedSites": [ { "host": "example.com", "at": "…" } ],
  "shutdownAck": "<uuid of the turn-off it is acting on>",
  "live": { "state": "ok", "foreground": "minecraft", "foregroundName": "Minecraft", "running": ["minecraft"],
            "launcher": true, "observeOnly": false, "idleSeconds": 3 },
  "browseResult": { "id": "<browse id>", "path": "C:\\Games", "entries": [ { "name": "Foo", "kind": "dir", "label": null } ], "error": null },
  "installResults": [ { "id": "<install id>", "status": "installing", "message": null } ] }
```

- `usage` is this kid's seconds on this PC for the day the app thinks it is (repeats are sent; keep the larger number).
- `installed` is sent every 6 hours and after an install finishes.
- `live.state` is `signed-out`, `screen-locked`, `ok`, `paused`, `pass`, `locked` or `unpaired`.
- `entries[].kind` is `drive`, `dir` or `exe`. `installResults[].status` is `installing`, `done` or `failed`.

Answer (the whole picture; the app saves it and works from it offline):

| Field | Meaning to the app |
| --- | --- |
| `serverTime`, `day`, `dayEndsAt` | The server's clock is the reference; the PC's own clock is not trusted. |
| `paused`, `locked` | The clock is paused / a grown-up locked this computer. |
| `kid` `{ id, name }` | Shown on the launcher and lock screen. |
| `allowance` `{ generalMinutes, baseMinutes, extraMinutes, appMinutes: {key: minutes} }` | Today's time. |
| `used` `{ generalSeconds, appSeconds: {key: seconds} }` | Used today on all of the kid's devices. |
| `apps[]` `{ key, name, category, exes[], allowed, budgeted, limitMinutes, free }` | The rules. Anything not listed and allowed is closed. `category`: `game`, `launcher`, `school`, `video`, `browser`, `other`, `system`. |
| `sites[]` `{ host, tile, folder, from, to }` | The kid's websites. `tile` (a name) puts it on the launcher. `from`/`to` are `HH:MM`. |
| `web` `{ mode: "sites" \| "filtered" \| "open", block: [hosts], words: [words] }` | Safe browsing, the same rules as the kid's phone. |
| `safeSearch` `{ search, youTube }` | SafeSearch on Google and Bing; YouTube Restricted Mode. |
| `launcher` `{ enabled, layout, theme, lookLocked }` | The launcher that replaces the desktop. |
| `lockdown` `{ taskManager, settings, store, commandLine }` | What is switched off in the kid's Windows account. Missing = all on. |
| `watchOnly` | `true`/`false` switches watch-only mode on this PC; `null` or missing keeps what setup chose. |
| `bedtime` `{ at, until, warnMinutes: [10, 5] }` or `null` | Tonight's bedtime. |
| `warnMinutes` | When to warn before time runs out. Default `[10, 5]`. |
| `requests[]` `{ id, exe, name, status: pending \| allowed \| denied }` | This kid's "Ask a grown-up" requests from the last day. |
| `voidUnlocks[]` | Emergency code counters that no longer work. |
| `shutdown` `{ id, at }`, `shutdownCancel` | A grown-up asked to turn the PC off (60-second warning) / took it back. |
| `update` `{ version, url, sha256, size }` or `null` | The newest installer. See "Updates". |
| `browse` `{ id, path }` or `null` | A parent is browsing this PC's folders: list this one. |
| `installs[]` `{ id, name, wingetId }` | Apps a parent asked to install (winget ids from the server's own trusted list). |
| `fastSync` | Check in every 2 seconds for now. |

### `POST /api/warden/request` (bearer)

When: the kid presses "Ask a grown-up" on the corner message for a program that was just closed.

Body: `{ "exe": "steam.exe", "path": "C:\\…\\steam.exe", "name": "Steam" }` (`exe` always ends in `.exe`).

Answer: `{ "status": "sent" | "pending" | "allowed" | "denied", "id": "<request id>", "message": "…" }`. `message` is
shown to the kid. With `sent` or `pending` and an `id`, the app syncs every 10 seconds until the request is answered.

### `POST /api/warden/redeem` (bearer)

When: the kid types a code ("I have a code" on the launcher, or the code box on the lock screen).

Body: `{ "code": "ABCD-2345" }`

Answer: a full sync answer, plus `minutes` (how many were added) and `appKey` (when the minutes are for one app).
A wrong or used code: 4xx with `error` (shown to the kid). If the code is 8 characters and the server said no, the
launcher then tries it as an offline emergency code.

### `POST /api/warden/launcher` (bearer)

When: once a minute while the kid is signed in, right after a launcher action, and when the launcher first opens.

Body: `{}`

Answer: `{ "kid": { "id", "name", "emoji", "color" }, "chores": [ { "id", "title", "status": "todo" | "waiting" | "done", "minutes" } ],
"chat": [ { "id", "who", "emoji", "color", "text", "at", "mine" } ], "choreMinutes": 15, "bedtimeText": "Bedtime at 8:30 pm", "dayText": null }`

`chat` missing hides the chat (difference 8). `dayText`, when set, replaces the date under "Hi <name>".

### `POST /api/warden/launcher/act` (bearer)

When: the kid (or a grown-up, from the PIN menu) does something on the launcher.

Body: `{ "action", "id"?, "text"?, "layout"?, "theme"?, "what"?, "minutes"? }`, one of:

| `action` | Other fields | When |
| --- | --- | --- |
| `chore` | `id` | A chore is ticked ("Earn more time"). |
| `chat` | `text` (300 characters at most) | A family chat message. |
| `look` | `layout`, `theme`; `what: "grownup"` when a grown-up changed it from the PIN menu | A colour change. |
| `ask` | `what: "time"`, `minutes` (15 or 30) | "Ask for 15 more minutes". |
| `ask` | `what: "app"` or `"site"`, `text` | "Ask for an app", "A website". |
| `parent` | `what: "time"`, `minutes` (15 or 30) | PIN menu: add time. |
| `parent` | `what: "lock"` | PIN menu: lock now. |

Answer: `{ "ok": true, "message": "…" }`. `message` is shown as a short note on the launcher (except after `look`,
`chore` and `chat` that went well). The PIN menu's "bedtime" (open for 30 minutes), "update" and "Windows desktop
for 30 minutes" are handled on the PC and are not sent to the server; the PIN is checked first (next endpoint).

### `POST /api/warden/pin` (bearer)

When: a grown-up types the family's screen PIN on the launcher (PIN menu, desktop time, bedtime skip, a locked
colour). The PIN is sent again with each grown-up action and checked again.

Body: `{ "pin": "1234" }`

Answer: `{ "ok": true | false, "message": "…" }`. Status 400, 401 or 403 also counts as "wrong PIN". Any other
failure, or no connection, makes the app try what was typed as an offline emergency code. Five wrong tries block the
PIN pad on that PC for five minutes.

## Updates

1. Every sync answer may carry `update: { "version": "1.0.13", "url": "/api/warden/download?v=1.0.13", "sha256": "<hex>", "size": 61234567 }`.
   `null`, a missing `url`, or a version that is not newer than the installed one means "nothing to do". Versions
   are compared as numbers (`1.0.13` > `1.0.9`); a leading `v` and anything after `-`, `+` or a space are ignored.
2. When a newer version first shows up, the app waits 5 to 10 minutes (a random time per PC), then installs it only
   while no kid is using the PC (signed out, screen locked, or no keyboard or mouse for 10 minutes). A grown-up can
   skip the wait: PIN menu, "Check for updates".
3. `GET <url>` (see below). The file must be exactly `size` bytes (when `size` > 0) and its SHA-256 must equal
   `sha256` (hex, any case). Otherwise it is deleted and tried again an hour later.
4. The installer is run silently (`/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /UPDATE=1`): it stops the service,
   swaps the files and starts the service again. Kids' settings and time are kept.

So the server must only offer a version whose file it can serve, and the `sha256` and `size` must be of that file.

## The installer download

### `GET /api/warden/download[?v=<version>]`

When: the app, for an update (the address comes from `update.url`). Also the parent console's download button and
`familyscreenwarden.com/setup` (not the app).

The app sends its bearer token with this request (it is a default header on every request to the server), but the
source's route did not need it and the app does not depend on it being checked. It follows redirects and expects
the installer's bytes with a 2xx status. `update.url` may also be a full address on another host; note that the app
would send its bearer token there too, so keep it on the Warden server.

### `GET /api/warden/setup/<code>` (the setup link; not called by the app)

A parent opens this link on the kid's PC and gets the installer. For the setup wizard to fill in the server address
and the code by itself, the download must be named (Content-Disposition):

```
FamilyScreenWarden-Setup [app.familyscreenwarden.com ABCD2345].exe
```

The app looks for `[<host, optionally :port> <code of 4 to 12 letters, digits or dashes>]` in its own installer's
file name (a browser's " (1)" at the end does not matter), uses `https://<host>` as the server address, and writes an
8-character code as `ABCD-2345`. Without the brackets the wizard starts with `https://app.familyscreenwarden.com` and
an empty code box.

## Publishing a new version (GitHub Actions, not the app)

`.github/workflows/windows.yml`, the "Publish to families" step (run by hand, Publish ticked). It mirrors the Android
app's publish step, with one more header:

```
POST ${WARDEN_SERVER_URL}/internal/windows/publish
Authorization: Bearer <PUBLISH_TOKEN>
X-Version: 1.0.13
X-Sha256: <SHA-256 of the file, lower-case hex>
X-FSW-Upload: 1
X-Notes: <the "What changed" text, UTF-8, base64>
Content-Type: application/octet-stream

<the bytes of FamilyScreenWarden-Setup.exe>
```

- `WARDEN_SERVER_URL` is the repository variable (a trailing slash is removed); `PUBLISH_TOKEN` is the repository
  secret. Both are the ones the Android workflow uses.
- The version is `windows/VERSION` + `.` + the workflow run number.
- When "What changed" is empty, curl leaves the `X-Notes` header out altogether (the Android step does the same):
  treat a missing header as no notes.
- The Android step does not send `X-FSW-Upload`. It was asked for here, and it is harmless to a route that does not
  look at it. If the route requires it, nothing changes; if the route should not get it, remove one line in the
  workflow.
- Any 2xx answer is success (curl runs with `--fail`, 3 retries, 10 minutes at most). The source's route answered
  `{ ok, version, sha256, size }`, refused a repeated version with 409, a wrong token with 401, a bad `X-Version`
  or a SHA-256 mismatch with 400, checked that the body starts with `MZ` and is at least 1 MB, and kept the newest
  3 files. The installer is about 60 to 80 MB (the source allowed 160 MB).

After a publish the server should: offer the version in every Windows computer's sync answer as `update` (step 1
above), serve it at `GET /api/warden/download?v=<version>`, and serve the newest one without `?v=`.

## What the parent console needs for the PC features (not called by the app)

The app only reacts to what sync and the launcher answer say. For the kept features to be usable, the console (or
its API) has to let a parent: make a setup code for a PC (30 minutes) and a pairing code for one kid; allow, block,
limit and mark apps free; keep the kid's websites and web rules; answer requests; lock, pause and turn off a PC;
switch watch-only; set bedtime, lock-downs, SafeSearch and the launcher's colour; make emergency codes; browse a
PC's folders; install an app from the catalog; and remove a PC. How it does that is the server's business.
