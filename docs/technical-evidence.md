# Zyla driver evidence

## Workspace and baseline (30 December 2026)

- Windows 10 x64; `dotnet --info` reports active SDK **10.0.405** and x64
  runtime **10.0.16**. `ZylaAlpaca.sln` targets `net10.0` with
  `PlatformTarget=x64`. SDK 7.0.120 is still installed for the older probes.
- The SDK directory on this machine is `A:\Development\AndorZyla` (workspace
  root). `dumpbin /headers` reports `8664` (x64) for atcore, atdevregcam,
  atusb_libusb, atusb_libusb10, atblkbx, atutility, atspooler, atcl_bitflow,
  atdevapogee, atdevchamcam and tbbmalloc. `dumpbin /exports atcore.dll`
  confirms the read-only entry points. No SDK binaries belong in source control.
- `ZylaSdkProbe` queried features. `ZylaSdkProbe2/zyla-report-2.txt` records
  ten separate dark frames, the camera serial, model `ZYLA4.2PUSB321D`,
  firmware `15.8.12.0`, SDK `3.15.30092.0`. It distinguishes the listed but
  unimplemented Global shutter from Rolling and RollingShutterGlobalClear.
- `ZylaSdkProbe3/zyla-report-3.txt` records 250 frames, ten pinned buffers,
  50.780 FPS at 2048 × 2048 Mono12Packed, 3072 bytes/row and 6,291,456
  bytes/frame. This is **304.7 MiB/s** (the report labels it MB/s). No
  timeouts or size/pointer mismatches; `Fixed` restored. Host intervals alone
  do not establish zero camera-side drops. These are probe results, not
  guarantees or measurements of the new library.
- The handover describes only the first probe. All three remain independent
  references, as does `mmCoreAndDevices-main`; none is the driver solution.

## Reproduce the read-only check

From the workspace root, with the x64 SDK3 files in that directory and no
other application using the camera, run in PowerShell:

```powershell
dotnet build ZylaAlpaca.sln -c Release
dotnet test ZylaAlpaca.sln -c Release --no-build
dotnet tools/Zyla.Inspect/bin/Release/net10.0/Zyla.Inspect.dll . YOURSERIAL
```

The inspector takes a trusted SDK directory, the expected serial of camera
index 0 and an optional **new** report filename. It loads the local SDK
without copying DLLs or editing PATH. The default report is timestamped in
the current directory. A missing field means not queried; a failed SDK read
is `null` with operation, feature, index and numeric code in `Errors`. Exit
codes: 0 success, 1 fatal error, 2 usage, 3 report with SDK query errors.

The default tests skip hardware. Opt in to the read-only reconnect test with:

```powershell
dotnet test ZylaAlpaca.sln -c Release --no-build --environment "ZYLA_TEST_SDK=$PWD" --environment "ZYLA_TEST_SERIAL=YOURSERIAL"
```

**Read-only milestone on the test camera:** all 13 initial tests passed with hardware enabled,
including rejecting a mismatched expected serial, closing and reopening the
camera in the same process. The [live report](zyla-features-2026-12-30.json)
contains 94 named feature queries with zero SDK errors. `Fixed` was selected,
`Continuous` available, and the camera idle. The inspector does not invoke
setters or acquisition commands. This is a diagnostic tool, not an HTTP server.

## Read-only ABI

The authoritative declarations are in the root `atcore.h`. The corresponding
C# declarations live in `src/Zyla.AndorSdk3/NativeMethods.cs`. Each uses the
exact C export name and Windows `AT_EXP_CONV` (`WINAPI` → `StdCall`; Windows
x64 has a unified calling convention). All returns are signed 32-bit status
codes, not Boolean results.

- `AT_InitialiseLibrary` / `AT_FinaliseLibrary`: no arguments. `AT_Open`
  takes an `int` device index and `out int` for `AT_H*`; `AT_Close` takes
  `int`. `AT_HANDLE_SYSTEM` is 1. The SDK3 v3.15 manual §§2.3.1–2.3.2
  documents zero-based indices and the separate `AT_OpenDevice` descriptor
  for Zyla (`regcam`). That export used by the probes is **absent from the
  supplied header**. The new library uses `AT_Open` and verifies identity.
- `AT_IsImplemented`, `AT_IsReadable`, `AT_IsWritable`, `AT_IsReadOnly`,
  `AT_GetBool` and both `AT_IsEnumIndex*` functions return `AT_BOOL*` via
  `out int` (`AT_FALSE=0`, `AT_TRUE=1`). Failed reads are not false values.
- `AT_GetInt[Min/Max]` uses `out long` for `AT_64*` (signed `long long`);
  `AT_GetFloat[Min/Max]` uses `out double`. Counts, indices and text buffer
  lengths are `int`, passed by `out` for native `int*`.
- `const AT_WC*` is a UTF-16 input string on Windows. `AT_GetString` and
  `AT_GetEnumStringByIndex` write to a Unicode `StringBuilder` with capacity
  in characters including space for NUL. See §§3.1.24–25, 3.1.28–32.
  Enum labels alone do not establish availability; query both index flags.

## Acquisition ABI and ownership

