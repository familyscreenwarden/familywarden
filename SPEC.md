# Family Screen Warden: build spec

Family Screen Warden is a parental screen-time product. Kid devices (a Windows app and an Android app, built elsewhere) enforce rules. This repo holds:

- `server/` the console server (Node 22, TypeScript, Express, `pg`, Postgres 16). It serves the parent API, the device API and, in production, the built web app.
- `web/` the parent console (React 18 + Vite + TypeScript). Works on phones.
- `site/` the static sales site (plain HTML/CSS, no build step), for Cloudflare Pages at familyscreenwarden.com.
- `docs/mockups/` the approved mockups (`*.dc.html`; read the markup inside `<x-dc>` for layout, colours and copy. Ignore the `support.js` and `text/x-dc` script parts).

One shared multi-tenant server: every row belongs to an `account` (a family). Every query must be scoped by the signed-in account. No row of one account may ever be readable or writable by another.

## Product facts (use these exact facts in copy; do not invent others)

- Name: Family Screen Warden. Domain: familyscreenwarden.com. Console at `app.familyscreenwarden.com`.
- Price: one plan, $4/month or $36/year per family, unlimited kids and devices. 30-day free trial, no card needed.
- After the trial ends without a plan: the account is locked (console shows "choose a plan"); device rules keep working with the last settings.
- Kid devices: Windows PCs and Android phones. Android setup needs a factory reset and a QR code (device-owner mode). No iPhone/iPad, Mac or Chromebook support.
- Features: daily time limits (school days / weekends), bedtime, per-app limits, "free" apps that never count, allowed-websites-only browsing, SafeSearch, YouTube Restricted Mode, kids can ask for more time or a new app and a parent answers from the console, pause all screens, family contacts that can always be called or texted on the phone, emergency calls always work, weekly reports, blocked-site log.
- Time only counts while an app or website is open. The home screen and family calls are free.
- Sign-in: email link. No passwords.
- Kids Quest (kidsquestgame.win) is a separate free kids' game that may be *recommended*; it is not part of this product.
- No testimonials, user counts, awards, or statistics. None exist. Do not invent any.

## Design tokens (dark dashboard style)

- Page backdrop `#0c1a2e`; app window `#04060f` with 1px border `#141b3f`, radius 24px; card `#080c22`, 1px border `#141b3f`, radius 10px, padding 20px; inset row `#0e1433`, radius 8px.
- Text `#eef1fb`; muted `#8e9ac0`; divider `#141b3f`; control border `#2a3468`.
- Accent green `#34d399` (dark text `#06281c` on it); periwinkle `#4f61b8` (white text on it), chart line periwinkle `#6f82de`; deep green `#1f6f56`; warning `#fbbf24` (text `#3b2a00`); danger border `#f87171`, danger text `#fca5a5`.
- Fonts: headings and big numbers "Space Grotesk" (400/500/600), body "Inter" (400/500/600). Page title 30px weight 400. Card titles 14px, weight 500, uppercase, letter-spacing 0.06em. Body 14px.
- Buttons min-height 44px, radius 8px. Primary = green; secondary = periwinkle; ghost = transparent with `#2a3468` border; danger = transparent with red border.
- Small pill tags: radius 5px, padding 2px 8px, 12px text.
- Logo: a shield outline with a circuit trace forming an S and two round nodes, stroke `#34d399`:
  `<svg viewBox="0 0 120 140"><path d="M60 8 L112 26 V68 C112 100 90 122 60 132 C30 122 8 100 8 68 V26 Z" fill="none" stroke="#34d399" stroke-width="9" stroke-linejoin="round"/><path d="M82 46 H46 V68 H74 V92 H38" fill="none" stroke="#34d399" stroke-width="8" stroke-linecap="round" stroke-linejoin="round"/><circle cx="82" cy="46" r="6" fill="#04060f" stroke="#34d399" stroke-width="4"/><circle cx="38" cy="92" r="6" fill="#04060f" stroke="#34d399" stroke-width="4"/></svg>`
- Accessibility: real `<button>`, `<a>`, `<label>`+inputs; text contrast at least 4.5:1; never colour alone to carry meaning; works at 360px wide (sidebar becomes a top/bottom menu, tables scroll in a box). No emoji as icons.

## Data model (Postgres)

All ids are UUIDs (`gen_random_uuid()`), all timestamps `timestamptz`. Minutes are integers. Clock times are `'HH:MM'` text in the family's time zone.

- `accounts`: id, email (unique, stored lower-case), timezone (IANA, default `America/Denver`), plan (`trial` | `active` | `locked`), trial_ends_at, stripe_customer_id, stripe_subscription_id, parent_pin_hash (nullable), parent_name (nullable; the display name in the family chat, shown as "Parent" when unset), paused_all (bool), created_at.
- `login_tokens`: token_hash (pk), email, expires_at (15 min), used_at.
- `sessions`: token_hash (pk), account_id, created_at, expires_at (30 days), last_seen_at.
- `kids`: id, account_id, name, color (hex), limit_school_minutes (default 120), limit_weekend_minutes (default 180), bed_school_start `'20:30'`, bed_school_end `'06:00'`, bed_other_start `'21:30'`, bed_other_end `'07:00'`, bedtime_enabled (bool), only_allowed_sites, safe_search, youtube_restricted, block_private (bools, default true), locked (bool, parent "lock now"), created_at.
- `devices`: id, account_id, kid_id, name, platform (`windows` | `android`), model, os_version, app_version, token_hash (unique), last_seen_at, front_app (text, nullable), created_at.
- `pairing_codes`: code (pk, 8 chars, upper-case letters and digits without 0/O/1/I), account_id, kid_id, platform, expires_at (30 min), used_at.
- `apps`: id, account_id, kid_id, kind (`app` | `site`), platform (`windows` | `android` | `any`), identifier (exe name, Android package, or host), name, allowed (bool), free (bool; never counts against time), limit_minutes (nullable = no own limit), created_at. Unique (kid_id, kind, identifier).
- `usage`: kid_id, device_id, app_id (nullable), day (date, family time zone), minutes. Unique (device_id, app_id, day). Device reports are *totals for that day*, so upsert with `GREATEST`.
- `time_grants`: id, kid_id, day, minutes, reason, created_at. Extra minutes for that day.
- `requests`: id, account_id, kid_id, device_id, kind (`time` | `app` | `site`), minutes (for time), detail (app name or host), identifier (nullable), status (`pending` | `approved` | `denied`), created_at, decided_at.
- `contacts`: id, account_id, kid_id, name, phone, can_call, can_text.
- `blocked_events`: id, account_id, kid_id, device_id, host, at.

