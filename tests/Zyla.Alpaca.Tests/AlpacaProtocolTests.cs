using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Zyla.Alpaca.Server;
using Zyla.Core;

namespace Zyla.Alpaca.Tests;

public class AlpacaProtocolTests : IDisposable
{
    private readonly Host host = new();
    private readonly HttpClient client;

    public AlpacaProtocolTests() => client = host.CreateClient();

    public void Dispose()
    {
        client.Dispose();
        host.Dispose();
    }

    [Fact]
    public async Task ManagementAndDisconnectedErrorsFollowAlpaca()
    {
        var versions = await Get("/management/apiversions");
        Assert.Equal(1, versions.GetProperty("Value")[0].GetInt32());
        var devices = await Get("/management/v1/configureddevices");
        Assert.Equal("Camera", devices.GetProperty("Value")[0].GetProperty("DeviceType").GetString());
        Assert.Equal(0, devices.GetProperty("Value")[0].GetProperty("DeviceNumber").GetInt32());

        var missing = await Get("/api/v1/camera/0/cameraxsize?ClientTransactionID=7");
        Assert.Equal(1031, missing.GetProperty("ErrorNumber").GetInt32());
        Assert.Equal(7u, missing.GetProperty("ClientTransactionID").GetUInt32());

        var variant = await Put("/api/v1/camera/0/connected", ("Connected", "true"), ("ClientTransactionID", "8"));
        Assert.Equal(0, variant.GetProperty("ErrorNumber").GetInt32());
        await WaitConnected();

        var notImplemented = await Get("/api/v1/camera/0/imagearrayvariant");
        Assert.Equal(1024, notImplemented.GetProperty("ErrorNumber").GetInt32());
    }

    [Fact]
    public async Task SetupPagesExposeServerAndCameraConfiguration()
    {
        using var setup = await client.GetAsync("/setup");
        Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
        Assert.Equal("text/html", setup.Content.Headers.ContentType?.MediaType);
        string main = await setup.Content.ReadAsStringAsync();
        Assert.Contains("Andor driver", main);
        Assert.Contains("Zyla Alpaca", main);
        Assert.Contains("/setup/v1/camera/0/setup", main);

        using var cameraSetup = await client.GetAsync("/setup/v1/camera/0/setup");
        Assert.Equal(HttpStatusCode.OK, cameraSetup.StatusCode);
        string cameraPage = await cameraSetup.Content.ReadAsStringAsync();
        Assert.Contains("Andor Zyla 4.2", cameraPage);
        Assert.Contains("Serial number", cameraPage);
        Assert.Contains("SDK directory", cameraPage);
        Assert.Contains("atcore.dll found", cameraPage);
        Assert.Contains("Read camera details", cameraPage);
        Assert.Contains("No camera read has been made", cameraPage);

        using var details = await client.PostAsync("/setup/v1/camera/0/setup",
            new FormUrlEncodedContent([new("Action", "details")]));
        Assert.Equal(HttpStatusCode.OK, details.StatusCode);
        string detailsPage = await details.Content.ReadAsStringAsync();
        Assert.Contains("ZYLA4.2PUSB321D", detailsPage);
        Assert.Contains("CAMERA-TEST", detailsPage);
        Assert.Contains("every queried value was read", detailsPage);
        Assert.Contains("Camera state: disconnected", detailsPage);
        Assert.DoesNotContain("Camera state: reading details", detailsPage);

        using var cleared = await client.PostAsync("/setup/v1/camera/0/setup",
            new FormUrlEncodedContent([new("SdkDirectory", SdkDirectory()), new("Serial", "")]));
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        using var found = await client.PostAsync("/setup/v1/camera/0/setup",
            new FormUrlEncodedContent([new("Action", "details")]));
        Assert.Equal(HttpStatusCode.OK, found.StatusCode);
        string foundPage = await found.Content.ReadAsStringAsync();
        Assert.Contains("FOUND-SERIAL", foundPage);
        Assert.Contains("Use the serial read from the camera", foundPage);
        using var adopted = await client.PostAsync("/setup/v1/camera/0/setup",
            new FormUrlEncodedContent([new("Action", "adopt-serial")]));
        Assert.Equal(HttpStatusCode.OK, adopted.StatusCode);
        string adoptedPage = await adopted.Content.ReadAsStringAsync();
        Assert.Contains("The serial read from the camera was saved", adoptedPage);
        Assert.Contains("FOUND-SERIAL", adoptedPage);
        Assert.DoesNotContain("Use the serial read from the camera", adoptedPage);

        using var missing = await client.GetAsync("/setup/v1/camera/1/setup");
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);