Checked against `atcore.h` (AT_SetEnumString through AT_Flush), with the
same Windows calling convention, `int` status, `AT_H` and UTF-16 rules above:

- `AT_Command(int, string)` takes a command feature name. `AT_SetEnumString(int,
  string, string)` takes two `const AT_WC*` inputs. Only the benchmark sets
  `CycleMode`, checks the selected label and restores the original on exit.
- `AT_QueueBuffer(int, nint, int)` takes an `AT_U8*` (native address, no
  marshaller copy) and a signed 32-bit byte count.
- `AT_WaitBuffer(int, out nint, out int, uint)` receives `AT_U8**` and `int*`
  results. The unsigned timeout is milliseconds. Waits use at most 100 ms per
  call, with cancellation checks and a per-frame monotonic deadline of five
  seconds plus exposure and one configured frame period.
- `AT_Flush(int)` takes just the camera handle. Stop is attempted before
  flush after a start attempt. Error 5 from stop is accepted only when a
  separate `CameraAcquiring` read confirms the camera already stopped.

The SDK3 manual §§2.3.9 and 3.1.33–35 requires 8-byte aligned caller-owned
buffers sized from live `ImageSizeBytes`. Do not release or reuse a queued
buffer until returned by a successful wait or released by a successful flush.
`CaptureQueue` validates each address and size before reading or requeuing.
The process roots the pinned arrays until cleanup succeeds or the session
closes successfully. Only the final frame leaves the pool; it is never
requeued. The tool writes and decodes it **after** SDK shutdown.

## Reproduce capture and the full-frame baseline

From the workspace root after the Release build, with exclusive access to
an idle, internally triggered camera:

```powershell
dotnet test ZylaAlpaca.sln -c Release --no-build --environment "ZYLA_TEST_SDK=$PWD" --environment "ZYLA_TEST_SERIAL=YOURSERIAL" --environment "ZYLA_PROBE2_OUTPUT=$PWD\ZylaSdkProbe2\bin\Debug\net7.0\probe2-output"
dotnet tools/Zyla.Capture/bin/Release/net10.0/Zyla.Capture.dll . YOURSERIAL
dotnet tools/Zyla.Capture/bin/Release/net10.0/Zyla.Capture.dll . YOURSERIAL --benchmark
```

Single capture requires `Fixed` and `FrameCount=1`; it sets no features.
The benchmark temporarily switches `Fixed` to `Continuous` if necessary.
Ctrl+C requests cancellation. Each successful run produces `frame.bin`
(exact SDK bytes) and `frame.json` under a timestamped `artifacts` folder.
Benchmark files describe the last frame and the run; earlier images are
recycled in memory. Neither command is an Alpaca endpoint.

**30 December 2026, driver library, test camera:** Release built with warnings
as errors. All 32 tests passed with both optional checks enabled. Managed
`Mono12Packed` decoding matched all 4,194,304 pixels of Probe2's saved
`AT_ConvertBuffer` result. Padded rows, Mono16, metadata parsing, invalid
buffer returns, timeouts, cancellation and restoration failures were tested
with synthetic inputs. Mono16 and embedded metadata remain untested live.

- [First dark frame](../artifacts/capture-20261230-091712-012Z/frame.json):
  2048 × 2048 Mono12Packed, stride 3072, 6,291,456 bytes, 9.8304 ms
  exposure. Counts 95–109, mean 100.017.
- [Continuous run](../artifacts/benchmark-20261230-091815-814Z/frame.json):
  250 validated returns, ten buffers, **50.782 FPS / 304.693 MiB/s** over
  249 host intervals (min/mean/max 18.580/19.692/20.658 ms). First frame
  278.14 ms from start command, excluded from steady-state FPS. No wait
  slice timed out; no host interval exceeded 1.5 configured periods.
  136 managed bytes allocated on the capture thread between start returning
  and final frame construction, excluding pool and timing arrays. Process
  CPU 250 ms over 5308 ms wall time for the entire benchmark call. This
  measures SDK delivery, not sustained decoding, recording or HTTP transfer.
- `Fixed` read back after stop/flush. A [second single capture](../artifacts/capture-20261230-091825-484Z/frame.json)
  after reopening succeeded. Exposure, gain, ROI, cooling and metadata
  were not set. `MetadataEnable=false` overrides the timestamp sub-option;
  device ticks and camera-side drop count are unknown, not zero.

## Camera state and ROI (30 December 2026)

`AndorSdk3Session.OpenCamera` opens an exclusive `Zyla.Core.CameraController`
for `Fixed`, `FrameCount=1`, `Internal`. Dispose the controller to close it.
`SetRegion` changes the active ROI, `Capture` uses the current ROI and
`CaptureTemporary` restores the original before returning. Configuration
and capture reject overlapping requests. Cancel and await an active capture
before disposing. Failed writes trigger rollback. A failed recovery or
configuration mismatch on restoration puts the controller in `Faulted`;
close it and recheck the camera configuration before restarting.

- Root `atcore.h` and SDK3 §3.1.12: `AT_SetInt(int, string, long)` returns
  signed 32-bit status, uses `WINAPI`, passes the handle as `int`, the name
  as UTF-16 `const AT_WC*`, and the signed 64-bit `AT_64` **by value**.
  Writes are private to the adapter and limited to the four AOI coordinates.
