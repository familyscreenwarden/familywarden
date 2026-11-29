# Family Screen Warden for Windows

The kids' PC app. A parent sets the rules in the parent console (their Family Screen Warden account); this app
applies them on the kid's Windows account: the kid's time, apps, websites, bedtime, chores and "Ask a grown-up".
Windows 10 (version 1809 or newer) and Windows 11, 64-bit.

- **One Windows account per kid.** Each kid signs in to Windows with their own Standard (not administrator) account.
  The rules follow the kid, so several kids can share one PC, and grown-ups' accounts are never touched.
- **The launcher replaces the Windows desktop** for the kid: no taskbar, Start menu or desktop, only the apps and
  websites a parent allowed, with a bar along the bottom (Home, open windows, time left, Wi-Fi, sound, power,
  Grown-up). It is the page in [`../launcher`](../launcher), shared with the Android app, in its desktop mode.
  With the launcher off, the kid gets the normal desktop and a small timer in the corner.
- **Time** counts while the kid is signed in and at the screen. Daily limits, per-app limits, free apps (homework
  apps that don't use the day's time), bonus time and reward codes all work. Time belongs to the kid, so a phone and
  a PC share one daily allowance. The PC's own clock is not trusted; the server's is.
- **Apps.** Only allowed apps stay open; anything else is closed, with a corner message and an "Ask a grown-up"
  button. Microsoft Store, Steam and Epic Games apps are found and opened the way their own launchers expect. A
  parent can install apps from the console's catalog and browse the PC's folders to pick a program.
