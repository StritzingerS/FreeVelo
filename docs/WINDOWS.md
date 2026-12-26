# FreeVelo for Windows (and a note on macOS)

Status: **first ride on 26 December 2026** (Tacx Neo 2, HRM-Pro, Zwift Click). It worked, but the trainer's link broke
every 95 s, see [Bluetooth](#bluetooth). The Unity app is the same as on Android; only the platform parts differ.

## What is Windows-specific

| Part | Android | Windows |
|---|---|---|
| Bluetooth LE | Kotlin library `android/ble` (`freevelo-ble.aar`) | Native plugin `windows/ble` (`FreeVeloBle.dll`, C++/WinRT) via `WindowsBleBackend.cs` |
| Byte log (`logs/ble-*.csv`) | written by the Kotlin library | written by `WindowsBleBackend.cs`, same format |
| Import workouts / backup | system file picker | Windows "open" dialog (several files at once) |
| Share / save FIT and logs | share sheet, Downloads | Explorer with the file selected, `Downloads\FreeVelo`, "save as" dialog |
| Share invite code | share sheet | copied to the clipboard |
| During a ride | foreground service, screen on | neither screen nor PC go to sleep |
| In the background | Kotlin background ticks | not needed: the app keeps running (Run In Background) |

### The window

FreeVelo runs in a normal window, so it fits beside a video (drag it to the screen's edge, or Windows key + ← / →). It
starts at about half the screen's width, keeps running when another program has the focus, and remembers its size.
Sizes follow the scaling set in Windows, not the window: a small window shows less, not smaller text, and only a very
small one shrinks. Settings → App → Text size makes everything larger, for a monitor far from the bike. Details:
[UI_LAYOUT.md](UI_LAYOUT.md), "On a PC".

### Keys while riding

| Key | Does |
|---|---|
| Space | pause, ride on |
| ↑ / ↓ | harder / easier gear; in workout blocks with a target power, more / less intensity (like a Zwift Click) |
| ← / → | the way on at a junction, while its card is shown |
| Esc | "End this ride?"; then Enter ends it, Esc keeps riding |
| Alt+Enter | full screen on / off (always) |

Only when the FreeVelo window is the active one, and never together with Ctrl, Alt or the Windows key (Windows key + ←
moves the window). The list is also in Settings → App. Code: `HudRide.ReadRideKeys`.

### Bluetooth

The Windows plugin does what the Kotlin library does: scan without a filter (active scan, so the name in the
scan response is seen), connect, discover services, subscribe in the same order (FTMS control point first), read
feature / power range / battery, queue writes per device (write with response where the characteristic allows it),
and reconnect after a lost link (`GattSession.MaintainConnection`, otherwise 2 s … 30 s).

Unlike Android (`CONNECTION_PRIORITY_HIGH`), Windows is **not** asked for a short connection interval. In the first ride it
was (`ThroughputOptimized`), and the Neo hung up 33 times in 53 minutes, every 95 s, each time for 2 to 3 s; the heart rate
strap, for which nothing was asked, never did. 95 s = 5 + 3 × 30 s is how long a device with Nordic's usual settings asks
for its own interval before it gives up. So most likely the Neo was refused its interval for as long as Windows was held
to the short one. To be confirmed in the next ride: no `RECONNECTING` for the trainer in the byte log. On Windows 11 the
log now also has what was agreed on (`Link: connection interval … ms, latency …, timeout … ms`).

A Zwift Click falls asleep about 65 s after the last press and disconnects; the next press wakes it. Until then the log
shows failed writes (the handshake, tried again and again). They are harmless.

Needs **Windows 10 version 2004 or newer** (64-bit) and a Bluetooth 4.0+ adapter. Devices do **not** need to be
paired in Windows settings; FreeVelo connects to them directly. If a device was paired with Windows earlier and
does not connect, remove it in Windows settings → Bluetooth & devices.

## Builds (GitHub Actions, workflow `Windows`)

1. **`FreeVeloBle.dll`** is built on every push (Windows runner, MSVC + CMake), loaded once as a smoke test and
   published as the pre-release **`ble-windows-latest`**. The Unity editor downloads it before a Windows build
   (menu **FreeVelo → Update Windows plugin**). Local build, if you want: Visual Studio 2022 with *Desktop
   development with C++*, then
   `cmake -S windows/ble -B windows/ble/build -A x64` and `cmake --build windows/ble/build --config Release`.
2. **The Windows app** is built with Unity (game-ci, Mono backend, on Linux) right after it. Unity needs a
   license for that, see below. Each run keeps `FreeVelo-Windows.zip` as an artifact for 30 days; builds of `main`
   and manual runs (*Actions → Windows → Run workflow*) are also published as the pre-release **`windows-latest`**:
   <https://github.com/StritzingerS/FreeVelo/releases/download/windows-latest/FreeVelo-Windows.zip>

### Unity license for GitHub Actions (once)

Unity Personal is free, but a CI build still has to activate it. Add three **repository secrets**
(GitHub → repository → *Settings → Secrets and variables → Actions → New repository secret*):

| Secret | Value |
|---|---|
| `UNITY_EMAIL` | the e-mail of your Unity account |
| `UNITY_PASSWORD` | its password (if the activation fails: game-ci cannot answer a two-factor login prompt) |
| `UNITY_LICENSE` | the whole content of your license file `Unity_lic.ulf` |

Older Unity Hubs write this file when they activate a Personal license:
Windows `C:\ProgramData\Unity\Unity_lic.ulf`, macOS `/Library/Application Support/Unity/Unity_lic.ulf`.
Open it in a text editor and paste everything into the secret. Then start *Actions → Windows → Run workflow*.

**Newer Unity Hubs (Unity 6)** only keep `%LOCALAPPDATA%\Unity\licenses\UnityEntitlementLicense.xml`, a
different format that game-ci does most likely not accept (not tried yet). Until that is sorted out, build the
Windows app on your PC (next section): it needs no secrets.

### Building on your own PC

Unity Hub → Installs → your Unity 6 → *Add modules* → **Windows Build Support (Mono)** (already there on a
Windows PC), then menu **FreeVelo → Build Windows app** and choose a folder. A build on your PC includes your
local bicycle model; CI builds have the placeholder bike.

## Installing on a PC

1. Download `FreeVelo-Windows.zip`, right-click → *Extract all*, start `FreeVelo.exe`.
2. Windows SmartScreen says "Windows protected your PC" (the app is not signed): *More info* → *Run anyway*.
   Only once per version.
3. **Devices → Scan**, connect trainer, heart rate strap, Click. Alt+Enter switches between a window and full screen.

Settings, rides and logs are in `%USERPROFILE%\AppData\LocalLow\FreeVelo\FreeVelo`.

## What to test first

- Scan shows the trainer and the heart rate strap with their names; connect → `READY`
- ERG workout: the trainer follows the targets; free ride: resistance follows the road (and virtual shifting)
- Zwift Click buttons
- Trainer switched off and on again during a ride → reconnects
- Group ride against an Android phone; Strava upload; import a .zwo file; save a FIT file
- Share the BLE log (Devices page) if something does not work

## macOS

Possible without Apple's paid developer program (99 $/year) – for a small group of friends that is fine:

- Unity can build a macOS app (Mono) on the same Linux CI as the Windows app; it is ad-hoc signed, which Apple
  Silicon Macs require and which needs no Apple account.
- Without **notarization**, macOS (Gatekeeper) blocks the first start. Each friend allows it once:
  open the app, *Done*, then *System Settings → Privacy & Security → "FreeVelo" was blocked → Open Anyway*
  (macOS 15 and newer; on older versions right-click → *Open*). Alternative in Terminal:
  `xattr -dr com.apple.quarantine /Applications/FreeVelo.app`.
- Bluetooth works for such apps: macOS asks once for Bluetooth access (the app's Info.plist needs
  `NSBluetoothAlwaysUsageDescription`).
- Missing for a Mac version: a Bluetooth plugin for macOS (CoreBluetooth, Objective-C/Swift, built on a free
  macOS runner of GitHub Actions), like `windows/ble` for Windows. Note that CoreBluetooth does not show MAC
  addresses: devices get a UUID per Mac instead, so remembered devices are per computer anyway.
- The App Store, or a start without any warning, would need the developer program.
