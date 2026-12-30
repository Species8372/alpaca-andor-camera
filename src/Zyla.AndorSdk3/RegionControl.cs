using Zyla.Core;
using static Zyla.AndorSdk3.NativeMethods;
using static Zyla.AndorSdk3.Sdk3Exception;

namespace Zyla.AndorSdk3;

public sealed partial class AndorSdk3Session
{
    /// <summary>Open an exclusively owned camera backend. Dispose the controller to disconnect.</summary>
    public static CameraController OpenCamera(string sdkDirectory, string? expectedSerial, int cameraIndex = 0) =>
        new(new Backend(Open(sdkDirectory, expectedSerial, cameraIndex)));

    // Keep the low-level setters private: the controller owns verification and rollback.
    private sealed class Backend : ICameraBackend
    {
        private readonly AndorSdk3Session session;
        private readonly bool metadataWasEnabled;
        private readonly string pixelEncodingWas;
        private bool timestampsEnabled;
        private DateTime syncUtc;
        private long syncClock;
        private long syncFrequency;

        public Backend(AndorSdk3Session session)
        {
            this.session = session;
            lock (Gate)
            {
                metadataWasEnabled = session.ReadBoolean("MetadataEnable");
                pixelEncodingWas = session.Current("PixelEncoding");
                try
                {
                    session.WriteBoolean("MetadataEnable", true);
                    timestampsEnabled = true;
                    // Live camera: PixelEncoding can read Mono12 while frame
                    // metadata and AT_GetPixelEncodingFromMetadata report Mono16
                    // until the current encoding is written again.
                    session.ApplyPixelEncoding(pixelEncodingWas);
                    if (!session.ReadBoolean("MetadataTimestamp"))
                        throw new InvalidOperationException("MetadataTimestamp is disabled, so exposure start time is unavailable.");
                    SyncTimestampClock();
                }
                catch
                {
                    RestoreSessionFeatures();
                    throw;
                }
            }
        }

        public CameraConfiguration ReadIdleConfiguration()
        {
            lock (Gate)
            {
                session.EnsureReady(default);
                if (session.Current("CycleMode") != "Fixed" || session.ReadInteger("FrameCount") != 1)
                    throw new InvalidOperationException("The camera controller requires Fixed mode and FrameCount=1.");
                int Read(string name) => checked((int)session.ReadInteger(name));
                var layout = session.ReadLayout();
                int binX = Read("AOIHBin"), binY = Read("AOIVBin");
                var limits = new CameraCapabilities(Read("SensorWidth"), Read("SensorHeight"), binX, binY,
                    checked((int)session.ReadIntegerMin("AOIWidth")), checked((int)session.ReadIntegerMin("AOIHeight")),
                    layout.PixelEncoding == "Mono12Packed" ? 2 : 1,
                    session.ReadBoolean("FullAOIControl") &&
                    !session.ReadBoolean("VerticallyCentreAOI") && !session.ReadBoolean("FastAOIFrameRateEnable"));
                var region = new Region(checked(Read("AOILeft") - 1), checked(Read("AOITop") - 1),
                    layout.Width, layout.Height);
                return new(limits, region, session.ReadFloat("ExposureTime"), session.ReadFloat("FrameRate"));
            }
        }

        public CameraLimits ReadLimits()
        {
            lock (Gate)
            {
                session.EnsureReady(default);
                string bitDepth = session.Current("BitDepth");
                int maxAdu = bitDepth switch
                {
                    "12 Bit" => 4095,
                    "16 Bit" => 65535,
                    _ => throw new InvalidDataException($"Unsupported BitDepth '{bitDepth}'.")
                };
                return new(session.ReadFloatMin("ExposureTime"), session.ReadFloatMax("ExposureTime"),
                    session.ReadFloat("PixelWidth"), session.ReadFloat("PixelHeight"),
                    session.ReadString("SensorType"), maxAdu, session.Current("SensorReadoutMode"),
                    session.ReadAvailableBins());
            }
        }

        public double ReadSensorTemperature()
        {
            lock (Gate)
            {
                session.EnsureReady(default);
                return session.ReadFloat("SensorTemperature");
            }
        }

        public void ApplyRegion(Region region)
        {
            lock (Gate)
            {
                // Rollback must also work after a partial write, when the intermediate
                // layout may not be decodable. Validate the complete layout afterwards.
                session.EnsureReady(default);
                // If a live size limit is constrained by the previous origin, clear
                // that offset before growing. Always apply the final offsets last per axis.
                if (region.Width > session.ReadIntegerMax("AOIWidth"))
                    session.WriteCoordinate("AOILeft", 1);
                if (region.Height > session.ReadIntegerMax("AOIHeight"))
                    session.WriteCoordinate("AOITop", 1);
                WriteRegion(region, session.WriteCoordinate);
                session.RaiseFrameRateToMaximum();
            }
        }