- **Websites.** Every browser goes through the app's filter, with the same web rules as the kid's phone (only the
  kid's sites, a filtered web, or an open web), a "This site is blocked" page, SafeSearch on Google and Bing, and
  YouTube Restricted Mode.
- **Time's up, bedtime and a grown-up's lock** cover the screen. From there the kid can ask for more time, do a chore
  for more time, or type a code. At bedtime the PC shows a good-night screen until morning (it stays on).
- **Lock-downs** (each one a switch): Task Manager, Windows Settings and Control Panel, the Microsoft Store, Command
  Prompt and PowerShell.
- **Grown-ups** leave the launcher with the family's screen PIN (the Grown-up button): the Windows desktop for 30
  minutes, add time, lock now, change the colours, update now. Without internet, an emergency code from the parent
  console works instead of the PIN.
- **Chores and family chat** are on the launcher: "Earn more time" and "Family chat".
- **Remote desktop.** From the parent console a parent can view, or take control of, the kid's screen (see below).
- **It updates itself** when nobody is using the PC.

## Remote desktop (for parents)

From the parent console you can watch what is on a kid's PC, and switch to taking control (mouse and keyboard) when
you need to help. It works while the kid is signed in and the PC is online.

- **Start it from the console:** open the PC and choose to view or control it. The PC picks the session up within a
  couple of seconds and starts sharing its screen. You can switch between **view** and **control** at any time; in
  view mode nothing you do touches the PC.
- **The kid always sees it.** Whenever a session is live, the kid's PC shows a small tray icon (the Warden shield) the
  whole time, and a message pops up when you connect ("A parent connected to this PC"). **This cannot be turned off** —
  there is no setting, and it shows in both view and control mode. It is there so screen-sharing is never secret.
- **Ending it.** Close the viewer in the console, or the kid signs out, and the session ends and the indicator goes
  away. A session also ends on its own after a set time.

Behind the scenes the PC runs a small bundled helper (`ScreenWardenRemoteHelper.exe`) that streams the screen to the
server; the console is the other end. Nothing is recorded. How it works for developers is in
[REMOTE.md](REMOTE.md). Like the rest of the app, the helper is not code-signed yet, so Windows SmartScreen and
Microsoft Defender may flag a screen-sharing tool on a brand-new install until the build is signed; it is installed
alongside the service from the same installer, so once you have trusted the installer there is nothing extra to allow.

What the app asks of the server is in [SERVER-CONTRACT.md](SERVER-CONTRACT.md). How it came to be is in
[PORTING-NOTES.md](PORTING-NOTES.md).

## Setting up a PC (for parents)

You need an administrator account on the PC and your Family Screen Warden account.

1. **Download the installer** on the kid's PC: in the parent console choose to add a Windows PC, or go to
   `familyscreenwarden.com/setup`. The file is `FamilyScreenWarden-Setup.exe`.
2. **Run it as an administrator.** Windows will warn you first, see the note below. The installer puts the app in
   `C:\Program Files\Family Screen Warden` and then opens the setup.
3. **Pair the PC with the code from the console.** If you downloaded the installer from the console's setup link, the
   address and the code are already filled in. Otherwise type the code (it works for 30 minutes). The server address
   is `https://app.familyscreenwarden.com` unless you run your own server.
4. **Give each kid their own Windows account.** The setup lists the PC's accounts; pick which kid each one belongs
   to, and leave yours as "Grown-up". It can create a new account for a kid, and it can turn a kid's administrator
   account into a Standard one (a kid who is an administrator can switch the app off). Keep your own administrator
   password to yourself.
5. **Choose the launcher, the safety switches, sign-in and bedtime.** Leave "Only watch for the first day" on.
6. **Restart the PC** and let the kid sign in.

**Watch-only for the first day.** In watch-only mode nothing is closed or locked and the launcher stays off: the app
only notes what it would have closed. That gives you a day to see what your kid really uses and allow the right
things in the console, before anything gets in their way. When the list looks right, turn the rules on for that PC
in the console, or run "Family Screen Warden setup" from the Start menu again with the switch off.

**Windows will warn about the installer.** The installer is not code-signed yet. Windows SmartScreen therefore
shows "Windows protected your PC" (choose More info, then Run anyway), and your browser may ask whether to keep the
file. That is expected for now. Only run an installer you downloaded from your own parent console or from
`familyscreenwarden.com`.

Good to know:

- "Family Screen Warden setup" in the Start menu opens the setup again (to add a kid, change accounts or sign-in).
  It asks for an administrator.
- The app needs the Microsoft Edge WebView2 Runtime. Windows 11 has it, and so does nearly every Windows 10 PC; if
  it is missing, the app says so and names where to get it.
- The log is `C:\ProgramData\FamilyScreenWarden\log.txt` (administrators only). In watch-only mode it lists what
  would have been closed.
- `ScreenWarden.exe status` (in the install folder, as an administrator) shows what the app knows.

## Updating

Nothing to do. When a new version is published, each PC downloads it from the server, checks it, and installs it 5
to 10 minutes later, but only while no kid is using the PC, so a game is never cut off. To update right away: on the
launcher, Grown-up, your PIN, "Check for updates". Running a newer `FamilyScreenWarden-Setup.exe` by hand works too;
settings and the kids' time are kept.

## Uninstalling

Windows Settings › Apps › Installed apps › Family Screen Warden › Uninstall (it asks for an administrator). That
removes the service, the launcher, the lock-downs, the browser settings, automatic sign-in into a kid's account, and
the app's files and settings. The kids' Windows accounts stay. Remove the PC in the parent console too.

## What is in here

| Folder | What |
| --- | --- |
| `src/Core` | The rules engine, the shapes the server sends, and `WardenApi.cs` (all server traffic). No Windows calls. |
| `src/Service` | `ScreenWarden.exe`: the Windows service (time, closing programs, the website filter, lock-downs, updates, app installs) and the setup commands. |
| `src/Ui` | `ScreenWardenUi.exe`: runs in the kid's session. The launcher and its bar (WebView2), the setup wizard page (`wizard/`), the lock screen, corner messages and the timer. |
| `installer` | The Inno Setup script. |
| `assets`, `tools` | The icon and the installer's pictures, and the script that draws them from the shield logo (`python3 tools/make-icons.py`, needs Pillow). |
| `tests` | Unit tests (`Core.Tests`) and tests that need Windows (`Service.Tests`). |

The service is named `ScreenWarden`. Settings are in `C:\ProgramData\FamilyScreenWarden`.

## Building

On Windows, with the .NET 8 SDK:

```
cd windows
dotnet build FamilyScreenWarden.sln -c Release
dotnet test tests/Core.Tests/FamilyScreenWarden.Core.Tests.csproj -c Release
dotnet test tests/Service.Tests/FamilyScreenWarden.Service.Tests.csproj -c Release
```

The installer (needs Inno Setup 6, `iscc` on the path):

```
dotnet publish src/Service/FamilyScreenWarden.Service.csproj -c Release -r win-x64 --self-contained true -o out
dotnet publish src/Ui/FamilyScreenWarden.Ui.csproj -c Release -r win-x64 --self-contained true -o out
iscc /DAppVersion=1.0.0 /DSourceDir=..\out installer\FamilyScreenWarden.iss
```

That makes `dist\FamilyScreenWarden-Setup.exe`. The launcher page is taken from `../launcher` at build time (there is
no copy of it in this folder), so build from a checkout of the whole repo.

The remote-desktop helper (`ScreenWardenRemoteHelper.exe`) is not in this folder and is not built by the commands
above. CI builds it from a pinned upstream agent and drops it into `out\` so the installer bundles it (see
[REMOTE.md](REMOTE.md) and the workflow for the source and pinned commit). A local installer built with the commands
above will simply not include it.

GitHub Actions does all of this on every push that touches `windows/` or `launcher/`
(`.github/workflows/windows.yml`); the installer is an artifact of the run. The version is `VERSION` plus the run
number, for example `1.0.12`. To release a version to families, run the workflow by hand with "Publish" ticked; it
needs the repository variable `WARDEN_SERVER_URL` and the secret `PUBLISH_TOKEN`.

To look at the pages without Windows, open `../launcher/index.html` and `src/Ui/wizard/index.html` in a browser: both
run on sample data when no app is behind them.
