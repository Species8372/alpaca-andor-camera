# ASCOM Alpaca server for Andor Zyla cameras (SDK3)

A 64-bit Windows server that implements the ASCOM **ICameraV4** interface
over Alpaca. The camera is driven through the Andor SDK3 `atcore.dll`
library. It was tested on an Andor Zyla 4.2 USB3 with SDK `3.15.30092.0`.

This is an Alpaca driver. It does not install a traditional ASCOM COM
driver.

---

## Screenshots

SharpCap live view:

![SharpCap live view of the Zyla Alpaca camera](docs/images/SharpCap.png)

Camera setup page, driver files, and the read-only details check:

![Camera setup page](docs/images/AlpacaDeviceSetup1.png)

![Camera details summary](docs/images/AlpacaDeviceSetup2.png)

![Queried camera features, first part](docs/images/AlpacaDeviceSetup3.png)

![Queried camera features, second part](docs/images/AlpacaDeviceSetup4.png)

![Queried camera features, third part](docs/images/AlpacaDeviceSetup5.png)

---

## Implemented ICameraV4 capabilities as of this driver version

| Capability | Supported |
|----------------------|-----------|
| BayerOffsetX | ✘ |
| BayerOffsetY | ✘ |
| BinX | ✔ |
| BinY | ✔ |
| CameraState | ✔ |
| CameraXSize | ✔ |
| CameraYSize | ✔ |
| CanAbortExposure | ✔ |
| CanAsymmetricBin | ✔ |
| CanFastReadout | ✘ |
| CanGetCoolerPower | ✘ |
| CanPulseGuide | ✘ |
| CanSetCCDTemperature | ✘ |
| CanStopExposure | ✘ |
| CCDTemperature | ✔ |
| CoolerOn | ✔ |
| CoolerPower | ✘ |
| ElectronsPerADU | ✘ |
| ExposureMax | ✔ |
| ExposureMin | ✔ |
| ExposureResolution | ✔ |
| FastReadout | ✘ |
| FullWellCapacity | ✘ |
| Gain | ✔ |
| GainMax | ✘ |
| GainMin | ✘ |
| Gains | ✔ |
| HasShutter | ✔ |
| HeatSinkTemperature | ✘ |
| ImageArray | ✔ |
| ImageReady | ✔ |
| IsPulseGuiding | ✘ |
| LastExposureDuration | ✔ |
| LastExposureStartTime | ✔ |
| MaxADU | ✔ |
| MaxBinX | ✔ |
| MaxBinY | ✔ |
| NumX | ✔ |
| NumY | ✔ |
| Offset | ✘ |
| OffsetMax | ✘ |
| OffsetMin | ✘ |
| Offsets | ✘ |
| PercentCompleted | ✘ |
| PixelSizeX | ✔ |
| PixelSizeY | ✔ |
| ReadoutMode | ✔ |
| ReadoutModes | ✔ |
| SensorName | ✔ |
| SensorType | ✔ |
| SetCCDTemperature | ✘ |
| StartX | ✔ |
| StartY | ✔ |
| SubExposureDuration | ✘ |
| AbortExposure | ✔ |
| PulseGuide | ✘ |
| StartExposure | ✔ |
| StopExposure | ✘ |

`HasShutter` returns false. `SensorType` returns 0 (monochrome).
`Gain` uses the `Gains` index list. Binning 1 through 8 is advertised,
including asymmetric pairs. `CoolerOn` maps to SDK3 `SensorCooling`.
The camera reports sensor temperature, but this driver does not offer a
writable CCD set-point.

Tested on the Andor Zyla 4.2 USB3.

---

## Architecture

| Path | Purpose |
|------|---------|
| `start-alpaca.ps1` | Build if needed and start the Alpaca server |
| `src/Zyla.Alpaca.Server` | Alpaca HTTP server, discovery, setup pages |
| `src/Zyla.Core` | Camera controller and backend interface |
| `src/Zyla.AndorSdk3` | SDK3 P/Invoke, capture, ROI, decoding |
| `tools/Zyla.Inspect` | Read-only SDK3 feature dump |
| `tools/Zyla.Capture` | Single-frame capture and benchmark |
| `tests` | Unit tests; hardware tests are opt-in |
| `docs/technical-evidence.md` | Confirmed hardware and protocol results |

The server talks Alpaca. Camera settings and image transfer stay in the
SDK3 backend.

---

## Requirements