        public void ApplyExposure(double seconds)
        {
            lock (Gate)
            {
                session.EnsureReady(default);
                session.WriteExposure(seconds);
            }
        }

        public void ApplyFrameRate(double framesPerSecond)
        {
            lock (Gate)
            {
                session.EnsureReady(default);
                session.WriteFrameRate(framesPerSecond);
            }
        }

        public CameraControls ReadControls()
        {
            lock (Gate)
            {
                session.EnsureReady(default);
                var gains = session.ReadAvailableEnums("SimplePreAmpGainControl");
                var modes = session.ReadAvailableEnums("SensorReadoutMode");
                return new(gains.Select(item => item.Label).ToArray(),
                    IndexOf(gains, session.ReadEnumIndex("SimplePreAmpGainControl")),
                    modes.Select(item => item.Label).ToArray(),
                    IndexOf(modes, session.ReadEnumIndex("SensorReadoutMode")),
                    session.ReadBoolean("SensorCooling"));
            }
        }

        public void ApplyGain(int index)
        {
            lock (Gate)
            {
                session.EnsureReady(default);
                session.WriteAvailableEnum("SimplePreAmpGainControl", index);
            }
        }

        public void ApplyReadoutMode(int index)
        {
            lock (Gate)
            {
                session.EnsureReady(default);
                session.WriteAvailableEnum("SensorReadoutMode", index);
                session.RaiseFrameRateToMaximum();
            }
        }

        public void ApplyCooler(bool on)
        {
            lock (Gate)
            {
                session.EnsureReady(default);
                session.WriteBoolean("SensorCooling", on);
            }
        }

        public void ApplyBin(int bin) => ApplyBinning(bin, bin);

        public void ApplyBinning(int binX, int binY)
        {
            lock (Gate)
            {
                session.EnsureReady(default);
                session.WriteBinning(binX, binY);
                session.EnsureDecodableRegion();
                session.RaiseFrameRateToMaximum();
            }
        }

        private static int IndexOf((int Index, string Label)[] items, int sdkIndex)
        {
            int found = Array.FindIndex(items, item => item.Index == sdkIndex);
            if (found < 0) throw new InvalidDataException($"Current SDK enum index {sdkIndex} is not available.");
            return found;
        }

        public ICameraFrame Capture(CancellationToken cancellation) => session.CaptureSingle(cancellation).Frame;
        public bool SupportsStreaming => true;
        public bool IsStreaming => session.IsContinuousActive;
        public void StartStreaming() => session.StartContinuousStream();
        public ICameraFrame WaitStreamingFrame(CancellationToken cancellation) => session.WaitContinuousFrame(cancellation);
        public void StopStreaming() => session.StopContinuousStream();

        public void RefreshTimestampSync()
        {
            lock (Gate)
            {
                session.EnsureReady(default);
                if (timestampsEnabled) SyncTimestampClock();
            }
        }

        public DateTimeOffset? ExposureStartUtc(ICameraFrame frame)
        {
            if (frame.TimestampTicks is not ulong ticks || syncFrequency <= 0) return null;
            double seconds = (ticks - (ulong)syncClock) / (double)syncFrequency;
            return new DateTimeOffset(syncUtc.AddSeconds(seconds), TimeSpan.Zero);
        }

        public void Dispose()
        {
            try
            {
                session.StopContinuousStream();
                lock (Gate)
                {
                    RestoreSessionFeatures();
                }
            }
            finally { session.Dispose(); }
        }

        private void RestoreSessionFeatures()
        {
            if (session.Current("PixelEncoding") != pixelEncodingWas)
                session.ApplyPixelEncoding(pixelEncodingWas);
            if (timestampsEnabled && session.ReadBoolean("MetadataEnable") != metadataWasEnabled)
                session.WriteBoolean("MetadataEnable", metadataWasEnabled);
        }

        private void SyncTimestampClock()
        {
            // SDK3 manual §4.4: read the PC clock, then TimestampClock.
            syncUtc = DateTime.UtcNow;
            syncClock = session.ReadInteger("TimestampClock");
            syncFrequency = session.ReadInteger("TimestampClockFrequency");
            if (syncFrequency <= 0)
                throw new InvalidDataException($"Invalid TimestampClockFrequency {syncFrequency}.");
        }
    }

    internal static void WriteRegion(Region region, Action<string, long> set)
    {
        // SDK3 §4.5: dependencies run from dimension to offset, independently on each axis.
        set("AOIWidth", region.Width);
        set("AOILeft", region.X + 1L);
        set("AOIHeight", region.Height);
        set("AOITop", region.Y + 1L);
    }

