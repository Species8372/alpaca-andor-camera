using Zyla.Core;

namespace Zyla.Alpaca.Server;

/// <summary>Alpaca camera adapter. SDK access stays behind CameraController.</summary>
public sealed class AlpacaCamera : IDisposable
{
    private readonly ICameraFactory factory;
    private readonly Lock gate = new();
    private CameraController? camera;
    private CameraLimits? limits;
    private CameraControls? controls;
    private CameraConfiguration? original;
    private CameraControls? originalControls;
    private int connections;
    private volatile bool connecting;
    private volatile bool readingDetails;
    private volatile int cameraState;
    private volatile bool imageReady;
    private ushort[]? pixels;
    private int imageWidth, imageHeight;
    private ICameraFrame? frame;
    private byte[]? imageBytes;
    private double? lastDuration;
    private string? lastStart;
    private int startX, startY, numX, numY;
    private bool subframeDirty;
    private double? lastTemperature;
    private double? appliedDuration;
    private CancellationTokenSource? exposure;
    private CancellationTokenSource? idleStop;
    private Task? capture;
    private string? lastError;
    private readonly object controlGate = new();

    public AlpacaCamera(ICameraFactory factory) => this.factory = factory;

    public bool Connected { get { lock (gate) return camera != null && connections > 0; } }
    public bool Connecting => connecting;
    public bool ReadingDetails => readingDetails;

    public bool TryBeginDetailsRead()
    {
        lock (gate)
        {
            if (readingDetails || connecting || connections > 0 || camera != null) return false;
            readingDetails = true;
            return true;
        }
    }

    public void EndDetailsRead()
    {
        lock (gate) readingDetails = false;
    }

    public void Connect()
    {
        lock (gate)
        {
            if (readingDetails)
                throw AlpacaException.InvalidOperation("Camera details are being read.");
            if (connections > 0 || connecting) { connections = Math.Max(connections, 1); return; }
            connecting = true;
        }
        _ = Task.Run(ConnectCore);
    }

    public void Disconnect()
    {
        lock (gate)
        {
            if (connections == 0 || connecting) return;
            connecting = true;
        }
        _ = Task.Run(DisconnectCore);
    }

    public void SetConnected(bool value)
    {
        if (value) ConnectAndWait();
        else DisconnectAndWait();
    }

    public object Get(string member) => member switch
    {
        "connected" => Connected,
        "connecting" => Connecting,
        "name" => "Andor Zyla 4.2",
        "description" => "Andor Zyla 4.2 USB3",
        "driverinfo" => "Andor Zyla SDK3 Alpaca camera",
        "driverversion" => "0.1.0",
        "interfaceversion" => 4,
        "supportedactions" => Array.Empty<string>(),
        "devicestate" => DeviceState(),
        _ => GetConnected(member)
    };

    public void Put(string member, IReadOnlyDictionary<string, string> values)
    {
        switch (member)
        {
            case "connected":
                SetConnected(ParseBool(values, "Connected"));
                return;
            case "binx":
                RequireConnected();
                SetBin(ParseInt(values, "BinX"), camera!.Configuration.Capabilities.BinY);
                return;
            case "biny":
                RequireConnected();
                SetBin(camera!.Configuration.Capabilities.BinX, ParseInt(values, "BinY"));
                return;
            case "startx":
                RequireConnected();
                startX = ParseInt(values, "StartX");
                subframeDirty = true;
                return;
            case "starty":
                RequireConnected();
                startY = ParseInt(values, "StartY");
                subframeDirty = true;
                return;
            case "numx":
                RequireConnected();
                numX = ParseInt(values, "NumX");
                subframeDirty = true;
                return;
            case "numy":
                RequireConnected();
                numY = ParseInt(values, "NumY");
                subframeDirty = true;
                return;
            case "readoutmode":
                RequireConnected();
                SetReadoutMode(ParseInt(values, "ReadoutMode"));
                return;
            case "gain":
                RequireConnected();
                SetGain(ParseInt(values, "Gain"));
                return;
            case "cooleron":
                RequireConnected();
                SetCooler(ParseBool(values, "CoolerOn"));
                return;
            default:
                throw AlpacaException.NotImplemented(member);
        }
    }

