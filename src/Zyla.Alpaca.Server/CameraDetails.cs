using Zyla.AndorSdk3;

namespace Zyla.Alpaca.Server;

public sealed record CameraDetailsReport(
    DateTimeOffset ObservedUtc,
    string SdkDirectory,
    bool SdkDirectoryExists,
    bool AtcoreFound,
    string ExpectedSerial,
    string? SdkVersion,
    string? LiveSerial,
    bool Opened,
    string? Error,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> Features,
    IReadOnlyList<FeatureInspector.QueryError> QueryErrors)
{
    public int FeatureCount => Features.Count;
    public int ReadableCount => Features.Values.Count(feature => feature.TryGetValue("Readable", out var readable) && readable is true);
    public bool SerialAccepted => string.IsNullOrWhiteSpace(ExpectedSerial) ||
        string.Equals(LiveSerial, ExpectedSerial, StringComparison.Ordinal);
    public bool Healthy => SdkDirectoryExists && AtcoreFound && Opened &&
        !string.IsNullOrWhiteSpace(LiveSerial) && SerialAccepted && QueryErrors.Count == 0;
}

public interface ICameraDetailsReader
{
    CameraDetailsReport Read(string sdkDirectory, string expectedSerial);
}

public sealed class SdkCameraDetailsReader : ICameraDetailsReader
{
    public CameraDetailsReport Read(string sdkDirectory, string expectedSerial)
    {
        string full = Path.GetFullPath(sdkDirectory);
        bool directoryExists = Directory.Exists(full);
        bool atcoreFound = File.Exists(Path.Combine(full, "atcore.dll"));
        if (!directoryExists || !atcoreFound)
        {
            string missing = !directoryExists
                ? $"SDK directory was not found: {full}"
                : $"SDK directory does not contain atcore.dll: {full}";
            return new(DateTimeOffset.UtcNow, full, directoryExists, atcoreFound, expectedSerial,
                null, null, false, missing, new Dictionary<string, IReadOnlyDictionary<string, object?>>(), []);
        }

        try
        {
            using var camera = AndorSdk3Session.Open(full, expectedSerial);
            var inspector = new FeatureInspector(camera);
            var features = inspector.Inspect();
            string liveSerial = features.TryGetValue("SerialNumber", out var serialFeature) &&
                serialFeature.TryGetValue("Value", out var serialValue)
                ? serialValue?.ToString() ?? ""
                : "";
            return new(DateTimeOffset.UtcNow, full, true, true, expectedSerial, camera.SoftwareVersion,
                liveSerial, true, null, ToReadonly(features), inspector.Errors);
        }
        catch (Exception error)
        {
            return new(DateTimeOffset.UtcNow, full, true, true, expectedSerial, null, null, false,
                error.Message, new Dictionary<string, IReadOnlyDictionary<string, object?>>(), []);
        }
    }

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> ToReadonly(
        Dictionary<string, Dictionary<string, object?>> features) =>
        features.ToDictionary(pair => pair.Key, pair => (IReadOnlyDictionary<string, object?>)pair.Value);
}

public sealed class CameraDetailsStore
{
    private readonly Lock gate = new();
    private CameraDetailsReport? last;

    public CameraDetailsReport? Last { get { lock (gate) return last; } }

    public void Store(CameraDetailsReport report)
    {
        lock (gate) last = report;
    }
}