    private void WriteExposure(double target)
    {
        if (!double.IsFinite(target))
            throw new ArgumentOutOfRangeException(nameof(target), target, "ExposureTime must be finite.");
        if (!IsWritable("ExposureTime"))
            throw new InvalidOperationException("ExposureTime is not currently writable.");
        double min = ReadFloatMin("ExposureTime"), max = ReadFloatMax("ExposureTime");
        if (target < min || target > max)
            throw new ArgumentOutOfRangeException(nameof(target), target, $"Live SDK3 limits: {min}..{max}.");
        if (ReadFloat("ExposureTime") != target)
        {
            Check(AT_SetFloat(handle, "ExposureTime", target), nameof(AT_SetFloat), "ExposureTime");
            double actual = ReadFloat("ExposureTime");
            if (!double.IsFinite(actual) || actual < min || actual > max)
                throw new InvalidDataException($"Requested ExposureTime={target}, read back {actual}.");
        }
        // Live camera: shortening ExposureTime does not raise FrameRate. Continuous
        // delivery then follows the leftover FrameRate, not the new exposure.
        RaiseFrameRateToMaximum();
    }

    internal void RaiseFrameRateToMaximum()
    {
        if (!IsWritable("FrameRate"))
            throw new InvalidOperationException("FrameRate is not currently writable.");
        double max = ReadFloatMax("FrameRate");
        // Live camera: FrameRate maximum can exceed MaxInterfaceTransferRate.
        // A sustained rate above that limit fills the camera buffer and acquisition
        // then stops delivering frames. The transfer limit is frames per second
        // and changes with the current image size.
        if (IsImplemented("MaxInterfaceTransferRate") && IsReadable("MaxInterfaceTransferRate"))
        {
            double transfer = ReadFloat("MaxInterfaceTransferRate");
            if (!double.IsFinite(transfer) || transfer <= 0)
                throw new InvalidDataException($"Invalid MaxInterfaceTransferRate: {transfer}.");
            if (transfer < max) max = transfer;
        }
        double min = ReadFloatMin("FrameRate");
        if (max < min) max = min;
        WriteFrameRate(max);
    }

    private void WriteFrameRate(double target)
    {
        if (!double.IsFinite(target) || target <= 0)
            throw new ArgumentOutOfRangeException(nameof(target), target, "FrameRate must be finite and positive.");
        if (!IsWritable("FrameRate"))
            throw new InvalidOperationException("FrameRate is not currently writable.");
        double min = ReadFloatMin("FrameRate"), max = ReadFloatMax("FrameRate");
        if (target < min || target > max)
            throw new ArgumentOutOfRangeException(nameof(target), target, $"Live SDK3 limits: {min}..{max}.");
        if (ReadFloat("FrameRate") == target) return;
        Check(AT_SetFloat(handle, "FrameRate", target), nameof(AT_SetFloat), "FrameRate");
        double actual = ReadFloat("FrameRate");
        if (!double.IsFinite(actual) || actual < min || actual > max)
            throw new InvalidDataException($"Requested FrameRate={target}, read back {actual}.");
    }

    private (int Index, string Label)[] ReadAvailableEnums(string name)
    {
        if (!IsReadable(name))
            throw new InvalidOperationException($"{name} is not currently readable.");
        int count = ReadEnumCount(name);
        var items = new List<(int Index, string Label)>();
        for (int index = 0; index < count; index++)
        {
            if (IsEnumIndexImplemented(name, index) && IsEnumIndexAvailable(name, index))
                items.Add((index, ReadEnumLabel(name, index)));
        }
        if (items.Count == 0)
            throw new InvalidDataException($"{name} has no available values.");
        return [.. items];
    }

    private void WriteAvailableEnum(string name, int alpacaIndex)
    {
        var items = ReadAvailableEnums(name);
        if (alpacaIndex < 0 || alpacaIndex >= items.Length)
            throw new ArgumentOutOfRangeException(nameof(alpacaIndex), alpacaIndex, $"{name} index is outside 0..{items.Length - 1}.");
        if (!IsWritable(name))
            throw new InvalidOperationException($"{name} is not currently writable.");
        int sdkIndex = items[alpacaIndex].Index;
        if (ReadEnumIndex(name) == sdkIndex) return;
        Check(AT_SetEnumIndex(handle, name, sdkIndex), nameof(AT_SetEnumIndex), name, sdkIndex);
        int actual = ReadEnumIndex(name);
        if (actual != sdkIndex)
            throw new InvalidDataException($"Requested {name} index {sdkIndex}, read back {actual}.");
    }

