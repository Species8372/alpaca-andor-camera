using Zyla.Alpaca.Server;

var builder = WebApplication.CreateBuilder(args);
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.PropertyNamingPolicy = null);
string sdk = Arg(args, "--sdk") ?? FindSdkDirectory();
string serial = Arg(args, "--serial") ?? "";
int port = int.TryParse(Arg(args, "--port"), out int parsed) ? parsed : 32323;
int discoveryPort = int.TryParse(Arg(args, "--discovery-port"), out int parsedDiscovery) ? parsedDiscovery : 32227;
bool discovery = !args.Contains("--no-discovery", StringComparer.OrdinalIgnoreCase) &&
    Environment.GetEnvironmentVariable("ZYLA_ALPACA_NO_DISCOVERY") != "1";
string uniqueId = LoadUniqueId();
var settings = AlpacaSettings.Load(AlpacaSettings.DefaultPath(), sdk, serial, "local", discoveryPort);
settings.OverrideCamera(Arg(args, "--sdk"), Arg(args, "--serial"));
if (Arg(args, "--discovery-port") != null) settings.OverrideServer(null, discoveryPort);

builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
builder.Services.AddSingleton(new ServerOptions(uniqueId, port, discovery));
builder.Services.AddSingleton(settings);
builder.Services.AddSingleton<ICameraFactory, SdkCameraFactory>();
builder.Services.AddSingleton<ICameraDetailsReader, SdkCameraDetailsReader>();
builder.Services.AddSingleton<CameraDetailsStore>();
builder.Services.AddSingleton<AlpacaCamera>();
if (discovery) builder.Services.AddHostedService(_ => new DiscoveryService(port, settings.DiscoveryPort));

var app = builder.Build();
var camera = app.Services.GetRequiredService<AlpacaCamera>();
var options = app.Services.GetRequiredService<ServerOptions>();
var detailsReader = app.Services.GetRequiredService<ICameraDetailsReader>();
var detailsStore = app.Services.GetRequiredService<CameraDetailsStore>();
settings = app.Services.GetRequiredService<AlpacaSettings>();
int serverTransaction = 0;

app.MapGet("/setup", () => SetupPages.Server(options, settings));
app.MapPost("/setup", async (HttpRequest request) =>
{
    var form = await request.ReadFormAsync();
    try
    {
        if (!int.TryParse(SetupPages.FormValue(form, "DiscoveryPort"), out int savedPort))
            throw new ArgumentException("Discovery port must be an integer.");
        settings.SaveServer(SetupPages.FormValue(form, "Location") ?? "", savedPort);
        return SetupPages.Server(options, settings, "Server settings saved. Restart the server to use a new discovery port.");
    }
    catch (Exception error)
    {
        return SetupPages.Server(options, settings, error.Message, StatusCodes.Status400BadRequest);
    }
});
app.MapGet("/setup/v1/camera/{device:int}/setup", (int device) =>
    device == 0 ? SetupPages.Camera(options, settings, camera, detailsStore.Last) : Results.Text("Camera device does not exist.", statusCode: 400));
