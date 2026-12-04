using System.Buffers.Binary;
using System.Text;

namespace Shifter.Application.Features.Import;

/// <summary>
/// A photograph without what the camera wrote around it: where it was taken,
/// on which phone, at what minute. Reading a rota or a receipt needs none of
/// that, and the picture is about to leave for an outside service.
///
/// Nothing is decoded. Every format here is a run of labelled blocks, and the
/// ones that are not the picture are stepped over, so the pixels come out
/// byte for byte as they went in and a twelve-megapixel frame costs one pass
/// over its bytes and no bitmap in memory.
/// </summary>
public static class ImageMetadata
{
    /// <summary>The picture alone, and what it turned out to be by its own first bytes rather than by its file name.</summary>
    public sealed record Clean(byte[] Bytes, string MediaType);

    /// <summary>
    /// Null where the bytes are none of the four formats read here, or are cut
    /// short before the picture starts. What cannot be walked cannot be shown
    /// to be clean, and is not sent anywhere.
    /// </summary>
    public static Clean? Strip(byte[] image)
    {
        ReadOnlySpan<byte> bytes = image;

        if (bytes.StartsWith(JpegStart))
            return Jpeg(bytes) is { } jpeg ? new Clean(jpeg, "image/jpeg") : null;

        if (bytes.StartsWith(PngStart))
            return Png(bytes) is { } png ? new Clean(png, "image/png") : null;

        if (bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..12].SequenceEqual("WEBP"u8))
            return Webp(bytes) is { } webp ? new Clean(webp, "image/webp") : null;

