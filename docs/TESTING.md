# Testing FreeVelo

## Automated tests

| Part | Command | Runs in CI |
|---|---|---|
| C# libraries (`src/`, `tests/`) | `dotnet test FreeVelo.slnx` | ✅ |
| Android BLE library + test app (Kotlin unit tests) | `cd android && ./gradlew :ble:testDebugUnitTest :testapp:testDebugUnitTest` | ✅ |

The protocol parsers exist twice (C# for the Unity app, minimal Kotlin for the test app);
both are tested with the **same byte vectors**.

### Virtual gears on the Tacx Neo

The trainer's answers prove nothing (it says "ok" to gears that it does not do), so the tests look at what reaches the
pedals:

- `VirtualNeo` is a stand-in for the Neo 2: it takes the app's commands and turns pedal torque into speed and power.
  `NeoReplayTests` keep it honest: fed with what went into the real one in three recorded rides, it has to report the
  same speed and power.
- `NeoRideTests` ride on it with a rider who pedals unevenly and whose cadence follows from effort and resistance. Each of
  the 24 gears has to feel like the same gear on the road, the all-out minute has to keep its power, cadence misreads
  must hardly be felt, and with the legs of a ride with a Garmin Edge and real cogs
  (`garmin-edge-real-gears-2026-12-22.csv`) the virtual gears have to take the same power.
- In Unity, `"gearCheck": true` in `RenderShots/request.json` rides the app itself on a simulated Neo (see
  [UI_LAYOUT.md](UI_LAYOUT.md)).

**None of this replaces a ride.** After one, look for the lines `Chain gear …` and `Gear check …` at the top of the shared
Bluetooth log: `Gear check ok: 2.49→2.49 (30 s), …` means that the trainer did the gears listed; `✗` marks the ones that it
did not do. A gear is listed once it was on for about 10 seconds with at least 50 rpm and 30 W, so the light ones need a
climb. To check all of them: some ERG first (half a minute shows the gear of the bike), then the light gears on the
Stelvio and the hard ones on the flat, 15 seconds each.

### Bluetooth while the radio is busy

`LinkCheckTest` covers the decisions: which connections count as useless and how long to wait before the next one. What the
radio of a phone does with headphones only shows on the phone (built with a plugin from after 24 December 2026):

1. Connect the headphones to the FreeVelo phone and to a second phone; in FreeVelo the trainer, the heart rate strap and
   the Click.
2. Start a ride and play a video on the second phone for about five minutes.
3. Values may stop for a while. Heart rate and shifting have to come back without a restart, at the latest about a
   minute after the video was stopped.
4. In the shared Bluetooth log, `No services found, reconnecting` or `Connected, but no heart rate, reconnecting` show that
   the app had to help.

Whether FreeVelo still sends sound: phone on USB, `adb shell dumpsys media.audio_flinger` while the app is open.

### Radio dropouts of the trainer

- `TrainerDropoutTests` ride the real dropout of 25 December 2026 again (`tacx-neo2-dropout-2026-12-25.csv`): the block has
  to last its 60 seconds, and the recording has to show what the trainer counted. They also cut gaps into three other
  recorded rides, wherever they fit, and compare the result with what was really ridden.
- In Unity, `"dropoutCheck": true` in `RenderShots/request.json` rides the app through one (see
  [UI_LAYOUT.md](UI_LAYOUT.md)).
- On the bike: start a workout, switch Bluetooth off on the phone for half a minute and pedal on. The workout has to go on.

## Getting the test app (APK) on your phone

Every push builds the Android test app in GitHub Actions and publishes it as the pre-release
**"ble-test-latest"**. The download link always points to the newest build:

**<https://github.com/StritzingerS/FreeVelo/releases/download/ble-test-latest/FreeVelo-BleTest.apk>**

1. Open the link on your phone (bookmark it) – no GitHub login needed.
2. Open the downloaded `FreeVelo-BleTest.apk` → **Install**. The first time, Android asks you to allow
   installing apps from your browser.
3. Later builds install as updates (same signing key). The build number is shown on the
   [release page](https://github.com/StritzingerS/FreeVelo/releases/tag/ble-test-latest).

> The APK is public – anyone can download it. It is a debug build for testing only.
> Each CI run also keeps the APK as an artifact for 30 days.

## Using the BLE test app

1. Start the app and allow **Nearby devices** (Bluetooth) permission.
2. **Scan** → only fitness devices are listed (headphones etc. are hidden). Tap your trainer (shown with `[FTMS]`), heart rate strap (`[HR]`) or power meter (`[Power]`).
   Wait until the state shows `READY`. Several devices can be connected at the same time.
3. Live values appear at the top (power, cadence, speed, heart rate).
4. **ERG test:** choose a target with the ±buttons → **Set ERG power**. The trainer should hold the wattage
   regardless of cadence. The log shows `← SetTargetPower: Success`.
5. **SIM test:** choose a grade → **Set grade (SIM)**. Resistance should change like on a climb.
6. Tap a connected device again to disconnect.

### What to report

Please check and report:

- [ ] Trainer is found and reaches `READY`
- [ ] Power / cadence / speed values look plausible
- [ ] Heart rate strap works
- [ ] ERG: trainer holds the target (try 100 W, 200 W, cadence 70 vs. 95 rpm)
- [ ] SIM: grade changes resistance (try 0 %, 5 %, 10 %, −3 %)
- [ ] Reconnect after switching the trainer off and on (or walking away with the phone)
- [ ] Log lines starting with `⚠` or `✗`

Then tap **Share byte log** (send it directly, e.g. by email or messenger) or **Save to Downloads**
(the file appears in `Downloads/FreeVelo/` in your file manager) and send the CSV file
(e.g. attach it to a GitHub issue).
Byte logs from real devices become regression tests (`FreeVelo.Devices.Logging.BleLogEntry`).