        await Put("/api/v1/camera/0/connected", ("Connected", "true"));
        await WaitConnected();
        using var blocked = await client.PostAsync("/setup/v1/camera/0/setup",
            new FormUrlEncodedContent([new("SdkDirectory", SdkDirectory()), new("Serial", "CAMERA-TEST")]));
        Assert.Equal(HttpStatusCode.BadRequest, blocked.StatusCode);
        Assert.Contains("Disconnect the camera", await blocked.Content.ReadAsStringAsync());
        using var blockedDetails = await client.PostAsync("/setup/v1/camera/0/setup",
            new FormUrlEncodedContent([new("Action", "details")]));
        Assert.Equal(HttpStatusCode.BadRequest, blockedDetails.StatusCode);
        Assert.Contains("Disconnect the camera before reading its details", await blockedDetails.Content.ReadAsStringAsync());
        Assert.Equal(0, (await Put("/api/v1/camera/0/connected", ("Connected", "false"))).GetProperty("ErrorNumber").GetInt32());
        await WaitDisconnected();

        using var saved = await client.PostAsync("/setup",
            new FormUrlEncodedContent([new("Location", "observatory"), new("DiscoveryPort", "32227")]));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Contains("observatory", await saved.Content.ReadAsStringAsync());
        Assert.Equal("observatory", (await Get("/management/v1/description")).GetProperty("Value").GetProperty("Location").GetString());
    }

    private static string SdkDirectory()
    {
        for (var directory = new DirectoryInfo(Directory.GetCurrentDirectory()); directory != null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "atcore.dll")))
                return directory.FullName;

        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        foreach (string candidate in new[]
        {
            Path.Combine(programFiles, "Andor Driver Pack 3"),
            Path.Combine(programFiles, "Andor SDK3")
        })
            if (File.Exists(Path.Combine(candidate, "atcore.dll")))
                return candidate;

        throw new InvalidOperationException("The test needs the SDK directory that contains atcore.dll.");
    }

    [Fact]
    public async Task ExposureRoiAndImageBytesRoundTrip()
    {
        await Put("/api/v1/camera/0/connected", ("Connected", "true"));
        await WaitConnected();
        Assert.Equal(0, (await Put("/api/v1/camera/0/startx", ("StartX", "2"))).GetProperty("ErrorNumber").GetInt32());
        Assert.Equal(0, (await Put("/api/v1/camera/0/starty", ("StartY", "1"))).GetProperty("ErrorNumber").GetInt32());
        Assert.Equal(0, (await Put("/api/v1/camera/0/numx", ("NumX", "4"))).GetProperty("ErrorNumber").GetInt32());
        Assert.Equal(0, (await Put("/api/v1/camera/0/numy", ("NumY", "3"))).GetProperty("ErrorNumber").GetInt32());

        Assert.Equal(2, (await Get("/api/v1/camera/0/maxbinx")).GetProperty("Value").GetInt32());
        Assert.Equal(0, (await Put("/api/v1/camera/0/binx", ("BinX", "2"))).GetProperty("ErrorNumber").GetInt32());
        Assert.Equal(2, (await Get("/api/v1/camera/0/binx")).GetProperty("Value").GetInt32());
        Assert.Equal(1, (await Get("/api/v1/camera/0/biny")).GetProperty("Value").GetInt32());
        Assert.True((await Get("/api/v1/camera/0/canasymmetricbin")).GetProperty("Value").GetBoolean());
        var badBin = await Put("/api/v1/camera/0/binx", ("BinX", "3"));
        Assert.Equal(1025, badBin.GetProperty("ErrorNumber").GetInt32());
        Assert.Equal(0, (await Put("/api/v1/camera/0/binx", ("BinX", "1"))).GetProperty("ErrorNumber").GetInt32());
        Assert.Equal(4, (await Get("/api/v1/camera/0/numx")).GetProperty("Value").GetInt32());
        Assert.Equal(3, (await Get("/api/v1/camera/0/numy")).GetProperty("Value").GetInt32());

        Assert.Equal(1035, (await Get("/api/v1/camera/0/lastexposureduration")).GetProperty("ErrorNumber").GetInt32());
        Assert.Equal(1035, (await Get("/api/v1/camera/0/lastexposurestarttime")).GetProperty("ErrorNumber").GetInt32());
        var started = await Put("/api/v1/camera/0/startexposure", ("Duration", "0.01"), ("Light", "true"), ("ClientTransactionID", "11"));
        Assert.Equal(0, started.GetProperty("ErrorNumber").GetInt32());
        Assert.Equal(11u, started.GetProperty("ClientTransactionID").GetUInt32());
        await WaitReady();
        Assert.Equal(0.01, (await Get("/api/v1/camera/0/lastexposureduration")).GetProperty("Value").GetDouble());
        Assert.Equal("2026-12-30T12:00:00.000", (await Get("/api/v1/camera/0/lastexposurestarttime")).GetProperty("Value").GetString());

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/camera/0/imagearray?ClientTransactionID=12");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/imagebytes"));
        using var response = await client.SendAsync(request);
        Assert.Equal("application/imagebytes", response.Content.Headers.ContentType?.MediaType);
        var payload = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(0, 4)));
        Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(4, 4)));
        Assert.Equal(12u, BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(8, 4)));
        Assert.Equal(44, BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(16, 4)));
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(20, 4)));
        Assert.Equal(8, BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(24, 4)));
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(28, 4)));
        Assert.Equal(4, BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(32, 4)));
        Assert.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(36, 4)));

        // Fake pixels are x + 10*y. ImageBytes stores Y fastest.
        int offset = 44;
        for (int x = 0; x < 4; x++)
        for (int y = 0; y < 3; y++)
        {
            Assert.Equal(x + 10 * y, BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(offset, 2)));
            offset += 2;
        }

        var json = await Get("/api/v1/camera/0/imagearray");
        Assert.Equal(0, json.GetProperty("ErrorNumber").GetInt32());
        Assert.Equal(2, json.GetProperty("Type").GetInt32());
        Assert.Equal(2, json.GetProperty("Rank").GetInt32());
        Assert.Equal(12, json.GetProperty("Value")[2][1].GetInt32());
        Assert.Equal(4, (await Get("/api/v1/camera/0/numx")).GetProperty("Value").GetInt32());
        Assert.Equal(3, (await Get("/api/v1/camera/0/numy")).GetProperty("Value").GetInt32());
        Assert.Equal(0, (await Put("/api/v1/camera/0/numx", ("NumX", "8"))).GetProperty("ErrorNumber").GetInt32());
        Assert.Equal(8, (await Get("/api/v1/camera/0/numx")).GetProperty("Value").GetInt32());

        var again = await Put("/api/v1/camera/0/startexposure", ("Duration", "0.01"), ("Light", "true"));
        Assert.Equal(0, again.GetProperty("ErrorNumber").GetInt32());
        await WaitReady();
        Assert.Equal(8, (await Get("/api/v1/camera/0/numx")).GetProperty("Value").GetInt32());
        Assert.Equal(3, (await Get("/api/v1/camera/0/numy")).GetProperty("Value").GetInt32());

        var gains = await Get("/api/v1/camera/0/gains");
        Assert.Equal(3, gains.GetProperty("Value").GetArrayLength());
        Assert.Equal(1024, (await Get("/api/v1/camera/0/gainmin")).GetProperty("ErrorNumber").GetInt32());
        Assert.Equal(0, (await Put("/api/v1/camera/0/gain", ("Gain", "2"))).GetProperty("ErrorNumber").GetInt32());
        Assert.Equal(2, (await Get("/api/v1/camera/0/gain")).GetProperty("Value").GetInt32());
        Assert.Equal(65535, (await Get("/api/v1/camera/0/maxadu")).GetProperty("Value").GetInt32());
        Assert.Equal(0, (await Put("/api/v1/camera/0/readoutmode", ("ReadoutMode", "0"))).GetProperty("ErrorNumber").GetInt32());
        Assert.Equal(0, (await Get("/api/v1/camera/0/readoutmode")).GetProperty("Value").GetInt32());
        Assert.Equal(0, (await Put("/api/v1/camera/0/cooleron", ("CoolerOn", "true"))).GetProperty("ErrorNumber").GetInt32());
        Assert.True((await Get("/api/v1/camera/0/cooleron")).GetProperty("Value").GetBoolean());

        Assert.Equal(0, (await Put("/api/v1/camera/0/connected", ("Connected", "false"))).GetProperty("ErrorNumber").GetInt32());
        await WaitDisconnected();
        Assert.Equal(0, (await Put("/api/v1/camera/0/connected", ("Connected", "true"))).GetProperty("ErrorNumber").GetInt32());
        await WaitConnected();
        Assert.Equal(1035, (await Get("/api/v1/camera/0/lastexposureduration")).GetProperty("ErrorNumber").GetInt32());
        Assert.Equal(1035, (await Get("/api/v1/camera/0/lastexposurestarttime")).GetProperty("ErrorNumber").GetInt32());
    }

    private async Task WaitConnected()
    {
        for (int i = 0; i < 100; i++)
        {
            if ((await Get("/api/v1/camera/0/connected")).GetProperty("Value").GetBoolean()) return;
            await Task.Delay(20);
        }
        throw new TimeoutException("Camera did not connect.");
    }

    private async Task WaitDisconnected()
    {
        for (int i = 0; i < 100; i++)
        {
            if (!(await Get("/api/v1/camera/0/connected")).GetProperty("Value").GetBoolean()) return;
            await Task.Delay(20);
        }
        throw new TimeoutException("Camera did not disconnect.");
    }

    private async Task WaitReady()
    {
        for (int i = 0; i < 100; i++)
        {
            if ((await Get("/api/v1/camera/0/imageready")).GetProperty("Value").GetBoolean()) return;
            await Task.Delay(20);
        }
        throw new TimeoutException("ImageReady did not become true.");
    }

    private async Task<JsonElement> Get(string path)
    {
        using var response = await client.GetAsync(path);
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    private async Task<JsonElement> Put(string path, params (string Key, string Value)[] values)
    {
        using var response = await client.PutAsync(path, new FormUrlEncodedContent(values.Select(v => new KeyValuePair<string, string>(v.Key, v.Value))));
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    public sealed class Host : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            Environment.SetEnvironmentVariable("ZYLA_ALPACA_NO_DISCOVERY", "1");
            string settingsPath = Path.Combine(Path.GetTempPath(), "ZylaAlpacaTests", Guid.NewGuid().ToString("N"), "settings.json");
            Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
            File.WriteAllText(settingsPath, """{"Serial":"CAMERA-TEST"}""");
            Environment.SetEnvironmentVariable("ZYLA_ALPACA_SETTINGS", settingsPath);
            builder.UseSetting("urls", "http://127.0.0.1:0");
            builder.ConfigureServices(services =>
            {
                var existing = services.Where(d => d.ServiceType == typeof(ICameraFactory) ||
                    d.ServiceType == typeof(ICameraDetailsReader) ||
                    d.ServiceType == typeof(AlpacaCamera) ||
                    d.ImplementationType == typeof(DiscoveryService)).ToList();
                foreach (var descriptor in existing) services.Remove(descriptor);
                services.AddSingleton<ICameraFactory, FakeFactory>();
                services.AddSingleton<ICameraDetailsReader, FakeDetailsReader>();
                services.AddSingleton<AlpacaCamera>();
            });
        }
    }

    private sealed class FakeFactory : ICameraFactory
    {
        public CameraController Open() => new(new FakeDevice());
    }

    private sealed class FakeDetailsReader : ICameraDetailsReader
    {
        public CameraDetailsReport Read(string sdkDirectory, string expectedSerial)
        {
            string liveSerial = string.IsNullOrWhiteSpace(expectedSerial) ? "FOUND-SERIAL" : expectedSerial;
            return new(
                DateTimeOffset.UtcNow, sdkDirectory, true, true, expectedSerial, "3.15.30092.0",
                liveSerial, true, null,
                new Dictionary<string, IReadOnlyDictionary<string, object?>>
                {
                    ["CameraModel"] = new Dictionary<string, object?> { ["Implemented"] = true, ["Readable"] = true, ["Value"] = "ZYLA4.2PUSB321D" },
                    ["SerialNumber"] = new Dictionary<string, object?> { ["Implemented"] = true, ["Readable"] = true, ["Value"] = liveSerial }
                },
                []);
        }
    }

    private sealed class FakeDevice : ICameraBackend
    {
        private CameraConfiguration current = new(new(16, 16, 1, 1, 4, 2, 2, true), new(0, 0, 16, 16), 0.01, 50);
        public CameraConfiguration ReadIdleConfiguration() => current;
        public CameraLimits ReadLimits() => new(0.001, 1, 6.5, 6.5, "CIS2020", gain == 2 ? 65535 : 4095, modes[readout], [1, 2]);
        public CameraControls ReadControls() => new(["12-bit (high well capacity)", "12-bit (low noise)", "16-bit (low noise & high well capacity)"], gain, modes, readout, cooler);
        public double ReadSensorTemperature() => 21;
        public void ApplyRegion(Region region) => current = current with { Region = region };
        public void ApplyExposure(double seconds) => current = current with { ExposureSeconds = seconds };
        public void ApplyFrameRate(double framesPerSecond) => current = current with { FrameRate = framesPerSecond };
        public void ApplyGain(int index) => gain = index;
        public void ApplyReadoutMode(int index) => readout = index;
        public void ApplyCooler(bool on) => cooler = on;
        public void ApplyBinning(int binX, int binY)
        {
            var capabilities = current.Capabilities with { BinX = binX, BinY = binY };
            int width = Math.Min(current.Region.Width, capabilities.SensorWidth / binX);
            int height = Math.Min(current.Region.Height, capabilities.SensorHeight / binY);
            current = current with
            {
                Capabilities = capabilities,
                Region = current.Region with { Width = width, Height = height }
            };
        }
        private int gain, readout;
        private bool cooler;
        private readonly string[] modes = ["Top Down Simultaneous", "Centre Out Simultaneous"];
        public ICameraFrame Capture(CancellationToken cancellation) => new FakeFrame(current.Region.Width, current.Region.Height);
        public DateTimeOffset? ExposureStartUtc(ICameraFrame frame) =>
            new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        public void Dispose() { }
    }

    private sealed record FakeFrame(int Width, int Height) : ICameraFrame
    {
        public DateTimeOffset ReceivedUtc => DateTimeOffset.UtcNow;
        public void Decode(Span<ushort> destination)
        {
            for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
                destination[y * Width + x] = (ushort)(x + 10 * y);
        }
    }
}
