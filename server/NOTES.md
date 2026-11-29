# Server notes: where SPEC.md was read one way or another

Each point is the simplest reading that still keeps families' data safe.

## Sign-in

- **The account is created when the link is opened, not when it is asked for.** Otherwise anyone could
  start a trial clock for somebody else's email address.
- **The 6th link for one email inside an hour answers 429** (the spec says `{ok:true}` "always", and also
  "5 per email per hour"). The 429 is the same whether or not the family exists, so it reveals nothing.
- `devLink` is `PUBLIC_URL + /api/auth/verify?token=…`.
- Session cookies are hashed with HMAC-SHA-256 keyed by `SESSION_SECRET` (plain SHA-256 when no secret is
  set, which is only allowed outside production). Link tokens and device tokens use plain SHA-256.
- `PATCH /api/account` with `pin: null` (or `""`) removes the PIN.

## Rules

- **Bedtime windows.** Start later than end (20:30 → 06:00) crosses midnight, as in the spec. Two cases the
  spec does not cover: start before end with a start after noon (19:00 → 23:00) lies inside that evening;
  start before end with a start before noon (00:30 → 06:00) starts after midnight and belongs to the night
  before. Start equal to end is an empty window.
- **`rules.bedtime` in sync** is the window in force right now if there is one (so Saturday 06:30 reports
  Friday's 21:30 → 07:00), otherwise the one that starts this evening.
- **`bedtimeTonight` on the dashboard** is that window's start as `'HH:MM'`, or `null` when bedtime is off.
- Usage rows whose app was removed still count against the daily time.
- "Used up" for a per-app limit is worked out in the rules module; the API sends `usedMinutes` and
  `limitMinutes` (as the spec lists) and the device compares them.

## Parent API

- Changes answer with the changed thing: `{kid}`, `{app}`, `{contact}`, `{device}`, `{request}`,
  `{account}`; deletes and logout answer `{ok:true}`; grant answers `{ok:true, today}`; lock answers
  `{ok:true, kid, today}`; pause-all answers `{ok:true, pausedAll}`. Creates answer 201.
- Objects are the camelCase of the columns. Extras beyond the spec: kids in `GET /api/kids` carry `today`;
  devices carry `frontApp` and `createdAt`; `appLimits` entries carry `appId`; report `byApp` entries
  carry `free`.
- **`statusText`**: "Paused", "Locked by a parent", "Bedtime until HH:MM", "Time is up. Family calls still
  work", "Using <front app>" (a device seen in the last 3 minutes reports one), else "<time> left".
- **`familyPercent`** = minutes used ÷ minutes allowed today over all kids (each kid capped at its limit).
- **Week chart and report day totals leave out free apps** (they match what counts against the limit).
  Report `byApp` still lists free apps.
- `GET /api/reports` without `kidId` (or with an empty one) reports all kids together.
- **Identifiers**: sites are stored as a bare lower-case host (`https://www.Example.com/x` → `example.com`);
  Windows program names are lower-cased; Android package names are kept as sent.
- Adding an app that is already in the kid's list answers 409.
- **Deleting an app** removes today's minutes for it (the device reports day totals, so they come back if
  the app is still used) and keeps older days, shown as "Removed app" in reports.
- **Deleting a device** keeps its usage rows (device id set to null), so a kid cannot win time back by
  having a device removed. Deleting a kid deletes that kid's devices, apps, usage, contacts and requests.
- Answering a request twice gives 409.
- **Locked accounts**: besides `/api/me`, `GET /api/billing` and sign-out, `POST /api/billing/checkout`
  and `/portal` stay open, otherwise a locked family could not choose a plan.
- Caps not in the spec, against abuse: 20 kids, 50 devices, 3000 apps and 50 contacts per kid.

## Device API

- The device API keeps working for a locked account (the spec: "device rules keep working").
- `pair`: the `platform` sent must match the one the code was made for (400 otherwise, the code is not
  used up). A wrong or expired code answers 404.
- `sync`: "today" is the server's date in the family's time zone. Minutes above 1440 are cut to 1440.
  A `blocked[].at` in the future, older than a week or unreadable is stored as "now". The app list sent to
  a device holds apps for its own platform and `any`. Limits per sync: 1000 usage rows, 3000 installed
  rows, 200 blocked rows, 1 MB body (other routes: 100 kB).
