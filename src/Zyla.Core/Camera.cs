namespace Zyla.Core;

/// <summary>Zero-based sensor offsets; dimensions count output pixels at the current binning.</summary>
public readonly record struct Region(int X, int Y, int Width, int Height);

public sealed record CameraCapabilities(int SensorWidth, int SensorHeight, int BinX, int BinY,
    int MinimumWidth, int MinimumHeight, int PixelGroupWidth, bool CanSetRegion)
{
    // Necessary conditions only. Additional restrictions can depend on the live device mode.
    public void Validate(Region region)
    {
        if (SensorWidth <= 0 || SensorHeight <= 0 || BinX <= 0 || BinY <= 0 ||
            MinimumWidth <= 0 || MinimumHeight <= 0 || PixelGroupWidth <= 0)
            throw new InvalidDataException("Invalid camera geometry.");
        if (region.X < 0 || region.Y < 0 ||
            region.Width < MinimumWidth || region.Height < MinimumHeight ||
            region.X + (long)region.Width * BinX > SensorWidth ||
            region.Y + (long)region.Height * BinY > SensorHeight)
            throw new ArgumentOutOfRangeException(nameof(region), region, "Region outside camera limits.");
        if (region.Width % PixelGroupWidth != 0)
            throw new ArgumentException($"Width must contain complete groups of {PixelGroupWidth} pixels.", nameof(region));
    }
}

public sealed record CameraConfiguration(CameraCapabilities Capabilities, Region Region,
    double ExposureSeconds, double FrameRate);

public interface ICameraFrame
{
    int Width { get; }
    int Height { get; }
    DateTimeOffset ReceivedUtc { get; }
    ulong? TimestampTicks => null;
    void Decode(Span<ushort> destination);
    /// <summary>Write UInt16 pixels with Y changing fastest. Returns false when the caller should transpose a decoded frame.</summary>
    bool TryWriteImageBytesPixels(Span<byte> destination) => false;
}

public sealed record CapturedImage(CameraConfiguration Configuration, ICameraFrame Frame);

/// <summary>Live limits read while the camera is idle. Exposure is seconds.</summary>
public sealed record CameraLimits(double ExposureMin, double ExposureMax, double PixelSizeX, double PixelSizeY,
    string SensorName, int MaxAdu, string ReadoutMode, int[] Bins)
{
    public int MaxBin => Bins.Length == 0 ? 1 : Bins.Max();
}

/// <summary>Named camera modes read while the camera is idle. Indexes are Alpaca indexes.</summary>
public sealed record CameraControls(string[] Gains, int GainIndex, string[] ReadoutModes, int ReadoutModeIndex,
    bool CoolerOn);

/// <summary>Owned exclusively by CameraController. Device writes may fail partway through.</summary>
public interface ICameraBackend : IDisposable
{
    CameraConfiguration ReadIdleConfiguration();
    CameraLimits ReadLimits();
    double ReadSensorTemperature();
    void ApplyRegion(Region region);
    void ApplyExposure(double seconds);
    void ApplyFrameRate(double framesPerSecond) =>
        throw new NotSupportedException("Frame rate changes are not available.");
    CameraControls ReadControls() =>
        throw new NotSupportedException("Camera controls are not available.");
    void ApplyGain(int index) =>
        throw new NotSupportedException("Gain changes are not available.");
    void ApplyReadoutMode(int index) =>
        throw new NotSupportedException("Readout-mode changes are not available.");
    void ApplyCooler(bool on) =>
        throw new NotSupportedException("Cooler control is not available.");
    void ApplyBin(int bin) => ApplyBinning(bin, bin);
    void ApplyBinning(int binX, int binY) =>
        throw new NotSupportedException("Binning changes are not available.");
    ICameraFrame Capture(CancellationToken cancellation);
    bool SupportsStreaming => false;
    bool IsStreaming => false;
    void StartStreaming() => throw new NotSupportedException("Continuous acquisition is not available.");
    ICameraFrame WaitStreamingFrame(CancellationToken cancellation) =>
        throw new NotSupportedException("Continuous acquisition is not available.");
    void StopStreaming() { }
    void RefreshTimestampSync() { }
    DateTimeOffset? ExposureStartUtc(ICameraFrame frame) => null;
}
