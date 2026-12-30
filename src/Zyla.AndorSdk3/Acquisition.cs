namespace Zyla.AndorSdk3;

public sealed record AcquisitionSettings(string CycleMode, string TriggerMode, double ExposureSeconds,
    double FrameRate, long TimestampClockFrequency, bool MetadataTimestamp, bool MetadataFrameInfo);

public sealed record CaptureResult(Sdk3Frame Frame, AcquisitionSettings Settings);

public sealed partial class AndorSdk3Session
{
    /// <summary>Acquire one frame without modifying feature values.</summary>
    public CaptureResult CaptureSingle(CancellationToken cancellation = default)
    {
        lock (Gate)
        {
            EnsureReady(cancellation);
            if (Current("CycleMode") != "Fixed" || ReadInteger("FrameCount") != 1)
                throw new InvalidOperationException("Single capture requires Fixed mode and FrameCount=1.");
            var run = Acquire(1, 1, cancellation, out var settings);
            return new(run.LastFrame, settings);
        }
    }

    private string Current(string name) => ReadEnumLabel(name, ReadEnumIndex(name));

    private void EnsureReady(CancellationToken cancellation)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellation.ThrowIfCancellationRequested();
        if (pendingBuffers != null || pendingStream != null)
            throw new InvalidOperationException("Previous acquisition did not clean up. Close the session.");
        if (ReadBoolean("CameraAcquiring") || Current("TriggerMode") != "Internal")
            throw new InvalidOperationException("Capture requires an idle camera with Internal triggering.");
    }

    internal bool IsContinuousActive
    {
        get
        {
            lock (Gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                return pendingStream != null;
            }
        }
    }

    internal void StartContinuousStream()
    {
        const int buffers = 10;
        lock (Gate)
        {
            EnsureReady(default);
            if (Current("CycleMode") != "Fixed" || ReadInteger("FrameCount") != 1)
                throw new InvalidOperationException("Continuous streaming requires Fixed mode and FrameCount=1 before start.");

            RaiseFrameRateToMaximum();
            SetCycleMode("Continuous");
            ContinuousStream? stream = null;
            try
            {
                if (Current("CycleMode") != "Continuous")
                    throw new InvalidOperationException("Continuous mode not confirmed.");
                var layout = ReadLayout();
                double exposure = ReadFloat("ExposureTime"), frameRate = ReadFloat("FrameRate");
                if (Current("TriggerMode") != "Internal")
                    throw new InvalidOperationException("Capture requires an idle camera with Internal triggering.");
                if (!double.IsFinite(frameRate) || frameRate <= 0 || !double.IsFinite(exposure) || exposure < 0)
                    throw new InvalidDataException("Invalid camera timing.");
                stream = new ContinuousStream(new CameraStream(handle), layout, buffers)
                {
                    Timeout = TimeSpan.FromSeconds(5 + exposure + 1 / frameRate)
                };
                pendingStream = stream;
                stream.Start();
            }
            catch (Exception failure)
            {
                List<Exception> errors = [failure];
                if (stream != null)
                {
                    try { stream.Stop(); }
                    catch (Exception cleanup) { errors.Add(cleanup); }
                    if (stream.CleanupSucceeded) pendingStream = null;
                }
                try
                {
                    if (Current("CycleMode") != "Fixed") SetCycleMode("Fixed");
                    if (Current("CycleMode") != "Fixed")
                        throw new InvalidOperationException("Failed to restore CycleMode.");
                }
                catch (Exception restore) { errors.Add(restore); }
                if (errors.Count > 1) throw new AggregateException(errors);
                throw;
            }
        }
    }

    internal Sdk3Frame WaitContinuousFrame(CancellationToken cancellation)
    {
        ContinuousStream stream;
        lock (Gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            stream = pendingStream ?? throw new InvalidOperationException("Continuous acquisition is not running.");
        }
        byte[] copy = stream.WaitCopy(stream.Timeout, cancellation);
        return new Sdk3Frame(stream.Layout, copy, DateTimeOffset.UtcNow);
    }

    internal void StopContinuousStream()
    {
        lock (Gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var stream = pendingStream;
            if (stream == null)
            {
                if (Current("CycleMode") == "Continuous")
                {
                    SetCycleMode("Fixed");
                    if (Current("CycleMode") != "Fixed")
                        throw new InvalidOperationException("Failed to restore CycleMode.");
                }
                return;
            }

            List<Exception> errors = [];
            try { stream.Stop(); }
            catch (Exception failure) { errors.Add(failure); }
            if (stream.CleanupSucceeded) pendingStream = null;
            try
            {
                if (ReadBoolean("CameraAcquiring"))
                    throw new InvalidOperationException("Camera still acquiring after stop and flush.");
                if (Current("CycleMode") != "Fixed") SetCycleMode("Fixed");
                if (Current("CycleMode") != "Fixed")
                    throw new InvalidOperationException("Failed to restore CycleMode.");
            }
            catch (Exception restore) { errors.Add(restore); }
            if (errors.Count > 1) throw new AggregateException(errors);
            if (errors.Count == 1) throw errors[0];
        }
    }

    private FrameLayout ReadLayout()
    {
        int Size(string name) => checked((int)ReadInteger(name));
        var layout = new FrameLayout(Size("AOIWidth"), Size("AOIHeight"), Size("AOIStride"),
            Size("ImageSizeBytes"), Current("PixelEncoding"), ReadBoolean("MetadataEnable"));
        layout.Validate();
        return layout;
    }

    private CaptureRun Acquire(int frames, int buffers, CancellationToken cancellation,
        out AcquisitionSettings settings)
    {
        var layout = ReadLayout();
        settings = new(Current("CycleMode"), Current("TriggerMode"), ReadFloat("ExposureTime"),
            ReadFloat("FrameRate"), ReadInteger("TimestampClockFrequency"),
            ReadBoolean("MetadataTimestamp"), ReadBoolean("MetadataFrameInfo"));
        if (settings.TriggerMode != "Internal" || settings.CycleMode != (frames == 1 ? "Fixed" : "Continuous"))
            throw new InvalidOperationException("Unexpected acquisition mode.");
        if (!double.IsFinite(settings.FrameRate) || settings.FrameRate <= 0 ||
            !double.IsFinite(settings.ExposureSeconds) || settings.ExposureSeconds < 0)
            throw new InvalidDataException("Invalid camera timing.");
        var timeout = TimeSpan.FromSeconds(5 + settings.ExposureSeconds + 1 / settings.FrameRate);
        var queue = new CaptureQueue(new CameraStream(handle), layout, buffers);
        pendingBuffers = queue;
        try
        {
            var result = queue.Run(frames, timeout, cancellation);
            if (ReadBoolean("CameraAcquiring"))
                throw new InvalidOperationException("Camera still acquiring after stop and flush.");
            return result;
        }
        finally
        {
            if (queue.CleanupSucceeded) pendingBuffers = null;
        }
    }
}
