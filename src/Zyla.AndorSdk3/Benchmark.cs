using System.Diagnostics;
using static Zyla.AndorSdk3.NativeMethods;
using static Zyla.AndorSdk3.Sdk3Exception;

namespace Zyla.AndorSdk3;

public sealed record BenchmarkResult(CaptureResult LastCapture, BenchmarkMetrics Metrics);

public sealed record BenchmarkMetrics(int FramesReceived, int BufferCount, double FirstFrameMs,
    double HostFps, double MiBPerSecond, double MinIntervalMs, double MeanIntervalMs,
    double MaxIntervalMs, int HostGapsOverOneAndHalfPeriods, int WaitSliceTimeouts,
    long LoopAllocatedBytes, ulong?[]? DeviceTimestampTicks)
{
    internal static BenchmarkMetrics Measure(CaptureRun run, int buffers, double configuredFps)
    {
        long[] arrival = run.ArrivalTimes;
        double msPerTick = 1000.0 / Stopwatch.Frequency;
        double durationMs = (arrival[^1] - arrival[0]) * msPerTick;
        if (arrival.Length < 2 || durationMs <= 0)
            throw new InvalidDataException("Insufficient timing data for a frame rate.");
        double mean = durationMs / (arrival.Length - 1);
        double min = double.MaxValue, max = 0;
        int gaps = 0;
        for (int i = 1; i < arrival.Length; i++)
        {
            double interval = (arrival[i] - arrival[i - 1]) * msPerTick;
            min = Math.Min(min, interval);
            max = Math.Max(max, interval);
            if (interval > 1500 / configuredFps) gaps++;
        }
        double fps = 1000 / mean;
        return new(arrival.Length, buffers, (arrival[0] - run.StartTime) * msPerTick,
            fps, fps * run.LastFrame.Raw.Length / (1024 * 1024), min, mean, max, gaps,
            run.WaitSliceTimeouts, run.LoopAllocatedBytes,
            run.Timestamps.Any(t => t.HasValue) ? run.Timestamps : null);
    }
}

public sealed partial class AndorSdk3Session
{
    /// <summary>Measure full SDK delivery rate without disk I/O or per-frame decoding.</summary>
    public BenchmarkResult BenchmarkContinuous(CancellationToken cancellation = default)
    {
        const int frames = 250, buffers = 10;
        lock (Gate)
        {
            EnsureReady(cancellation);
            return WithContinuousMode(() => Current("CycleMode"), SetCycleMode, () =>
            {
                var run = Acquire(frames, buffers, cancellation, out var settings);
                return new BenchmarkResult(new(run.LastFrame, settings),
                    BenchmarkMetrics.Measure(run, buffers, settings.FrameRate));
            });
        }
    }

    private void SetCycleMode(string value)
    {
        const string name = "CycleMode";
        if (ReadBoolean("CameraAcquiring") || !IsWritable(name))
            throw new InvalidOperationException($"Cannot change CycleMode to {value} in the current state.");
        int count = ReadEnumCount(name);
        for (int index = 0; index < count; index++)
        {
            if (!IsEnumIndexImplemented(name, index) || !IsEnumIndexAvailable(name, index) ||
                ReadEnumLabel(name, index) != value) continue;
            Check(AT_SetEnumString(handle, name, value), nameof(AT_SetEnumString), name, index);
            return;
        }
        throw new InvalidOperationException($"CycleMode={value} is unavailable.");
    }

    internal static T WithContinuousMode<T>(Func<string> read, Action<string> write, Func<T> acquire)
    {
        string original = read();
        if (original == "Continuous") return acquire();
        if (original != "Fixed") throw new NotSupportedException($"Unexpected CycleMode: {original}.");

        Exception? primary = null;
        bool changed = false;
        try
        {
            write("Continuous");
            changed = true;
            if (read() != "Continuous") throw new InvalidOperationException("Continuous mode not confirmed.");
            return acquire();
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
                if (changed || read() != original) write(original);
                if (read() != original) throw new InvalidOperationException("Failed to restore CycleMode.");
            }
            catch (Exception restore) when (primary != null)
            {
                throw new AggregateException(primary, restore);
            }
        }
    }
}