- SDK3 §4.5: dimensions count output pixels, offsets count sensor pixels.
  The core uses zero-based offsets; the adapter adds one for SDK3 (the
  full-frame origin reads back as 1,1). Apply width before left and height
  before top. Read live limits immediately before writes and verify each
  result, the final rectangle, and the new layout before capture.
- ROI changes require full manual AOI control, vertical centering off and
  fast AOI off. Reported minima 4 × 8 are not step sizes. Even width is
  required by the packed decoder. Other alignment restrictions are left to
  SDK validation; requests are never silently rounded.

**Opt-in physical check** (not part of `dotnet test`): start at full frame
with the conditions above. The Zyla hardware guide, table 7, lists a
vertically centered 512 × 512 ROI for the 4.2 USB3 model.

```powershell
dotnet tools/Zyla.Capture/bin/Release/net10.0/Zyla.Capture.dll . YOURSERIAL --roi-check
```

The [live ROI report](../artifacts/roi-20261230-092442-071Z/roi.json)
records three captures in one session. Both full frames were 2048 × 2048,
stride 3072, 6,291,456 bytes. Between them the requested 512 × 512 region
at (768,768) read back exactly: stride 768, 393,216 bytes, 262,144 decoded
samples, dark counts 96–105. All three were decoded after shutdown. The
tool stores `crop.bin` beside `roi.json`. Exposure remained 9.8304 ms and
configured rate 50.7635 FPS. This was not a continuous ROI speed test.

The six-project Release build passed with warnings as errors. All 52 tests
passed with the reference image and physical reconnect enabled (18 core,
34 SDK3). Invalid geometry, partial writes, silent rounding, recovery and
cancellation paths were exercised using a simulated device.

## Alpaca camera server (30 December 2026)

The official `ASCOM.Alpaca.Templates` package `0.5.0-alpha03` generated a
safety-monitor Blazor host targeting `net8.0`. Its generated `NuGet.config`
points at the myget ASCOM feed, and restore failed with HTTP 500. Official
`ASCOM.Common.Components` 4.1.0 restored from nuget.org, but this server
implements the published Alpaca REST, discovery and ImageBytes contract
directly so the SDK backend stays separate from HTTP.

`Zyla.Alpaca.Server` binds `http://127.0.0.1:32323` and answers discovery
on UDP 32227 with `alpacadiscovery1`. Camera paths are
`/api/v1/camera/0/...`. `InterfaceVersion` is 4. `ImageArrayVariant`
returns Alpaca error 1024. Unsupported members, including gain, offset,
cooling control, pulse guide, `StopExposure`, `PercentCompleted` and
`LastExposureStartTime`, return 1024 rather than invented values.
`LastExposureDuration` is the camera `ExposureTime` read back after the
exposure, not a measured photon interval. `ExposureResolution` is 0.0
because the SDK step is not established. `MaxADU` is 4095 only while live
`BitDepth` is `12 Bit`. `SensorName` is the camera `SensorType` text
`CIS2020`. `ReadoutModes` advertises the live `SensorReadoutMode`
options. Disconnect restores the region, exposure, gain, readout mode,
binning and cooler present at connect.

While ROI and the requested exposure stay unchanged, successive
`StartExposure` calls keep one SDK3 `Continuous` acquisition running.
Each waited buffer is copied before it is requeued. ROI or exposure
changes, abort, disconnect, and five seconds without a new exposure stop
the stream, flush, and restore `Fixed`. ImageBytes requests no longer
build the JSON `ImageArray` as well. JSON `ImageArray` includes `Type` 2
and `Rank` 2. ImageBytes advertises `ImageElementType` 2 (`Int32`) and
transmits `UInt16`.

Root `atcore.h` declares
`AT_SetFloat(AT_H, const AT_WC*, double)`. The binding uses `WINAPI`,
UTF-16 names and a `double` passed by value. Writes stay private to the
adapter, check live min/max, and read the value back.

```powershell
dotnet src/Zyla.Alpaca.Server/bin/Release/net10.0/Zyla.Alpaca.Server.dll --sdk A:\Development\AndorZyla --serial YOURSERIAL --port 32323
```

The [live Alpaca report](../artifacts/alpaca-20261230-093243-153Z/alpaca.json)
records one local session against the test camera. Discovery returned
`{"AlpacaPort":32323}`. A full-frame `StartExposure` of 0.0098304 s
produced ImageBytes metadata version 1, error 0, UInt16 transmission,
rank 2, 2048 × 2048. Dark counts were 94–109, mean 100.018. A later
64 × 64 exposure at StartX/StartY 992 requested 0.02 s and the camera
reported 0.0199968 s. Crop counts were 97–103. JSON `ImageArray[0][0]`
and the first ImageBytes sample were both 99, and the next serialized
sample was 100, matching Y-fastest order. After disconnect, the
[read-only check](../artifacts/alpaca-20261230-093243-153Z/after-disconnect.json)
found AOI 2048 × 2048 at 1,1, exposure 0.0098304 s, `Fixed`,
`FrameCount` 1 and `Internal`. That first live session was one `Fixed`
frame per exposure.