    public void Invoke(string member, IReadOnlyDictionary<string, string> values)
    {
        switch (member)
        {
            case "connect":
                Connect();
                return;
            case "disconnect":
                Disconnect();
                return;
            case "startexposure":
                StartExposure(ParseDouble(values, "Duration"), ParseBool(values, "Light"));
                return;
            case "abortexposure":
                AbortExposure();
                return;
            case "stopexposure":
                throw AlpacaException.NotImplemented("StopExposure");
            case "action":
                throw new AlpacaException(0x40C, "No custom actions are implemented.");
            default:
                throw AlpacaException.NotImplemented(member);
        }
    }

    public byte[] RequireImageBytes(uint clientTransaction, uint serverTransaction)
    {
        RequireConnected();
        if (!imageReady || pixels == null)
            throw AlpacaException.InvalidOperation("ImageArray is unavailable because ImageReady is false.");
        int required = ImageBytes.HeaderBytes + checked(imageWidth * imageHeight * 2);
        if (imageBytes == null || imageBytes.Length != required)
            imageBytes = ImageBytes.Allocate(imageWidth, imageHeight);
        ImageBytes.Success(imageBytes, clientTransaction, serverTransaction, pixels, imageWidth, imageHeight, frame);
        return imageBytes;
    }

    public void Dispose()
    {
        try { DisconnectAndWait(); }
        catch (Exception) { }
        camera?.Dispose();
    }

    private object GetConnected(string member)
    {
        if (member is "bayeroffsetx" or "bayeroffsety" or "cangetcoolerpower" or "canfastreadout" or
            "canpulseguide" or "cansetccdtemperature" or "canstopexposure" or "canabortexposure" or
            "canasymmetricbin" or "camerastate" or "cameraxsize" or "cameraysize" or "ccdtemperature" or
            "electronsperadu" or "exposuremax" or "exposuremin" or "exposureresolution" or "fullwellcapacity" or
            "gain" or "gainmax" or "gainmin" or "gains" or "hasshutter" or "heatsinktemperature" or
            "imagearray" or "imagearrayvariant" or "imageready" or "ispulseguiding" or "lastexposureduration" or
            "lastexposurestarttime" or "maxadu" or "maxbinx" or "maxbiny" or "numx" or "numy" or "offset" or
            "offsetmax" or "offsetmin" or "offsets" or "percentcompleted" or "pixelsizex" or "pixelsizey" or
            "pulseguide" or "readoutmode" or "readoutmodes" or "sensorname" or "sensortype" or "setccdtemperature" or
            "startx" or "starty" or "subexposureduration" or "fastreadout" or "cooleron" or "coolerpower" or
            "binx" or "biny")
            RequireConnected();

