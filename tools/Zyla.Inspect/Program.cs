using System.Runtime.InteropServices;
using System.Text.Json;
using Zyla.AndorSdk3;

if (args.Length is < 2 or > 3)
{
    Console.Error.WriteLine("Usage: Zyla.Inspect <SDK directory> <expected serial> [new report.json]");
    return 2;
}

try
{
    Console.WriteLine($"Process: {RuntimeInformation.ProcessArchitecture}, {RuntimeInformation.FrameworkDescription}");
    var observed = DateTimeOffset.UtcNow;
    string reportPath = Path.GetFullPath(args.Length == 3 ? args[2] : $"zyla-{observed:yyyyMMdd-HHmmss-fff}.json");
    if (File.Exists(reportPath)) throw new IOException($"Report already exists: {reportPath}");
    string sdkVersion;
    FeatureInspector inspector;
    Dictionary<string, Dictionary<string, object?>> features;
    using (var camera = AndorSdk3Session.Open(args[0], args[1]))
    {
        sdkVersion = camera.SoftwareVersion;
        inspector = new FeatureInspector(camera);
        features = inspector.Inspect();
    }
    Console.WriteLine("Camera closed and SDK3 finalised.");
    var report = new
    {
        ObservedUtc = observed,
        SdkVersion = sdkVersion,
        SerialNumber = args[1],
        Features = features,
        inspector.Errors
    };
    using var output = new FileStream(reportPath, FileMode.CreateNew, FileAccess.Write);
    JsonSerializer.Serialize(output, report, new JsonSerializerOptions { WriteIndented = true });
    Console.WriteLine($"SDK3 {sdkVersion}, serial {args[1]}. {features.Count} features queried.");
    foreach (string name in new[] { "CameraModel", "FirmwareVersion", "AOIWidth", "AOIHeight",
                                   "PixelEncoding", "AOIStride", "ImageSizeBytes", "CycleMode", "CameraAcquiring" })
        Console.WriteLine($"{name}: {features[name].GetValueOrDefault("Value") ?? "unavailable"}");
    Console.WriteLine($"Report: {reportPath} ({inspector.Errors.Count} SDK query errors)");
    return inspector.Errors.Count == 0 ? 0 : 3;
}
catch (Exception error)
{
    Console.Error.WriteLine(error);
    return 1;
}