Later on 30 December 2026, SharpCap 4.1.14340 opened
`Andor Zyla 4.2 (#0) on 127.0.0.1 (Zyla Alpaca)`. Before the ImageBytes
and JSON type fix, SharpCap saved zero frames even though direct HTTP
reads returned real pixels. SharpCap copies camera pixels only from
`int[,]`, `int[,,]` or `int[]`. After the fix, the official ASCOM Alpaca
client 4.1.0 returned `System.Int32[,]` for BestAvailable, JSON and
ImageBytes. A SharpCap 20 ms full-frame capture
`C:\Users\Markus\Desktop\SharpCap Captures\2026-12-30\Capture\11_02_14.ser`
contained 6 frames of 2048 × 2048 16-bit data. Frame 0 counts were
4080–9440, mean 6709.675, zeros 0. Those saved values are the camera
counts left-shifted by 4 because SharpCap maps `MaxADU` 4095 onto 16-bit
MONO16. SharpCap reported about 1.4–1.8 fps in that one-frame-per-exposure
session. NINA was not installed and was not tested.

The [continuous ImageBytes report](../artifacts/alpaca-stream-20261230.json)
then kept acquisition running across exposures on the same camera. Twenty
full-frame 0.02 s exposures, each downloaded as ImageBytes, had host
intervals of 43.40 / 109.39 / 234.85 ms min/mean/max, **9.142 fps**. The
first frame was ready after 841.98 ms. First and last frames had no zero
pixels; first-frame counts were 234–533, mean 379.481. A following
64 × 64 series at StartX/StartY 992 had mean host interval 28.91 ms
(**34.591 fps**). One crop interval was 1.63 ms, shorter than the
requested exposure, so these host times are not camera timestamps and do
not establish a drop count. `CCDTemperature` stayed readable at 26.54
during the stream. The official client again returned `System.Int32[,]`
with non-zero 64 × 64 pixels. After disconnect, the
[read-only check](../artifacts/inspect-after-stream-client-20261230.json)
found AOI 2048 × 2048 at 1,1, exposure 0.0009984 s, `Fixed`,
`FrameCount` 1 and idle. That exposure is the value present at connect,
left over from an earlier SharpCap session, not the original 0.0098304 s
baseline. SharpCap was not re-run after continuous acquisition was added.
This is still well below the SDK-only continuous rate of about 50.8 fps.

The eight-project Release build passed. This run passed 63 tests with the
reference image and physical reconnect enabled (20 core, 41 SDK3,
2 Alpaca protocol). The protocol tests use a simulated camera.

## FrameRate stickiness and the later SharpCap timeout

SharpCap preview at 396 × 394 started with `Duration=1`, then requested
6.81e-05 s. The
[preview trace](../artifacts/sharpcap-trace-20261230.txt) shows kept
captures of about 780–1000 ms. Request handling and ImageBytes download
were only a few milliseconds. A direct HTTP loop at the same ROI and
short exposure, without the initial 1 s exposure, reached about 81 fps.

A live SDK write then measured the camera rule. At exposure
6.72e-05 s, `FrameRate` was 100.644. Setting exposure to 1 s changed
`FrameRate` to 0.990. Shortening exposure back to 6.72e-05 s left
`FrameRate` at 0.990. Continuous waits after that change were about
1010 ms. After the driver began writing the live `FrameRate` maximum
after exposure and ROI changes, the same 1 s then 68 µs sequence restored
`FrameRate` 100.644 at full frame and 255.938 at 396 × 394. Disconnect
now restores the connect-time `FrameRate` as well as region and exposure.
The [post-fix inspect](../artifacts/inspect-after-framerate-fix-20261230.json)
found AOI 2048 × 2048, exposure 6.72e-05 s and `FrameRate` 100.644.

That FrameRate fix made SharpCap preview fast, then the stream stopped.
SharpCap reported `No SDK3 frame within 00:00:05.0039744`. The same stall
reproduced without SharpCap. A direct `CaptureStreaming` loop at
396 × 394 and 68 µs ran 5059 frames in 20.121 s when each frame was taken
immediately. The same loop with a 15 ms pause after each frame failed
after 424–433 frames, with `CameraAcquiring` still true and every buffer
still rotating and requeued. Increasing the SDK buffer count from 10 to
50 did not prevent the stall.

The driver now runs a background pump that copies each returned buffer
and requeues it immediately, so a slower client cannot leave the SDK
output queue sitting full. After that change, the 15 ms paused SDK loop
ran 1123 frames in 20.130 s. A 20 s HTTP ImageBytes loop completed
634 frames. SharpCap preview then ran past the earlier stall point:
2150 captures in 32.502 s, host rate 66.12 fps, at StartX/StartY
404/338. Kept capture waits in that session stayed at or below 0.376 ms.
These are host times, not camera timestamps, and they do not establish a
drop count. NINA was not tested.

The Release build after the pump change passed 61 tests with 2 hardware
opt-in tests skipped.

## Full-frame timeout from FrameRate above the interface limit

