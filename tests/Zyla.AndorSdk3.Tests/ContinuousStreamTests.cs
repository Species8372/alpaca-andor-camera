using System.Runtime.InteropServices;

namespace Zyla.AndorSdk3.Tests;

public class ContinuousStreamTests
{
    private static readonly FrameLayout Layout = new(1, 1, 2, 2, "Mono16", false);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);

    private sealed class Stream : ICameraStream
    {
        private readonly Lock gate = new();
        public readonly List<string> Calls = [];
        public readonly Queue<nint> Queued = [];
        public int StartError, WaitError;
        public int Size = 2;
        public bool InvalidAddress;
        public Action? Waiting;
        private short value;

        public int Queue(nint address, int size)
        {
            lock (gate)
            {
                Calls.Add("queue");
                Assert.Equal(0, address & 7);
                Assert.Equal(Layout.ImageSizeBytes, size);
                Assert.DoesNotContain(address, Queued);
                Queued.Enqueue(address);
                return 0;
            }
        }
        public int Start() { lock (gate) Calls.Add("start"); return StartError; }
        public int Wait(out nint address, out int size, uint timeoutMs)
        {
            Waiting?.Invoke();
            lock (gate)
            {
                Calls.Add("wait");
                Assert.InRange(timeoutMs, 1u, 100u);
                address = 0;
                size = Size;
                if (WaitError != 0) return WaitError;
                if (Queued.Count == 0) return 13;
                address = Queued.Dequeue();
                Marshal.WriteInt16(address, ++value);
                if (InvalidAddress) address++;
                return 0;
            }
        }
        public int Stop() { lock (gate) Calls.Add("stop"); return 0; }
        public int Flush() { lock (gate) Calls.Add("flush"); return 0; }
        public string[] Snapshot() { lock (gate) return [.. Calls]; }
    }

    [Fact]
    public void CopiesEachFrameBeforeRequeueAndStopsCleanly()
    {
        var stream = new Stream();
        var live = new ContinuousStream(stream, Layout, 2);
        live.Start();
        byte[] first = live.WaitCopy(Timeout, default);
        byte[] second = live.WaitCopy(Timeout, default);
        live.Stop();
        Assert.True(live.CleanupSucceeded);
        // The pump may already have dropped earlier copies if this thread starts late.
        Assert.Equal(0, first[1]);
        Assert.Equal(0, second[1]);
        Assert.True(first[0] >= 1);
        Assert.True(second[0] > first[0]);
        string[] calls = stream.Snapshot();
        Assert.Equal("queue", calls[0]);
        Assert.Contains("start", calls);
        Assert.Contains("wait", calls);
        Assert.Equal("flush", calls[^1]);
        Assert.Equal("stop", calls[^2]);
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 1)]
    [InlineData(false, 3)]
    public void InvalidReturnsAreNeverRequeued(bool badAddress, int size)
    {
        var stream = new Stream { InvalidAddress = badAddress, Size = size };
        var live = new ContinuousStream(stream, Layout, 1);
        live.Start();
        Assert.Throws<InvalidDataException>(() => live.WaitCopy(Timeout, default));
        live.Stop();
        string[] calls = stream.Snapshot();
        Assert.DoesNotContain("queue", calls.Skip(1));
        Assert.Equal("stop", calls[^2]);
        Assert.Equal("flush", calls[^1]);
    }

    [Fact]
    public void FailedStartStopsAndFlushes()
    {
        var failed = new Stream { StartError = 17 };
        Assert.Throws<Sdk3Exception>(() => new ContinuousStream(failed, Layout, 1).Start());
        Assert.Equal(new[] { "queue", "start", "stop", "flush" }, failed.Snapshot());
    }

    [Fact]
    public void CancellationDuringWaitLeavesStopToTheCaller()
    {
        using var source = new CancellationTokenSource();
        var stream = new Stream { WaitError = 13, Waiting = source.Cancel };
        var live = new ContinuousStream(stream, Layout, 1);
        live.Start();
        Assert.Throws<OperationCanceledException>(() => live.WaitCopy(Timeout, source.Token));
        live.Stop();
        Assert.True(live.CleanupSucceeded);
        string[] calls = stream.Snapshot();
        Assert.Contains("wait", calls);
        Assert.Equal("stop", calls[^2]);
        Assert.Equal("flush", calls[^1]);
    }
}