- `request`: the 6th waiting request for a kid answers 429.
- `pin`: wrong PIN → 403 with `triesLeft`; no PIN set → 403; during the 5-minute lock-out → 429 with
  `retryAfterSeconds`. The count is per family, not per device.

## Billing

- Webhook: `active`, `trialing`, `past_due` → plan `active`. `canceled`, `unpaid`, `incomplete_expired`,
  `paused` or a deleted subscription → `trial` when the trial is still running, else `locked`; only the
  family's current subscription can end the plan. `checkout.session.completed` is handled too (it links
  the Stripe customer and subscription). Other events are accepted and ignored.
- `portal` before any checkout answers 400.
- Extra env settings: `TRUST_PROXY`, `WEB_DIST`, `NODE_ENV`, and `STRIPE_API_BASE` (tests only).

## Not done here

- No real call to Stripe or Amazon SES was made. Both were tested against stand-ins; the SES signer matches
  two official AWS SigV4 test vectors and the Stripe signature check follows Stripe's documented scheme.
- Rate limits per network address live in memory (one server process). The per-email link limit, the
  request limit and the PIN lock-out live in the database.
- No weekly report email; the spec has no route for it.


## Android phones, chores, the kid-device API (added later)

How the app's words and rules were fitted to this server. The app's code in `android/` and its launcher page in
`launcher/` were the contract.

### Time

- **The day runs midnight to midnight** in the family's time zone (`dayEndsAt` = the next local midnight,
  `resetHour: 0` in the pair answer).
- **Phones report seconds, the console counts minutes.** What a phone reports is kept as it came in
  `usage_seconds` (highest value wins) and turned into `usage` minute rows after every sync: one row per app
  (whole minutes) and one row without an app for the rest of the day's counted time (website tiles, rounding).
  So dashboard, reports and the simple `/api/device` API all see phone time, and phones see time used on devices
  that report minutes.
- **`paused` is always false.** In the app's words "paused" means the rules are off for a while. Warden's
  "pause all screens" is a lock, so it is sent as `locked: true`, like a parent's "lock now".
- **Bedtime** is sent as two instants (the window we are in, else the next one), read the same way as the rule
  engine reads start and end. The device locks itself between them.
- **Per-app limits** go out as `limitMinutes`; `budgeted` is always false and `allowance.appMinutes` is empty
  (Warden has no separate per-app time budget).

### Apps and websites

- **Only allowed apps are sent**, for the device's platform. The app key is the id of the app's row; `exes` holds
  the one identifier.
- **Apps the phone finds** (`installed`, and apps it closed) are added turned off, as with the simple API.
- **An app allowed by name** (a kid typed "Roblox" in "Ask a grown-up") and the same app reported by package are
  one row: whichever comes second joins the first (names are compared as slugs).
- **Categories** (`game`, `school`, `browser`, `video`, `other`) are guessed from the name when a phone reports an
  app. There is no console control for them yet.
- **Allowed websites** are sent as tiles (`tile` = the name). "Only allowed websites" off has no meaning on the
  phone: its built-in browser only ever opens listed sites.

### Setup

- **A setup code is for one kid** (the parent picks the kid in the console), so `setup/check` always answers
  `oneKid: true` with that kid. QR codes last 60 minutes; codes from `POST /api/devices/pairing-code` for Android
  work on the phone API too.
- `family` in `setup/check` is the parent's email address (accounts have no family name).
- **The same phone may pair again with its code** (same device row, new token, emergency counter back to 0).
- **The QR carries one checksum**: the signing certificate's when the publish step sent `X-Signature-Checksum`,
  otherwise the file's SHA-256.
- The quick-install link and the QR's admin extras use the key `server` for this server's address.
- The Wi-Fi password is only put into the QR; it is not stored or logged.

### Requests, chores, codes

- `POST /api/android/request` and the launcher's "ask" make ordinary requests. The same thing is not asked twice,
  a "no" stands for 12 hours, at most 5 wait per kid (the 6th gets `status: pending` with a message, not an error).
