using System.Net;
using System.Text;

namespace Zyla.Alpaca.Server;

public static class SetupPages
{
    public static IResult Server(ServerOptions options, AlpacaSettings settings, string? message = null, int status = 200) =>
        Html(status, "Zyla Alpaca setup", $"""
            <h1>Zyla Alpaca setup</h1>
            {Notice(message)}
            <p>Manufacturer: {Encode(ServerIdentity.Manufacturer)}</p>
            <p>Server: {Encode(ServerIdentity.ServerName)}</p>
            <p>Version: {Encode(ServerIdentity.Version)}</p>
            <p>Alpaca port: {options.Port}</p>
            <p>Discovery: {(options.Discovery ? "enabled" : "disabled")}</p>
            <p><a href="/setup/v1/camera/0/setup">Andor Zyla 4.2 camera setup</a></p>
            <form method="post" action="/setup">
              <label>Location <input name="Location" value="{Encode(settings.Location)}"></label>
              <label>Discovery port <input name="DiscoveryPort" value="{settings.DiscoveryPort}"></label>
              <button type="submit">Save</button>
            </form>
            <p>A saved discovery port is used the next time this server starts.</p>
            """);

    public static IResult Camera(ServerOptions options, AlpacaSettings settings, AlpacaCamera camera,
        CameraDetailsReport? details = null, string? message = null, int status = 200)
    {
        string state = camera.ReadingDetails ? "reading details" : camera.Connecting ? "connecting" : camera.Connected ? "connected" : "disconnected";
        string disabled = camera.Connected || camera.Connecting || camera.ReadingDetails ? " disabled" : "";
        return Html(status, "Andor Zyla 4.2 setup", $"""
            <h1>Andor Zyla 4.2 setup</h1>
            {Notice(message)}
            <p><a href="/setup">Server setup</a></p>
            <p>Device: Andor Zyla 4.2</p>
            <p>Unique ID: {Encode(options.UniqueId)}</p>
            <p>Camera state: {state}</p>
            <p>Gain, cooling, exposure, binning and ROI are controlled by the imaging application.</p>
            <form method="post" action="/setup/v1/camera/0/setup">
              <label>SDK directory <input name="SdkDirectory" value="{Encode(settings.SdkDirectory)}"{disabled}></label>
              <label>Serial number <input name="Serial" value="{Encode(settings.Serial)}"{disabled}></label>
              <button type="submit"{disabled}>Save</button>
            </form>
            <p>Leave the serial empty to use the camera SDK3 finds. Disconnect the camera before changing the SDK directory or serial number. The next connection uses the saved values.</p>
            {DriverFiles(settings)}
            <form method="post" action="/setup/v1/camera/0/setup">
              <input type="hidden" name="Action" value="details">
              <button type="submit"{disabled}>Read camera details</button>
            </form>
            <p>This check opens the camera, reads its current values, and closes it again. It does not change camera settings. Disconnect the imaging application first.</p>
            {AdoptSerial(settings, details, disabled)}
            {Details(details)}
            """);
    }

    public static string? FormValue(IFormCollection form, string name) =>
        form.TryGetValue(name, out var value) ? value.ToString() : null;