    private int[] ReadAvailableBins()
    {
        // AOIBinning lists only 1x1, 2x2, 3x3, 4x4 and 8x8. AOIHBin and AOIVBin
        // accept every integer in their live range, including 5, 6 and 7.
        // Bins above 8 are not advertised yet: live 12 Bit frames above that
        // range produced counts greater than 4095 while BitDepth stayed 12 Bit.
        int min = checked((int)Math.Max(ReadIntegerMin("AOIHBin"), ReadIntegerMin("AOIVBin")));
        int liveMax = checked((int)Math.Min(ReadIntegerMax("AOIHBin"), ReadIntegerMax("AOIVBin")));
        int max = Math.Min(liveMax, 8);
        if (min < 1 || max < min)
            throw new InvalidDataException($"Invalid symmetric binning range {min}..{max}.");
        return [.. Enumerable.Range(min, max - min + 1)];
    }

    private void WriteBinning(int binX, int binY)
    {
        var allowed = ReadAvailableBins();
        if (binX < allowed[0] || binX > allowed[^1])
            throw new ArgumentOutOfRangeException(nameof(binX), binX, $"Binning must be {allowed[0]}..{allowed[^1]}.");
        if (binY < allowed[0] || binY > allowed[^1])
            throw new ArgumentOutOfRangeException(nameof(binY), binY, $"Binning must be {allowed[0]}..{allowed[^1]}.");
        if (!IsWritable("AOIHBin") || !IsWritable("AOIVBin"))
            throw new InvalidOperationException("AOIHBin and AOIVBin must be writable.");
        if (ReadInteger("AOIHBin") == binX && ReadInteger("AOIVBin") == binY) return;
        // SDK3 §4.5: set binning before width and height. AOIBinning does not
        // list every factor that AOIHBin and AOIVBin accept, and it can keep
        // reporting the previous enum after an integer bin write.
        WriteCoordinate("AOIHBin", binX);
        WriteCoordinate("AOIVBin", binY);
        if (ReadInteger("AOIHBin") != binX || ReadInteger("AOIVBin") != binY)
            throw new InvalidDataException($"Requested binning {binX}x{binY}, read back {ReadInteger("AOIHBin")}x{ReadInteger("AOIVBin")}.");
    }

    private void EnsureDecodableRegion()
    {
        var layout = ReadLayout();
        int sensorWidth = checked((int)ReadInteger("SensorWidth"));
        int sensorHeight = checked((int)ReadInteger("SensorHeight"));
        int binX = checked((int)ReadInteger("AOIHBin"));
        int binY = checked((int)ReadInteger("AOIVBin"));
        int left = checked((int)ReadInteger("AOILeft"));
        int top = checked((int)ReadInteger("AOITop"));
        bool fits = left >= 1 && top >= 1 &&
            left - 1 + (long)layout.Width * binX <= sensorWidth &&
            top - 1 + (long)layout.Height * binY <= sensorHeight;
        if (fits) return;
        // A binning change can leave the previous AOI outside the sensor.
        // Keep the origin and shrink to the live maxima rather than inventing a crop.
        WriteCoordinate("AOILeft", 1);
        WriteCoordinate("AOITop", 1);
        WriteCoordinate("AOIWidth", ReadIntegerMax("AOIWidth"));
        WriteCoordinate("AOIHeight", ReadIntegerMax("AOIHeight"));
    }

    private void ApplyPixelEncoding(string encoding)
    {
        if (!IsWritable("PixelEncoding"))
            throw new InvalidOperationException("PixelEncoding is not currently writable.");
        // Always write. A readback of the same label does not mean the camera
        // is delivering that encoding in the frame metadata.
        Check(AT_SetEnumString(handle, "PixelEncoding", encoding), nameof(AT_SetEnumString), "PixelEncoding");
        string actual = Current("PixelEncoding");
        if (actual != encoding)
            throw new InvalidDataException($"Requested PixelEncoding={encoding}, read back {actual}.");
    }

    private void WriteBoolean(string name, bool target)
    {
        if (!IsWritable(name))
            throw new InvalidOperationException($"{name} is not currently writable.");
        if (ReadBoolean(name) == target) return;
        Check(AT_SetBool(handle, name, target ? 1 : 0), nameof(AT_SetBool), name);
        bool actual = ReadBoolean(name);
        if (actual != target)
            throw new InvalidDataException($"Requested {name}={target}, read back {actual}.");
    }

    private void WriteCoordinate(string name, long target)
    {
        if (ReadInteger(name) == target) return;
        if (!IsWritable(name)) throw new InvalidOperationException($"{name} is not currently writable.");
        // Never cache offset limits from the previous dimensions.
        long min = ReadIntegerMin(name), max = ReadIntegerMax(name);
        if (target < min || target > max)
            throw new ArgumentOutOfRangeException(name, target, $"Live SDK3 limits: {min}..{max}.");
        Check(AT_SetInt(handle, name, target), nameof(AT_SetInt), name);
        long actual = ReadInteger(name);
        if (actual != target)
            throw new InvalidDataException($"Requested {name}={target}, read back {actual}.");
    }
}
