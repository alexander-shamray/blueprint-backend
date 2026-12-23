using System.Buffers.Binary;

namespace Web.Bff.Assistant;

/// <summary>A JPEG's picture without what a camera writes beside it: where it was taken, when and on what (ADR-369).
/// </summary>
public static class CleanJpeg
{
    private const byte StartOfImage = 0xD8;

    private const byte EndOfImage = 0xD9;

    private const byte StartOfScan = 0xDA;

    private const byte Comment = 0xFE;

    private const byte FirstApplication = 0xE0;

    // Says how the colours are coded, without which some pictures decode in the wrong ones.
    private const byte Adobe = 0xEE;

    private const byte LastApplication = 0xEF;

    /// <summary>
    /// The picture from its first marker to its last, less every application segment and comment but the two that say
    /// how to decode it; null for bytes that are not one whole JPEG. What follows the last marker is dropped.
    /// </summary>
    public static ReadOnlyMemory<byte>? Of(ReadOnlySpan<byte> source)
    {
        if (source.Length < 4 || source[0] != 0xFF || source[1] != StartOfImage)
            return null;

        byte[] clean = new byte[source.Length];
        int length = 0;
        int at = 2;
        bool scanned = false;

        Copy(source[..2]);

        while (at + 1 < source.Length)
        {
            if (source[at] != 0xFF)
                return null;

            byte marker = source[at + 1];

            // Any marker may be padded with further 0xFF bytes.
            if (marker == 0xFF)
            {
                at++;
                continue;
            }

            if (marker == EndOfImage)
            {
                Copy(source.Slice(at, 2));

                // Typed, because a bare null converts to an empty memory and not to none.
                return scanned ? clean.AsMemory(0, length) : (ReadOnlyMemory<byte>?)null;
            }

            if (at + 4 > source.Length)
                return null;

            int size = 2 + BinaryPrimitives.ReadUInt16BigEndian(source[(at + 2)..]);

            if (size < 4 || at + size > source.Length)
                return null;

            if (marker != Comment && marker is not (> FirstApplication and <= LastApplication and not Adobe))
                Copy(source.Slice(at, size));

            at += size;

            if (marker == StartOfScan)
            {
                int data = PictureData(source[at..]);
                Copy(source.Slice(at, data));
                at += data;
                scanned = true;
            }
        }

        return null;

        void Copy(ReadOnlySpan<byte> part)
        {
            part.CopyTo(clean.AsSpan(length));
            length += part.Length;
        }
    }

    // The coded picture runs to the next marker; 0xFF00 is a data byte and 0xFFD0 to 0xFFD7 restart it in place.
    private static int PictureData(ReadOnlySpan<byte> rest)
    {
        for (int i = 0; i + 1 < rest.Length; i++)
        {
            if (rest[i] == 0xFF && rest[i + 1] is not (0x00 or 0xFF or (>= 0xD0 and <= 0xD7)))
                return i;
        }

        return rest.Length;
    }
}
