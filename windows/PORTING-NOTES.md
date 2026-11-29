# Porting notes: Family Screen Warden for Windows

This app was ported from an earlier in-house kids' PC app (about 7,400 lines of C#, its version 1.5). These notes
say what was done in the port, what was left alone, and what is still open. "Source" means that earlier app and its
launcher page. The Android app in this repo was ported the same way; this port follows its conventions
(`../android/PORTING-NOTES.md`).

## Not compiled

There is no .NET SDK on the machine that did the port and none could be installed, so **no C# in this folder has
been through a compiler since it was edited**, and no test has run. The first run of `.github/workflows/windows.yml`
is the real compile test. Expect it to find something. What was checked instead is under "Checked, and not" below.

## Copied

- The source app → `windows/`: `src/Core`, `src/Service`, `src/Ui`, `installer/`, `tests/`, the solution,
  `Directory.Build.props`, `.gitignore`, `VERSION`. The source had no build outputs, certificates or secrets; none
  were copied.
- **Not copied: the source's own copy of the launcher page.** The launcher lives once, in `../launcher` (already in
  the Family Screen Warden look, shared with the Android app). `src/Ui/FamilyScreenWarden.Ui.csproj` takes it from
  there at build time and puts it next to the program as `launcher\`. The setup wizard's fonts are the launcher's
  fonts, copied next to the wizard page as `wizard\fonts\` by two small build targets in the same project file.

## Renamed

Nothing keeps the source's name, on screen or inside.

| What | Is now |
| --- | --- |
| Solution | `FamilyScreenWarden.sln` (the Windows tests project was added to it) |
| Namespaces | `FamilyScreenWarden.Core`, `.Service`, `.Ui`, `.Tests`, `.Core.Tests`, `.Service.Tests`; `FamilyScreenWarden` for the shared Store-apps file |
| Project files | `FamilyScreenWarden.Core.csproj`, `.Service.csproj`, `.Ui.csproj`, `.Core.Tests.csproj`, `.Service.Tests.csproj` |
| Programs | `ScreenWarden.exe` (the service and the setup commands), `ScreenWardenUi.exe` (launcher, lock screen, wizard) |
| Core library | `FamilyScreenWarden.Core.dll` |
| Windows service | `ScreenWarden`, shown as "Family Screen Warden" |
| Named pipe (service ↔ screen program) | `ScreenWarden` |
| One-per-session mutex | `ScreenWardenUi-<session>` |
| Install folder | `C:\Program Files\Family Screen Warden` |
| Settings and log folder | `C:\ProgramData\FamilyScreenWarden` |
| Per-user cache and WebView2 folders | `%LOCALAPPDATA%\FamilyScreenWarden\…` |
| Registry: the lock-down marker in the kid's own registry, and the names of the "don't run" entries | `Software\FamilyScreenWarden`, `ScreenWarden1`… |
| Temporary registry mount name | `ScreenWardenTemp` |
| The server client (class and file) | `WardenApi` / `WardenApi.cs`, `WardenApiException`; all server traffic is in this one class |
| Server paths | `/api/warden/*` (same sub-paths and shapes; see SERVER-CONTRACT.md) |
| Saved settings and local messages | `serverUrl` in the settings file and in the state sent to the page (`launcher.serverUrl`); `server` in the wizard's messages, its plan and the command-line options (`--server`) |
| WebView2 hosts | `app.screenwarden`, `cache.screenwarden`, `setup.screenwarden` |
| Installer | `FamilyScreenWarden-Setup.exe` (no version in the file name), a new AppId, publisher "Family Screen Warden", `https://familyscreenwarden.com` |
| Setup link file name | `FamilyScreenWarden-Setup [<host> <CODE>].exe` |
| Machine id salt | `screenwarden:` (so a PC's id differs from the one the source worked out) |
| `VERSION` | 1.0 (versions are `1.0.<run number>`) |
| Default server address | `https://app.familyscreenwarden.com` (pre-filled in the wizard and the console setup) |
| Wording on screen and in logs | Family Screen Warden / "your Family Screen Warden account" / "the parent console" / "the Screen Warden service" |
| Comments, test names | "the server"; people's names in test data and sample data were replaced with made-up ones |

The source used no firewall rules, certificates, event-log sources or scheduled tasks, so there were none to rename.
The solution's project GUIDs are the source's placeholder values (1111…, 2222…); they name nothing.

## Removed

The source's built-in game, everywhere:

- The class that downloaded and installed it silently, its release check, its site address, its install folder (and
  the installer's line that deleted that folder).
- The special app rule for it, the "is it running" flag, its state in the launcher data, the launcher command that
  opened it and the action that fetched it.
- The 3D hero: the model downloads and the `assetBase` field in the state sent to the page.
- Its switch in the launcher settings, its step in the setup wizard, its field in the wizard's plan and in the
  settings file, and its step in the setup's progress list.
- Its field in the live status sent with every sync, and the game's test.

With it, because they only fed the layouts and panels that are gone from the launcher: the hero, family ("who's
online"), feed, cheers, friends and "minutes this week" parts of the launcher data model. A server that still sends
them is fine.

Also removed:

- **The three contract-test files** that drove the source's own server through its parent API (and the CI job that
  started that server). This repo's server has its own tests; the workflow runs those instead.
- **The old one-kid pairing window** (a WinForms form). Nothing opened it any more: `--pair` already opened the
  wizard. The one-kid console setup (`ScreenWarden.exe setup`) is kept.
- The CI step that pushed a zip of the build to a branch.

Nothing for wall screens, other kiosks or an account portal was in the Windows app itself; the only tie was the
update download, which now asks the Warden server (see below).

## Kept, unchanged in behaviour

Time limits, per-app limits, free apps, bedtime (warnings, the good-night screen, a grown-up's 30-minute skip), the
lock screen, the launcher replacing the Windows desktop, the bar, the lock-down switches, the filtering proxy with
the shared web rules and its blocked page, SafeSearch and YouTube Restricted Mode, requests ("Ask a grown-up": a
closed program, time, an app, a website), the parent PIN menu (desktop time, add time, lock, colours, update),
emergency codes offline, reward codes, the app install catalog (winget), browse folders, Microsoft Store / Epic /
Steam app handling, the setup wizard with one Windows account per kid (creating accounts, making one Standard,
automatic sign-in), watch-only mode, turning the PC off from the console, chores for extra time, the family chat,
and self-update.

- **Network contract.** Request bodies and answer parsing are the source's, except the path prefix and what
  SERVER-CONTRACT.md lists at its top.
- **Updates.** Unchanged in the app: the sync answer says which version is newest and where to get it, the app
  downloads it through `WardenApi`, checks size and SHA-256, and runs it silently. Only the server side moved: the
  Warden server stores what CI publishes and serves it itself.
- **The class named `Kiosk`** is the code that makes the launcher the kid's Windows shell. It was kept, name and
  all; it has nothing to do with any other product's kiosks.
- **Reading an older settings file** (one kid per PC, and a saved bedtime shutdown) is still there, with its test.
  No Family Screen Warden PC will ever have such a file. It is harmless and could be deleted.

## Changed on purpose

- **Watch-only in the wizard.** New switch "Only watch for the first day" on the Safety page, on by default for a
  new PC (off when the wizard is run again on a PC that is set up). The source could only switch watch-only from
  its parent console. The wizard's choice is saved on the PC for each kid and sent as `observeOnly: true` in
  `setup/pair` (a field the source's server already took).
- **The launcher's "time left" meter** needs the day's whole allowance; the Windows status did not carry it (the
  phone's does). `StatusDto.TotalSeconds` was added, from `allowance.generalMinutes`.
- **Chat list.** `LauncherInfo.Chat` can now be missing, so the launcher hides the chat when the server sends none
  (the Android convention).
- **Notes after launcher actions.** A chat message that was sent no longer shows a note (it appears in the chat); an
  empty message from the server no longer shows an empty note.
- **CI.** Publish is unticked by default (the source's was ticked), and the build now fails when publishing is
  asked for without the variable and the secret (the source only warned). The workflow also triggers on
  `launcher/**`, checks the two pages, and checks that the launcher and the wizard's fonts landed in the build.

## Remote desktop (stage two)

Added after the port: a parent can view/control a kid's PC from the console. The server half (WSS relay, viewer,
session model, guardian gate) was built separately; this folder got the PC half. The contract is in `REMOTE.md`.

- **Reused helper, pinned and built in CI.** The screen-capture/input helper is the owner's own **Apex RMM agent**
  (`cmd/apex-agent`, root module), not vendored here. `.github/workflows/windows.yml` checks out
  `hardynetworks/apex-rmm` at the pinned commit **`241a48357fc149571be7dde2af24a27696a42b5f`** (branch `main`),
  builds `./cmd/apex-agent` for windows/amd64 (CGO off; capture/injection use lazy system DLLs + `purego`) into
  `out\ScreenWardenRemoteHelper.exe`, and the installer bundles everything in `out\`. **Correction to an earlier
  draft of REMOTE.md:** it said to build `apex-rmm/desktop` via `desktop/build.ps1` — that module is Apex's WebView2
  *dashboard viewer*, which does not capture the screen, so it was not used. The helper's entry point is
  `apex-agent desktop --url … --session … --token …` → `internal/agent/desktop.Run`. Cross-repo checkout needs a
  `APEX_RMM_TOKEN` secret (read access to the Apex repo); it falls back to the workflow token.
- **Service changes (C#).** `Snapshot.Remote` (a `RemoteStart`: `sessionId/url/token/mode/showIndicator`, camelCase,
  matching the server's `remote` object) parses the new sync field in `WardenApi`/`Models`. A new `RemoteDesktop`
  class per `KidWorker` launches the helper for a new `sessionId` (ignoring one already running — the dedupe key),
  in the kid's interactive session via the new `Sessions.LaunchInSession` (the `winsta0\default` / user-token path
  that `Sessions.LaunchUi` already uses), passing the relay URL, token and mode. It watches the process; the session
  ends when the helper exits or the kid signs out, and it is stopped on service stop. One helper per PC.
- **Non-defeatable indicator.** `PipeReply.Remote` tells the kid's `ScreenWardenUi.exe` that a session is live; the
  tray gets a second shield icon for the whole session plus a start toast ("A parent connected to this PC") in the
  Warden dark style (`NoticeForm`). It is driven only by the live helper via the service's status reply — no setting,
  env var, config or registry is read in that path — so there is no off switch. The service relaunches the UI if the
  kid kills it, and the indicator reappears on the next poll.
- **Mode.** The helper takes only url/session/token (no mode flag); `view` vs `control` is enforced by the server
  relay. `mode` is carried through to the service for logging and so the indicator can reflect it (the indicator
  shows in both modes per REMOTE.md §4).
- **Not done here.** Capturing the UAC secure desktop / lock screen (Apex runs the helper as SYSTEM in the session
  for that; here it runs as the kid). Nothing was compiled or run — see "Not checked" additions below.

## The look

- **Native windows** (`Theme.cs`): background `#04060f`, cards `#080c22` with a 1-pixel `#141b3f` line, text
  `#eef1fb`, muted `#8e9ac0`, green buttons `#34d399` with `#06281c` text, periwinkle `#4f61b8`, warning `#fbbf24`.
  Applied to the lock screen, the code box, corner messages, the timer pill, the turn-off banner, the launcher and
  wizard window backgrounds and the "WebView2 is missing" messages. Emoji were taken out of their texts. They use
  Windows' own font (Segoe UI): Space Grotesk and Inter are web fonts and are used in the pages.
- **The timer pill** is a card-coloured pill with green text; it turns to the warning colour for the last ten
  minutes (it was purple, then red).
- **The setup wizard page** was re-skinned: the shield, the dashboard cards, Space Grotesk / Inter from the
  launcher's bundled fonts, 44-pixel buttons, no emoji. The layout picker is gone (one look); the colour picker
  offers the four accent colours by name. Steps: Welcome, Connect this PC, Windows accounts, Launcher, Safety,
  Sign-in and bedtime, Review and set up, Done.
- **The blocked page** (served by the filter for plain-http sites) is a dark card with the shield in the warning
  colour. It loads nothing.
- **Icon and installer pictures**: `assets/app.ico` (the shield on `#04060f`, nine sizes from 16 to 256), and the
  installer's two pictures, all drawn by `tools/make-icons.py` (Python with Pillow). Both programs, the tray icon,
  the windows and the installer use the icon. The installer's welcome and finish texts were rewritten.
- **Corner radius.** The timer pill is rounded. Corner messages and the code dialog are square-cornered windows with
  the card line: rounding a borderless WinForms window means cutting its region, which leaves jagged corners.

## Launcher (`../launcher`)

The shared page already had a desktop mode, the bar, the WebView2 bridge and every command the Windows host handles.
The source's current launcher was compared against it, command by command; the page sends `hello`, `front`, `home`,
`dialog`, `launch`, `site`, `switch`, `volume`, `power`, `act`, `parent`, `pin`, `desktop`, `code` and understands
`state`, `toast`, `dialog`, `pin`, `code`, which is the Windows host's whole vocabulary minus the game. Changed:

- **The power menu and the notes sat too high on Windows.** They were placed to clear a bar at the bottom of the
  same page, which is only true in the browser preview: on Windows the bar is its own window. Fixed in
  `launcher.css` for the desktop host only.
- **The bar's Home button** now also brings the launcher back to the top with its dialogs closed (the bar window
  asks the launcher window, through the app, like its other buttons).
- **"Videos"** is a category chip, for the server's `video` app kind (it is in the approved desktop mockup).
- The bar's clock has the date as its tooltip (the source showed the date under the clock).
- Not restored, on purpose: the game, the hero, the two extra layouts, the feed and cheers, "most used", and
  sorting website tiles into app categories (they are under "Websites", as in the mockup).

Phone mode was re-checked after these edits (below). The Android notes' line that "no Windows app exists in this
repo yet" is now out of date; that file was not edited.

## Checked, and not

What ran, on Linux:

- A script that reads every `.cs` file without compiling it: each file's namespace against its folder; every
  `using FamilyScreenWarden…` against a declared namespace; every project and file reference in the five project
  files, the solution (names, paths, GUIDs) and the installer script; `InternalsVisibleTo` against the test
  project's name; every type used against the types defined in the projects that file can see; no use left of a
  removed type or member; every `Theme.`, `Paths.`, `Json.`… member used exists. It ended with no errors.
- A line-by-line read of every C# change against the source.
- All project files, `Directory.Build.props` and the manifest parse as XML; the workflow parses as YAML; `node
  --check` on `launcher.js` and `android.js`; the wizard's script compiles; the workflow's own page checks pass.
- No file name, name or text in `windows/`, `launcher/` or `.github/` mentions the source product, its game or its
  site.
- Headless Chrome with `window.chrome.webview` stubbed and state shaped like `LauncherHost` sends it: the launcher
  at 1280x720, 1280x664 and 1920x1024 (the launcher window is the screen minus the 56-pixel bar), the bar at
  1280x56, the three lock screens, the PIN pad, the grown-up menu, the power menu, sound, chat, colours and Ask
  dialogs; the messages the page sent were read back and match what `LauncherHost.Handle` takes. The wizard's eight
  pages at 1000x680 and two at 760x560, with answers shaped like `SetupWizard.cs` sends them. The blocked page. The
  launcher's phone mode at 390x844 with the Android bridge's shape, and the browser preview. No console errors, no
  request outside the page, bundled fonts loaded. Fixed from the screenshots: the power menu and note position, the
  bedtime rows overflowing their card in the wizard, the wizard's error line colour.
- The icon file was read back (nine sizes) and looked at.

Not checked, so the first CI build and a real PC are the test:

1. **Everything C#.** The build, the 5 project files' MSBuild (the linked launcher folder and the two font-copy
   targets are new), the unit tests, the Windows tests.
2. **The installer script** (new `[Messages]`, icon and picture lines). Inno Setup was not run.
3. **The native windows' look.** The colours were set in code and never seen on a screen.
4. **Real WebView2**, the launcher as the Windows shell, the filter, lock-downs, winget installs, updates.
5. **The server.** Its PC routes were being written at the same time and were not tried against this app.

## Unsure / open

1. **`X-FSW-Upload: 1` on the publish request.** The brief asked for it; the Android publish step this was to
   mirror does not send it. It is sent (harmless if ignored). See SERVER-CONTRACT.md.
2. **Code signing.** The source had none, so there is none. Windows SmartScreen will warn on every install until
   the installer is signed (README says so). Self-updates run silently as the system and are not affected.
3. **Watch-only depends on the console for switching it off.** The wizard can turn it on, and running the wizard
   again turns it off. If the parent console has no "only watch" switch for a PC, the README's "turn the rules on in
   the console" needs rewording.
4. **Wording that assumes console features**: "Get a setup code in the parent console (Add a Windows PC)", "It
   works for 30 minutes", "Remove this computer in the parent console too", "Use an emergency code from the parent
   console". They match the source's server; the Warden console's own labels were not checked.
5. **"Your request goes to a parent. They can say yes from anywhere."** on the lock screen (shared page): same open
   point as in the Android notes.
6. **Reward codes on the launcher.** "I have a code" keeps only the digits of what is typed (as in the source's
   page), while the lock screen's native code box takes letters too ("like ABCD-2345"). If Warden's reward codes
   have letters, the launcher's box drops them. Left as in the source.
7. **The installer's dark look.** Inno Setup's own pages are light. Only the icon, the two pictures and the texts
   are branded. Newer Inno Setup versions have a dark style; it was not turned on because the version on the build
   machine is not known.
8. **Installer file name without a version.** The brief named `FamilyScreenWarden-Setup.exe`; the source put the
   version in the name. The version is in the file's properties and in the artifact's name.
9. **The update download carries the PC's bearer token** to whatever address `update.url` names (as in the source).
   Keep that address on the Warden server.
10. **The `server-tests` job** is the Android workflow's job, copied. A push that touches `launcher/` now runs it
    twice (once per workflow).
