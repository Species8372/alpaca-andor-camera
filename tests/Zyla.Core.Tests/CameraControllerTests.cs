namespace Zyla.Core.Tests;

public class CameraControllerTests
{
    private static readonly Region Full = new(0, 0, 2048, 2048);
    private static readonly Region Crop = new(768, 768, 512, 512);
    private static readonly CameraCapabilities Limits = new(2048, 2048, 1, 1, 4, 8, 2, true);

    private sealed record Frame(int Width, int Height) : ICameraFrame
    {
        public DateTimeOffset ReceivedUtc => default;
        public void Decode(Span<ushort> destination) => destination.Clear();
    }

    private sealed class Device : ICameraBackend
    {
        internal CameraConfiguration Current = new(Limits, Full, 0.01, 50);
        internal readonly List<Region> Writes = [];
        internal Action<Region>? AfterWrite;
        internal Func<ICameraFrame>? OnCapture;
        internal bool Closed;
        public CameraConfiguration ReadIdleConfiguration() => Current;
        public CameraLimits ReadLimits() => new(0.001, 30, 6.5, 6.5, "CIS2020", 4095, "Centre Out Simultaneous", [1, 2, 4]);
        public double ReadSensorTemperature() => 25.5;
        public void ApplyRegion(Region region)
        {
            Writes.Add(region);
            Current = Current with { Region = region };
            AfterWrite?.Invoke(region);
        }
        public void ApplyExposure(double seconds) => Current = Current with { ExposureSeconds = seconds };
        public void ApplyFrameRate(double framesPerSecond) => Current = Current with { FrameRate = framesPerSecond };
        public CameraControls ReadControls() => new(["A", "B"], 0, ["Centre Out Simultaneous"], 0, false);
        public void ApplyGain(int index) { }
        public void ApplyReadoutMode(int index) { }
        public void ApplyCooler(bool on) { }
        public void ApplyBinning(int binX, int binY)
        {
            if (binX < 1) throw new ArgumentOutOfRangeException(nameof(binX), binX, "Binning must be at least 1.");
            if (binY < 1) throw new ArgumentOutOfRangeException(nameof(binY), binY, "Binning must be at least 1.");
            var capabilities = Current.Capabilities with { BinX = binX, BinY = binY };
            int width = Math.Min(Current.Region.Width, capabilities.SensorWidth / binX);
            int height = Math.Min(Current.Region.Height, capabilities.SensorHeight / binY);
            Current = Current with
            {
                Capabilities = capabilities,
                Region = Current.Region with { Width = width, Height = height }
            };
        }
        public ICameraFrame Capture(CancellationToken cancellation) =>
            OnCapture?.Invoke() ?? new Frame(Current.Region.Width, Current.Region.Height);
        public void Dispose() => Closed = true;
    }

    [Theory]
    [InlineData(-1, 0, 512, 512)]
    [InlineData(0, -1, 512, 512)]
    [InlineData(0, 0, 2, 512)]
    [InlineData(0, 0, 512, 7)]
    [InlineData(0, 0, 511, 512)]
    [InlineData(1537, 0, 512, 512)]
    [InlineData(0, 1537, 512, 512)]
    [InlineData(int.MaxValue, 0, 512, 512)]
    public void RejectsInvalidRequestsWithoutWrites(int x, int y, int width, int height)
    {
        var device = new Device();
        using var camera = new CameraController(device);
        Assert.ThrowsAny<ArgumentException>(() => camera.SetRegion(new(x, y, width, height)));
        Assert.Empty(device.Writes);
        Assert.Equal(CameraState.Idle, camera.State);
    }

    [Fact]
    public void SetBinUpdatesCapabilitiesAndRestoresAfterFailure()
    {
        var device = new Device();
        using var camera = new CameraController(device);
        var changed = camera.SetBin(2);
        Assert.Equal(2, changed.Capabilities.BinX);
        Assert.Equal(2, camera.Configuration.Capabilities.BinY);
        Assert.Equal(1024, changed.Region.Width);
        var asymmetric = camera.SetBin(2, 1);
        Assert.Equal(2, asymmetric.Capabilities.BinX);
        Assert.Equal(1, asymmetric.Capabilities.BinY);
        Assert.Equal(1024, asymmetric.Region.Width);
        Assert.Equal(1024, asymmetric.Region.Height);
        device.AfterWrite = null;
        Assert.Throws<ArgumentOutOfRangeException>(() => camera.SetBin(0));
        Assert.Equal(2, camera.Configuration.Capabilities.BinX);
        Assert.Equal(CameraState.Idle, camera.State);
    }

