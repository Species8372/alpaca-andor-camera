using System.Runtime.InteropServices;

namespace Zyla.AndorSdk3.Tests;

public class CaptureQueueTests
{
    private static readonly FrameLayout Layout = new(1, 1, 2, 2, "Mono16", false);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);

    private sealed class Stream : ICameraStream
    {
        public readonly List<string> Calls = [];
        public readonly Queue<nint> Queued = [];
        public int StartError, WaitError, FlushError, FailQueueAt;
        public int Size = 2;
        public bool InvalidAddress;
        public Action? Waiting;
        private int queuedCount;
        private short value;

        public int Queue(nint address, int size)
        {
            Calls.Add("queue");
            Assert.Equal(0, address & 7);
            Assert.Equal(Layout.ImageSizeBytes, size);
            Assert.DoesNotContain(address, Queued);
            if (++queuedCount == FailQueueAt) return 14;
            Queued.Enqueue(address);
            return 0;
        }
        public int Start() { Calls.Add("start"); return StartError; }
        public int Wait(out nint address, out int size, uint timeoutMs)
        {
            Calls.Add("wait");
            Assert.InRange(timeoutMs, 1u, 100u);
            Waiting?.Invoke();
            address = 0;
            size = Size;
            if (WaitError != 0) return WaitError;
            address = Queued.Dequeue();
            Marshal.WriteInt16(address, ++value);
            if (InvalidAddress) address++;
            return 0;
        }
        public int Stop() { Calls.Add("stop"); return 0; }
        public int Flush() { Calls.Add("flush"); return FlushError; }
    }

    [Fact]
    public void RecyclesOnlyCompletedBuffersAndPreservesFinalFrame()
    {
        var stream = new Stream();
        var pool = new CaptureQueue(stream, Layout, 2);
        var run = pool.Run(4, Timeout, default);
        Assert.True(pool.CleanupSucceeded);
        Assert.Equal(4, run.ArrivalTimes.Length);
        Assert.Single(stream.Queued);
        Assert.Equal(new byte[] { 4, 0 }, run.LastFrame.Raw.ToArray());
        Assert.Throws<InvalidOperationException>(() => pool.Run(1, Timeout, default));
        Assert.Equal(new[] { "queue", "queue", "start", "wait", "queue", "wait", "queue",
            "wait", "queue", "wait", "stop", "flush" }, stream.Calls);
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 1)]
    [InlineData(false, 3)]
    public void InvalidReturnsAreNeverRequeued(bool badAddress, int size)
    {
        var stream = new Stream { InvalidAddress = badAddress, Size = size };
        var pool = new CaptureQueue(stream, Layout, 1);
        Assert.Throws<InvalidDataException>(() => pool.Run(2, Timeout, default));
        Assert.Equal(new[] { "queue", "start", "wait", "stop", "flush" }, stream.Calls);
    }

    [Fact]
    public void FlushesPartialQueuesAndStopsFailedStarts()
    {
        var partial = new Stream { FailQueueAt = 2 };
        Assert.Throws<Sdk3Exception>(() => new CaptureQueue(partial, Layout, 2).Run(1, Timeout, default));
        Assert.Equal(new[] { "queue", "queue", "flush" }, partial.Calls);
        var failed = new Stream { StartError = 17 };
        Assert.Throws<Sdk3Exception>(() => new CaptureQueue(failed, Layout, 1).Run(1, Timeout, default));
        Assert.Equal(new[] { "queue", "start", "stop", "flush" }, failed.Calls);
    }

    [Fact]
    public void PreservesAcquisitionAndCleanupErrors()
    {
        var stream = new Stream { WaitError = 100, FlushError = 17 };
        var pool = new CaptureQueue(stream, Layout, 1);
        var failure = Assert.Throws<AggregateException>(() => pool.Run(1, Timeout, default));
        Assert.Equal(new[] { 100, 17 }, failure.InnerExceptions.Cast<Sdk3Exception>().Select(ex => ex.Code));
        Assert.False(pool.CleanupSucceeded);
    }

    [Fact]
    public void CancellationDuringWaitStillStopsAndFlushes()
    {
        using var source = new CancellationTokenSource();
        var stream = new Stream { WaitError = 13, Waiting = source.Cancel };
        var pool = new CaptureQueue(stream, Layout, 1);
        Assert.Throws<OperationCanceledException>(() => pool.Run(1, Timeout, source.Token));
        Assert.Equal(new[] { "queue", "start", "wait", "stop", "flush" }, stream.Calls);
    }

    [Fact]
    public void RepeatedSliceTimeoutsCannotExtendDeadline()
    {
        var stream = new Stream { WaitError = 13 };
        var pool = new CaptureQueue(stream, Layout, 1);
        Assert.Throws<TimeoutException>(() => pool.Run(1, TimeSpan.FromMilliseconds(5), default));
        Assert.True(pool.CleanupSucceeded);
        Assert.Equal(new[] { "stop", "flush" }, stream.Calls.TakeLast(2));
    }
}
