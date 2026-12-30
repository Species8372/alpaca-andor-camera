using System.Buffers.Binary;
using Zyla.Core;

namespace Zyla.AndorSdk3;

public sealed record FrameLayout(int Width, int Height, int StrideBytes, int ImageSizeBytes,
    string PixelEncoding, bool MetadataEnabled)
{
    internal void Validate()
    {
        if (Width <= 0 || Height <= 0 || ImageSizeBytes <= 0 || ImageSizeBytes > Array.MaxLength - 7)
            throw new InvalidDataException("Invalid SDK3 dimensions or buffer size.");

        long rowBytes = PixelEncoding switch
        {
            "Mono12Packed" when Width % 2 == 0 => Width / 2L * 3,
            "Mono12Packed" => throw new NotSupportedException("Packed rows must contain complete pixel pairs."),
            "Mono12" or "Mono16" => Width * 2L,
            "Mono32" => Width * 4L,
            _ => throw new NotSupportedException($"Unsupported SDK3 encoding: {PixelEncoding}.")
        };
        if (StrideBytes < rowBytes || (long)StrideBytes * Height + (MetadataEnabled ? 8 : 0) > ImageSizeBytes)
            throw new InvalidDataException("ImageSizeBytes or AOIStride cannot contain the requested pixel layout.");
    }

    // SDK3 manual §4.4: walk backwards; length includes the CID but not the length field.
    internal (int Offset, ulong? Ticks) LocatePixels(ReadOnlySpan<byte> raw)
    {
        if (raw.Length != ImageSizeBytes) throw new InvalidDataException("Unexpected frame size.");
        if (!MetadataEnabled) return (0, null);

        int? offset = null;
        ulong? ticks = null;
        while (!raw.IsEmpty)
        {
            if (raw.Length < 8) throw new InvalidDataException("Truncated SDK3 metadata header.");
            int length = BinaryPrimitives.ReadInt32LittleEndian(raw[^4..]);
            int cid = BinaryPrimitives.ReadInt32LittleEndian(raw[^8..]);
            if (length < 4 || length > raw.Length - 4)
                throw new InvalidDataException("Invalid SDK3 metadata length.");
            int start = raw.Length - 4 - length;
            var data = raw.Slice(start, length - 4);
            switch (cid)
            {
                case 0:
                    if (offset.HasValue || data.Length < (long)StrideBytes * Height)
                        throw new InvalidDataException("Invalid or duplicate SDK3 image chunk.");
                    offset = start;
                    break;
                case 1:
                    if (ticks.HasValue || data.Length != 8)
                        throw new InvalidDataException("Invalid or duplicate SDK3 timestamp.");
                    ticks = BinaryPrimitives.ReadUInt64LittleEndian(data);
                    break;
                case 7:
                    if (data.Length != 8 || BinaryPrimitives.ReadUInt16LittleEndian(data) != StrideBytes ||
                        data[2] != EncodingCode(PixelEncoding) ||
                        BinaryPrimitives.ReadUInt16LittleEndian(data[4..]) != Width ||
                        BinaryPrimitives.ReadUInt16LittleEndian(data[6..]) != Height)
                        throw new InvalidDataException("Frame information disagrees with the active layout.");
                    break;
            }
            raw = raw[..start];
        }
        return (offset ?? throw new InvalidDataException("Missing SDK3 image chunk."), ticks);
    }

    // SDK3 manual §4.4: 0 Mono16, 1 Mono12, 2 Mono12Packed, 3 Mono32.
    private static byte EncodingCode(string encoding) => encoding switch
    {
        "Mono16" => 0,
        "Mono12" => 1,
        "Mono12Packed" => 2,
        "Mono32" => 3,
        _ => throw new NotSupportedException($"Unsupported SDK3 encoding: {encoding}.")
    };
}

/// <summary>The SDK no longer owns this buffer. Its data survives camera close and subsequent captures.</summary>
public sealed class Sdk3Frame : ICameraFrame
{
    private readonly int pixelOffset;
    public FrameLayout Layout { get; }
    public int Width => Layout.Width;
    public int Height => Layout.Height;
    public ReadOnlyMemory<byte> Raw { get; }
    public ulong? TimestampTicks { get; }
    public DateTimeOffset ReceivedUtc { get; }

    internal Sdk3Frame(FrameLayout layout, ReadOnlyMemory<byte> raw, DateTimeOffset receivedUtc)
    {
        layout.Validate();
        (pixelOffset, TimestampTicks) = layout.LocatePixels(raw.Span);
        Layout = layout;
        Raw = raw;
        ReceivedUtc = receivedUtc;
    }

    /// <summary>Row-major unscaled counts, without row padding or metadata. SDK3 manual §§4.2–4.3.</summary>
    public void Decode(Span<ushort> destination)
    {
        if (destination.Length < checked(Layout.Width * Layout.Height))
            throw new ArgumentException("Destination is too small for the frame.", nameof(destination));
        for (int y = 0; y < Layout.Height; y++)
        {
            var row = Raw.Span.Slice(pixelOffset + y * Layout.StrideBytes, Layout.StrideBytes);
            var pixels = destination.Slice(y * Layout.Width, Layout.Width);
            if (Layout.PixelEncoding is "Mono16" or "Mono12")
            {
                // SDK3 §4.3.2: Mono12 is 16-bit little-endian with zero-padded upper bits.
                for (int x = 0; x < pixels.Length; x++)
                    pixels[x] = BinaryPrimitives.ReadUInt16LittleEndian(row[(2 * x)..]);
                continue;
            }
            if (Layout.PixelEncoding == "Mono32")
            {
                // SDK3 §4.3.4: 32-bit little-endian. The Alpaca image path stores UInt16.
                for (int x = 0; x < pixels.Length; x++)
                {
                    uint value = BinaryPrimitives.ReadUInt32LittleEndian(row[(4 * x)..]);
                    if (value > ushort.MaxValue)
                        throw new InvalidDataException($"Mono32 pixel {value} exceeds the UInt16 image path.");
                    pixels[x] = (ushort)value;
                }
                continue;
            }
            for (int x = 0, i = 0; x < pixels.Length; x += 2, i += 3)
            {
                pixels[x] = (ushort)((row[i] << 4) | (row[i + 1] & 15));
                pixels[x + 1] = (ushort)((row[i + 2] << 4) | (row[i + 1] >> 4));
            }
        }
    }
}
