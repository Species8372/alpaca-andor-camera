using System.Text.Json;
using Zyla.AndorSdk3;
using Zyla.Core;

internal static class RegionCheck
{
    internal static void Run(string directory, string serial, string folder, CancellationToken cancellation)
    {
        CapturedImage before, crop, after;
        using (var camera = AndorSdk3Session.OpenCamera(directory, serial))
        {
            var original = camera.Configuration;
            if (original.Capabilities is not { SensorWidth: 2048, SensorHeight: 2048, BinX: 1, BinY: 1,
                    CanSetRegion: true } || original.Region != new Region(0, 0, 2048, 2048))
                throw new InvalidOperationException("ROI check requires a full 2048 × 2048 unbinned frame with manual ROI.");

            before = camera.Capture(cancellation);
            crop = camera.CaptureTemporary(new(768, 768, 512, 512), cancellation);
            after = camera.Capture(cancellation);
            if (camera.State != CameraState.Idle || after.Configuration != original ||
                ((Sdk3Frame)before.Frame).Layout != ((Sdk3Frame)after.Frame).Layout)
                throw new InvalidDataException("Full-frame configuration or layout was not restored.");
        }

        // Decode all three after reconfiguration and shutdown, so stale buffer ownership is visible.
        var report = new { SerialNumber = serial, Before = Describe(before), Crop = Describe(crop), After = Describe(after) };
        string json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        using (var raw = File.Open(Path.Combine(folder, "crop.bin"), FileMode.CreateNew, FileAccess.Write))
            raw.Write(((Sdk3Frame)crop.Frame).Raw.Span);
        using (var file = File.Open(Path.Combine(folder, "roi.json"), FileMode.CreateNew, FileAccess.Write))
        using (var writer = new StreamWriter(file))
            writer.WriteLine(json);
        Console.WriteLine(folder);
        Console.WriteLine(json);
    }

    private static object Describe(CapturedImage image)
    {
        var frame = (Sdk3Frame)image.Frame;
        var pixels = new ushort[checked(frame.Width * frame.Height)];
        frame.Decode(pixels);
        long sum = 0;
        foreach (ushort value in pixels) sum += value;
        return new
        {
            image.Configuration, frame.Layout, ReturnedBytes = frame.Raw.Length, frame.ReceivedUtc,
            frame.TimestampTicks, PixelCount = pixels.Length, Min = pixels.Min(), Max = pixels.Max(),
            Mean = (double)sum / pixels.Length
        };
    }
}