    private static IResult Html(int status, string title, string body) =>
        Results.Content($$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width, initial-scale=1">
              <title>{{Encode(title)}}</title>
              <style>
                body { font-family: sans-serif; max-width: 58rem; margin: 2rem auto; padding: 0 1rem; line-height: 1.4; }
                label { display: block; margin: 0.8rem 0; }
                input { display: block; width: 100%; margin-top: 0.3rem; padding: 0.4rem; }
                button { margin-top: 0.6rem; padding: 0.4rem 0.8rem; }
                .notice { padding: 0.6rem 0.8rem; background: #eef4ea; }
                .warn { padding: 0.6rem 0.8rem; background: #f8ecec; }
                table { width: 100%; border-collapse: collapse; margin: 0.8rem 0 1.4rem; font-size: 0.92rem; }
                th, td { text-align: left; vertical-align: top; padding: 0.25rem 0.4rem; border-bottom: 1px solid #ddd; }
                th { width: 14rem; }
              </style>
            </head>
            <body>
            {{body}}
            </body>
            </html>
            """, "text/html; charset=utf-8", Encoding.UTF8, status);

    private static string Notice(string? message) =>
        string.IsNullOrWhiteSpace(message) ? "" : $"<p class=\"notice\">{Encode(message)}</p>";

    private static string DriverFiles(AlpacaSettings settings)
    {
        string directory = settings.SdkDirectory;
        bool directoryExists = Directory.Exists(directory);
        bool atcoreFound = File.Exists(Path.Combine(directory, "atcore.dll"));
        return $"""
            <h2>Driver files</h2>
            <table>
              <tr><th>SDK directory</th><td>{Encode(directory)}</td></tr>
              <tr><th>Directory found</th><td>{YesNo(directoryExists)}</td></tr>
              <tr><th>atcore.dll found</th><td>{YesNo(atcoreFound)}</td></tr>
              <tr><th>Expected serial</th><td>{Encode(string.IsNullOrWhiteSpace(settings.Serial) ? "none; the found camera is used" : settings.Serial)}</td></tr>
            </table>
            """;
    }

    private static string Details(CameraDetailsReport? details)
    {
        if (details == null) return "<h2>Camera details</h2><p>No camera read has been made in this server session.</p>";

        var summary = new StringBuilder();
        summary.Append("<h2>Camera details</h2>");
        summary.Append(details.Healthy
            ? "<p class=\"notice\">The camera opened, the serial was accepted, and every queried value was read.</p>"
            : $"<p class=\"warn\">{Encode(details.Error ?? "The camera read did not complete cleanly.")}</p>");
        summary.Append("<table>");
        Row(summary, "Observed UTC", details.ObservedUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"));
        Row(summary, "SDK version", details.SdkVersion ?? "unavailable");
        Row(summary, "Camera opened", YesNo(details.Opened));
        Row(summary, "Live serial", details.LiveSerial ?? "unavailable");
        Row(summary, "Features queried", details.FeatureCount.ToString());
        Row(summary, "Readable features", details.ReadableCount.ToString());
        Row(summary, "Query errors", details.QueryErrors.Count.ToString());
        foreach (string name in SummaryFeatures)
            Row(summary, name, FeatureValue(details, name));
        summary.Append("</table>");

        if (details.QueryErrors.Count > 0)
        {
            summary.Append("<h3>Query errors</h3><table>");
            foreach (var error in details.QueryErrors)
                summary.Append($"<tr><th>{Encode(error.Feature ?? error.Operation)}</th><td>{Encode(error.Message)} ({error.Code})</td></tr>");
            summary.Append("</table>");
        }

        if (details.Features.Count > 0)
        {
            summary.Append("<h3>All queried features</h3><table>");
            foreach (var feature in details.Features)
                summary.Append($"<tr><th>{Encode(feature.Key)}</th><td>{Encode(Describe(feature.Value))}</td></tr>");
            summary.Append("</table>");
        }
        return summary.ToString();
    }

    private static readonly string[] SummaryFeatures =
    [
        "CameraModel", "CameraName", "FirmwareVersion", "InterfaceType", "SensorType",
        "SensorWidth", "SensorHeight", "PixelWidth", "PixelHeight", "SensorTemperature",
        "SensorCooling", "PixelEncoding", "BitDepth", "AOIWidth", "AOIHeight", "AOIHBin",
        "AOIVBin", "CycleMode", "CameraAcquiring", "MetadataEnable"
    ];

    private static string FeatureValue(CameraDetailsReport details, string name) =>
        details.Features.TryGetValue(name, out var feature) ? Describe(feature) : "not queried";

    private static string Describe(IReadOnlyDictionary<string, object?> feature)
    {
        if (feature.TryGetValue("Implemented", out var implemented) && implemented is false)
            return "not implemented";
        if (feature.TryGetValue("Readable", out var readable) && readable is false)
            return "not readable";
        if (!feature.TryGetValue("Value", out var value) || value == null)
        {
            if (feature.TryGetValue("Type", out var type) && type is "Command")
                return "command, not invoked";
            return "unavailable";
        }

        string text = Format(value);
        if (feature.TryGetValue("Min", out var min) && min != null && feature.TryGetValue("Max", out var max) && max != null)
            text += $" (min {Format(min)}, max {Format(max)})";
        if (feature.TryGetValue("Options", out var options) && options is System.Collections.IEnumerable labels and not string)
        {
            var available = new List<string>();
            foreach (object? item in labels)
            {
                if (item is not IReadOnlyDictionary<string, object?> option) continue;
                if (option.TryGetValue("Available", out var availableFlag) && availableFlag is true &&
                    option.TryGetValue("Label", out var label) && label != null)
                    available.Add(label.ToString() ?? "");
            }
            if (available.Count > 0) text += $". Available: {string.Join(", ", available)}";
        }
        return text;
    }

    private static string Format(object value) => value switch
    {
        bool flag => flag ? "true" : "false",
        IFormattable formattable => formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture) ?? "",
        _ => value.ToString() ?? ""
    };

    private static void Row(StringBuilder html, string name, string value) =>
        html.Append($"<tr><th>{Encode(name)}</th><td>{Encode(value)}</td></tr>");

    private static string AdoptSerial(AlpacaSettings settings, CameraDetailsReport? details, string disabled)
    {
        if (details?.Opened != true || string.IsNullOrWhiteSpace(details.LiveSerial)) return "";
        if (string.Equals(settings.Serial, details.LiveSerial, StringComparison.Ordinal)) return "";
        return $"""
            <form method="post" action="/setup/v1/camera/0/setup">
              <input type="hidden" name="Action" value="adopt-serial">
              <button type="submit"{disabled}>Use the serial read from the camera</button>
            </form>
            """;
    }

    private static string YesNo(bool value) => value ? "yes" : "no";

    private static string Encode(string value) => WebUtility.HtmlEncode(value);
}

public static class ServerIdentity
{
    public const string ServerName = "Zyla Alpaca";
    public const string Manufacturer = "Andor driver";
    public const string Version = "0.1.0";
}