        if (bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8))
            return Gif(bytes) is { } gif ? new Clean(gif, "image/gif") : null;

        return null;
    }

    // ==== JPEG ====

    private static ReadOnlySpan<byte> JpegStart => [0xFF, 0xD8];

    private const byte StartOfScan = 0xDA;
    private const byte EndOfImage = 0xD9;
    private const byte Comment = 0xFE;

    private static byte[]? Jpeg(ReadOnlySpan<byte> image)
    {
        using var output = new MemoryStream(image.Length);

        output.Write(image[..2]);

        var at = 2;

        // The header: labelled segments up to the first scan. Everything a
        // camera says about itself lives here.
        while (true)
        {
            // Bytes between segments mean nothing, and a marker may be padded
            // with any number of 0xFF in front.
            while (at < image.Length && image[at] != 0xFF) at += 1;
            while (at < image.Length && image[at] == 0xFF) at += 1;

            if (at >= image.Length) return null;

            var marker = image[at];

            at += 1;

            if (marker == 0x00) continue;

            // An end before any scan is a file with no picture in it.
            if (marker == EndOfImage) return null;

            if (Bare(marker))
            {
                output.WriteByte(0xFF);
                output.WriteByte(marker);

                continue;
            }

            if (at + 2 > image.Length) return null;

            var length = BinaryPrimitives.ReadUInt16BigEndian(image[at..]);

            if (length < 2 || at + length > image.Length) return null;

            var body = image.Slice(at, length);

            at += length;

            if (KeptInJpeg(marker, body))
            {
                output.WriteByte(0xFF);
                output.WriteByte(marker);
                output.Write(body);
            }
            else if (Orientation(marker, body) is { } turned)
            {
                output.Write(turned);
            }

            if (marker == StartOfScan) break;
        }

        // The scans: compressed pixels, with tables between them in a
        // progressive file. Copied as they stand, up to the end-of-image
        // marker and no further: a phone may append a second picture, a depth
        // map or a few seconds of video after it, and none of that is the
        // photograph somebody chose to send.
        var from = at;
        var end = image.Length;

        while (at + 1 < image.Length)
        {
            if (image[at] != 0xFF)
            {
                at += 1;

                continue;
            }

            var marker = image[at + 1];

            // Inside a scan 0xFF is always followed by a zero it was padded
            // with, or by a restart marker; neither ends anything.
            if (marker == 0x00 || Bare(marker))
            {
                at += 2;

                continue;
            }

            if (marker == 0xFF)
            {
                at += 1;

                continue;
            }

            if (marker == EndOfImage)
            {
                output.Write(image[from..(at + 2)]);

                return output.ToArray();
            }

            // A segment that runs past the end of the file cannot be told from
            // the picture or from a note about it, so the file stops before it.
            if (at + 4 > image.Length)
            {
                end = at;

                break;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(image[(at + 2)..]);

            if (length < 2 || at + 2 + length > image.Length)
            {
                end = at;

                break;
            }

            if (!KeptInJpeg(marker, image.Slice(at + 2, length)))
            {
                output.Write(image[from..at]);

                from = at + 2 + length;
            }

            at += 2 + length;
        }

        // No end marker: the file was cut short. A decoder shows what there is
        // of it, so what there is goes on.
        output.Write(image[from..end]);

        return output.ToArray();
    }

    /// <summary>Markers that stand alone, with no length after them: restarts, the start of an image, and the one reserved for arithmetic coding.</summary>
    private static bool Bare(byte marker) => marker is (>= 0xD0 and <= 0xD8) or 0x01;

    /// <summary>
    /// Application segments are where metadata lives, so they are dropped
    /// unless they are one of the three a decoder needs to draw the picture
    /// right: the JFIF header, a colour profile, and Adobe's note on how the
    /// colours were stored. Comments go too. Everything that is not an
    /// application segment is the picture's own structure and stays.
    /// </summary>
    private static bool KeptInJpeg(byte marker, ReadOnlySpan<byte> body)
    {
        if (marker == Comment) return false;
        if (marker is < 0xE0 or > 0xEF) return true;

        // The first two bytes of a body are its length.
        var name = body[2..];

        return marker switch
        {
            // JFIF only: the same marker also carries JFXX thumbnails, a
            // second copy of the picture that nothing here reads.
            0xE0 => name.StartsWith("JFIF\0"u8),
            0xE2 => name.StartsWith("ICC_PROFILE\0"u8),
            0xEE => name.StartsWith("Adobe"u8),
            _ => false,
        };
    }

    /// <summary>
    /// Which way up the picture is, as the one thing kept out of the camera's
    /// notes. A phone held upright stores the frame on its side and says so in
    /// a tag; without the tag a receipt arrives lying down. The answer is one
    /// of eight numbers and says nothing about anybody, so it is written back
    /// as a segment of its own with nothing else in it.
    /// </summary>
    private static byte[]? Orientation(byte marker, ReadOnlySpan<byte> body)
    {
        if (marker != 0xE1) return null;

        var exif = body[2..];

        if (!exif.StartsWith("Exif\0\0"u8)) return null;

        var tiff = exif[6..];

        if (tiff.Length < 8) return null;

        bool little;

        if (tiff.StartsWith("II"u8)) little = true;
        else if (tiff.StartsWith("MM"u8)) little = false;
        else return null;

        ushort Short(ReadOnlySpan<byte> at) => little
            ? BinaryPrimitives.ReadUInt16LittleEndian(at)
            : BinaryPrimitives.ReadUInt16BigEndian(at);

        uint Long(ReadOnlySpan<byte> at) => little
            ? BinaryPrimitives.ReadUInt32LittleEndian(at)
            : BinaryPrimitives.ReadUInt32BigEndian(at);

        if (Short(tiff[2..]) != 42) return null;

        var directory = Long(tiff[4..]);

        if (directory > tiff.Length - 2) return null;

        var entries = Short(tiff[(int)directory..]);
        var first = (long)directory + 2;

        for (var index = 0; index < entries; index += 1)
        {
            var entry = first + (index * 12L);

            if (entry + 12 > tiff.Length) return null;

            var field = tiff.Slice((int)entry, 12);

            if (Short(field) != 0x0112) continue;

            // A SHORT, once. Anything else under this tag is not an orientation.
            if (Short(field[2..]) != 3 || Long(field[4..]) != 1) return null;

            var value = Short(field[8..]);

            // One is "as stored", which is what no tag at all means.
            if (value is < 2 or > 8) return null;

            return
            [
                0xFF, 0xE1, 0x00, 0x22,
                (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0x00, 0x00,
                (byte)'M', (byte)'M', 0x00, 0x2A, 0x00, 0x00, 0x00, 0x08,
                0x00, 0x01,
                0x01, 0x12, 0x00, 0x03, 0x00, 0x00, 0x00, 0x01, 0x00, (byte)value, 0x00, 0x00,
                0x00, 0x00, 0x00, 0x00,
            ];
        }

        return null;
    }

    // ==== PNG ====

    private static ReadOnlySpan<byte> PngStart => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>The chunks that are the picture or say how to draw it. Text, timestamps, EXIF and anything private to the program that wrote the file are not among them.</summary>
    private static readonly HashSet<string> PngKept =
    [
        "IHDR", "PLTE", "IDAT", "IEND", "tRNS", "gAMA", "cHRM", "sRGB", "iCCP", "sBIT",
        "bKGD", "pHYs", "hIST", "sPLT", "cICP", "mDCV", "cLLI", "acTL", "fcTL", "fdAT",
    ];

    private static byte[]? Png(ReadOnlySpan<byte> image)
    {
        using var output = new MemoryStream(image.Length);

        output.Write(image[..8]);

        var at = 8;

        // Length, name, data, checksum. A chunk is dropped or kept whole, so
        // no checksum has to be worked out again.
        while (at + 12 <= image.Length)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(image[at..]);

            if (length > (uint)(image.Length - at - 12)) return null;

            var name = Encoding.ASCII.GetString(image.Slice(at + 4, 4));
            var whole = 12 + (int)length;

            if (PngKept.Contains(name)) output.Write(image.Slice(at, whole));

            at += whole;

            // Nothing after the end is part of the picture.
            if (name == "IEND") return output.ToArray();
        }

        return null;
    }

    // ==== WebP ====

    private static readonly HashSet<string> WebpKept = ["VP8 ", "VP8L", "VP8X", "ALPH", "ANIM", "ANMF", "ICCP"];

    private static byte[]? Webp(ReadOnlySpan<byte> image)
    {
        using var output = new MemoryStream(image.Length);

        // The total is written last, once it is known what stayed.
        output.Write(image[..12]);

        var at = 12;
        var picture = false;

        // The file says how long it is, and whatever lies past that is not it.
        var end = (int)Math.Min(image.Length, 8L + BinaryPrimitives.ReadUInt32LittleEndian(image[4..]));

        while (at + 8 <= end)
        {
            var name = Encoding.ASCII.GetString(image.Slice(at, 4));
            var length = BinaryPrimitives.ReadUInt32LittleEndian(image[(at + 4)..]);

            // Data is padded to an even length.
            var whole = 8L + length + (length & 1);

            if (whole > end - at)
            {
                // The last chunk may lack its padding byte in files written
                // carelessly; anything shorter than its own data is cut off.
                if (8L + length != end - at) return null;

                whole = 8L + length;
            }

            if (WebpKept.Contains(name))
            {
                var start = (int)output.Position;

                output.Write(image.Slice(at, (int)whole));

                if ((whole & 1) == 1) output.WriteByte(0);

                // The header of the extended format says which extras follow.
                // EXIF and XMP no longer do.
                if (name == "VP8X" && length >= 1)
                {
                    output.Position = start + 8;
                    output.WriteByte((byte)(image[at + 8] & ~0x0C));
                    output.Position = output.Length;
                }

                picture |= name is "VP8 " or "VP8L" or "ANMF";
            }

            at += (int)whole;
        }

        if (!picture) return null;

        var bytes = output.ToArray();

        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)(bytes.Length - 8));

        return bytes;
    }

    // ==== GIF ====

    private static byte[]? Gif(ReadOnlySpan<byte> image)
    {
        // Signature, then the logical screen: 13 bytes and an optional palette.
        if (image.Length < 13) return null;

        var at = 13 + Palette(image[10]);

        if (at > image.Length) return null;

        using var output = new MemoryStream(image.Length);

        output.Write(image[..at]);

        while (at < image.Length)
        {
            var from = at;
            var kind = image[at];

            // The trailer. Nothing after it is part of the picture.
            if (kind == 0x3B)
            {
                output.WriteByte(0x3B);

                return output.ToArray();
            }

            bool kept;

            if (kind == 0x2C)
            {
                // A frame: its descriptor, an optional palette, the code size,
                // and the compressed pixels in sub-blocks.
                if (at + 10 > image.Length) return null;

                at += 10 + Palette(image[at + 9]) + 1;
                kept = true;
            }
            else if (kind == 0x21)
            {
                if (at + 2 > image.Length) return null;

                var label = image[at + 1];

                at += 2;

                // Timing and transparency stay, and so does the note that an
                // animation loops. A comment is text somebody wrote, and any
                // other application block is a program's own data: XMP lives
                // in one.
                kept = label switch
                {
                    0xF9 or 0x01 => true,
                    0xFF => at + 12 <= image.Length
                        && image[at] == 11
                        && (image.Slice(at + 1, 11).SequenceEqual("NETSCAPE2.0"u8)
                            || image.Slice(at + 1, 11).SequenceEqual("ANIMEXTS1.0"u8)),
                    _ => false,
                };
            }
            else
            {
                return null;
            }

            // Sub-blocks: a length, that many bytes, and a zero to end the run.
            while (true)
            {
                if (at >= image.Length) return null;

                var size = image[at];

                at += 1 + size;

                if (size == 0) break;
            }

            if (at > image.Length) return null;

            if (kept) output.Write(image[from..at]);
        }

        return null;
    }

    /// <summary>The bytes of a colour table announced by a packed field, or none.</summary>
    private static int Palette(byte packed) => (packed & 0x80) == 0 ? 0 : 3 * (1 << ((packed & 0x07) + 1));
}
