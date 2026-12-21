# FreeVelo

Source-available indoor cycling training app for small groups of friends – free for noncommercial use.

- Structured ERG workouts, workout editor, FTP tests, adaptive (rule-based) training plans
- Ride together with friends – **Keep Together** (group speed = average W/kg) or free mode
- Stylized 3D world, procedural routes and GPX import (real surface & vegetation from OpenStreetMap)
- Smart trainers via BLE FTMS (Tacx Neo 2, Wahoo Kickr), power meters, heart rate monitors, Zwift Click/Play
- Strava auto upload, FIT export
- Android first, Windows build in progress ([docs/WINDOWS.md](docs/WINDOWS.md)), later iOS / macOS · German & English

**Status:** phase 1 (solo training) and phase 2 (server & riding together, Strava) complete, phase 3 next – see [docs/PHASE1.md](docs/PHASE1.md), [docs/PHASE2.md](docs/PHASE2.md), [docs/PHASE3.md](docs/PHASE3.md). Concept: [docs/CONCEPT.md](docs/CONCEPT.md), testing: [docs/TESTING.md](docs/TESTING.md), Unity setup: [docs/UNITY_SETUP.md](docs/UNITY_SETUP.md), server: [docs/SERVER.md](docs/SERVER.md) (hosting: [Render](docs/RENDER.md), [Oracle](docs/ORACLE.md)).

## Repository layout
| Path | Content |
|---|---|
| `src/FreeVelo.Core` | C# training core: physics, workouts, workout engine, zones, metrics, FTP tests |
| `src/FreeVelo.Devices` | C# protocol library: FTMS (ERG/SIM), Cycling Power, Heart Rate, BLE byte logs (.NET Standard 2.1, shared with Unity) |
| `src/FreeVelo.Shared` | C# network messages shared by app and server (.NET Standard 2.1) |
| `src/FreeVelo.Server` | ASP.NET Core server: riders (no email/password) and group rides with 4-letter codes (later realtime, Strava OAuth) – one Docker container with SQLite |
| `tests/` | xUnit tests |
| `android/ble` | Kotlin Bluetooth LE library (scan, connect, GATT queue, byte log) – later the Unity plugin |
| `android/testapp` | Native Android test app for trainers and sensors |
| `windows/ble` | Native Bluetooth LE plugin for the Windows app (C++/WinRT, `FreeVeloBle.dll`) |
| `docs/` | Concept and testing guide |

## Tech
Unity 6 (C#) client · pure C# core libraries · Kotlin BLE plugin for Android · ASP.NET Core server

## License
FreeVelo is **source-available** under the [PolyForm Noncommercial License 1.0.0](LICENSE.md).
You may use, modify and share it – including building your own free app from it – for **noncommercial purposes**.
Commercial use (e.g. paid apps, subscriptions, ads, use by companies for profit) requires written permission from the author.

Required Notice: Copyright 2026 Stritzinger S (https://github.com/StritzingerS)

Third-party assets and data (3D assets, OpenStreetMap, Copernicus DEM, …) keep their own licenses and attributions.
Contributions: see [CONTRIBUTING.md](CONTRIBUTING.md).
