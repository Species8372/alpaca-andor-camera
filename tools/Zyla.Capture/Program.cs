using System.Diagnostics;
using System.Text.Json;
using Zyla.AndorSdk3;

bool benchmark = args.Length == 3 && args[2] == "--benchmark";
bool roiCheck = args.Length == 3 && args[2] == "--roi-check";
if (args.Length != 2 && !benchmark && !roiCheck)
{
    Console.Error.WriteLine("Usage: Zyla.Capture <sdk-directory> <expected-serial> [--benchmark | --roi-check]");
    return 2;
}

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };
try
{
    string prefix = roiCheck ? "roi" : benchmark ? "benchmark" : "capture";
    string folder = Path.GetFullPath(Path.Combine("artifacts", $"{prefix}-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}Z"));
    Directory.CreateDirectory(folder);
    if (roiCheck)
    {
        RegionCheck.Run(args[0], args[1], folder, cancellation.Token);
        return 0;
    }
    CaptureResult result;
    BenchmarkMetrics? metrics = null;
    string model, version, cycleBefore, cycleAfter;
    double cpuMs, elapsedMs;
    using (var camera = AndorSdk3Session.Open(args[0], args[1]))
    {
        model = camera.ReadString("CameraModel");
        version = camera.SoftwareVersion;
        cycleBefore = camera.ReadEnumLabel("CycleMode", camera.ReadEnumIndex("CycleMode"));
        using var process = Process.GetCurrentProcess();
        var cpuStart = process.TotalProcessorTime;
        long start = Stopwatch.GetTimestamp();
        if (benchmark)
            (result, metrics) = camera.BenchmarkContinuous(cancellation.Token);
        else
            result = camera.CaptureSingle(cancellation.Token);
        elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        cpuMs = (process.TotalProcessorTime - cpuStart).TotalMilliseconds;
        cycleAfter = camera.ReadEnumLabel("CycleMode", camera.ReadEnumIndex("CycleMode"));
    }

    // Keep conversion and disk I/O outside the camera lifetime.
    var frame = result.Frame;
    using (var raw = File.Open(Path.Combine(folder, "frame.bin"), FileMode.CreateNew, FileAccess.Write))
        raw.Write(frame.Raw.Span);
    ushort[] pixels = new ushort[checked(frame.Layout.Width * frame.Layout.Height)];
    frame.Decode(pixels);
    long sum = 0;
    foreach (var pixel in pixels) sum += pixel;
    var report = new
    {
        CameraModel = model, SerialNumber = args[1], SdkVersion = version,
        CycleModeBefore = cycleBefore, result.Settings, CycleModeAfter = cycleAfter, frame.Layout,
        CaptureElapsedMs = elapsedMs, CaptureProcessCpuMs = cpuMs,
        Benchmark = metrics, CameraDroppedFrames = (int?)null,
        ReturnedBytes = frame.Raw.Length, frame.ReceivedUtc, frame.TimestampTicks,
        Pixels = new { Count = pixels.Length, Min = pixels.Min(), Max = pixels.Max(), Mean = (double)sum / pixels.Length }
    };
    string json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
    using (var sidecar = File.Open(Path.Combine(folder, "frame.json"), FileMode.CreateNew, FileAccess.Write))
    using (var writer = new StreamWriter(sidecar))
        writer.WriteLine(json);
    Console.WriteLine(folder);
    Console.WriteLine(json);
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(error);
    return 1;
}