- **Chores**: `once` (gone the day after it was approved), `daily`, `weekly` (once per Monday-to-Sunday week).
  A chore marked done and not answered yet stays "waiting" however long it takes. Declined = to do again.
  Approval adds the minutes to the day of the approval, not the day the kid tapped. A chore worth 0 minutes is fine.
- `choreMinutes` in the launcher answer is 0, because every chore has its own minutes.
- **Bonus-time codes** (`/api/warden/redeem`): 8 characters, 24 hours, once. Redeeming also lifts the parent's
  "lock now" (the parent handed out the code), but not "pause all screens".
- **Emergency codes**: the device checks them by itself. At most 5 unused ones per device (the app only tries the
  next 10 counters). The per-device secret is stored as it is in `devices.unlock_secret` (not encrypted): a
  database leak would let someone work out codes for that device.
- **The PIN route** answers `{ok:false}` for a wrong PIN (200), 409 with no PIN, 429 in the lock-out; the same
  5-tries rule as `/api/device/pin`, counted per family.
- `launcher/act` with `action: parent` or `look` + `what: grownup` is trusted: the device checked the PIN.
  A modified app with a valid device token could skip that check.

### Family chat and texts

- **Family chat** is per family: every kid's launcher and the parent console. 300 characters; a kid may send 6 a
  minute, parents 20. Launchers get the last 40 messages of 7 days; the console shows 30 days; messages older than
  90 days are deleted. A parent can remove any message. There is no switch to turn the chat off.
- **Texts (SMS)**: the app is the phone's texting app now. It sends copies of texts in `sync` (`texts`), pictures
  through `text-media`, "ask to add a friend" (`/api/android/friend`), and reads `texting` back. See "Kids' photos,
  videos and texts" below.
- **Who is family and who is a friend.** The app has two lists: `phone.contacts` (family: texts and calls, and with
  `always` also while the phone is locked) and `texting.friends` (texts and calls, never while locked). Here family =
  contacts with "Call" on; friends = contacts with only "Text" on. So the two switches no longer mean exactly "can
  call" and "can text": a family contact can always be texted, a friend can also be called. The console says so.

### Files and publishing

- Files live under `DATA_DIR`: `releases/android/<version>.apk`, `apks/<id>.apk`, `text-media/<id>`,
  `kid-media/<account>/<kid>/<id>`.
  Uploads are streamed to disk through a `.part` file. Limits: app version 200 MB, APK 200 MB (20 per family),
  photo 8 MB.
- App versions are for the whole server, not per family. The newest 3 keep their file.
- `GET /internal/android/latest` needs no token (it shows a version number and checksums).

### Paywall switch

- The existing tests describe the paywall, so the test helper starts servers with `BILLING_ENABLED=1`;
  `test/android.test.ts` runs with the real default (off).
- With billing off a `locked` row is left as it is in the database and only shown as `trial`.

### Left out

- A game hero, a family feed and cheers: not in this product. Unknown launcher actions answer `{ok:false}`.
- (The Windows routes and remote "turn off" / "only watch" came later: see "Windows PCs" below.)
- No email or push to parents when a kid asks for something or marks a chore done: it shows in the console only.
- There is still no "delete family" route. Photos, videos and pictures from texts of a family removed in the
  database are swept by housekeeping; APK files a removed family uploaded are not.
- The mock mode of the web app (`npm run dev:mock`) knows the Texts and Photos pages (pictures only, no videos); it
  does not know the phone, chores, chat or APK routes.


## Kids' photos, videos and texts (added with the app's Camera, Movie Maker and Texts)

The app's code in `android/`, its `SERVER-CONTRACT-CHANGES.md` and the server the app was first written for were the
contract. Every item of `SERVER-CONTRACT-CHANGES.md` has a test in `test/android.test.ts` or `test/media.test.ts`.

### Read one way or another

- **`X-FSW-Upload: 1` is required** on the two raw uploads (400 without), as the app sends it.
- **A file that is not what its type says answers 415, not 400.** The app retries a 400 for ever and sends nothing
  after it; on 415 it gives up on that one file and goes on.
- **Room used up answers 507**, which the app retries later, so uploads start again once a parent deleted something.
  Nothing is deleted automatically to make room (a kid could push older photos out by filling the room).