        var config = camera?.Configuration;
        var live = limits;
        return member switch
        {
            "binx" => camera!.Configuration.Capabilities.BinX,
            "biny" => camera!.Configuration.Capabilities.BinY,
            "camerastate" => cameraState,
            "cameraxsize" => config!.Capabilities.SensorWidth,
            "cameraysize" => config!.Capabilities.SensorHeight,
            "canabortexposure" => true,
            "canasymmetricbin" => true,
            "canfastreadout" => false,
            "cangetcoolerpower" => false,
            "canpulseguide" => false,
            "cansetccdtemperature" => false,
            "canstopexposure" => false,
            "ccdtemperature" => ReadTemperature(),
            "exposuremax" => live!.ExposureMax,
            "exposuremin" => live!.ExposureMin,
            "exposureresolution" => 0.0,
            "hasshutter" => false,
            "imagearray" => ToJson(RequirePixels(), imageWidth, imageHeight),
            "imageready" => imageReady,
            "lastexposureduration" => lastDuration ?? throw AlpacaException.InvalidOperation("No exposure has completed."),
            "lastexposurestarttime" => lastStart ?? throw AlpacaException.InvalidOperation("No exposure has completed."),
            "maxadu" => live!.MaxAdu,
            "maxbinx" => live!.MaxBin,
            "maxbiny" => live!.MaxBin,
            "numx" => !subframeDirty && imageReady && pixels != null ? imageWidth : numX,
            "numy" => !subframeDirty && imageReady && pixels != null ? imageHeight : numY,
            "pixelsizex" => live!.PixelSizeX,
            "pixelsizey" => live!.PixelSizeY,
            "cooleron" => controls!.CoolerOn,
            "gain" => controls!.GainIndex,
            "gains" => controls!.Gains,
            "readoutmode" => controls!.ReadoutModeIndex,
            "readoutmodes" => controls!.ReadoutModes,
            "sensorname" => NormalizeSensor(live!.SensorName),
            "sensortype" => 0,
            "startx" => startX,
            "starty" => startY,
            "bayeroffsetx" or "bayeroffsety" or "coolerpower" or "electronsperadu" or
            "fastreadout" or "fullwellcapacity" or "gainmax" or "gainmin" or
            "heatsinktemperature" or "imagearrayvariant" or "ispulseguiding" or
            "offset" or "offsetmax" or "offsetmin" or "offsets" or "percentcompleted" or "pulseguide" or
            "setccdtemperature" or "subexposureduration"
                => throw AlpacaException.NotImplemented(member),
            _ => throw AlpacaException.NotImplemented(member)
        };
    }

