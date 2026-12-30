using System.Text.Json;

namespace Zyla.Alpaca.Server;

public sealed class AlpacaSettings
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly Lock gate = new();
    private readonly string path;
    private string sdkDirectory;
    private string serial;
    private string location;
    private int discoveryPort;

    public AlpacaSettings(string path, string sdkDirectory, string serial, string location, int discoveryPort)
    {
        this.path = path;
        this.sdkDirectory = sdkDirectory;
        this.serial = serial;
        this.location = location;
        this.discoveryPort = discoveryPort;
    }

    public string Path => path;
    public string SdkDirectory { get { lock (gate) return sdkDirectory; } }
    public string Serial { get { lock (gate) return serial; } }
    public string Location { get { lock (gate) return location; } }
    public int DiscoveryPort { get { lock (gate) return discoveryPort; } }

    public static string DefaultPath()
    {
        string? configured = Environment.GetEnvironmentVariable("ZYLA_ALPACA_SETTINGS");
        if (!string.IsNullOrWhiteSpace(configured)) return configured;
        return System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ZylaAlpaca", "settings.json");
    }

    public static AlpacaSettings Load(string path, string sdkDirectory, string serial, string location, int discoveryPort)
    {
        if (!File.Exists(path))
            return new(path, sdkDirectory, serial, location, discoveryPort);

        StoredSettings stored = JsonSerializer.Deserialize<StoredSettings>(File.ReadAllText(path))
            ?? throw new InvalidDataException($"Alpaca settings file is empty: {path}");
        return new(
            path,
            string.IsNullOrWhiteSpace(stored.SdkDirectory) ? sdkDirectory : stored.SdkDirectory,
            string.IsNullOrWhiteSpace(stored.Serial) ? serial : stored.Serial,
            string.IsNullOrWhiteSpace(stored.Location) ? location : stored.Location,
            stored.DiscoveryPort is int port ? port : discoveryPort);
    }

    public void OverrideServer(string? location, int? discoveryPort)
    {
        lock (gate)
        {
            if (!string.IsNullOrWhiteSpace(location)) this.location = location.Trim();
            if (discoveryPort is int port)
            {
                if (port is < 1 or > 65535)
                    throw new ArgumentOutOfRangeException(nameof(discoveryPort), port, "Discovery port must be 1..65535.");
                this.discoveryPort = port;
            }
        }
    }

    public void OverrideCamera(string? sdkDirectory, string? serial)
    {
        lock (gate)
        {
            if (!string.IsNullOrWhiteSpace(sdkDirectory)) this.sdkDirectory = System.IO.Path.GetFullPath(sdkDirectory.Trim());
            if (!string.IsNullOrWhiteSpace(serial)) this.serial = serial.Trim();
        }
    }

    public void SaveServer(string location, int discoveryPort)
    {
        if (string.IsNullOrWhiteSpace(location))
            throw new ArgumentException("Location is required.");
        if (discoveryPort is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(discoveryPort), discoveryPort, "Discovery port must be 1..65535.");
        lock (gate)
        {
            this.location = location.Trim();
            this.discoveryPort = discoveryPort;
            WriteLocked();
        }
    }

    public void SaveCamera(string sdkDirectory, string serial)
    {
        if (string.IsNullOrWhiteSpace(sdkDirectory))
            throw new ArgumentException("SDK directory is required.");
        string full = System.IO.Path.GetFullPath(sdkDirectory.Trim());
        if (!File.Exists(System.IO.Path.Combine(full, "atcore.dll")))
            throw new ArgumentException($"SDK directory does not contain atcore.dll: {full}");
        lock (gate)
        {
            this.sdkDirectory = full;
            this.serial = serial?.Trim() ?? "";
            WriteLocked();
        }
    }

    private void WriteLocked()
    {
        string? directory = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        File.WriteAllText(path, JsonSerializer.Serialize(new StoredSettings
        {
            SdkDirectory = sdkDirectory,
            Serial = serial,
            Location = location,
            DiscoveryPort = discoveryPort
        }, Json));
    }

    private sealed class StoredSettings
    {
        public string? SdkDirectory { get; set; }
        public string? Serial { get; set; }
        public string? Location { get; set; }
        public int? DiscoveryPort { get; set; }
    }
}