- **A phone reaches only what that phone uploaded** (looked up by device and the phone's id). A phone set up again
  after it was removed in the console is a new device: it cannot make links for its old uploads; the parents still see them.
- **Removing a phone keeps its copies** and the links already sent; removing the kid removes everything.
- **Links**: any item can get one (the app only asks for videos and movies). `PUBLIC_URL` is the link's address.
  Changing `SESSION_SECRET` does not break links already sent, but the next ask makes a new link. A parent ending a
  link is not told to the phone: the app keeps the old link and would text it again; it then shows "not working".
- **A parent's delete is not told to the phone either.** If the kid later shares that item, the app uploads it again.
- **Link pages keep working whatever the plan says** (like the device API).
- **Friend requests** are ordinary requests of kind `contact`; yes makes a text-only contact (a friend). The contact's
  number is stored as digits; the request keeps the number as typed for the parent to read.
- **`texting.asked[].phone`** is the number's digits (the app compares digits).
- **Held texts** are not listed among the chats until the phone reports them as shown.
- **Limits chosen here**: 200 MB a file, 5 GB a kid (`KID_MEDIA_QUOTA_MB`), 300 uploads an hour and 60 link asks an
  hour per phone, 240 link-page requests a minute per address; pictures in texts 8 MB each, 1 GB a kid; 90 days.
  The app stops a recording at 300 MB, so a recording between 200 and 300 MB is never copied (413).
- **No thumbnails**: the gallery shows the photos themselves and each video's first frame.
- **The demo family** gets texts, photos and videos only when the seed is given a data folder (`npm run seed` does).

### Left out, because this product does not have them

- **The family screen** (a wall screen or kiosk showing a slideshow) and its approval: `family-screen` answers
  `{status:'unavailable', message}`; no `familyScreen` field in the gallery, no yes / no for it.
- **Family photos / the photo frame** (a kid's photo going into the family's shared photos).
- **One-tap answer links** from emails or push messages for friend requests (there are no notifications; a parent
  answers in the console), and the note to parents when a stranger's text is held.
- **A parents' control for sound, screen or rotation**: the app keeps those on the phone and sends nothing.


## Levels, safe browsing and the live map (added with the app's shared web rules and location)

The app's code in `android/`, the 28 November section of its `SERVER-CONTRACT-CHANGES.md` and the server the app was
first written for were the contract. Every item of that section (calls 9 to 12) has a test in `test/android.test.ts`
("levels and safe browsing", "live map"), `test/levels-routes.test.ts` or `test/location-routes.test.ts`.

### Map tiles: pick a provider before launch

**The public OpenStreetMap tile servers (`tile.openstreetmap.org`, the default of `MAP_TILE_URL`) have a usage policy
that a commercial service proxying tiles for its customers may not satisfy.** They are run by volunteers on donated
servers, give no guarantee, and their policy asks heavy or commercial users to use another source. This server does
what that policy asks of any client (a User-Agent that says who is asking, tiles kept at least a week, few
connections, no bulk download, the credit on the map), but that does not make a paid product an allowed user.
**Before launch the owner should pick a tile provider** (a paid tile service, or tiles hosted by ourselves), set
`MAP_TILE_URL` to its template (an API key can be part of the address; it never reaches a browser),
`MAP_TILE_ATTRIBUTION` and `MAP_TILE_ATTRIBUTION_URL` to the credit that provider asks for, and check that the
provider allows keeping tiles on our disk for 14 days. The server logs a reminder at every start while the default is
in use. `MAP_TILE_URL=off` runs the map without tiles (the kids on a plain background).

### Read one way or another

- **Kids who had "Only allowed websites" off are on the open web after the migration**, with the websites that were
  switched off in their list as their blocked list. On phones that switch never had an effect before (the built-in
  browser only opened listed sites), so for those kids the phone now really opens other websites. This is what the
  parent had set; a parent who wants a filter picks "Filtered web" or a level.
- **A website switched off in the list is "not on the list", not "blocked"**, from now on. Blocking by name is its own
  list (`web_blocked`).
- **Bedtime has one switch here.** A level sets both bedtime starts and switches bedtime on; wake-up times stay. With
  bedtime off, both bedtimes show as changed.
- **"Today" for a birthday and "blocked today"** follow the rule clock; the map uses the real clock.
- **A phone with sharing off gets 200**, not an error (the app retries errors every 5 seconds).
- **The simple `/api/device` API is unchanged**: it still sends `safe.onlyAllowedSites` and no `web`.
- **Removing a phone removes its positions** (kept photos and texts stay, as before); its check-ins stay 90 days.
- **Emails.** A check-in, and arriving at or leaving a place when that is switched on, is emailed to the family's
  address through Amazon SES. Without SES nothing is sent and nothing about it is logged: check-ins then show on
  the Map page only, although the kid reads "Sent to your parents".
- **Ring phone** works with sharing off too (it sends no position).

### Left out

- Address search and "near <street>": they would send addresses and children's positions to an outside look-up
  service. Places are made by tapping the map.
- "Directions" links (they put a child's position into another site's address), fetching tiles ahead around the
  kids, emoji on places, music, bedside and wall screens, the assistant.
- The Map and "Levels and web" pages are not in the web app's mock mode.

## Windows PCs (migration `006_windows_pc`)

Built for the kids' Windows app (`windows/`; its own list of calls is `windows/SERVER-CONTRACT.md`, reconciled
item by item in `test/windows.test.ts`). Request and answer shapes are the earlier PC app's, under `/api/warden`.