    private object DeviceState()
    {
        var stamp = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture);
        if (!Connected)
            return new object[] { new { Name = "TimeStamp", Value = stamp } };
        return new object[]
        {
            new { Name = "CameraState", Value = cameraState },
            new { Name = "CCDTemperature", Value = ReadTemperature() },
            new { Name = "ImageReady", Value = imageReady },
            new { Name = "TimeStamp", Value = stamp }
        };
    }

    private double ReadTemperature()
    {
        if (cameraState != 0 || camera?.IsStreaming == true)
        {
            if (lastTemperature is double cached) return cached;
            throw AlpacaException.InvalidOperation("Sensor temperature is unavailable until the camera has been idle.");
        }
        try
        {
            lastTemperature = camera!.ReadSensorTemperature();
            return lastTemperature.Value;
        }
        catch (Exception error) { throw AlpacaException.Driver(error.Message); }
    }

    private void SetGain(int index)
    {
        lock (controlGate)
        {
            PrepareControlChange();
            try
            {
                camera!.SetGain(index);
                RefreshAfterControlChange();
            }
            catch (ArgumentOutOfRangeException error) { throw AlpacaException.InvalidValue(error.Message); }
            catch (Exception error) { throw AlpacaException.Driver(error.Message); }
        }
    }

    private void SetReadoutMode(int index)
    {
        lock (controlGate)
        {
            PrepareControlChange();
            try
            {
                camera!.SetReadoutMode(index);
                RefreshAfterControlChange();
            }
            catch (ArgumentOutOfRangeException error) { throw AlpacaException.InvalidValue(error.Message); }
            catch (Exception error) { throw AlpacaException.Driver(error.Message); }
        }
    }

    private void SetCooler(bool on)
    {
        lock (controlGate)
        {
            PrepareControlChange();
            try
            {
                StopLiveStream();
                controls = camera!.SetCooler(on);
                appliedDuration = null;
                ClearImage();
            }
            catch (Exception error) { throw AlpacaException.Driver(error.Message); }
        }
    }

    private void PrepareControlChange()
    {
        RequireConnected();
        Task? running;
        lock (gate) running = capture;
        if (running != null && !running.Wait(TimeSpan.FromSeconds(15)))
            throw AlpacaException.InvalidOperation("The current exposure did not finish before the camera setting change.");
        if (cameraState == 5)
            throw AlpacaException.Driver(lastError ?? "The camera is in an error state.");
    }

    private void RefreshAfterControlChange()
    {
        limits = camera!.ReadLimits();
        controls = camera.ReadControls();
        var config = camera.Configuration;
        // A client may already have written the next subframe. Keep those
        // pending binned coordinates across a gain, readout, or binning change.
        if (!subframeDirty) StoreSubframe(config);
        appliedDuration = null;
        ClearImage();
    }

    private void SetBin(int binX, int binY)
    {
        var allowed = limits!.Bins;
        if (Array.IndexOf(allowed, binX) < 0)
            throw AlpacaException.InvalidValue($"Binning {binX} is outside the live range {allowed[0]}..{allowed[^1]}.");
        if (Array.IndexOf(allowed, binY) < 0)
            throw AlpacaException.InvalidValue($"Binning {binY} is outside the live range {allowed[0]}..{allowed[^1]}.");
        lock (controlGate)
        {
            PrepareControlChange();
            try
            {
                camera!.SetBin(binX, binY);
                RefreshAfterControlChange();
            }
            catch (ArgumentOutOfRangeException error) { throw AlpacaException.InvalidValue(error.Message); }
            catch (Exception error) { throw AlpacaException.Driver(error.Message); }
        }
    }

    private void StoreSubframe(CameraConfiguration config)
    {
        int binX = config.Capabilities.BinX, binY = config.Capabilities.BinY;
        if (binX <= 0 || binY <= 0 || config.Region.X % binX != 0 || config.Region.Y % binY != 0)
            throw AlpacaException.Driver("Camera region is not aligned to the current binning.");
        startX = config.Region.X / binX;
        startY = config.Region.Y / binY;
        numX = config.Region.Width;
        numY = config.Region.Height;
    }

    private void StartExposure(double duration, bool light)
    {
        RequireConnected();
        var live = limits!;
        if (!double.IsFinite(duration) || duration < 0)
            throw AlpacaException.InvalidValue($"Duration={duration} is invalid.");
        if (!light && duration < live.ExposureMin) duration = live.ExposureMin;
        if (duration < live.ExposureMin || duration > live.ExposureMax)
            throw AlpacaException.InvalidValue(
                $"Duration={duration} is outside the live ExposureTime range {live.ExposureMin}..{live.ExposureMax}.");

        var config = camera!.Configuration;
        int binX = config.Capabilities.BinX, binY = config.Capabilities.BinY;
        var region = new Region(checked(startX * binX), checked(startY * binY), numX, numY);
        try { config.Capabilities.Validate(region); }
        catch (ArgumentException error)
        {
            throw AlpacaException.InvalidValue(
                $"Subframe StartX={startX}, StartY={startY}, NumX={numX}, NumY={numY}, BinX={binX}, BinY={binY} is invalid. {error.Message}");
        }

        lock (controlGate)
        {
            RequireConnected();
            lock (gate)
            {
                if (cameraState != 0 || capture is { IsCompleted: false })
                    throw AlpacaException.InvalidOperation("An exposure is already in progress.");
                CancelIdleStop();
                cameraState = 2;
                ClearImage();
                lastError = null;
                exposure = new CancellationTokenSource();
                var token = exposure.Token;
                capture = Task.Run(() => CaptureCore(duration, region, token));
            }
        }
    }

    private void CaptureCore(double duration, Region region, CancellationToken token)
    {
        try
        {
            var captureStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            bool keepStream = camera!.IsStreaming && appliedDuration == duration && camera.Configuration.Region == region;
            if (!keepStream)
            {
                camera.StopStreaming();
                camera.SetExposure(duration);
                camera.SetRegion(region);
                appliedDuration = duration;
            }
            camera.RefreshTimestampSync();
            var captured = camera.CaptureStreaming(token);
            if (AlpacaTrace.Enabled)
            {
                double captureMs = System.Diagnostics.Stopwatch.GetElapsedTime(captureStarted).TotalMilliseconds;
                AlpacaTrace.Write($"capture keep={keepStream} duration={duration} region={region} {captured.Frame.Width}x{captured.Frame.Height} {captureMs:F3}ms");
            }
            int width = captured.Frame.Width, height = captured.Frame.Height;
            int count = checked(width * height);
            if (pixels == null || pixels.Length != count)
                pixels = new ushort[count];
            captured.Frame.Decode(pixels);
            imageWidth = width;
            imageHeight = height;
            frame = captured.Frame;
            lastDuration = captured.Configuration.ExposureSeconds;
            var started = camera.ExposureStartUtc(captured.Frame)
                ?? throw new InvalidOperationException("The camera frame did not include an exposure timestamp.");
            lastStart = started.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture);
            // A client may write the next subframe while this exposure is still running.
            if (!subframeDirty)
                StoreSubframe(captured.Configuration);
            imageReady = true;
            cameraState = 0;
            ScheduleIdleStop();
        }
        catch (OperationCanceledException)
        {
            ClearImage();
            cameraState = camera?.State == CameraState.Faulted ? 5 : 0;
        }
        catch (Exception error)
        {
            lastError = error.Message;
            ClearImage();
            cameraState = 5;
        }
    }

    private void AbortExposure()
    {
        RequireConnected();
        Task? running;
        lock (gate)
        {
            if (cameraState == 0) return;
            exposure?.Cancel();
            running = capture;
        }
        if (running != null && !running.Wait(TimeSpan.FromSeconds(15)))
            throw AlpacaException.InvalidOperation("Abort did not finish cleanup.");
        if (cameraState == 5)
            throw AlpacaException.Driver(lastError ?? "Abort left the camera in an error state.");
        StopLiveStream();
    }

    private void ConnectCore()
    {
        try
        {
            var opened = factory.Open();
            var config = opened.Configuration;
            limits = opened.ReadLimits();
            controls = opened.ReadControls();
            original = config;
            originalControls = controls;
            StoreSubframe(config);
            subframeDirty = false;
            appliedDuration = null;
            lastDuration = null;
            lastStart = null;
            try { lastTemperature = opened.ReadSensorTemperature(); }
            catch (Exception) { lastTemperature = null; }
            lock (gate)
            {
                camera = opened;
                connections = 1;
                cameraState = 0;
                imageReady = false;
            }
        }
        catch (Exception error)
        {
            lastError = error.Message;
            lock (gate) { camera = null; connections = 0; }
        }
        finally { connecting = false; }
    }

    private void DisconnectCore()
    {
        try { DisconnectAndWait(); }
        finally { connecting = false; }
    }

    private void ConnectAndWait()
    {
        if (Connected) return;
        Connect();
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (Connecting && DateTime.UtcNow < deadline) Thread.Sleep(20);
        if (!Connected)
            throw AlpacaException.Driver(lastError ?? "Camera connection did not complete.");
    }

    private void DisconnectAndWait()
    {
        if (!Connected && camera == null) return;
        try
        {
            if (cameraState != 0) AbortExposure();
            StopLiveStream();
            var current = camera;
            var baseline = original;
            if (current != null && baseline != null && current.State == CameraState.Idle)
            {
                var baselineControls = originalControls;
                if (baselineControls != null)
                {
                    var liveControls = current.ReadControls();
                    if (liveControls.GainIndex != baselineControls.GainIndex)
                        current.SetGain(baselineControls.GainIndex);
                    if (liveControls.ReadoutModeIndex != baselineControls.ReadoutModeIndex)
                        current.SetReadoutMode(baselineControls.ReadoutModeIndex);
                    if (liveControls.CoolerOn != baselineControls.CoolerOn)
                        current.SetCooler(baselineControls.CoolerOn);
                }
                if (current.Configuration.Capabilities.BinX != baseline.Capabilities.BinX ||
                    current.Configuration.Capabilities.BinY != baseline.Capabilities.BinY)
                    current.SetBin(baseline.Capabilities.BinX, baseline.Capabilities.BinY);
                if (current.Configuration.Region != baseline.Region)
                    current.SetRegion(baseline.Region);
                if (current.Configuration.ExposureSeconds != baseline.ExposureSeconds)
                    current.SetExposure(baseline.ExposureSeconds);
                if (current.Configuration.FrameRate != baseline.FrameRate)
                    current.SetFrameRate(baseline.FrameRate);
            }
        }
        finally
        {
            CameraController? closing;
            lock (gate)
            {
                closing = camera;
                camera = null;
                connections = 0;
                ClearImage();
                lastDuration = null;
                lastStart = null;
                cameraState = 0;
            }
            closing?.Dispose();
        }
    }

    private void CancelIdleStop()
    {
        idleStop?.Cancel();
        idleStop = null;
    }

    private void ScheduleIdleStop()
    {
        CancelIdleStop();
        var stop = new CancellationTokenSource();
        idleStop = stop;
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(TimeSpan.FromSeconds(5), stop.Token); }
            catch (OperationCanceledException) { return; }
            try
            {
                lock (controlGate)
                {
                    if (stop.IsCancellationRequested || !Connected) return;
                    Task? running;
                    lock (gate) running = capture;
                    if (cameraState != 0 || running is { IsCompleted: false }) return;
                    // Control changes hold controlGate. Stopping here waits until
                    // the camera is no longer Configuring.
                    StopLiveStream();
                }
            }
            catch (Exception error)
            {
                if (camera?.State is CameraState.Configuring or CameraState.Capturing)
                {
                    ScheduleIdleStop();
                    return;
                }
                lastError = error.Message;
                cameraState = 5;
            }
        });
    }

    private void StopLiveStream()
    {
        CancelIdleStop();
        camera?.StopStreaming();
    }

    private void RequireConnected()
    {
        if (!Connected) throw AlpacaException.NotConnected();
        if (cameraState == 5)
            throw AlpacaException.Driver(lastError ?? "The camera is in an error state.");
    }

    private ushort[] RequirePixels()
    {
        RequireConnected();
        if (!imageReady || pixels == null)
            throw AlpacaException.InvalidOperation("ImageArray is unavailable because ImageReady is false.");
        return pixels;
    }

    private void ClearImage()
    {
        imageReady = false;
        frame = null;
    }

    private static int[][] ToJson(ushort[] pixels, int width, int height)
    {
        var columns = new int[width][];
        for (int x = 0; x < width; x++)
        {
            columns[x] = new int[height];
            for (int y = 0; y < height; y++) columns[x][y] = pixels[y * width + x];
        }
        return columns;
    }

    private static string NormalizeSensor(string value)
    {
        var text = value.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();
        return text.Length == 0 ? "" : text;
    }

    private static int ParseInt(IReadOnlyDictionary<string, string> values, string name) =>
        int.TryParse(Require(values, name), System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out int value)
            ? value : throw AlpacaException.InvalidValue($"{name} is not an integer.");

    private static double ParseDouble(IReadOnlyDictionary<string, string> values, string name) =>
        double.TryParse(Require(values, name), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out double value)
            ? value : throw AlpacaException.InvalidValue($"{name} is not a number.");

    private static bool ParseBool(IReadOnlyDictionary<string, string> values, string name)
    {
        string text = Require(values, name);
        if (text.Equals("true", StringComparison.OrdinalIgnoreCase) || text == "1") return true;
        if (text.Equals("false", StringComparison.OrdinalIgnoreCase) || text == "0") return false;
        throw AlpacaException.InvalidValue($"{name} is not a boolean.");
    }

    private static string Require(IReadOnlyDictionary<string, string> values, string name) =>
        values.TryGetValue(name, out string? value) && value.Length > 0
            ? value : throw AlpacaException.InvalidValue($"{name} is required.");
}