app.MapPost("/setup/v1/camera/{device:int}/setup", async (int device, HttpRequest request) =>
{
    if (device != 0) return Results.Text("Camera device does not exist.", statusCode: 400);
    var form = await request.ReadFormAsync();
    if (string.Equals(SetupPages.FormValue(form, "Action"), "details", StringComparison.Ordinal))
    {
        if (!camera.TryBeginDetailsRead())
            return SetupPages.Camera(options, settings, camera, detailsStore.Last,
                "Disconnect the camera before reading its details.", StatusCodes.Status400BadRequest);
        CameraDetailsReport report;
        try { report = detailsReader.Read(settings.SdkDirectory, settings.Serial); }
        finally { camera.EndDetailsRead(); }
        detailsStore.Store(report);
        string message = report.Healthy
            ? "Camera details read. The camera was opened and closed without changing settings."
            : report.Error ?? "Camera details were incomplete.";
        return SetupPages.Camera(options, settings, camera, report, message,
            report.Healthy ? StatusCodes.Status200OK : StatusCodes.Status400BadRequest);
    }
    if (string.Equals(SetupPages.FormValue(form, "Action"), "adopt-serial", StringComparison.Ordinal))
    {
        if (camera.Connected || camera.Connecting || camera.ReadingDetails)
            return SetupPages.Camera(options, settings, camera, detailsStore.Last,
                "Disconnect the camera before changing these settings.", StatusCodes.Status400BadRequest);
        string? liveSerial = detailsStore.Last?.LiveSerial;
        if (string.IsNullOrWhiteSpace(liveSerial))
            return SetupPages.Camera(options, settings, camera, detailsStore.Last,
                "Read the camera details before using the serial from the camera.", StatusCodes.Status400BadRequest);
        try
        {
            settings.SaveCamera(settings.SdkDirectory, liveSerial);
            return SetupPages.Camera(options, settings, camera, detailsStore.Last,
                "The serial read from the camera was saved. The next connection uses this serial.");
        }
        catch (Exception error)
        {
            return SetupPages.Camera(options, settings, camera, detailsStore.Last, error.Message, StatusCodes.Status400BadRequest);
        }
    }
    if (camera.Connected || camera.Connecting || camera.ReadingDetails)
        return SetupPages.Camera(options, settings, camera, detailsStore.Last,
            "Disconnect the camera before changing these settings.", StatusCodes.Status400BadRequest);
    try
    {
        settings.SaveCamera(SetupPages.FormValue(form, "SdkDirectory") ?? "", SetupPages.FormValue(form, "Serial") ?? "");
        return SetupPages.Camera(options, settings, camera, detailsStore.Last, "Camera settings saved. The next connection uses these values.");
    }
    catch (Exception error)
    {
        return SetupPages.Camera(options, settings, camera, detailsStore.Last, error.Message, StatusCodes.Status400BadRequest);
    }
});

app.MapGet("/management/apiversions", (HttpRequest request) =>
    Json(request, new[] { 1 }));
app.MapGet("/management/v1/description", (HttpRequest request) =>
    Json(request, new
    {
        ServerName = ServerIdentity.ServerName,
        Manufacturer = ServerIdentity.Manufacturer,
        ManufacturerVersion = ServerIdentity.Version,
        Location = settings.Location
    }));
app.MapGet("/management/v1/configureddevices", (HttpRequest request) =>
    Json(request, new[]
    {
        new { DeviceName = "Andor Zyla 4.2", DeviceType = "Camera", DeviceNumber = 0, UniqueID = uniqueId }
    }));

app.MapMethods("/api/v1/camera/{device:int}/{member}", ["GET", "PUT"], async (HttpContext context, int device, string member) =>
{
    if (device != 0) return Results.Text("Camera device does not exist.", statusCode: 400);
    member = member.ToLowerInvariant();
    var started = System.Diagnostics.Stopwatch.GetTimestamp();
    var form = HttpMethods.IsPut(context.Request.Method) ? await ReadForm(context.Request) : null;
    uint clientTransaction = Transaction(context.Request, form);
    uint server = (uint)Interlocked.Increment(ref serverTransaction);
    bool imageBytes = member == "imagearray" &&
        context.Request.Headers.Accept.Any(value => value?.Contains("application/imagebytes", StringComparison.OrdinalIgnoreCase) == true);
    IResult Finish(IResult result, string detail)
    {
        if (AlpacaTrace.Enabled)
        {
            string extra = "";
            if (form != null)
            {
                extra = string.Join("&", form
                    .Where(pair => pair.Key is "Duration" or "Light" or "StartX" or "StartY" or "NumX" or "NumY" or "Connected")
                    .Select(pair => pair.Key + "=" + pair.Value));
            }
            double ms = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            AlpacaTrace.Write($"{context.Request.Method} {member} imageBytes={imageBytes} {detail} {ms:F3}ms {extra}".Trim());
        }
        return result;
    }

    try
    {
        object? value = null;
        if (imageBytes)
        {
            var payload = ImageBytes.Success(clientTransaction, server, camera.RequireImage());
            return Finish(Results.Bytes(payload, "application/imagebytes"), $"bytes={payload.Length}");
        }

        if (form == null)
            value = camera.Get(member);
        else if (IsMethod(member)) camera.Invoke(member, form);
        else camera.Put(member, form);

        if (member == "imagearray")
        {
            return Finish(Results.Json(new
            {
                Value = value,
                Type = 2,
                Rank = 2,
                ClientTransactionID = clientTransaction,
                ServerTransactionID = server,
                ErrorNumber = 0,
                ErrorMessage = ""
            }), "json-image");
        }

        string detail = member is "imageready" or "camerastate" or "connected" ? $"value={value}" : "ok";
        return Finish(Results.Json(new
        {
            Value = value,
            ClientTransactionID = clientTransaction,
            ServerTransactionID = server,
            ErrorNumber = 0,
            ErrorMessage = ""
        }), detail);
    }
    catch (AlpacaException error)
    {
        if (imageBytes)
            return Finish(Results.Bytes(ImageBytes.Failure(clientTransaction, server, error.Number, error.Message), "application/imagebytes"), $"error={error.Number}");
        return Finish(Results.Json(new
        {
            ClientTransactionID = clientTransaction,
            ServerTransactionID = server,
            ErrorNumber = error.Number,
            ErrorMessage = error.Message
        }), $"error={error.Number}");
    }
});