Approving a request: `time` adds a `time_grants` row for today; `app`/`site` upserts an `apps` row with allowed = true.

### Rule evaluation (pure function, unit-tested)

For a kid at time *now* in the account's time zone:

- School day = Monday to Friday. "School night" bedtime applies on nights before a school day (Sunday to Thursday nights); "other" on Friday and Saturday nights. A bedtime window crosses midnight: it runs from start on its evening until end the next morning.
- `limit` = school or weekend limit + today's grants. `used` = sum of today's usage minutes over all devices, excluding apps marked free. `left` = max(0, limit - used).
- `lockReason` priority: `paused` (account.paused_all) > `parent` (kid.locked) > `bedtime` > `time` (left = 0) > null. `locked` = lockReason is not null.
- Per app: `usedMinutes` today; an app with `limit_minutes` is used up when its own minutes reach it.

## HTTP API

JSON everywhere. Errors: `{ "error": "plain sentence a parent can read" }` with a fitting status. Validate every body; reject unknown ids with 404 (also when the id belongs to another account).

### Parent API (cookie session `fsw_session`, httpOnly, SameSite=Lax, Secure in production)

Auth
- `POST /api/auth/request-link` `{email}` → `{ok:true}` always (never reveal whether an account exists). Creates the account on first use with a 30-day trial. Sends the email through Amazon SES when `AWS_SES_*` is set; otherwise logs the link. When `DEV_LINKS=1` the response also carries `devLink`. Rate-limit: 5 per email per hour.
- `GET /api/auth/verify?token=…` → sets the cookie, 302 to `/`. A used or expired token → 302 to `/signin?error=expired`.
- `POST /api/auth/logout` → `{ok:true}`.
- `GET /api/me` → `{account:{id,email,timezone,plan,trialEndsAt,trialDaysLeft,pausedAll,hasPin,parentName}}` or 401. `parentName` is the parent's display name in the family chat (null = shown as "Parent").
- `PATCH /api/account` `{timezone?, pin?, parentName?}` (pin = 4 to 8 digits, stored hashed; parentName = 1 to 40 characters, trimmed, no control characters, empty or null clears it back to "Parent").

Dashboard
- `GET /api/dashboard` →
  ```
  { kids: [{id,name,color,limitMinutes,usedMinutes,leftMinutes,locked,lockReason,statusText,bedtimeTonight}],
    devices: [{id,name,platform,model,osVersion,appVersion,kidId,kidName,status,lastSeenAt}],   // status: in_use | locked | off (off = not seen for 3 minutes)
    requests: [pending requests, newest first, with kidName, deviceName],
    week: [{day:'YYYY-MM-DD', minutes:{<kidId>: n}}],        // last 7 days, oldest first
    blocked: [{day, count}],                                  // last 7 days
    appLimits: [{kidId,kidName,appName,usedMinutes,limitMinutes}],
    familyPercent: n, pausedAll: bool }
  ```
- `POST /api/pause-all` `{paused}`.

Kids
- `GET /api/kids` → `{kids:[…]}`; `POST /api/kids` `{name,color?}`.
- `GET /api/kids/:id` → `{kid, apps:[… with usedMinutes today], contacts:[…], today:{limitMinutes,usedMinutes,leftMinutes,locked,lockReason}}`.
- `PATCH /api/kids/:id` any kid field; `DELETE /api/kids/:id`.
- `POST /api/kids/:id/grant` `{minutes}` (1 to 240); `POST /api/kids/:id/lock` `{locked}`.
- `POST /api/kids/:id/apps` `{kind,platform?,identifier,name,allowed?,free?,limitMinutes?}`; `PATCH /api/apps/:id`; `DELETE /api/apps/:id`.
- `POST /api/kids/:id/contacts` `{name,phone,canCall?,canText?}`; `PATCH /api/contacts/:id`; `DELETE /api/contacts/:id`.

Devices
- `GET /api/devices`; `POST /api/devices/pairing-code` `{kidId,platform}` → `{code,expiresAt}`; `PATCH /api/devices/:id` `{name?,kidId?}`; `DELETE /api/devices/:id`.

Requests
- `GET /api/requests?status=pending|all`; `POST /api/requests/:id/decide` `{approve}`.

Reports
- `GET /api/reports?kidId=&days=7|30` → `{days:[{day,minutes,byApp:[{name,minutes}]}], blocked:[{host,count,lastAt}]}`.

Billing
- `GET /api/billing` → `{plan,trialEndsAt,trialDaysLeft,prices:{month:4,year:36},stripeReady}`.
- `POST /api/billing/checkout` `{interval:'month'|'year'}` → `{url}` (Stripe Checkout session, prices found by lookup keys `fsw_family_month` / `fsw_family_year`); 503 with a clear message when `STRIPE_SECRET_KEY` is not set.
- `POST /api/billing/portal` → `{url}`.
- `POST /stripe/webhook` (raw body, signature checked with `STRIPE_WEBHOOK_SECRET`): subscription created/updated/deleted set `plan`.
- A background check moves `trial` accounts past `trial_ends_at` to `locked`. A `locked` account can still read `/api/me`, `/api/billing` and sign out; every other parent route answers 402 `{error, locked:true}`.

### Device API (header `Authorization: Bearer <device token>`)