SharpCap preview at 2048 × 2048 started at 11:42:21 and reported
`No SDK3 frame within 00:00:05.0112703` at 11:42:34. The
[preview trace](../artifacts/sharpcap-trace-after-pump-20261230.txt)
shows 50 completed full-frame captures, then a `StartExposure` at
10:42:28.728Z that stayed in `CameraState=2` until that timeout. The same
error reproduced without SharpCap: an HTTP ImageBytes loop stopped after
63 frames in 11.81 s, and a direct `CaptureStreaming` loop stopped after
339 frames in 11.105 s. The timeout text matches
`5 + ExposureTime + 1/FrameRate` at the live full-frame values.

At exposure 0.0007008 s the camera reported `FrameRate` maximum
94.611 and `MaxInterfaceTransferRate` 52.085. The same transfer-rate
feature rose with smaller images: 134.636 at 1280 × 1024, 348.151 at
396 × 394, and 1929.529 at 64 × 64. On those smaller images the live
`FrameRate` maximum stayed below the transfer-rate value. areaDetector's
Andor3 notes describe `MaxInterfaceTransferRate` as the maximum sustained
interface rate in frames/s, and say a sustained rate above it can fill
camera RAM and hang acquisition. That matches this camera: a full-frame
loop held at `FrameRate` 50 completed 987 frames in 20.02 s, while the
same loop at the live `FrameRate` maximum stalled.

The driver now raises `FrameRate` only to the lower of the live
`FrameRate` maximum and `MaxInterfaceTransferRate`. After that change,
full-frame `CaptureStreaming` set `FrameRate` to 52.085 and completed
1027 frames in 20.004 s, host rate 51.34 fps. A 396 × 394 loop set
`FrameRate` to 220.226 and completed 4354 frames in 20.000 s, host rate
217.695 fps. A 25 s HTTP ImageBytes loop at 2048 × 2048 completed
301 frames with no timeout. A 1 s exposure followed by 15 s of short
full-frame exposures completed 176 frames. These are host times, not
camera timestamps, and they do not establish a drop count. SharpCap was
not reconnected after this fix. The
[measurement record](../artifacts/alpaca-fullframe-timeout-20261230.json)
and [post-test inspect](../artifacts/inspect-after-fullframe-fix-20261230.json)
keep the camera at full frame, `Fixed`, and idle.

The Release build after this change passed 61 tests with 2 hardware
opt-in tests skipped.

## Cooler change during live view

SharpCap live view at 11:54:21 reported `Camera is Configuring` on
`ImageReady` about 3 s after preview restarted. The same error then
stayed latched on later `CCDTemperature` and `CoolerOn` reads until the
camera was reconnected. Exposure changes did not take this path: the
next `StartExposure` applies a new duration on the capture thread after
the previous frame. A cooler write can arrive while that next exposure
is starting, and the controller then rejects the capture because its
state is already `Configuring`.

Cooler, gain and readout-mode writes now wait for the current exposure,
stop the live stream, apply the setting, and only then allow the next
`StartExposure`. An HTTP preview loop at 396 × 394 completed 88 frames,
accepted `CoolerOn=true`, continued to 169 frames, accepted
`CoolerOn=false`, and continued to 300 frames with no driver error.
`CoolerOn` read back true and then false. `CCDTemperature` during that
run was 26.54 °C. That reading does not show a temperature drop. The
[post-test inspect](../artifacts/inspect-after-cooler-live-20261230.json)
is the restore check after the loop. SharpCap was not reconnected after
this change.

## Mono12 encoding

After the 12:00 SharpCap session the camera was left at `PixelEncoding`
`Mono12`, full frame 2048 × 2048, `AOIStride` 4096 and `ImageSizeBytes`
8,388,608. Connect then failed with `Unsupported SDK3 encoding: Mono12`,
because layout validation accepted only `Mono12Packed` and `Mono16`.

SDK3 manual §4.3.2 stores `Mono12` as 16-bit little-endian pixels with
zero-padded upper bits. The decoder now reads that layout. A live
2048 × 2048 capture returned stride 4096 and 8,388,608 bytes. The decoded
pixels ranged from 94 to 105 with mean 100.10. The same raw frame
converted by `AT_ConvertBuffer` from `Mono12` to `Mono16` matched all
4,194,304 pixels, and no pixel had bits above 11 set. An HTTP connect
then captured one frame with `MaxADU` 4095. The
[capture record](../artifacts/capture-20261230-110425-856Z/frame.json)
and [post-test inspect](../artifacts/inspect-after-mono12-20261230.json)
keep the camera at `Mono12`, `Fixed`, and idle. The cause of the switch
away from `Mono12Packed` is not established by the SharpCap log.

The Release build after this change passed 62 tests with 2 hardware
opt-in tests skipped.

## Binning

Live `AOIBinning` options are `1x1`, `2x2`, `3x3`, `4x4` and `8x8`.
`CanAsymmetricBin` is false. SDK3 §4.5: `AOIWidth` and `AOIHeight` are
super-pixels, and `AOILeft` and `AOITop` are sensor pixels. ASCOM
`StartX`/`StartY` and `NumX`/`NumY` are binned pixels, so the driver
writes `AOILeft = StartX * BinX + 1`.