app.MapFallback(() => Results.Text("Unsupported Alpaca path.", statusCode: 400));
app.Lifetime.ApplicationStopping.Register(camera.Dispose);
app.Run();

static IResult Json(HttpRequest request, object value) => Results.Json(new
{
    Value = value,
    ClientTransactionID = Transaction(request),
    ServerTransactionID = 1u,
    ErrorNumber = 0,
    ErrorMessage = ""
});

static bool IsMethod(string member) =>
    member is "connect" or "disconnect" or "startexposure" or "abortexposure" or "stopexposure" or "action" or "commandblind" or "commandbool" or "commandstring" or "pulseguide";

static async Task<Dictionary<string, string>> ReadForm(HttpRequest request)
{
    var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var pair in request.Query)
        values[pair.Key] = pair.Value.ToString();
    if (request.HasFormContentType)
    {
        var form = await request.ReadFormAsync();
        foreach (var pair in form)
            values[pair.Key] = pair.Value.ToString();
    }
    return values;
}

static uint Transaction(HttpRequest request, IReadOnlyDictionary<string, string>? form = null)
{
    if (form != null && form.TryGetValue("ClientTransactionID", out string? body) &&
        uint.TryParse(body, out uint fromBody))
        return fromBody;
    return uint.TryParse(request.Query["ClientTransactionID"], out uint value) ? value : 0;
}

static string? Arg(string[] args, string name)
{
    int index = Array.FindIndex(args, value => value.Equals(name, StringComparison.OrdinalIgnoreCase));
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}

static string FindSdkDirectory()
{
    foreach (string candidate in SdkDirectoryCandidates())
    {
        if (string.IsNullOrWhiteSpace(candidate)) continue;
        string full = Path.GetFullPath(candidate);
        if (HasX64Atcore(full)) return full;
    }

    string driverPack = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Andor Driver Pack 3");
    throw new InvalidOperationException(
        "Pass --sdk with the directory that contains the 64-bit atcore.dll. " +
        $"The default Driver Pack directory is {driverPack}.");
}

static IEnumerable<string> SdkDirectoryCandidates()
{
    for (var directory = new DirectoryInfo(Directory.GetCurrentDirectory()); directory != null; directory = directory.Parent)
        yield return directory.FullName;

    string settingsPath = AlpacaSettings.DefaultPath();
    if (File.Exists(settingsPath))
    {
        string? stored = null;
        try { stored = AlpacaSettings.Load(settingsPath, "", "", "local", 32227).SdkDirectory; }
        catch (Exception) { }
        if (!string.IsNullOrWhiteSpace(stored)) yield return stored;
    }

    string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    yield return Path.Combine(programFiles, "Andor Driver Pack 3");
    yield return Path.Combine(programFiles, "Andor SDK3");
}

static bool HasX64Atcore(string directory)
{
    string path = Path.Combine(directory, "atcore.dll");
    if (!File.Exists(path)) return false;
    try
    {
        using FileStream stream = File.OpenRead(path);
        using BinaryReader reader = new(stream);
        if (reader.ReadUInt16() != 0x5A4D) return false;
        stream.Position = 0x3C;
        int pe = reader.ReadInt32();
        if (pe < 0 || pe > stream.Length - 6) return false;
        stream.Position = pe;
        if (reader.ReadUInt32() != 0x00004550) return false;
        return reader.ReadUInt16() == 0x8664;
    }
    catch (Exception)
    {
        return false;
    }
}

static string LoadUniqueId()
{
    string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZylaAlpaca");
    Directory.CreateDirectory(directory);
    string path = Path.Combine(directory, "camera-0.id");
    if (File.Exists(path)) return File.ReadAllText(path).Trim();
    string id = Guid.NewGuid().ToString("N");
    File.WriteAllText(path, id);
    return id;
}

public partial class Program;