    [Fact]
    public void BinningScalesTheExtentButNotSensorOffsets()
    {
        var limits = Limits with { BinX = 2, BinY = 4 };
        limits.Validate(new(1024, 1024, 512, 256));
        Assert.Throws<ArgumentOutOfRangeException>(() => limits.Validate(new(1025, 1024, 512, 256)));
        Assert.Throws<ArgumentOutOfRangeException>(() => limits.Validate(new(1024, 1025, 512, 256)));
    }

    [Fact]
    public void RefusesRestrictedRegionControl()
    {
        var device = new Device();
        device.Current = device.Current with { Capabilities = Limits with { CanSetRegion = false } };
        using var camera = new CameraController(device);
        Assert.Throws<NotSupportedException>(() => camera.SetRegion(Crop));
        Assert.Empty(device.Writes);
    }

    [Fact]
    public void TemporaryFrameRetainsGeometryAndRestoresBeforeReturn()
    {
        var device = new Device();
        using var camera = new CameraController(device);
        device.AfterWrite = _ => Assert.Equal(CameraState.Configuring, camera.State);
        var image = camera.CaptureTemporary(Crop);
        Assert.Equal(Crop, image.Configuration.Region);
        Assert.Equal(512, image.Frame.Width);
        Assert.Equal(Full, camera.Configuration.Region);
        Assert.Equal(new[] { Crop, Full }, device.Writes);
        Assert.Equal(2048, camera.Capture().Frame.Width);
    }

    [Fact]
    public void PersistentRegionChangesAreIdempotentAndSerializeCapture()
    {
        var device = new Device();
        using var camera = new CameraController(device);
        camera.SetRegion(Crop);
        camera.SetRegion(Crop);
        device.OnCapture = () =>
        {
            Assert.Equal(CameraState.Capturing, camera.State);
            Assert.Throws<InvalidOperationException>(() => camera.SetRegion(Full));
            Assert.Throws<InvalidOperationException>(() => camera.Capture());
            Assert.Throws<InvalidOperationException>(camera.Dispose);
            return new Frame(512, 512);
        };
        Assert.Equal(Crop, camera.Capture().Configuration.Region);
        Assert.Single(device.Writes);
        camera.Dispose();
        Assert.True(device.Closed);
        Assert.Throws<ObjectDisposedException>(() => camera.Capture());
    }

    [Fact]
    public void RejectsSilentRoundingAndRollsBack()
    {
        var device = new Device();
        using var camera = new CameraController(device);
        device.AfterWrite = r =>
        {
            if (r == Crop) device.Current = device.Current with { Region = r with { X = 752 } };
        };
        Assert.Throws<InvalidDataException>(() => camera.SetRegion(Crop));
        Assert.Equal(new[] { Crop, Full }, device.Writes);
        Assert.Equal(CameraState.Idle, camera.State);
    }

    [Fact]
    public void RollsBackPartialWriteAndCancellation()
    {
        var device = new Device();
        using var camera = new CameraController(device);
        device.AfterWrite = r => { if (r == Crop) throw new IOException(); };
        Assert.Throws<IOException>(() => camera.SetRegion(Crop));
        Assert.Equal(Full, device.Current.Region);
        device.AfterWrite = null;
        device.OnCapture = () => throw new OperationCanceledException();
        Assert.Throws<OperationCanceledException>(() => camera.CaptureTemporary(Crop));
        Assert.Equal(Full, device.Current.Region);
        Assert.Equal(CameraState.Idle, camera.State);
    }

    [Fact]
    public void CancellationBeforeTemporaryRequestNeverTouchesRegion()
    {
        var device = new Device();
        using var camera = new CameraController(device);
        Assert.Throws<OperationCanceledException>(() =>
            camera.CaptureTemporary(Crop, new CancellationToken(canceled: true)));
        Assert.Empty(device.Writes);
        Assert.Equal(CameraState.Idle, camera.State);
    }

    [Fact]
    public void DetectsChangedTimingEvenIfTheOriginalRegionWasRestored()
    {
        var device = new Device();
        using var camera = new CameraController(device);
        device.AfterWrite = _ => device.Current = device.Current with { FrameRate = 42 };
        Assert.Throws<InvalidDataException>(() => camera.CaptureTemporary(Crop));
        Assert.Equal(Full, device.Current.Region);
        Assert.Equal(CameraState.Faulted, camera.State);
    }