A live `CameraController` run captured and decoded full-frame images at
each available bin. Readback sizes were 2048 × 2048, 1024 × 1024,
682 × 682, 512 × 512 and 256 × 256. 2048 / 3 truncates to 682; the
driver uses the live size. A 2 × 2 crop at sensor offset 128,160 and
size 64 × 48 also decoded. Dark means rose with binning, from 100.10 at
1 × 1 to 106.47 at 8 × 8. That measurement does not show whether the
camera sums or averages. The
[SDK record](../artifacts/binning-live-20261230.json) has the pixel
statistics. After that run the camera was back at 1 × 1 and
2048 × 2048. The controller then reported `FrameRate` 39.319. A later
inspect of the same idle camera read `FrameRate` 100.644 and
`MaxInterfaceTransferRate` 39.319. The later value matches the
pre-test `FrameRate`. The reason the immediate readback differed is not
established.

The rebuilt Alpaca server then accepted every `AOIBinning` value over HTTP.
`BinX=5` returned error 1025. `BinX=2` set `BinY` to 2. A 1024 × 1024
exposure and a 64 × 48 crop at binned origin 64,80 both returned those
image sizes, and the crop delivered 121 frames in 3 seconds. The same
server captured one frame at each bin size above. A full-frame `Mono12`
loop then received 91 frames in 8.9 seconds with no driver error.
Disconnect restored bin 1 × 1, origin 1,1 and 2048 × 2048. The
[HTTP record](../artifacts/binning-http-20261230.json) and
[post-test inspect](../artifacts/inspect-after-binning-sizes-20261230.json)
keep the camera at `Mono12`, `Fixed`, and idle.

SharpCap then listed binning 1 through 8 and rejected 5 and 6 with
`Binning 5 is not in the live AOIBinning list`. The camera accepted
`AOIHBin` and `AOIVBin` writes for every integer from 1 through 512.
`AOIBinning` updated only for 1, 2, 3, 4 and 8; after a write of 5 it
still read `1x1`. Full-frame sizes followed the live maxima, including
409 × 409 at 5 × 5 and 341 × 341 at 6 × 6. Decoded 5 × 5, 6 × 6 and
7 × 7 frames stayed below 150 counts. The driver now sets `AOIHBin` and
`AOIVBin` and advertises every integer from 1 through 8. `BinX=9` returns
error 1025. HTTP captures returned 409 × 409, 341 × 341 and 292 × 292.
The [integer-bin record](../artifacts/binning-integer-live-20261230.json)
and [post-test inspect](../artifacts/inspect-after-integer-bin-http-20261230.json)
keep the camera at 1 × 1, `Mono12`, `Fixed`, and idle.

Bins above 8 are not advertised. Live `BitDepth` stayed `12 Bit`,
`PixelEncoding` stayed `Mono12`, and `BytesPerPixel` stayed 2 at bins
9, 16, 96 and 512. A dark frame at bin 96 already contained a count of
4114, and bin 512 reached 65535. `MaxADU` for those bins is not
established. The
[feature record](../artifacts/binning-high-features-20261230.json)
keeps the camera at 1 × 1 after those reads. The hardware guide lists
hardware binning as 2 × 2, 3 × 3, 4 × 4 and 8 × 8; the live integer
writes above that list are camera readbacks, not brochure values.

SharpCap 4.1 then reconnected and previewed bins 5, 6 and 8. The log
records `changing Binning from 4 to 5`, `from 5 to 6` and `from 6 to 8`,
followed by live frames. A later full-frame bin-5 preview started at
409 × 409. The client record is
`C:\Users\Markus\AppData\Local\SharpCap\logs\Log_2026-12-30T11_20_31-20720.log`.
Disconnect restore after that session was not separately inspected,
because SharpCap was still connected.

## 16-bit gain

Live `SimplePreAmpGainControl` option 2 is
`16-bit (low noise & high well capacity)`. Setting it changed
`PixelEncoding` from `Mono12` to `Mono16` and `BitDepth` from `12 Bit`
to `16 Bit`. Full-frame stride stayed 4096 and `ImageSizeBytes` stayed
8,388,608. The
[encoding record](../artifacts/gain16-encoding-20261230.json) has those
readbacks.

An Alpaca gain write of 2 changed `MaxADU` from 4095 to 65535. A
2048 × 2048 capture decoded with counts 80–140 and mean 104.81. A
128 × 96 crop at 64,80 decoded, and that crop delivered 99 frames in
3 seconds. Restoring gain 0 returned `MaxADU` 4095 and a full frame
with mean 100.27. The
[HTTP record](../artifacts/gain16-http-20261230.json) and
[post-test inspect](../artifacts/inspect-after-gain16-20261230.json)
keep the camera at `12-bit (high well capacity)`, `Mono12`, `12 Bit`,
1 × 1, `Fixed`, and idle. A separate SDK capture in the 16-bit mode
decoded 2048 × 2048 with mean 104.85. The
[SDK record](../artifacts/gain16-live-20261230.json) has those counts.
SharpCap was not reconnected after this change.

## Low-noise gain, readout modes and abort

