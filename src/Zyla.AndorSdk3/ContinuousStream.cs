using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using static Zyla.AndorSdk3.NativeMethods;
using static Zyla.AndorSdk3.Sdk3Exception;

namespace Zyla.AndorSdk3;

// Long-lived acquisition. A pump keeps SDK buffers moving even when the client is slower
// than the camera. Each waited buffer is copied before it is requeued.
internal sealed class ContinuousStream
{
    private readonly Dictionary<nint, ReadOnlyMemory<byte>> buffers = [];
    private readonly ICameraStream stream;
    private readonly object sync = new();
    private readonly Queue<byte[]> ready = [];
    private readonly int readyLimit;
    private bool started;
    private bool startAttempted;
    private bool stopped;
    private bool stopping;
    private int waitSliceTimeouts;
    private Exception? fault;
    private Thread? pump;
    internal FrameLayout Layout { get; }
    internal bool CleanupSucceeded { get; private set; }
    internal int WaitSliceTimeouts => waitSliceTimeouts;
    internal TimeSpan Timeout { get; init; }

    internal ContinuousStream(ICameraStream stream, FrameLayout layout, int bufferCount)
    {
        layout.Validate();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bufferCount);
        this.stream = stream;
        Layout = layout;
        readyLimit = bufferCount;
        for (int i = 0; i < bufferCount; i++)
        {
            var storage = GC.AllocateArray<byte>(layout.ImageSizeBytes + 7, pinned: true);
            nint address = Marshal.UnsafeAddrOfPinnedArrayElement(storage, 0);
            int offset = (int)(-address & 7);
            buffers.Add(address + offset, storage.AsMemory(offset, layout.ImageSizeBytes));
        }
    }

    internal void Start()
    {
        if (started || stopped)
            throw new InvalidOperationException("This continuous stream has already been used.");
        List<Exception> errors = [];
        try
        {
            foreach (var address in buffers.Keys)
                Check(stream.Queue(address, Layout.ImageSizeBytes), nameof(AT_QueueBuffer));
            startAttempted = true;
            Check(stream.Start(), nameof(AT_Command), "AcquisitionStart");
            started = true;
            pump = new Thread(Pump) { IsBackground = true, Name = "Zyla SDK3 frame pump" };
            pump.Start();
        }
        catch (Exception failure)
        {
            errors.Add(failure);
            StopCore(errors);
            if (errors.Count > 1) throw new AggregateException(errors);
            ExceptionDispatchInfo.Throw(errors[0]);
        }
    }

    internal byte[] WaitCopy(TimeSpan timeout, CancellationToken cancellation)
    {
        long start = Stopwatch.GetTimestamp();
        lock (sync)
        {
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                if (fault != null) ExceptionDispatchInfo.Throw(fault);
                if (ready.Count > 0) return ready.Dequeue();
                if (!started || stopped || stopping)
                    throw new InvalidOperationException("Continuous acquisition is not running.");
                double remainingMs = (timeout - Stopwatch.GetElapsedTime(start)).TotalMilliseconds;
                if (remainingMs <= 0) throw new TimeoutException($"No SDK3 frame within {timeout}.");
                Monitor.Wait(sync, TimeSpan.FromMilliseconds(Math.Min(100, remainingMs)));
            }
        }
    }

    internal void Stop()
    {
        if (stopped) return;
        List<Exception> errors = [];
        StopCore(errors);
        if (errors.Count > 1) throw new AggregateException(errors);
        if (errors.Count == 1) ExceptionDispatchInfo.Throw(errors[0]);
    }

    private void StopCore(List<Exception> errors)
    {
        int priorErrors = errors.Count;
        lock (sync)
        {
            stopping = true;
            Monitor.PulseAll(sync);
        }
        if (pump != null && pump.IsAlive && !pump.Join(TimeSpan.FromSeconds(2)))
            errors.Add(new TimeoutException("SDK3 frame pump did not stop."));
        if (startAttempted)
        {
            try { Check(stream.Stop(), nameof(AT_Command), "AcquisitionStop"); }
            catch (Exception failure) { errors.Add(failure); }
        }
        try { Check(stream.Flush(), nameof(AT_Flush)); }
        catch (Exception failure) { errors.Add(failure); }
        CleanupSucceeded = errors.Count == priorErrors;
        lock (sync)
        {
            stopped = true;
            started = false;
            ready.Clear();
            Monitor.PulseAll(sync);
        }
    }

    private void Pump()
    {
        try
        {
            while (true)
            {
                lock (sync)
                {
                    if (stopping) return;
                }
                nint address;
                int size;
                int rc = stream.Wait(out address, out size, 100);
                if (rc == 13)
                {
                    waitSliceTimeouts++;
                    continue;
                }
                Check(rc, nameof(AT_WaitBuffer));
                if (!buffers.ContainsKey(address) || size != Layout.ImageSizeBytes)
                    throw new InvalidDataException($"Unexpected AT_WaitBuffer address 0x{address:X} or size {size}.");
                // Copy before requeue. The SDK may overwrite the buffer as soon as it is queued again.
                byte[] copy = buffers[address].ToArray();
                Check(stream.Queue(address, Layout.ImageSizeBytes), nameof(AT_QueueBuffer));
                lock (sync)
                {
                    if (stopping) return;
                    if (ready.Count == readyLimit) ready.Dequeue();
                    ready.Enqueue(copy);
                    Monitor.PulseAll(sync);
                }
            }
        }
        catch (Exception failure)
        {
            lock (sync)
            {
                fault = failure;
                Monitor.PulseAll(sync);
            }
        }
    }
}
