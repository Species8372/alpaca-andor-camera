using System.Runtime.InteropServices;

namespace Zyla.AndorSdk3.Tests;

public class FrameTests
{
    [Fact]
    public void PackedPairsKeepLowNibblesAndSkipPadding()
    {
        var layout = new FrameLayout(2, 2, 4, 8, "Mono12Packed", false);
        byte[] raw = [0xab, 0x3c, 0x12, 0xee, 0, 0xf0, 0xff, 0xee];
        var frame = new Sdk3Frame(layout, raw, default);
        ushort[] pixels = new ushort[4];
        frame.Decode(pixels);
        Assert.Equal(new ushort[] { 0xabc, 0x123, 0, 4095 }, pixels);
        Assert.Null(frame.TimestampTicks);
        Assert.Throws<ArgumentException>(() => frame.Decode(new ushort[3]));
    }

    [Fact]
    public void Mono12KeepsLittleEndianValuesAndSkipsPadding()
    {
        var layout = new FrameLayout(2, 2, 6, 12, "Mono12", false);
        byte[] raw = [0x34, 0x02, 0xff, 0x0f, 0xee, 0xee, 0x00, 0x00, 0xbc, 0x0a, 0xdd, 0xdd];
        ushort[] pixels = new ushort[4];
        new Sdk3Frame(layout, raw, default).Decode(pixels);
        Assert.Equal(new ushort[] { 0x0234, 0x0fff, 0, 0x0abc }, pixels);
    }

    [Fact]
    public void Mono12WithoutPaddingWritesImageBytesWithYFastest()
    {
        var layout = new FrameLayout(2, 2, 4, 8, "Mono12", false);
        byte[] raw = [0x01, 0x00, 0x02, 0x00, 0x03, 0x00, 0x04, 0x00];
        var frame = new Sdk3Frame(layout, raw, default);
        var destination = new byte[8];
        Assert.True(frame.TryWriteImageBytesPixels(destination));
        Assert.Equal(new byte[] { 0x01, 0x00, 0x03, 0x00, 0x02, 0x00, 0x04, 0x00 }, destination);
    }

    [Fact]
    public void PackedFramesLeaveImageBytesTransposeToTheCaller()
    {
        var layout = new FrameLayout(2, 2, 4, 8, "Mono12Packed", false);
        byte[] raw = [0xab, 0x3c, 0x12, 0xee, 0, 0xf0, 0xff, 0xee];
        Assert.False(new Sdk3Frame(layout, raw, default).TryWriteImageBytesPixels(new byte[8]));
    }

    [Fact]
    public void Mono16KeepsUnsignedLittleEndianValues()
    {
        var layout = new FrameLayout(1, 2, 4, 8, "Mono16", false);
        byte[] raw = [0x34, 0x92, 1, 2, 255, 255, 3, 4];
        ushort[] pixels = new ushort[2];
        new Sdk3Frame(layout, raw, default).Decode(pixels);
        Assert.Equal(new ushort[] { 0x9234, 65535 }, pixels);
    }

    [Fact]
    public void Mono32KeepsLittleEndianValuesThatFitUInt16()
    {
        var layout = new FrameLayout(2, 1, 8, 8, "Mono32", false);
        byte[] raw = [0x64, 0x00, 0x00, 0x00, 0xff, 0xff, 0x00, 0x00];
        ushort[] pixels = new ushort[2];
        new Sdk3Frame(layout, raw, default).Decode(pixels);
        Assert.Equal(new ushort[] { 100, 65535 }, pixels);
        raw[6] = 1;
        Assert.Throws<InvalidDataException>(() => new Sdk3Frame(layout, raw, default).Decode(new ushort[2]));
    }

    [Fact]
    public void ChecksFrameInfoAndExtractsHardwareTicks()
    {
        byte[] raw = [
            42, 0, 0,0,0,0, 6,0,0,0,
            1,2,3,4,5,6,7,8, 1,0,0,0, 12,0,0,0,
            2,0,0,0,1,0,1,0, 7,0,0,0, 12,0,0,0
        ];
        var layout = new FrameLayout(1, 1, 2, raw.Length, "Mono16", true);
        var frame = new Sdk3Frame(layout, raw, default);
        Assert.Equal(0x0807060504030201UL, frame.TimestampTicks);
        var pixel = new ushort[1];
        frame.Decode(pixel);
        Assert.Equal(42, pixel[0]);
        raw[26] = 4;
        Assert.Throws<InvalidDataException>(() => new Sdk3Frame(layout, raw, default));
        raw[^4] = 255;
        Assert.Throws<InvalidDataException>(() => new Sdk3Frame(layout, raw, default));
    }

    [Fact]
    public void RejectsUnverifiedOrInconsistentLayouts()
    {
        var layout = new FrameLayout(2, 2, 3, 6, "Mono12Packed", false);
        Assert.Throws<NotSupportedException>(() => (layout with { Width = 1 }).Validate());
        Assert.Throws<NotSupportedException>(() => (layout with { PixelEncoding = "Mono8" }).Validate());
        (layout with { PixelEncoding = "Mono32", StrideBytes = 8, ImageSizeBytes = 16 }).Validate();
        Assert.Throws<InvalidDataException>(() => new FrameLayout(2, 2, 3, 6, "Mono12", false).Validate());
        Assert.Throws<InvalidDataException>(() => (layout with { StrideBytes = 2 }).Validate());
        Assert.Throws<InvalidDataException>(() => (layout with { Height = int.MaxValue }).Validate());
        Assert.Throws<InvalidDataException>(() => new Sdk3Frame(layout, new byte[5], default));
    }

    private sealed class ReferenceFactAttribute : FactAttribute
    {
        public ReferenceFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ZYLA_PROBE2_OUTPUT")))
                Skip = "Set ZYLA_PROBE2_OUTPUT to the directory with the original Probe2 reference pair.";
        }
    }

    [ReferenceFact]
    public void MatchesEveryPixelOfProbe2VendorConversion()
    {
        string directory = Environment.GetEnvironmentVariable("ZYLA_PROBE2_OUTPUT")!;
        var layout = new FrameLayout(2048, 2048, 3072, 6291456, "Mono12Packed", false);
        byte[] raw = File.ReadAllBytes(Path.Combine(directory, "frame-00.bin"));
        byte[] expected = File.ReadAllBytes(Path.Combine(directory, "frame-00-mono16.bin"));
        var pixels = new ushort[layout.Width * layout.Height];
        new Sdk3Frame(layout, raw, default).Decode(pixels);
        Assert.NotEqual(pixels.Min(), pixels.Max());
        Assert.True(MemoryMarshal.AsBytes(pixels.AsSpan()).SequenceEqual(expected));
    }
}