- `POST /api/device/pair` (no auth) `{code,name,platform,model?,osVersion?,appVersion?}` → `{deviceToken,deviceId,kid:{id,name,color}}`. The code is single-use.
- `POST /api/device/sync` `{appVersion?, frontApp?, usage:[{kind,identifier,name,minutes}], blocked:[{host,at}], installed:[{kind,identifier,name}]}` (all optional) →
  ```
  { serverTime, kid:{id,name,color},
    rules:{ limitMinutes, usedMinutes, leftMinutes, locked, lockReason,
            bedtime:{enabled,start,end},            // tonight's window
            apps:[{kind,platform,identifier,name,allowed,free,limitMinutes,usedMinutes}],
            safe:{onlyAllowedSites,safeSearch,youtubeRestricted,blockPrivate},
            contacts:[{name,phone,canCall,canText}] } }
  ```
  `usage` minutes are totals for today per app on this device. Unknown apps in `usage`/`installed` are added as `apps` rows with allowed = false (so the parent can see and allow them), except that usage is still recorded. Updates `last_seen_at`, `front_app`.
- `POST /api/device/request` `{kind,minutes?,detail?,identifier?}` → `{id,status}`; at most 5 pending per kid.
- `GET /api/device/requests/:id` → `{id,status}`.
- `POST /api/device/pin` `{pin}` → `{ok:true}` or 403; 5 wrong tries lock PIN checks for 5 minutes.

### Other

- `GET /healthz` → `{status:'ok', db:true}`.
- In production the server serves `web/dist` and falls back to `index.html` for non-API paths.

## Config (env)

`DATABASE_URL`, `PORT` (3000), `PUBLIC_URL` (e.g. `https://app.familyscreenwarden.com`), `SESSION_SECRET`, `DEV_LINKS`, `AWS_SES_REGION`, `AWS_SES_ACCESS_KEY_ID`, `AWS_SES_SECRET_ACCESS_KEY`, `MAIL_FROM_EMAIL`, `STRIPE_SECRET_KEY`, `STRIPE_WEBHOOK_SECRET`, `BILLING_ENABLED`, `PUBLISH_TOKEN`, `DATA_DIR`, `KID_MEDIA_QUOTA_MB` (the last four: see "Android phones, chores and the kid-device API" and "Kids' photos, videos and texts"), `MAP_TILE_URL`, `MAP_TILE_ATTRIBUTION`, `MAP_TILE_ATTRIBUTION_URL`, `MAP_TILE_CACHE_MB` (see "Levels, safe browsing and the live map"). Secrets never go in the repo: ship `.env.example` only.


## Android phones, chores and the kid-device API

Added for the kids' Android app (`android/`, package `com.familyscreenwarden.kids`, device-admin receiver
`com.familyscreenwarden.kids/.admin.KidsAdminReceiver`). The simple `/api/device` API above still works and is unchanged.

### The paywall switch

`BILLING_ENABLED` (default off; `1`, `true`, `yes` or `on` switch it on). Off: no account is ever locked, the
trial-expiry job does nothing, no route answers 402, `GET /api/me` carries `billingEnabled: false` beside `account`,
`GET /api/billing` carries `billingEnabled: false` and `stripeReady: false`, checkout and portal answer 503, and an
account stored as `locked` reads as `trial`. `GET /api/config` (no sign-in) → `{billingEnabled}` for the sign-in page.
The console hides Billing from the menu, the trial wording and the "choose a plan" screen. On: everything in
"Billing" above applies as before. The Stripe webhook is handled either way.

### Kid-device API (header `Authorization: Bearer <device token>`, JSON)

Words in the JSON: `member` = kid, `computer` = device, setup code = pairing code, app `key` = the id of the app's
row, `exes` = `[identifier]` (an Android package name). Errors are `{error}` like everywhere else.

- `POST /api/warden/setup/check` (no token) `{code}` → `{family, name, oneKid:true, minutesLeft, kids:[{id,name,color,avatar:null}]}`. 400 for a wrong or expired code.
- `POST /api/android/pair` (no token) `{code, memberId, deviceId, model?, version?}` → `{token, secret, computerId, name, member:{id,name}, resetHour:0, warnMinutes:[10,5]}`. `deviceId` is the phone's own stable id: the same phone may pair again with the same code (same device row, new token); another phone gets 409. `secret` (32 random bytes, base64) is for emergency codes.
- `POST /api/warden/sync` → the whole picture. Sends (all optional): `version`, `usage:{day, generalSeconds, appSeconds:{<app key>|"site": seconds}}` (totals for the day; the highest value is kept; another day is dropped), `installed:[{name, exe}]`, `blocked:[{exe,name,at}]`, `blockedSites:[{host,at}]`, `unlocksUsed:[n]`, `live:{state, foreground, foregroundName, …}`, `device:{model, android, battery, charging, deviceOwner, usageAccess}`, `installResults:[{id, status: installing|done|failed, message?, package?, label?}]`, `playInstalled:[{package,label}]`, `texts:[{id, thread:[numbers], dir: in|out, from?, body, at (ms), status?: shown|held|waiting, media?:[{id,type}]}]`. Answer:
  ```
  { serverTime, day, dayEndsAt,            // the family's day: midnight to midnight in their time zone
    paused:false, locked,                  // locked = "pause all screens" or the parent's "lock now"
    kid:{id,name},
    allowance:{generalMinutes, baseMinutes, extraMinutes, appMinutes:{}},
    used:{generalSeconds, appSeconds:{<app key>: s}},          // over all the kid's devices
    apps:[{key,name,category,exes:[identifier],allowed:true,budgeted:false,limitMinutes,free}],   // allowed apps only
    sites:[{host, tile, folder:null, from:null, to:null}],
    warnMinutes:[10,5],
    requests:[{id, exe, name, status: pending|allowed|denied}],   // the last day
    voidUnlocks:[n], shutdown:null, shutdownCancel:null, watchOnly:null,
    bedtime:{at, until, warnMinutes}|null,                        // two instants; the device compares them itself
    fastSync,                                                     // true while a fresh APK install waits
    safeSearch:{search, youTube},
    launcher:{enabled:true, layout, theme, lookLocked},
    update:{version, url, sha256, size}|null,
    // Android only:
    phone:{ rules:{blockSettings, blockReset, blockSafeBoot, blockInstalls, blockAccounts, blockUsb, emergencyNumber, playMinutes},
            contacts:[{id,name,phone,always,canCall,canText}] },   // contacts that can be called
    texting:{ friends:[{id,name,phone}], asked:[{name,phone,status}], blocked:[num], drop:[text id] },
    apkInstalls:[{id, name, url:'/api/android/apk/<id>', sha256, size}] }
  ```
