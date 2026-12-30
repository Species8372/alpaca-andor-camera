using System.Diagnostics;
using static Zyla.AndorSdk3.AndorSdk3Session;

namespace Zyla.AndorSdk3.Tests;

public class BenchmarkTests
{
    [Fact]
    public void MeasuresIntervalsRatherThanCountingStartupAsAFrame()
    {
        var frame = new Sdk3Frame(new(1, 1, 2, 2, "Mono16", false), new byte[2], default);
        long second = Stopwatch.Frequency;
        var run = new CaptureRun(frame, [second, 2 * second, 4 * second], [null, null, null], 0, 0, 0);
        var metrics = BenchmarkMetrics.Measure(run, 2, 1);
        Assert.Equal(2.0 / 3, metrics.HostFps, 10);
        Assert.Equal(1000, metrics.FirstFrameMs, 6);
        Assert.Equal(1000, metrics.MinIntervalMs, 6);
        Assert.Equal(1500, metrics.MeanIntervalMs, 6);
        Assert.Equal(2000, metrics.MaxIntervalMs, 6);
        Assert.Equal(1, metrics.HostGapsOverOneAndHalfPeriods);
        Assert.Null(metrics.DeviceTimestampTicks);
    }

    [Fact]
    public void LeavesAnAlreadyContinuousCameraAlone() =>
        Assert.True(WithContinuousMode(() => "Continuous", _ => throw new InvalidOperationException(), () => true));

    [Fact]
    public void RestoresAfterCancellation()
    {
        string mode = "Fixed";
        Assert.Throws<OperationCanceledException>(() => WithContinuousMode<int>(() => mode, v => mode = v, () =>
        {
            Assert.Equal("Continuous", mode);
            throw new OperationCanceledException();
        }));
        Assert.Equal("Fixed", mode);
    }

    [Fact]
    public void RejectsUnconfirmedSwitchBeforeStarting()
    {
        bool started = false;
        Assert.Throws<InvalidOperationException>(() =>
            WithContinuousMode(() => "Fixed", _ => { }, () => started = true));
        Assert.False(started);
    }

    [Fact]
    public void ReportsBothAcquisitionAndRestoreFailure()
    {
        string mode = "Fixed";
        void Write(string value)
        {
            if (value == "Continuous") mode = value;
        }
        var failure = Assert.Throws<AggregateException>(() =>
            WithContinuousMode<int>(() => mode, Write, () => throw new TimeoutException()));
        Assert.Collection(failure.InnerExceptions, e => Assert.IsType<TimeoutException>(e),
            e => Assert.IsType<InvalidOperationException>(e));
    }
}
