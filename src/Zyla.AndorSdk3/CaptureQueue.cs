using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using static Zyla.AndorSdk3.NativeMethods;
using static Zyla.AndorSdk3.Sdk3Exception;

namespace Zyla.AndorSdk3;

internal interface ICameraStream
{
    int Queue(nint address, int size);
    int Start();
    int Wait(out nint address, out int size, uint timeoutMs);
    int Stop();
    int Flush();
}

internal sealed class CameraStream(int handle) : ICameraStream
{
    public int Queue(nint address, int size) => AT_QueueBuffer(handle, address, size);
    public int Start() => AT_Command(handle, "AcquisitionStart");
    public int Wait(out nint address, out int size, uint timeoutMs)
    {
        int rc = AT_WaitBuffer(handle, out address, out size, timeoutMs);
        return rc;
    }
    public int Stop()
    {
        int rc = AT_Command(handle, "AcquisitionStop");
        // A fixed cycle can already have completed. Never mask a failed stop on a running camera.
        if (rc == 5 && AT_GetBool(handle, "CameraAcquiring", out int running) == 0 && running == 0)
            return 0;
        return rc;
    }
    public int Flush() => AT_Flush(handle);
}

internal sealed record CaptureRun(Sdk3Frame LastFrame, long[] ArrivalTimes, ulong?[] Timestamps,
    long StartTime, long LoopAllocatedBytes, int WaitSliceTimeouts);

// A single acquisition owns this pool. Only the final frame escapes, never recycled.
internal sealed class CaptureQueue
{
    private readonly Dictionary<nint, ReadOnlyMemory<byte>> buffers = [];
    private readonly FrameLayout layout;
    private readonly ICameraStream stream;
    private bool used;
    private int waitSliceTimeouts;
    internal bool CleanupSucceeded { get; private set; }

    internal CaptureQueue(ICameraStream stream, FrameLayout layout, int bufferCount)
    {
        layout.Validate();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bufferCount);
        this.stream = stream;
        this.layout = layout;
        for (int i = 0; i < bufferCount; i++)
        {
            // Allocate on the pinned object heap. The session roots this queue until
            // stop/flush or SDK teardown, even on a partially successful enqueue.
            var storage = GC.AllocateArray<byte>(layout.ImageSizeBytes + 7, pinned: true);
            nint address = Marshal.UnsafeAddrOfPinnedArrayElement(storage, 0);
            int offset = (int)(-address & 7);
            buffers.Add(address + offset, storage.AsMemory(offset, layout.ImageSizeBytes));
        }
    }

    internal CaptureRun Run(int frameCount, TimeSpan timeout, CancellationToken cancellation)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameCount);
        if (Interlocked.Exchange(ref used, true))
            throw new InvalidOperationException("This acquisition pool has already been used.");
        var arrivals = new long[frameCount];
        var ticks = new ulong?[frameCount];
        bool startAttempted = false;
        CaptureRun? result = null;
        List<Exception> errors = [];
        try
        {
            cancellation.ThrowIfCancellationRequested();
            foreach (var address in buffers.Keys)
                Check(stream.Queue(address, layout.ImageSizeBytes), nameof(AT_QueueBuffer));

            cancellation.ThrowIfCancellationRequested();
            startAttempted = true;
            long startTime = Stopwatch.GetTimestamp();
            Check(stream.Start(), nameof(AT_Command), "AcquisitionStart");
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < frameCount; i++)
            {
                nint address = Wait(timeout, cancellation);
                arrivals[i] = Stopwatch.GetTimestamp();
                var raw = buffers[address];
                if (i == frameCount - 1)
                {
                    long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                    var frame = new Sdk3Frame(layout, raw, DateTimeOffset.UtcNow);
                    ticks[i] = frame.TimestampTicks;
                    result = new(frame, arrivals, ticks, startTime, allocated, waitSliceTimeouts);
                    break;
                }
                if (layout.MetadataEnabled)
                    ticks[i] = layout.LocatePixels(raw.Span).Ticks;
                Check(stream.Queue(address, layout.ImageSizeBytes), nameof(AT_QueueBuffer));
            }
        }
        catch (Exception failure) { errors.Add(failure); }
        finally
        {
            int priorErrors = errors.Count;
            if (startAttempted)
            {
                try { Check(stream.Stop(), nameof(AT_Command), "AcquisitionStop"); }
                catch (Exception failure) { errors.Add(failure); }
            }
            try { Check(stream.Flush(), nameof(AT_Flush)); }
            catch (Exception failure) { errors.Add(failure); }
            CleanupSucceeded = errors.Count == priorErrors;
        }
        if (errors.Count > 1) throw new AggregateException(errors);
        if (errors.Count == 1) ExceptionDispatchInfo.Throw(errors[0]);
        return result!;
    }

    private nint Wait(TimeSpan timeout, CancellationToken cancellation)
    {
        long start = Stopwatch.GetTimestamp();
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            double remainingMs = (timeout - Stopwatch.GetElapsedTime(start)).TotalMilliseconds;
            if (remainingMs <= 0) throw new TimeoutException($"No SDK3 frame within {timeout}.");
            uint slice = (uint)Math.Min(100, Math.Ceiling(remainingMs));
            int rc = stream.Wait(out nint address, out int size, slice);
            if (rc == 13)
            {
                waitSliceTimeouts++;
                continue; // The monotonic deadline above bounds all retries.
            }
            Check(rc, nameof(AT_WaitBuffer));
            if (!buffers.ContainsKey(address) || size != layout.ImageSizeBytes)
                throw new InvalidDataException($"Unexpected AT_WaitBuffer address 0x{address:X} or size {size}.");
            return address;
        }
    }
}