- `POST /api/warden/launcher` → `{kid:{id,name,emoji:null,color}, chores:[{id,title,status: todo|waiting|done, minutes, timer:false}], choreMinutes:0, dayText, bedtimeText, chat:[{id, who, mine, emoji:null, color, text, at}], dm:[…same shape]}`. `chat` is the **family thread** (everyone sees it) and `dm` is **this kid's private thread** with a parent (only a parent and this kid see it); both are always lists (the last 40 messages of the last 7 days, oldest first). `who` on a parent message is the parent's display name (`parentName`, falling back to "Parent"). A phone only ever receives the family thread and its own kid's private thread. Full details in `launcher/CHAT-CONTRACT.md`.
- `POST /api/warden/launcher/act` `{action, …}` → `{ok, message}`:
  - `chore` `{id}`: marks a chore done (waits for a parent). 404 when it is not the kid's.
  - `chat` `{text, to?}`: a message to a chat thread (300 characters, 6 a minute per kid). `to:"dm"` is this kid's private thread with a parent; absent or `"family"` is the family thread. A kid can only write to the family thread or their own private thread.
  - `look` `{layout?, theme?, what?}`: stores the launcher's layout (`bright|gamer|glass`) and colour theme (`galaxy|ocean|jungle|sunset`); unknown names are ignored, never refused. `{ok:false}` when a parent locked the look, unless `what:"grownup"`.
  - `ask` `{what: time|app|site, minutes?, text?}`: a request for a parent.
  - `parent` `{what: time|lock, minutes?}`: from the device's PIN menu (the device checked the PIN): adds minutes to today, or locks the kid.
  - any other action → `{ok:false}`.
- `POST /api/warden/pin` `{pin}` → `{ok, message}`; 409 when no parent PIN is set; 429 during the lock-out.
- `POST /api/warden/redeem` `{code}` → the sync answer plus `{minutes, appKey:null}`; 400 for a wrong or used code. Redeeming a bonus-time code also lifts the parent's "lock now".
- `POST /api/android/request` `{package, name?}` → `{status: sent|pending|denied|allowed, id?, message}`.
- `POST /api/android/friend` `{name, phone, note?}` → `{status: sent|pending|denied|approved, id?, message}` (a request of kind `contact`; yes makes a text-only contact).
- `GET /api/android/apk/:installId` → the pushed APK. `POST /api/android/text-media/:msgId/:mediaId` (raw body, image/video/audio, 8 MB) → `{ok,id}`.
- No token: `GET /api/android/download[?v=]` → the published app (APK). `GET /api/android/get?c=<code>` → a small page for quick install with a `screenwarden://setup?server=…&code=…` link.

### Publishing the app

- `POST /internal/android/publish`: `Authorization: Bearer <PUBLISH_TOKEN>`, headers `X-Version` (`1.2.3`), `X-Sha256` (hex of the file, optional but checked), `X-Signature-Checksum` (SHA-256 of the signing certificate; URL-safe base64, also accepted as base64 or hex; optional), `X-Notes` (base64), body = the APK (200 MB at most). → `{ok, version, sha256, size, signatureChecksum?}`. 401 wrong token, 409 version exists, 503 when `PUBLISH_TOKEN` is shorter than 32 characters. Files go to `DATA_DIR/releases/android/<version>.apk`; the newest 3 keep their file.
- `GET /internal/android/latest` → `{version,size,sha256,signatureChecksum,notes,createdAt}` or `null`.
- The setup QR is the JSON Android's setup screen reads: `PROVISIONING_DEVICE_ADMIN_COMPONENT_NAME`, `…_PACKAGE_DOWNLOAD_LOCATION` (`PUBLIC_URL/api/android/download?v=`), one checksum (`…_SIGNATURE_CHECKSUM` when the publisher sent it, else `…_PACKAGE_CHECKSUM` of the file), `PROVISIONING_LEAVE_ALL_SYSTEM_APPS_ENABLED`, optional `PROVISIONING_WIFI_SSID` / `_SECURITY_TYPE` / `_PASSWORD`, and `PROVISIONING_ADMIN_EXTRAS_BUNDLE: {server, code}`.

### Parent API additions (cookie session)