Gain index 1, `12-bit (low noise)`, kept `MaxADU` 4095 and returned a
2048 × 2048 frame with counts 73–145 and mean 107.70. Each of the six
live `SensorReadoutMode` values read back after the write and returned a
2048 × 2048 frame with mean about 100.30. `AbortExposure` during a 2 s
exposure returned in 0.35 s, left `CameraState` idle and `ImageReady`
false, and the next short exposure completed. Those times are host
times. Disconnect restored `12-bit (high well capacity)`,
`Centre Out Simultaneous`, 2048 × 2048, `Mono12`, `Fixed`, and idle.
The [HTTP record](../artifacts/modes-abort-http-20261230.json) and
[post-test inspect](../artifacts/inspect-after-modes-abort-20261230.json)
are the restore check. SharpCap was not reconnected after this change.

## ROI alignment, timestamps and asymmetric binning

On the current `Mono12` camera, `SetRegion` accepted odd origins and odd
sizes: (1,1) 5 × 9, (3,2) 7 × 11, (100,50) 64 × 48, and the far corner
(2043,2039) 5 × 9. Each read back exactly and decoded. The same four
regions returned those image sizes over HTTP. The
[SDK record](../artifacts/roi-alignment-live-20261230.json),
[HTTP record](../artifacts/roi-http-20261230.json) and
[post-test inspect](../artifacts/inspect-after-roi-http-20261230.json)
keep the camera at full frame, 1 × 1, `Fixed`, and idle. Even width is
still required only for `Mono12Packed`.

With `MetadataEnable` on, 20 continuous full-frame timestamps increased
on every frame. The interval was constant at 397440 ticks. At the live
40 MHz timestamp clock that is 9.936 ms, matching the configured
`FrameRate` near 100.64 fps. The SDK manual says the timestamp marks
exposure start. This run does not map those ticks to UTC.
`MetadataEnable` was restored to false. The
[timestamp record](../artifacts/timestamp-live-20261230.json) has the
tick values.

`AOIHBin=2` with `AOIVBin=1` produced 1024 × 2048. `1×2` produced
2048 × 1024. `4×2` produced 512 × 1024. Each frame decoded, with dark
means 100.67, 100.66 and 102.66. While the axes differed, `AOIBinning`
was not readable. Both axes were restored to 1. The
[asymmetric record](../artifacts/asymmetric-bin-live-20261230.json)
has the captures. The Alpaca driver now reports
`CanAsymmetricBin=true`. `BinX=2` with `BinY=1` returned a 1024 × 2048
frame, and a 32 × 24 crop at binned origin 10,20 returned that size.
Disconnect restored 1 × 1 and 2048 × 2048. The
[HTTP record](../artifacts/asymmetric-http-20261230.json) and
[post-test inspect](../artifacts/inspect-after-asymmetric-http-20261230.json)
are the restore check. SharpCap was not reconnected after this change.

NINA and ASCOM Conform were not found on this PC.

## UTC mapping and Mono32

The SDK manual says to read the PC clock, then `TimestampClock`, and use
that pair to convert a frame timestamp to calendar time. Five full-frame
captures used that method. The mapped start was 31.7–34.1 ms before the
host receive time. A later sync stayed in the same band after 0 s, 1 s
and 3 s. The first probe’s PC/clock pair spanned about 1.05 ms. This
does not measure drift over a long session. The
[UTC record](../artifacts/utc-mono32-live-20261230.json) and
[drift record](../artifacts/utc-drift-mono32-20261230.json) have the
samples. Alpaca `LastExposureStartTime` was still unimplemented at that
point because the capture path did not yet enable metadata.

`PixelEncoding=Mono32` was accepted. Full-frame stride became 8192 and
`ImageSizeBytes` 16777216. `BitDepth` stayed `12 Bit`. Live
`BytesPerPixel` stayed 1.5, so layout comes from stride. A dark frame
decoded as 32-bit little-endian counts 94–106 and matched
`AT_ConvertBuffer` on all 4,194,304 pixels. Alpaca then returned a
2048 × 2048 frame with mean 100.51 while the camera was left in
`Mono32`. The driver does not select `Mono32` itself, and it rejects a
`Mono32` pixel above 65535 because the image path stores `UInt16`.
At bin 512, dark `Mono12` and `Mono16` frames were 65535 in every pixel,
while `Mono32` reported 4095. The
[bin record](../artifacts/mono32-bins-20261230.json),
[encoding comparison](../artifacts/bin512-encodings-20261230.json),
[HTTP record](../artifacts/mono32-http-20261230.json) and
[post-test inspect](../artifacts/inspect-after-mono32-http-20261230.json)
keep the camera at `Mono12`, 1 × 1, full frame, `Fixed`, and idle.
SharpCap was not reconnected after this change.

## Conform Universal

