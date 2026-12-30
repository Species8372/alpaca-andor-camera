namespace Zyla.Core;

public enum CameraState { Idle, Configuring, Capturing, Faulted, Closed }

/// <summary>Serializes device operations without blocking status reads or queuing stale requests.</summary>
public sealed class CameraController : IDisposable
{
    private readonly ICameraBackend backend;
    private readonly Lock gate = new();
    private volatile CameraState state;
    private volatile CameraConfiguration configuration;
    private volatile bool streaming;

    public CameraController(ICameraBackend backend)
    {
        this.backend = backend;
        try { configuration = ReadIdle(); }
        catch (Exception failure)
        {
            try { backend.Dispose(); }
            catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
            throw;
        }
    }

    public CameraState State => state;
    /// <summary>Last verified snapshot. Do not use after a fault or disconnect.</summary>
    public CameraConfiguration Configuration => configuration;
    public bool IsStreaming => streaming;

    public CameraLimits ReadLimits()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(state == CameraState.Closed, this);
            if (state != CameraState.Idle) throw new InvalidOperationException($"Camera is {state}.");
            EnsureStreamingStopped();
            return backend.ReadLimits();
        }
    }

    public double ReadSensorTemperature()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(state == CameraState.Closed, this);
            if (state != CameraState.Idle) throw new InvalidOperationException($"Camera is {state}.");
            if (streaming || backend.IsStreaming)
                throw new InvalidOperationException("Sensor temperature is unavailable while continuous acquisition is running.");
            return backend.ReadSensorTemperature();
        }
    }

    public void RefreshTimestampSync()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(state == CameraState.Closed, this);
            if (state != CameraState.Idle) throw new InvalidOperationException($"Camera is {state}.");
            if (streaming || backend.IsStreaming) return;
            backend.RefreshTimestampSync();
        }
    }

    public DateTimeOffset? ExposureStartUtc(ICameraFrame frame) => backend.ExposureStartUtc(frame);

    public CameraConfiguration SetRegion(Region region) =>
        WithRegion(region, temporary: false, () => configuration);

    public CameraConfiguration SetExposure(double seconds)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(state == CameraState.Closed, this);
            if (state != CameraState.Idle) throw new InvalidOperationException($"Camera is {state}.");
            EnsureStreamingStopped();
            state = CameraState.Configuring;
        }

        var original = configuration;
        bool attempted = false;
        Exception? primary = null;
        try
        {
            if (!double.IsFinite(seconds))
                throw new ArgumentOutOfRangeException(nameof(seconds), seconds, "Exposure must be finite.");
            attempted = true;
            backend.ApplyExposure(seconds);
            var actual = ReadIdle();
            if (actual.Region != original.Region || actual.Capabilities.BinX != original.Capabilities.BinX ||
                actual.Capabilities.BinY != original.Capabilities.BinY)
                throw new InvalidDataException($"Exposure write changed geometry: {actual}.");
            configuration = actual;
            return actual;
        }
        catch (Exception error)
        {
            primary = error;
            throw;
        }
        finally
        {
            try
            {
                if (primary != null && attempted)
                {
                    backend.ApplyExposure(original.ExposureSeconds);
                    backend.ApplyFrameRate(original.FrameRate);
                    var restored = ReadIdle();
                    if (restored.Region != original.Region ||
                        restored.Capabilities.BinX != original.Capabilities.BinX ||
                        restored.Capabilities.BinY != original.Capabilities.BinY)
                        throw new InvalidDataException($"Exposure restoration changed the camera: {restored}.");
                    configuration = restored;
                }
                else if (primary != null && ReadIdle() != original)
                    throw new InvalidDataException("Camera configuration changed during a failed exposure write.");
                state = CameraState.Idle;
            }
            catch (Exception recovery)
            {
                state = CameraState.Faulted;
                if (primary != null) throw new AggregateException(primary, recovery);
                throw;
            }
        }
    }

    public CameraConfiguration SetFrameRate(double framesPerSecond)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(state == CameraState.Closed, this);
            if (state != CameraState.Idle) throw new InvalidOperationException($"Camera is {state}.");
            EnsureStreamingStopped();
            state = CameraState.Configuring;
        }

        var original = configuration;
        bool attempted = false;
        Exception? primary = null;
        try
        {
            if (!double.IsFinite(framesPerSecond) || framesPerSecond <= 0)
                throw new ArgumentOutOfRangeException(nameof(framesPerSecond), framesPerSecond, "FrameRate must be finite and positive.");
            attempted = true;
            backend.ApplyFrameRate(framesPerSecond);
            var actual = ReadIdle();
            if (actual.Region != original.Region || actual.ExposureSeconds != original.ExposureSeconds ||
                actual.Capabilities.BinX != original.Capabilities.BinX ||
                actual.Capabilities.BinY != original.Capabilities.BinY)
                throw new InvalidDataException($"FrameRate write changed geometry or exposure: {actual}.");
            configuration = actual;
            return actual;
        }
        catch (Exception error)
        {
            primary = error;
            throw;
        }
        finally
        {
            try
            {
                if (primary != null && attempted)
                {
                    backend.ApplyFrameRate(original.FrameRate);
                    var restored = ReadIdle();
                    if (restored.Region != original.Region || restored.ExposureSeconds != original.ExposureSeconds)
                        throw new InvalidDataException($"FrameRate restoration changed the camera: {restored}.");
                    configuration = restored;
                }
                else if (primary != null && ReadIdle() != original)
                    throw new InvalidDataException("Camera configuration changed during a failed FrameRate write.");
                state = CameraState.Idle;
            }
            catch (Exception recovery)
            {
                state = CameraState.Faulted;
                if (primary != null) throw new AggregateException(primary, recovery);
                throw;
            }
        }
    }

    public CameraControls ReadControls()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(state == CameraState.Closed, this);
            if (state != CameraState.Idle) throw new InvalidOperationException($"Camera is {state}.");
            EnsureStreamingStopped();
            return backend.ReadControls();
        }
    }

    public CameraConfiguration SetBin(int bin) => SetBin(bin, bin);

    public CameraConfiguration SetBin(int binX, int binY)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(state == CameraState.Closed, this);
            if (state != CameraState.Idle) throw new InvalidOperationException($"Camera is {state}.");
            EnsureStreamingStopped();
            state = CameraState.Configuring;
        }

        var original = configuration;
        Exception? primary = null;
        try
        {
            if (binX < 1) throw new ArgumentOutOfRangeException(nameof(binX), binX, "Binning must be at least 1.");
            if (binY < 1) throw new ArgumentOutOfRangeException(nameof(binY), binY, "Binning must be at least 1.");
            backend.ApplyBinning(binX, binY);
            var actual = ReadIdle();
            if (actual.Capabilities.BinX != binX || actual.Capabilities.BinY != binY)
                throw new InvalidDataException($"Requested binning {binX}x{binY}, camera reported {actual.Capabilities.BinX}x{actual.Capabilities.BinY}.");
            configuration = actual;
            return actual;
        }
        catch (Exception error)
        {
            primary = error;
            throw;
        }
        finally
        {
            try
            {
                if (primary != null)
                {
                    backend.ApplyBinning(original.Capabilities.BinX, original.Capabilities.BinY);
                    backend.ApplyRegion(original.Region);
                    var restored = ReadIdle();
                    if (restored != original)
                        throw new InvalidDataException($"Binning restoration changed the camera: {restored}.");
                    configuration = restored;
                }
                state = CameraState.Idle;
            }
            catch (Exception recovery)
            {
                state = CameraState.Faulted;
                if (primary != null) throw new AggregateException(primary, recovery);
                throw;
            }
        }
    }

    public CameraConfiguration SetGain(int index) =>
        Configure(() => backend.ApplyGain(index), controls => backend.ApplyGain(controls.GainIndex));

    public CameraConfiguration SetReadoutMode(int index) =>
        Configure(() => backend.ApplyReadoutMode(index), controls => backend.ApplyReadoutMode(controls.ReadoutModeIndex));

    public CameraControls SetCooler(bool on)
    {
        Configure(() => backend.ApplyCooler(on), controls => backend.ApplyCooler(controls.CoolerOn));
        return ReadControls();
    }

    private CameraConfiguration Configure(Action apply, Action<CameraControls> restore)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(state == CameraState.Closed, this);
            if (state != CameraState.Idle) throw new InvalidOperationException($"Camera is {state}.");
            EnsureStreamingStopped();
            state = CameraState.Configuring;
        }

        var original = configuration;
        var previous = backend.ReadControls();
        Exception? primary = null;
        try
        {
            apply();
            var actual = ReadIdle();
            configuration = actual;
            return actual;
        }
        catch (Exception error)
        {
            primary = error;
            throw;
        }
        finally
        {
            try
            {
                if (primary != null)
                {
                    restore(previous);
                    var restored = ReadIdle();
                    if (restored.Region != original.Region)
                        throw new InvalidDataException($"Control restoration changed the camera: {restored}.");
                    configuration = restored;
                }
                state = CameraState.Idle;
            }
            catch (Exception recovery)
            {
                state = CameraState.Faulted;
                if (primary != null) throw new AggregateException(primary, recovery);
                throw;
            }
        }
    }

    public CapturedImage Capture(CancellationToken cancellation = default) =>
        WithRegion(null, temporary: false, () => CaptureCurrent(cancellation));

    public CapturedImage CaptureStreaming(CancellationToken cancellation = default)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(state == CameraState.Closed, this);
            if (state != CameraState.Idle) throw new InvalidOperationException($"Camera is {state}.");
            state = CameraState.Capturing;
        }

        Exception? primary = null;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            ICameraFrame frame;
            if (backend.SupportsStreaming)
            {
                if (!backend.IsStreaming)
                    backend.StartStreaming();
                streaming = true;
                frame = backend.WaitStreamingFrame(cancellation);
            }
            else
            {
                frame = backend.Capture(cancellation);
            }
            if (frame.Width != configuration.Region.Width || frame.Height != configuration.Region.Height)
                throw new InvalidDataException("Returned frame dimensions do not match the configured region.");
            return new(configuration, frame);
        }
        catch (Exception error)
        {
            primary = error;
            throw;
        }
        finally
        {
            try
            {
                if (primary != null && (streaming || backend.IsStreaming))
                {
                    backend.StopStreaming();
                    streaming = false;
                }
                if (primary != null)
                {
                    var snapshot = ReadIdle();
                    if (snapshot != configuration)
                        throw new InvalidDataException("Camera configuration changed during capture.");
                    configuration = snapshot;
                }
                state = CameraState.Idle;
            }
            catch (Exception recovery)
            {
                state = CameraState.Faulted;
                if (primary != null) throw new AggregateException(primary, recovery);
                throw;
            }
        }
    }

    public void StopStreaming()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(state == CameraState.Closed, this);
            if (state is CameraState.Configuring or CameraState.Capturing)
                throw new InvalidOperationException($"Camera is {state}.");
            EnsureStreamingStopped();
        }
    }

    public CapturedImage CaptureTemporary(Region region, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        return WithRegion(region, temporary: true, () => CaptureCurrent(cancellation));
    }

    private T WithRegion<T>(Region? requested, bool temporary, Func<T> operation)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(state == CameraState.Closed, this);
            if (state != CameraState.Idle) throw new InvalidOperationException($"Camera is {state}.");
            EnsureStreamingStopped();
            state = CameraState.Configuring;
        }

        var original = configuration;
        bool restore = false;
        Exception? primary = null;
        try
        {
            if (requested is Region target && target != original.Region)
            {
                original.Capabilities.Validate(target);
                if (!original.Capabilities.CanSetRegion)
                    throw new NotSupportedException("Region changes are unavailable in the current camera mode.");
                restore = true; // A failed write may already have changed another coordinate.
                configuration = ApplyAndVerify(target);
                restore = temporary;
            }
            return operation();
        }
        catch (Exception error)
        {
            primary = error;
            throw;
        }
        finally
        {
            try
            {
                if (restore)
                {
                    state = CameraState.Configuring;
                    configuration = ApplyAndVerify(original.Region);
                    if (configuration != original)
                        throw new InvalidDataException($"Camera configuration changed after restoration: {configuration}.");
                }
                else if (primary != null && state == CameraState.Capturing)
                {
                    // Timeouts and cancellation are recoverable only after verified cleanup.
                    if (ReadIdle() != original)
                        throw new InvalidDataException("Camera configuration changed during capture.");
                }
                state = CameraState.Idle;
            }
            catch (Exception recovery)
            {
                state = CameraState.Faulted;
                if (primary != null) throw new AggregateException(primary, recovery);
                throw;
            }
        }
    }

    private CameraConfiguration ReadIdle()
    {
        var snapshot = backend.ReadIdleConfiguration();
        snapshot.Capabilities.Validate(snapshot.Region);
        return snapshot;
    }

    private void EnsureStreamingStopped()
    {
        if (!streaming && !backend.IsStreaming) return;
        backend.StopStreaming();
        streaming = false;
        configuration = ReadIdle();
    }

    private CameraConfiguration ApplyAndVerify(Region target)
    {
        backend.ApplyRegion(target);
        var actual = ReadIdle();
        if (actual.Region != target || actual.Capabilities.BinX != configuration.Capabilities.BinX ||
            actual.Capabilities.BinY != configuration.Capabilities.BinY)
            throw new InvalidDataException($"Requested {target}, camera reported {actual}.");
        return actual;
    }

    private CapturedImage CaptureCurrent(CancellationToken cancellation)
    {
        state = CameraState.Capturing;
        cancellation.ThrowIfCancellationRequested();
        var frame = backend.Capture(cancellation);
        if (frame.Width != configuration.Region.Width || frame.Height != configuration.Region.Height)
            throw new InvalidDataException("Returned frame dimensions do not match the configured region.");
        return new(configuration, frame);
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (state == CameraState.Closed) return;
            if (state is CameraState.Configuring or CameraState.Capturing)
                throw new InvalidOperationException("Cancel the active operation and wait for cleanup before closing.");
            try { EnsureStreamingStopped(); }
            catch
            {
                state = CameraState.Faulted;
                throw;
            }
            state = CameraState.Closed;
        }
        backend.Dispose();
    }
}
