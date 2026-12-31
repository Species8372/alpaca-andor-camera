using System.Buffers.Binary;
using Zyla.Core;

namespace Zyla.Alpaca.Server;

internal static class ImageBytes
{
    internal const int HeaderBytes = 44;
    internal const int UInt16 = 8;
    internal const int Int32 = 2;
    private const int Tile = 32;

    internal static byte[] Allocate(int width, int height) =>
        new byte[HeaderBytes + checked(width * height * 2)];

    internal static void Success(byte[] payload, uint clientTransaction, uint serverTransaction,
        ushort[] pixels, int width, int height, ICameraFrame? frame)
    {
        int required = HeaderBytes + checked(width * height * 2);
        if (payload.Length < required)
            throw new ArgumentException("ImageBytes payload is too small.", nameof(payload));
        // ASCOM camera ImageArray is Int32. UInt16 is only the on-wire transmission type.
        WriteHeader(payload, 0, clientTransaction, serverTransaction, Int32, UInt16, 2, width, height);
        var destination = payload.AsSpan(HeaderBytes, width * height * 2);
        // ImageBytes uses row-major order of Array[NumX, NumY], so Y changes fastest.
        if (frame == null || !frame.TryWriteImageBytesPixels(destination))
            Transpose(pixels, width, height, destination);
    }

    internal static byte[] Failure(uint clientTransaction, uint serverTransaction, int errorNumber, string message)
    {
        var text = System.Text.Encoding.UTF8.GetBytes(message);
        var payload = new byte[HeaderBytes + text.Length];
        WriteHeader(payload, errorNumber, clientTransaction, serverTransaction, 0, 0, 0, 0, 0);
        text.CopyTo(payload, HeaderBytes);
        return payload;
    }

    internal static void Transpose(ushort[] pixels, int width, int height, Span<byte> destination)
    {
        for (int y0 = 0; y0 < height; y0 += Tile)
        {
            int y1 = Math.Min(y0 + Tile, height);
            for (int x0 = 0; x0 < width; x0 += Tile)
            {
                int x1 = Math.Min(x0 + Tile, width);
                for (int y = y0; y < y1; y++)
                {
                    int source = y * width;
                    for (int x = x0; x < x1; x++)
                    {
                        int offset = (x * height + y) * 2;
                        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(offset, 2), pixels[source + x]);
                    }
                }
            }
        }
    }

    private static void WriteHeader(byte[] payload, int errorNumber, uint clientTransaction, uint serverTransaction,
        int imageType, int transmissionType, int rank, int dimension1, int dimension2)
    {
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(0, 4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(4, 4), errorNumber);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(8, 4), clientTransaction);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(12, 4), serverTransaction);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(16, 4), HeaderBytes);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(20, 4), imageType);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(24, 4), transmissionType);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(28, 4), rank);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(32, 4), dimension1);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(36, 4), dimension2);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(40, 4), 0);
    }
}