### How the earlier shapes map onto this server

- **A PC is one `devices` row per kid on it**, tied by `machine_id`, each with the kid's `windows_user`, its own
  token and its own emergency-code secret. A token only ever reaches its own kid. The wizard's "kids taken off
  this PC" removes their rows for that `machine_id` (their time and reports stay with the kid).
- **A setup code for a whole PC is a `pairing_codes` row without a kid** (30 minutes). After its first use it
  works again only from the same `machineId` (409 otherwise). A one-kid Windows pairing code works in the wizard
  for that kid only, and with `POST /api/warden/pair` once. The simple `/api/device/pair` and `/api/android/pair`
  refuse a PC code.
- **App keys are app row ids** (as for phones), not slugs of names. The Windows app matches a running program by
  the app's `exes` and then by its *name*, so names carry the matching the earlier keys did. An app is one row:
  `identifier` is its program name (lower-case, never a path) or, when none is known, a slug of its name;
  `extra_identifiers` holds further programs of the same app (set by installs from the list).
- **`apps` in the sync answer holds allowed apps only** (the earlier server also sent switched-off ones with
  `allowed:false`). The app closes whatever is not listed, so the effect is the same.
- **`installed` and `blocked` are kept as the PC sent them** (`devices.installed`, `devices.blocked`) and shown as
  "Found on the PC" (with a suggestion) and "Recently blocked". Nothing becomes an app until a parent allows it.
  (A phone's lists still become switched-off app rows, as before.)
- **Bedtime in the wizard** has a switch for school nights and one for other nights; a kid here has one switch.
  Read: both show the kid's switch. Written: bedtime is on when either is on; a night whose switch is off keeps
  the start time the kid had. Bedtime ends at the kid's own end times.
- **`resetHour` is 0** (the family's day is midnight to midnight), `budgeted` is always false, `appMinutes` empty,
  `paused` false; "pause all screens" and a parent's "lock now" read as `locked`. Lock is the kid's, not one PC's.
- **`observeOnly` in `setup/pair`**: `true` starts that kid's place in watch-only mode (`watchOnly: true` in sync)
  until a parent presses "Start the rules"; absent stores null ("keep what setup chose").
- **`launcher.enabled`** is the kid's "launcher instead of the desktop" switch on a PC, and always true on a phone.
- **`weekMinutes`** (minutes per app key, 7 days) is in a PC's launcher answer only; the phone's answer is unchanged.
- Wizard extras in `setup/check` (`launcher`, `lockdown`, `safeSearch`, `bedtime` per kid) are sent for Windows
  codes only; a phone code keeps the short kid form.
- A program asked for with `POST /api/warden/request` is stored by program name only (a path is cut down to it;
  the `path` sent is not kept). Yes makes an allowed app of a guessed kind.
- Times a PC reports (`blocked[].at`) are checked against the wall clock.

### The installer

- `POST /internal/windows/publish` is the Android route's request plus `X-FSW-Upload: 1` (400 without it; the
  Android route does not ask for it). The body must start with `MZ`, be 100 kB to 200 MB, and match `X-Sha256`
  when sent. A missing `X-Notes` is "no notes". Files: `DATA_DIR/releases/windows/<version>.exe`, newest 3 kept.
- `GET /api/warden/download[?v=]` serves published versions only, as `FamilyScreenWarden-Setup.exe`
  (`…-<version>.exe` with `?v=`), `application/vnd.microsoft.portable-executable`. No Range (the Android route has
  none either). `GET /api/warden/setup/<code>` is the same newest file named
  `FamilyScreenWarden-Setup [<host of PUBLIC_URL> <CODE>].exe` when the code is a live Windows code, the plain
  name otherwise.
- The installer is not code-signed: the console and the site say that SmartScreen will warn.

### Left out (each was in the earlier product's computers tab)

- The game, its heroes, the family feed, cheers and friends; "who is online".
- Per-app time of its own (`budgeted`, reward codes for one app) and taking time away; days off and custom school days.
- The minute-by-minute day strip, and emailing an emergency code to every parent.
- Web apps (a list of websites with launcher tiles, colours and symbols); website hours (`from`/`to` are null) and
  site folders (`folder` null). Websites stay on the kid's list and the "Levels and web" page.
- Symbols on folders, renaming the built-in folders, drag and drop (apps move with a "Folder" picker).
- Phone and email notices for requests, and answering from a shared screen.
- The console has no button for a one-kid Windows pairing code any more (the API still makes them:
  `POST /api/devices/pairing-code`); "Add a PC" uses the setup code.
- The install list is fixed in `src/pc.ts` (8 programs, winget ids taken over as they were; not re-checked against
  winget's catalogue here).

### Not checked here

- No real Windows PC or installer was used: the tests send what `windows/SERVER-CONTRACT.md` and the app's code
  say it sends. The GitHub workflow's publish step was not run against this server.

## Remote desktop (migration 008, windows/REMOTE.md)

A signed-in parent views/controls a kid's Windows PC. The server is a dumb WebSocket relay that speaks Apex RMM's
desktop wire protocol, so Apex's desktop helper (bundled by the Windows agent in a later stage) and a reused copy of
Apex's viewer work against it unchanged.

- Relay lives in `src/remote.ts` (`RemoteHub`): a viewer socket `/api/remote/viewer/:sid` (fsw_session cookie) and a
  host socket `/api/remote/host?session=&token=` (per-session single-use token, never the device's long-term token).
  Attached to the HTTP server by `attachRemoteRelay()` in `src/app.ts`; the hub is shared with the parent routes.
- Routes in `src/routes/remote.ts`: `POST /api/devices/:id/remote`, `GET /api/remote/:sid`, `POST /api/remote/:sid/end`,
  `POST /api/remote/:sid/mode`, `POST /api/account/attest`. Everything is account-scoped (another account → 404).
- The start instruction reaches the PC on the **existing sync answer** as `remote` (sessionId, relay url, token,
  mode, `showIndicator:true`). `showIndicator` is always true and non-defeatable. See windows/REMOTE.md.
- `view` mode is enforced **server-side**: the relay drops input (mouse/keyboard/file) until control is taken.
- Guardian attestation: `accounts.guardian_attested_at`; starting a session is blocked until it is set; exposed on
  `/api/me` as `guardianAttestedAt` and set by `POST /api/account/attest`. A matching clause is in `site/terms.html`.

### Decisions / open here

- **"Activity log":** Warden has no general activity-log table. Every start and end is recorded in `remote_sessions`
  itself (started_at/ended_at/ended_reason, bytes), which is the record for remote sessions. If a unified activity
  feed is added later, feed it from this table.
- **Concurrency:** at most 3 live sessions per account (`MAX_SESSIONS_PER_ACCOUNT`); a session's helper has ~90 s to
  join and a session is capped at 2 h.
- **Not verified here:** no real Windows helper or PC. The relay + protocol were tested end-to-end against a Node
  stub helper (`test/stub-helper.mjs`) that streams solid-fill + one real JPEG tile per frame — this exercises the
  size/frame/ack/opt handshake and both directions, but **not** real H.264, clipboard/file transfer or input
  injection, which need a real Apex helper build and a Windows PC.
- WebRTC: Apex's direct path is left off; the viewer advertises relay-only, so all frames go through the server.