- Windows x64
- .NET 10 SDK
- 64-bit Andor SDK3 runtime: `atcore.dll` and its dependent DLLs
- A Zyla camera visible to SDK3

Andor files are not part of this repository. This driver already contains
its own C# bindings for `atcore.dll`, so the C headers are not needed to
build or run it. Point the server at a directory that contains the 64-bit
`atcore.dll`.

Install the runtime and USB drivers from Andor Driver Pack 3. Driver Pack 3
supplies `atcore.dll` for a Zyla that already appears in Device Manager.
The separate SDK3 package is the developer kit and is the source of the
headers and `.lib` files.

Download from Andor / Oxford Instruments:

- [Andor Driver Pack 3, 3.15.30092.0 (sCMOS)](https://www.oxinst.com/downloads/view/andor-driver-pack-3.15.30092.0-(scmos))
- [Andor SDK3, 3.15.30092.0](https://www.oxinst.com/downloads/view/andor-sdk3-3.15.30092.0)
- [Andor SDK 3 Manual](https://www.oxinst.com/downloads/view/andor-sdk-3-manual)
- [Zyla sCMOS Hardware Guide](https://www.oxinst.com/downloads/view/zyla-scmos-hardware-guide)
- [Andor downloads](https://andor.oxinst.com/downloads/)

On this machine, Driver Pack 3 installed the 64-bit runtime to
`C:\Program Files\Andor Driver Pack 3`. The `win32` copies in that install
are 32-bit and cannot be used.

---

## Configuration

The server reads optional command-line values:

| Argument | Default | Purpose |
|----------|---------|---------|
| `--sdk` | saved setup path, then `Program Files\Andor Driver Pack 3`, then `Program Files\Andor SDK3` | SDK3 runtime directory |
| `--serial` | none | Expected camera serial |
| `--port` | `32323` | Alpaca HTTP port |
| `--discovery-port` | `32227` | Alpaca discovery UDP port |
| `--no-discovery` | discovery enabled | Disable UDP discovery |

If no serial is set, the server uses the camera SDK3 finds. The camera setup page can also save the serial it reads from that camera.
Saved setup values live in `%LocalAppData%\ZylaAlpaca\settings.json`.
Command-line values override that file for the current process.

The HTTP server currently listens on `http://127.0.0.1` only.

Camera properties such as sensor size, pixel size, exposure limits,
gain names and readout modes are queried from the camera at connection
time.

---

## Quick start

```powershell
.\start-alpaca.ps1
```

The script builds the Release server if needed, uses the saved SDK
directory or the default Andor install directory, and starts the server.
If PowerShell blocks the script:

```powershell
powershell -ExecutionPolicy Bypass -File .\start-alpaca.ps1
```

The same server can also be started directly:

```powershell
dotnet build ZylaAlpaca.sln -c Release
dotnet run --project src/Zyla.Alpaca.Server -c Release
```

Then open:

- Server setup: `http://127.0.0.1:32323/setup`
- Camera setup: `http://127.0.0.1:32323/setup/v1/camera/0/setup`

The camera setup page checks that `atcore.dll` is present. **Read camera
details** opens the camera, reads the SDK3 feature list, and closes it
again without changing settings. Disconnect SharpCap or any other client
before running that check.

In an Alpaca client, choose the discovered camera
`Andor Zyla 4.2 (#0)`.

---

## Tests

Default tests do not open the camera:

```powershell
dotnet test ZylaAlpaca.sln -c Release
```

Read-only hardware tests:

```powershell
dotnet test ZylaAlpaca.sln -c Release --environment "ZYLA_TEST_SDK=C:\path\to\sdk3" --environment "ZYLA_TEST_SERIAL=YOURSERIAL"
```

Read-only feature dump:

```powershell
dotnet tools/Zyla.Inspect/bin/Release/net10.0/Zyla.Inspect.dll C:\path\to\sdk3 YOURSERIAL
```

---

## Clients

SharpCap 4.1 connected to this server and captured from the Zyla 4.2.
NINA has not been tested yet.

---

## ASCOM conformance

Last tested with **Conform Universal 4.6.0.56430** on 2026-12-30 against
the live Zyla 4.2:

| Device | Errors | Issues | Status |
|--------|:------:|:------:|:------:|
| Andor Zyla 4.2 (Camera #0) | 0 | 0 | PASS |

Conform reported no errors, warnings or issues, and all timed members
returned within their target response times.

---

## License

Apache License 2.0. See `LICENSE`.