    [Fact]
    public void TimeoutWithVerifiedIdleConfigurationAllowsRetry()
    {
        var device = new Device { OnCapture = () => throw new TimeoutException() };
        using var camera = new CameraController(device);
        Assert.Throws<TimeoutException>(() => camera.Capture());
        Assert.Equal(CameraState.Idle, camera.State);
        device.OnCapture = null;
        Assert.Equal(Full, camera.Capture().Configuration.Region);
    }

    [Fact]
    public void FailedRestorationFaultsControllerAndKeepsBothErrors()
    {
        var device = new Device();
        using var camera = new CameraController(device);
        device.OnCapture = () => new Frame(2048, 2048);
        device.AfterWrite = r => { if (r == Full) throw new IOException(); };
        var failure = Assert.Throws<AggregateException>(() => camera.CaptureTemporary(Crop));
        Assert.Collection(failure.InnerExceptions, e => Assert.IsType<InvalidDataException>(e),
            e => Assert.IsType<IOException>(e));
        Assert.Equal(CameraState.Faulted, camera.State);
        Assert.Throws<InvalidOperationException>(() => camera.Capture());
    }

    private sealed class StreamingDevice : ICameraBackend
    {
        internal CameraConfiguration Current = new(Limits, Full, 0.01, 50);
        internal int Starts, Stops, Frames;
        internal bool Running;
        public CameraConfiguration ReadIdleConfiguration()
        {
            if (Running) throw new InvalidOperationException("Camera is acquiring.");
            return Current;
        }
        public CameraLimits ReadLimits() => new(0.001, 30, 6.5, 6.5, "CIS2020", 4095, "Centre Out Simultaneous", [1]);
        public double ReadSensorTemperature() => Running ? throw new InvalidOperationException("Acquiring.") : 25.5;
        public void ApplyRegion(Region region)
        {
            if (Running) throw new InvalidOperationException("Camera is acquiring.");
            Current = Current with { Region = region };
        }
        public void ApplyExposure(double seconds)
        {
            if (Running) throw new InvalidOperationException("Camera is acquiring.");
            Current = Current with { ExposureSeconds = seconds };
        }
        public void ApplyFrameRate(double framesPerSecond)
        {
            if (Running) throw new InvalidOperationException("Camera is acquiring.");
            Current = Current with { FrameRate = framesPerSecond };
        }
        public CameraControls ReadControls() => new(["A"], 0, ["Centre Out Simultaneous"], 0, false);
        public void ApplyGain(int index) { }
        public void ApplyReadoutMode(int index) { }
        public void ApplyCooler(bool on) { }
        public ICameraFrame Capture(CancellationToken cancellation) => new Frame(Current.Region.Width, Current.Region.Height);
        public bool SupportsStreaming => true;
        public bool IsStreaming => Running;
        public void StartStreaming() { Starts++; Running = true; }
        public ICameraFrame WaitStreamingFrame(CancellationToken cancellation)
        {
            Frames++;
            return new Frame(Current.Region.Width, Current.Region.Height);
        }
        public void StopStreaming() { Stops++; Running = false; }
        public void Dispose() => Running = false;
    }

    [Fact]
    public void ContinuousStreamingSurvivesSuccessiveFramesUntilASettingChanges()
    {
        var device = new StreamingDevice();
        using var camera = new CameraController(device);
        Assert.Equal(2048, camera.CaptureStreaming().Frame.Width);
        Assert.Equal(2048, camera.CaptureStreaming().Frame.Width);
        Assert.Equal(1, device.Starts);
        Assert.Equal(2, device.Frames);
        Assert.True(camera.IsStreaming);
        Assert.Throws<InvalidOperationException>(() => camera.ReadSensorTemperature());
        camera.SetRegion(Crop);
        Assert.Equal(1, device.Stops);
        Assert.False(camera.IsStreaming);
        Assert.Equal(Crop, camera.CaptureStreaming().Configuration.Region);
        Assert.Equal(2, device.Starts);
        camera.StopStreaming();
        Assert.Equal(2, device.Stops);
        Assert.False(camera.IsStreaming);
        Assert.Equal(25.5, camera.ReadSensorTemperature());
    }

    [Fact]
    public void ExposureWriteUpdatesTheSnapshotWithoutChangingGeometry()
    {
        var device = new Device();
        using var camera = new CameraController(device);
        var updated = camera.SetExposure(0.05);
        Assert.Equal(0.05, updated.ExposureSeconds);
        Assert.Equal(Full, updated.Region);
        Assert.Equal(0.05, camera.Configuration.ExposureSeconds);
        Assert.Equal(4095, camera.ReadLimits().MaxAdu);
        Assert.Equal(25.5, camera.ReadSensorTemperature());
    }
}