- `GET /api/android-app` → `{latest, package, admin}`. `POST /api/devices/android-qr` `{kidId, wifi?:{ssid,password?,security: WPA|WEP|NONE}}` → `{code, expiresAt, minutes:60, kidId, version, payload, svg, link, linkSvg, download}`; 409 when no app is published.
- `GET /api/kids/:id/phone` → `{rules, launcher:{layout,theme,lookLocked}, contacts:[… with always], phones:[{id,name,model,osVersion,appVersion,lastSeenAt,battery,charging,deviceOwner,usageAccess,canUnlock}], timeCodes}`. `PUT /api/kids/:id/phone-rules`, `PUT /api/kids/:id/launcher`. Contacts take `always` in `POST`/`PATCH` (their answers keep the old shape).
- Chores: `GET|POST /api/kids/:id/chores` `{name, minutes (0–240), repeat?: once|daily|weekly}`, `PATCH|DELETE /api/chores/:id` (`active` too). `GET /api/chore-approvals?status=pending|all` → `{approvals:[{id,choreId,choreName,kidId,kidName,deviceName,minutes,day,status,createdAt,decidedAt}]}`. `POST /api/chore-approvals/:id/decide` `{approve}`: yes adds a `time_grants` row (reason `chore`) for today.
- Family chat (threads: the family thread, and one private thread per kid): `GET /api/chat/threads` → `{threads:[{kidId,name,color,lastAt,lastText}]}` (the family thread first with `kidId:null`, then one per kid, for the conversation list); `GET /api/chat?thread=family|<kidId>` → `{maxLength, messages:[{id,kidId,from,color,text,at}]}` (one thread, 30 days, 200 at most, default family; another family's kid or a non-kid id → 404), `POST /api/chat` `{text, thread?}`, `DELETE /api/chat/:id`. A parent can read and post to every thread of their own family.
- Texts copied from phones: `GET /api/kids/:id/texts`, `GET /api/kids/:id/texts/thread?t=`, `GET /api/text-media/:id`, `POST /api/texts/:id/delete` (a held text), `POST /api/kids/:id/blocked-numbers` `{phone}`, `DELETE /api/kids/:id/blocked-numbers/:num`.
- APKs: `GET /api/apks`, `POST /api/apks/upload?name=` (raw body, headers `X-FSW-Upload: 1`, `X-Filename`), `DELETE /api/apks/:id`, `POST /api/apks/:id/push` `{kidIds}`.
- Codes: `POST /api/devices/:id/unlock-code` → `{code, counter, expiresAt}` (emergency code n = HMAC-SHA256(secret, "unlock:" + n), first 4 bytes big-endian, mod 1e8, 8 digits; checked by the device itself, 24 hours), `DELETE /api/devices/:id/unlock-codes/:counter`. `POST /api/kids/:id/time-code` `{minutes}` → `{code, minutes, expiresAt}` (bonus time, once, 24 hours).
- Requests have a fourth kind, `contact`.

### Tables (migration `002_android_compat`)

New columns: `kids.launcher_layout|launcher_theme|launcher_look_locked`, `kids.phone_block_settings|_reset|_safe_boot|_installs|_accounts|_usb`, `kids.phone_emergency_number`, `kids.phone_play_minutes`; `devices.machine_id|unlock_secret|unlock_counter|paired_at|info`; `pairing_codes.machine_id|device_id`; `apps.category`; `contacts.always`; `requests.kind` also allows `contact`.
New tables: `usage_seconds` (device, kid, day, app_key, seconds), `chores`, `chore_completions`, `family_chat`, `texts`, `text_media`, `blocked_numbers`, `apks`, `apk_installs`, `app_releases`, `unlock_codes`, `time_codes`.

### Config

`BILLING_ENABLED` (see above), `PUBLISH_TOKEN` (32+ characters; empty = publishing off), `DATA_DIR` (default `server/data`, `/data` in Docker: published app versions, uploaded APKs, photos from texts).


## Kids' photos, videos and texts

Added for the app's Camera, My photos, Movie Maker and its own Texts (with picture texts). This is children's photos,
videos and messages, so the rules are strict: every parent route is scoped to the signed-in family (another family
gets 404, a signed-out visitor 401); a phone only reaches what that same phone uploaded; a share link shows exactly
one item; nothing is ever listed without a sign-in. `server/test/media.test.ts` proves each of these.

### The phone (its token)

Both raw uploads must carry `X-FSW-Upload: 1` (400 without it), the same marker the console sends with an APK.

- `POST /api/android/media`: the body is the file. Headers: `Content-Type` (`image/jpeg`, `image/png`, `video/webm`, `video/mp4`), `X-Media-Id` (the phone's own id for it, at most 64 characters), `X-Media-Kind` (`photo` | `video` | `movie`), `X-Media-Title` (UTF-8 then base64, may be empty; kept as one line of at most 120 characters), `X-Media-At` (milliseconds), `X-Media-Duration` (whole seconds). → `201 {ok, id}`; the same `X-Media-Id` again → `200 {ok, id}`. 415: another type, or a file whose first bytes are not what its type says (the phone does not try that file again). 413: over 200 MB. 507: the kid's room is used up (the phone tries again later). 400: a header is missing or kind and type disagree. 429: more than 300 uploads an hour.
- `POST /api/android/media/:id/deleted` (`:id` = the `X-Media-Id`) → `{ok:true}`: the kid deleted it on the phone; the copy here stays, marked. 404 when this phone never uploaded that id.
- `POST /api/android/media/:id/link` → `{link: PUBLIC_URL + '/m/<token>'}`. The same link again while it lasts; every ask gives it 30 more days. 404 when this phone never uploaded that id (the app then uploads and asks again).
- `POST /api/android/media/:id/family-screen` → `200 {status:'unavailable', message}`: there is no shared family screen in this product; the app shows the message.
- `POST /api/android/text-media/:msgId/:mediaId`: a picture, clip or sound from a text (8 MB). Only the types a picture text carries (JPEG, PNG, GIF, WebP, BMP, HEIC; MP4, 3GPP, WebM, QuickTime; AMR, MP3, AAC, Ogg, WAV), checked by the first bytes where the type has a signature. 415 otherwise; 507 past 1 GB per kid.
- `POST /api/android/friend` `{name, phone, note?}`: `note` (200 characters) and the number as typed are kept with the request and shown to the parent.
- `POST /api/warden/sync`: `texts` in and `texting` out, as listed above; nothing new in the launcher answers. Sound, screen and rotation settings live on the phone only; the server has no part in them.

### Anyone with a link

- `GET /m/<token>` → a small page (the Family Screen Warden look, `noindex`, `no-store`) with the kid's first name, the title, the date and that one photo or video. `GET /m/<token>/file` → the file (Range works). A wrong, ended or removed link → 404. The token is 43 URL-safe characters (256 bits). Only its SHA-256 and a nonce are stored: the token is HMAC-SHA256(`SESSION_SECRET`, item id + nonce), so the same link can be given again without keeping it. A link ends after 30 days, when a parent ends it, when the item is deleted or expires, and when the kid or family is removed.

### Parents (cookie session)

- `GET /api/kids/:id/media` → `{keepDays:90, linkDays:30, usedBytes, quotaBytes, items:[{id, kind, title, at, durationSec, size, type, url:'/api/media/<id>/file', deviceName, deletedOnPhone, linkShared, linkExpiresAt}]}` (newest first, 1000 at most).
- `GET /api/media/:id/file[?download=1]` → the file (Range; `download=1` sends it as an attachment). `DELETE /api/media/:id` → gone, file and link too. `DELETE /api/media/:id/link` → the link stops working.
- Texts: the routes listed under "Parent API additions". A friend request (`kind: contact`) also carries `note` and `phone`.
- Files from phones are only ever sent as data: a fixed `Content-Type` from the server's own list (anything else as `application/octet-stream`, attachment), `X-Content-Type-Options: nosniff`, `Content-Security-Policy: default-src 'none'; sandbox`.

### Storage, limits, clean-up

- Photos and videos: `DATA_DIR/kid-media/<account id>/<kid id>/<item id>`. Pictures from texts: `DATA_DIR/text-media/<id>`. File and folder names are ids the server made; nothing a phone sends becomes part of a path.
- Per file 200 MB (photos and videos), 8 MB (pictures in texts). Per kid `KID_MEDIA_QUOTA_MB` (default 5120 = 5 GB) of photos and videos, and 1 GB of pictures in texts.
- Copies are kept 90 days from the day they arrived (texts: 90 days from the text's time).
- Removing a kid removes that kid's rows, files and links at once. Housekeeping (every 10 minutes) removes expired copies and sweeps files nobody owns: folders of kids or families that are gone (however they were removed), files without a row, half uploads. Files younger than an hour are left alone.

### Console

Each kid has four pages: Time, apps and websites; Phone and chores; Texts (`/kids/:id/texts`: friend requests, held texts with "Add as a friend", "Block number" and "Delete", the chats to read, who the kid can text, blocked numbers); Photos and videos (`/kids/:id/photos`: a grid with All / Photos / Videos / Movies, room used, a viewer with Download, End the link and Delete).

### Table (migration `003_kid_media`)

`kid_media`: id, account_id, kid_id, device_id (null once the phone is removed), phone_id, kind, title, type, size, duration_sec, at, created_at, deleted_on_phone_at, share_token_hash, share_nonce, share_expires_at; unique (device_id, phone_id). New columns `requests.note`, `requests.phone`.


## Levels, safe browsing and the live map

Added for the app's shared safe browsing, texting by level, location sharing, Check in and Ring phone.

### Levels and one set of website rules

A level (`little` "Little kid" ages 5 to 8, `big` "Big kid" 9 to 12, `teen` "Teen" 13 to 17) sets a kid's time limits,
bedtimes, website rule, SafeSearch, YouTube Restricted Mode and who they can text, in one go. Any setting can be
changed afterwards; the console lists what differs from the level and can put each back. A birthday only makes a
suggestion: the server never changes a level by itself. Apps, the kid's website list and wake-up times are not part of a level.

| | school day / weekend | bedtime school night / Fri, Sat | websites | blocked kinds | texting |
| --- | --- | --- | --- | --- | --- |
| Little kid | 60 / 90 min | 19:30 / 20:00 | `sites` | (all, unused) | `family` |
| Big kid | 120 / 180 min | 20:30 / 21:00 | `filtered` | adult, gambling, violence, proxies, social, chat | `friends` |
| Teen | 240 / 300 min | 22:30 / 23:00 | `filtered` | adult, gambling, proxies | `anyone` |

Website rule (`web_mode`), the same for every device of the kid:

- `sites`: only the kid's list (allowed `apps` rows of kind `site`). This is what "Only allowed websites" always was; `kids.only_allowed_sites` is kept equal to `web_mode = 'sites'`.
- `filtered`: anything except the well-known sites and name words of the blocked kinds (`adult`, `gambling`, `violence`, `proxies`, `social`, `chat`, `games`, `shopping`) and websites a parent blocked by name.
- `open`: anything except websites a parent blocked by name.

The kid's list always wins. A word blocks a host only as a whole part of its name between dots or hyphens
(`free-porn.net`, not `essex.ac.uk`). The pure logic and its tests: `server/src/levels.ts`, `test/levels.test.ts`.

Kid-device API:

- `POST /api/warden/sync` answer, new: `web: {mode, block:[host], words:[word]}` (every platform; `block` and `words` are what the mode needs, subdomains count), and for phones `texting.who: family|friends|anyone` and `location: {sharing, live, ring}` (below). `blockedSites` in the request is the phone's whole list of the last day every time: a `(device, host, at)` already stored is not stored again.
- `POST /api/android/request` also takes `{site}` (cleaned to a bare host; 400 when it is none) → the usual `{status, id?, message}`; `allowed` when the site is on the kid's list already. A parent's yes puts the site on the list and takes it off the blocked list.

Parent API (cookie session; another family's kid → 404):

- `GET /api/kids/:id/safety` → `{kid:{id,name}, level, birthday, suggested, next:{level,on}|null, levels, changes:[{key,label,level,now}], settings:{schoolMinutes,offMinutes,schoolBedtime,otherBedtime,webMode,categories,safeSearch,youTube,texting}, blockPrivate, web:{mode,categories,blocked,allowed}, categories:[{id,name,sites}], devices:[{id,name,platform,lastSeenAt,appVersion}], blockedToday:[{host,at,devices,category}]}`. `schoolBedtime`/`otherBedtime` are `''` when bedtime is off.
- `POST /api/kids/:id/safety/level` `{level, only?}` (`only`: one key of `settings`, put back to the level's value).
- `PUT /api/kids/:id/safety/birthday` `{birthday: 'YYYY-MM-DD' | null}`.
- `PUT /api/kids/:id/safety/web` `{mode?, categories?, safeSearch?, youTube?, blockPrivate?}`.
- `POST /api/kids/:id/safety/site` `{host, allow, remove?}`: always allow (onto the kid's list), always block (at most 500), or with `remove` off both.
- `PUT /api/kids/:id/safety/texting` `{who}`.
- `PATCH /api/kids/:id` `onlyAllowedSites` still works: `true` sets `sites`; `false` sets `open` unless a filter is set.

Console: each kid has a fifth page, "Levels and web" (`/kids/:id/levels`). "Safe browsing" in the menu is an overview of every kid with a link to that page.

Migration `004_levels_web`: new columns `kids.level`, `birthday`, `web_mode`, `web_categories`, `web_blocked`, `texting_who` (default `friends`, the behaviour before). Existing kids: "Only allowed websites" on → `sites`; off → `open`, and the websites that were switched off for that kid become its blocked list. Nothing else is changed.

### The live map

The location of children. Rules, each with a test in `server/test/location-routes.test.ts`:

- Every parent route is scoped to the signed-in family: another family gets 404, a signed-out visitor 401, a locked account 402. A device token opens no parent route.
- A phone writes for the kid it is paired to; nothing in a body can name another kid.
- A parent can switch sharing off per kid (default on). The phone hears it in `location.sharing`; anything it still sends is answered `200 {sharing:false, live:false}` and not kept. A check-in is then kept without a position.
- Positions and arrive / leave are deleted after the kid's keep time: 1, 30 or 90 days, 30 by default. Check-ins after 90 days. At most 50,000 positions per kid. Housekeeping runs every 10 minutes; a shorter keep time counts at once.
- A parent can clear a kid's location history. Removing a kid or a family removes everything; removing a phone removes its positions.
- Nothing is public. No coordinates are sent to any other service (no address look-up) or put in emails.

The phone (its token; Android only, a PC gets 404):

- `POST /api/android/location` `{fixes:[{lat, lng, accuracy?, at?, battery?, charging?}]}` (1 to 30) or one fix as the body → `{sharing, live}`. `at` counts when it is within an hour of now. 120 calls a minute per phone.
- `POST /api/android/checkin` `{kind: ok|pickup|help, lat?, lng?, accuracy?}` → `{ok, id?, message}`; the same kind again within a minute → `{ok, message}` without a new check-in. `pickup` and `help` make the phone "live" for up to 30 minutes or until a parent answers. The parent gets an email (who and what, no position) when Amazon SES is set up.
- sync answer: `location: {sharing, live, ring}`. `live` while a parent has the map open (2 minutes after the last look). `ring` is an id that changes with every "Ring phone", sent for 10 minutes.

Parents:

- `GET /api/location[?live=1]` → `{kids:[{id,name,color,sharing,alerts,keepDays,live,phone,last:{lat,lng,accuracy,at,battery,charging,place:{id,name}|null}|null,trail:[[lat,lng,at]],events:[{placeName,kind,at}],ringing}], places:[{id,name,lat,lng,radius}], checkins:[{id,kidId,kind,lat,lng,at,answer,answeredAt}], tiles:{enabled,attribution,attributionUrl,maxZoom}, keepDaysOptions}`. Kids with an Android phone; today's trail (family time zone, fixes better than 250 m, newest 2000); check-ins of the last 12 hours.
- `GET /api/kids/:id/location/trail?day=YYYY-MM-DD`, `PUT /api/kids/:id/location/settings` `{sharing?, alerts?, keepDays?}`, `DELETE /api/kids/:id/location`, `POST /api/kids/:id/ring` (6 a minute).
- `GET|POST /api/places`, `PUT|DELETE /api/places/:id` `{name, lat, lng, radius (50 to 2000 m, default 150)}`, 50 per family. Arriving needs a fix inside the circle that is good to 250 m; leaving needs to be past it by 50 m or the fix's accuracy.
- `POST /api/checkins/:id/answer` `{text}`.
- `GET /api/map-tiles/:z/:x/:y.png`: a map tile, for signed-in parents only. The server fetches it from `MAP_TILE_URL` (a template with `{z}`, `{x}`, `{y}`; default the public OpenStreetMap servers; `off` = no tiles) with the User-Agent `FamilyScreenWarden/1.0 (parent console map; +https://familyscreenwarden.com; <PUBLIC_URL>)`, keeps it in `DATA_DIR/map-tiles` for 14 days (an old copy is used when the source is down), and never lets the folder pass `MAP_TILE_CACHE_MB` (default 512). Only PNG, JPEG or WebP of at most 1 MB is passed on. 300 tiles a minute per family; at most 4 fetches at a time; nothing is fetched ahead. The map shows `MAP_TILE_ATTRIBUTION` (default "© OpenStreetMap contributors") linking to `MAP_TILE_ATTRIBUTION_URL`.

Console: "Map" in the menu (`/map`): the map (Leaflet, bundled; the browser loads nothing from other sites), a card per kid (place, time, accuracy, battery, last check-in, Ring phone, today's trail and arrivals), waiting check-ins on top with "On my way", places, and per kid: sharing, arrive / leave emails, keep time, "Clear location history".

Tables (migration `005_kid_location`): `kid_location_settings` (kid, sharing, alerts, keep_days, live_until, ring_id, ring_at), `family_places`, `kid_locations`, `kid_place_state`, `kid_place_events`, `kid_checkins`; each with `account_id` except the state table.


## Windows PCs

Added for the kids' Windows app (`windows/`; every call it makes is listed in `windows/SERVER-CONTRACT.md`).

A PC can be shared: each kid has their own standard Windows account on it, and each account is one `devices` row
(same `machine_id`, own `windows_user`, own token). A token reaches its own kid only.

### Kid-device API, PC parts (`/api/warden`, JSON; "computer" = one kid's place on a PC)

- `POST /api/warden/setup/check` (no token) `{code}`: for a Windows code each kid also carries `launcher:{enabled,layout,theme,lookLocked}`, `lockdown:{taskManager,settings,store,commandLine}`, `safeSearch:{search,youTube}`, `bedtime:{schoolOn,schoolTime,otherOn,otherTime}`. A PC setup code: `oneKid:false`, all the family's kids, `name` = the PC name.
- `POST /api/warden/setup/pair` (no token) `{code, machineId (8 to 80), pcName, version?, kids:[{memberId, windowsUser, launcher?, bedtime?}] (1 to 12), safety?:{safeSearch,youtubeRestrict,taskManager,settings,store,commandLine}, observeOnly?}` → `{kids:[{memberId,name,windowsUser,computerId,token,secret}], resetHour:0, warnMinutes:[10,5]}`. 400: a kid of another family, a kid twice, two kids on one Windows account, a one-kid code with another kid, a phone code. 409: the code was used on another PC. The same kid on the same PC keeps its row (new token); kids left out lose their row for that PC (PC codes only). `observeOnly:true` starts watch-only.
- `POST /api/warden/pair` (no token) `{code, version?}`: a one-kid Windows code, once → `{token, secret, computerId, name, member:{id,name}, resetHour:0, warnMinutes}`.
- `POST /api/warden/sync`: a PC also sends `installed:[{name, exe?, publisher?}]` (1000), `blocked:[{exe, path?, name?, at?}]` (60), `shutdownAck`, `live:{state, foreground, foregroundName, running, launcher, observeOnly, idleSeconds}`, `browseResult:{id, path, entries:[{name, kind: drive|dir|exe, label}], error}`, `installResults:[{id, status: installing|done|failed, message?}]` (20). Its answer has, beside the shared fields: `apps[].category` (`game|launcher|school|video|browser|other|system`) and all of an app's program names in `exes`, `launcher.enabled` (desktop mode), `lockdown`, `watchOnly` (true|false|null), `shutdown:{id,at}|null`, `shutdownCancel`, `browse:{id,path}|null`, `installs:[{id,name,wingetId}]`, `fastSync` (true while a parent browses or an install waits), `update:{version, url:'/api/warden/download?v=…', sha256, size}|null`. No `phone`, `texting`, `apkInstalls` or `location`.
- `POST /api/warden/request` `{exe, path?, name?}` (`exe` ends in `.exe`; only the program name is kept) → `{status: sent|pending|denied|allowed, id?, message}`.
- `POST /api/warden/launcher` on a PC adds `weekMinutes:{<app key>: minutes}`. `launcher/act`, `pin`, `redeem`: as for phones.
- No token: `GET /api/warden/download[?v=]` → the published installer (`FamilyScreenWarden-Setup.exe`, `application/vnd.microsoft.portable-executable`; 404 when nothing or not that version is published). `GET /api/warden/setup/<code>` → the same file named `FamilyScreenWarden-Setup [<console host> <CODE>].exe` for a live Windows code.

### Publishing the installer

- `POST /internal/windows/publish`: `Authorization: Bearer <PUBLISH_TOKEN>`, `X-FSW-Upload: 1`, `X-Version`, `X-Sha256` (optional, checked), `X-Notes` (base64, optional), body = the installer (starts with `MZ`, 200 MB at most) → `{ok, version, sha256, size}`. 401 wrong token, 400 no marker / bad version / not an installer / checksum mismatch, 409 version exists, 413 too big, 503 without a 32-character `PUBLISH_TOKEN`. Files: `DATA_DIR/releases/windows/<version>.exe`; the newest 3 keep their file.
- `GET /internal/windows/latest` → `{version,size,sha256,notes,createdAt}` or `null`.

### Parent API additions (cookie session; another family's ids answer 404)

- `GET /api/windows-app` → `{latest, download:'/api/warden/download', fileName}`. `POST /api/devices/pc-setup-code` `{name?}` → `{code, expiresAt, minutes:30, name, link}`.
- Windows devices in `GET /api/devices` also carry `machineId, windowsUser, watchOnly, turningOff, canUnlock, live:{state,foregroundName,launcher,observeOnly,at}|null`.
- `POST /api/devices/:id/watch` `{watchOnly}`; `POST /api/devices/:id/shutdown` `{cancel?}` (the PC warns 60 seconds; cancel answers `cancelled: before|countdown`, 409 when too late). Emergency codes: the existing `POST /api/devices/:id/unlock-code`.
- `GET /api/kids/:id/pc` → `{rules:{launcher,taskManager,settings,store,commandLine}, look, pcs, folders:[{id,name,category,hidden,own}], apps:[… with category, folderId, exes], found:[{name,exe,publisher,identifier,category,action,reason}], blocked:[{exe,name,path,at,deviceName,category}], catalog:[{id,name,by,about,category,wingetId,on:[{deviceId,status,message}]}]}`. `PUT /api/kids/:id/pc-rules` (all five switches).
- `POST /api/kids/:id/pc-apps` `{name, exe?, category?, allowed?}`; limits, free and allowed through `PATCH /api/apps/:id`. Folders: `POST /api/kids/:id/app-folders` `{name}`, `PATCH|DELETE /api/app-folders/:id`, `POST /api/kids/:id/pc-apps/move` `{appIds, to}` (`to` = a folder id or `cat:<kind>`; `cat:system` also switches the app off), `POST /api/kids/:id/pc-apps/folder-allow` `{folder, allowed}`.
- `POST /api/devices/:id/install` `{catalogId}` (only programs of the server's own list; the PC installs with winget and the app is then allowed), `POST /api/devices/:id/browse` `{path}` → `{id}` (`""` = the drives; no `..`), `GET /api/devices/:id/browse/:reqId` → `{waiting:true}` or `{waiting:false, path, entries, error}`.

### Console and site

Devices: "Add a PC" shows a "Download for Windows" button with the published version (or a notice that nothing is published), the setup code large with its expiry, the steps (run the installer as administrator, type the code, match Windows accounts to kids, one standard account per kid) and the note that Windows SmartScreen warns because the installer is not code-signed yet. One card per PC lists each kid's Windows account with Only watch / Start the rules, Turn off, Emergency code. Each kid has a "PC and apps" page (`/kids/:id/pc`): lock-downs, launcher colours, apps in folders with limits, recently blocked, found on the PC, add an app (also by looking through the PC's folders), install a program. The site's setup page and home page link `https://app.familyscreenwarden.com/api/warden/download`.

### Tables (migration `006_windows_pc`)

`pairing_codes.kid_id` may be null (a PC setup code), `pairing_codes.pc_name`; `devices.windows_user|watch_only|installed|installed_at|blocked|live|live_at|browse|fast_until|shutdown_id|shutdown_at|shutdown_acked_at|shutdown_cancel_id`; `kids.pc_launcher|pc_block_task_manager|pc_block_settings|pc_block_store|pc_block_command_line`; `apps.extra_identifiers|folder_id`, `apps.category` also `launcher`, `system`; new tables `app_folders`, `pc_installs`, `windows_releases`.

## Parent name and private chat threads (migration `007_chat_threads`)

New columns: `accounts.parent_name` (the display name in the family chat) and `family_chat.to_kid` (`NULL` = the
family thread everyone sees; a kid id = the private thread between a parent and that kid). `family_chat.kid_id` keeps
its meaning (who wrote it; `NULL` = a parent). The 90-day chat clean-up covers the new rows unchanged. The thread
contract the kid apps rely on is in `launcher/CHAT-CONTRACT.md`.