The first Conform Universal 4.6.0 run recorded 1301 issues and 0 errors.
`LastExposureDuration` still returned a value from an earlier server
session, and a live-stream stop 5 seconds after the last exposure raced
a bin write and left later calls reporting `Camera is Configuring.`
The [first log](file:///C:/Users/Markus/Documents/ASCOM/Logs%202026-12-30/ASCOM.ConformU.1257.079720.txt)
has that run.

After clearing the last duration on connect and disconnect, and stopping
the idle stream only while the camera is idle, Conform reported no
errors, warnings or issues. `LastExposureDuration` then returned
`No exposure has completed.` before the first exposure. One
`DeviceState` call took 0.361 s, outside Conform’s 0.1 s fast target.
The camera disconnected at 1 × 1, full frame, `Mono12`, cooler off, and
idle. The [passing log](../artifacts/conformu-20261230-fix.txt) and
[post-test inspect](../artifacts/inspect-after-conform-fix-20261230.json)
are the record. SharpCap was not reconnected after this change.

## Exposure start time

On connect the driver now enables `MetadataEnable` and writes the
current `PixelEncoding` again. On the test camera, `PixelEncoding` could read
`Mono12` while the first metadata frame and
`AT_GetPixelEncodingFromMetadata` reported `Mono16`. After the encoding
was written, metadata reported `Mono12`. Stride stayed 4096 and the
dark 16-bit counts stayed near 100 in both cases. The
[encoding record](../artifacts/encoding-apply-live-20261230.json) has
those frames.

A continuous `OpenCamera` capture then returned a 2048 × 2048 frame
with a hardware timestamp and mapped start
`2026-12-30T12:18:25.7384081+00:00`, mean 100.57. Over HTTP,
`LastExposureStartTime` returned `No exposure has completed.` before
the first exposure. A 0.01 s exposure returned
`2026-12-30T12:19:04.112`. That time was 308 ms after the host
`StartExposure` call and 96 ms before `ImageReady`. A later reconnect
returned the same pre-exposure error. Disconnect restored
`MetadataEnable=false`, `Mono12`, 2048 × 2048, `Fixed`, and idle. The
[HTTP record](../artifacts/starttime-http-20261230.json) and
[post-test inspect](../artifacts/inspect-after-starttime-http-20261230.json)
are the record.

Conform Universal then reported no errors, warnings or issues.
`LastExposureStartTime` agreed with the PC UTC clock to within about
0.2 s on the checked exposures. All timed members were within
Conform’s target response times. The camera disconnected at 1 × 1,
full frame, `Mono12`, cooler off, and idle. The
[Conform log](../artifacts/conformu-20261230-starttime.txt) and
[post-test inspect](../artifacts/inspect-after-starttime-conform-20261230.json)
are the record. Long session clock drift is still unmeasured.

SharpCap 4.1 then reconnected to the same Alpaca server. Preview ran at
256 × 256, 2048 × 2048, and the asymmetric sizes 1024 × 341 for `2x6`
and 512 × 256 for `4x8`. Each of those preview stops reported 0 dropped
frames. A 2048 × 2048 snapshot succeeded. The saved 16-bit PNG counts
were 1520–1712 with mean 1618.11. SharpCap could not reload the saved
profile value `Binning=4`, because the driver now lists binning as
pairs such as `4x4`. Disconnect left the camera at 1 × 1, full frame,
`Mono12`, cooler off, metadata off, and idle. The
[SharpCap log](file:///C:/Users/Markus/AppData/Local/SharpCap/logs/Log_2026-12-30T11_20_31-20720.log),
[snapshot settings](file:///C:/Users/Markus/Desktop/SharpCap%20Captures/2026-12-30/Capture/13_27_22/Capture_00001.CameraSettings.txt)
and [post-test inspect](../artifacts/inspect-after-sharpcap-starttime-20261230.json)
are the record. NINA is still untested.

## Setup pages

`/setup` and `/setup/v1/camera/0/setup` are the Alpaca setup pages. The
camera page reports whether the configured SDK directory exists and
whether it contains `atcore.dll`. **Read camera details** opens
The test camera with the same read-only query list as `Zyla.Inspect`, then
closes the camera. It does not invoke setters or acquisition commands.
The check is refused while an Alpaca client has the camera connected.

On this machine the live read opened the camera, matched serial
the configured serial, and queried 94 features with 0 SDK query errors. The page
showed model `ZYLA4.2PUSB321D`, firmware `15.8.12.0`, SDK
`3.15.30092.0`, sensor `CIS2020`, 2048 × 2048, `Mono12`, cooler off,
and idle. A later inspect found the camera still at 1 × 1, full frame,
`Mono12`, cooler off, metadata off, and idle. The
[setup-page HTML](../artifacts/setup-details-live-20261230.html) and
[post-test inspect](../artifacts/inspect-after-setup-details-20261230.json)
are the record. NINA is still untested.

If no serial is configured, the driver opens camera index 0 and accepts
the serial SDK3 reports. On this machine that path connected and
returned `CameraXSize` 2048. After a details read, **Use the serial read
from the camera** saved the live serial. The camera then disconnected at
1 × 1, full frame, `Mono12`, cooler off, metadata off, and idle.

## Boundaries for later milestones

`MaxADU` for bins above 8, SharpCap asymmetric binning, and NINA still
require verification. Offset stays unimplemented.
`CanSetCCDTemperature` stays false. `StopExposure` stays unimplemented
because preserving a partial Zyla exposure has not been established.
`PercentCompleted` stays unimplemented.
