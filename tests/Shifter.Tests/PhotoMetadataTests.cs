using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Common.Repositories;
using Shifter.Application.Features.Import;

using Xunit;

namespace Shifter.Tests;

/// <summary>
/// A photographed rota or receipt leaves for the reader as the picture alone.
/// Where it was taken, on which phone and at what minute stay behind, and the
/// pixels arrive byte for byte as they were sent.
/// </summary>
public class PhotoMetadataTests
{
    // Three small pictures as ordinary encoders write them, with nothing
    // around the pixels. Each is what a photo has to come out as.
    private static readonly byte[] Jpeg = Convert.FromBase64String(
        "/9j/4AAQSkZJRgABAQAASABIAAD/wAARCAAGAAgDASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIE"
        + "AwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNk"
        + "ZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3"
        + "+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHB"
        + "CSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOk"
        + "paanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9sAQwAJCQkJCQkQCQkQFhAQEBYeFhYWFh4mHh4eHh4m"
        + "LiYmJiYmJi4uLi4uLi4uNzc3Nzc3QEBAQEBISEhISEhISEhI/9sAQwELDAwSERIfEREfSzMqM0tLS0tLS0tLS0tLS0tLS0tLS0tLS0tLS0tLS0tL"
        + "S0tLS0tLS0tLS0tLS0tLS0tLS0tL/90ABAAB/9oADAMBAAIRAxEAPwCDSPC1tx0rpP8AhFrb2qfSO1dJTpzfLuXluMrewj7x/9k=");

    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAgAAAAGCAIAAABxZ0isAAAAgklEQVR42gXBIRUFIRAF0JdhEyBWTAI0EjkaRQACjOIQgQjvkIEAqD0T4Uui/HsB"
        + "IOBJeCviQCbKQbvogDxB3iSxSh5SKO1IvzIBfYPGpLlqGdqo/ei8ugCLwXKyUq0N67R5bF3bAHNgSWyVfXCS63BffoCX4C15rz6HL/o+/l3//QHp"
        + "eTwB5R/t8AAAAABJRU5ErkJggg==");

    private static readonly byte[] Webp = Convert.FromBase64String(
        "UklGRkAAAABXRUJQVlA4IDQAAADQAQCdASoIAAYAAsBMJbACdAD0rsa2AAD+81U9RsbzwacoJfLVAof9qbf+sVs4PJe6zgAA");

    private const string Coordinates = "50 deg 27 min N, 30 deg 31 min E";
    private const string Phone = "Phone 15 Pro";

    /// <summary>What a phone puts after the end of the picture: a second frame, with the place in it once more.</summary>
    private static readonly byte[] Appended = Encoding.ASCII.GetBytes("MPF second frame, " + Coordinates);

    // ==== What the reader is sent ====

    [Fact]
    public async Task AReceiptLeavesWithoutWhatTheCameraWroteAroundIt()
    {
        var outside = new OutsideCalls { Reply = Said("""{"amount":"182.50","currency":"UAH"}""") };

        var read = await Reader(outside).ReadReceiptAsync(
            1, FromACamera(Jpeg), new DateOnly(2026, 11, 28), CancellationToken.None);

        // The reading itself is untouched by any of this.
        Assert.Equal(182.50m, read.Amount);

        var (sent, type) = Photo(Assert.Single(outside.Seen));

        Assert.Equal("image/jpeg", type);
        Unmarked(sent);

        // Byte for byte the picture the encoder wrote: every table and every
        // scan is where it was, so not one pixel decodes differently.
        Assert.Equal(Jpeg, sent);
    }

    [Fact]
    public async Task ARotaLeavesWithoutWhatTheCameraWroteAroundIt()
    {
        var outside = new OutsideCalls { Reply = Said("""{"days":[]}""") };

        await Reader(outside).ReadAsync(2, FromACamera(Jpeg), "Олена", 2026, 11, CancellationToken.None);

        var (sent, type) = Photo(Assert.Single(outside.Seen));

        Assert.Equal("image/jpeg", type);
        Unmarked(sent);
        Assert.Equal(Jpeg, sent);
    }

    [Fact]
    public async Task AFileThatIsNotAPictureIsRefusedBeforeItCostsAReading()
    {
        var outside = new OutsideCalls();

        // Named .jpg by whoever sent it; the first bytes say otherwise.
        await Assert.ThrowsAsync<ValidationException>(() => Reader(outside).ReadReceiptAsync(
            3, Encoding.UTF8.GetBytes("<html>not a photo</html>"), new DateOnly(2026, 11, 28), CancellationToken.None));

        Assert.Empty(outside.Seen);
    }

    // ==== JPEG ====

    [Fact]
    public void WhichWayUpThePictureIsStaysAndNothingElseOfTheCamerasDoes()
    {
        // A phone held upright stores the frame on its side and says so in a
        // tag. Without it a receipt arrives lying down, and the tag says
        // nothing about anybody.
        var clean = ImageMetadata.Strip(FromACamera(Jpeg, orientation: 6))!;

        Unmarked(clean.Bytes);

        // The JFIF header is the first twenty bytes; what follows it now is
        // one short segment holding the one tag, and then the picture as it was.
        byte[] turned =
        [
            0xFF, 0xE1, 0x00, 0x22,
            (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0,
            (byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8,
            0, 1,
            0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, 6, 0, 0,
            0, 0, 0, 0,
        ];

        Assert.Equal([.. Jpeg[..20], .. turned, .. Jpeg[20..]], clean.Bytes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheOrientationIsReadInEitherByteOrder(bool little)
    {
        var clean = ImageMetadata.Strip(FromACamera(Jpeg, orientation: 8, little))!;

        Assert.Equal(8, clean.Bytes[20 + 29]);
        Unmarked(clean.Bytes);
    }

    [Fact]
    public void WhatAPhoneAppendsAfterThePictureDoesNotTravelWithIt()
    {
        // A second frame, a depth map, a few seconds of video: phones put them
        // after the end-of-image marker, and none of it is the photo chosen.
        byte[] appended = [.. Jpeg, .. Encoding.ASCII.GetBytes("ftypmp4 " + Coordinates)];

        Assert.Equal(Jpeg, ImageMetadata.Strip(appended)!.Bytes);
    }

    [Fact]
    public void AColourProfileStaysBecauseThePictureIsDrawnWithIt()
    {
        byte[] profiled =
        [
            .. Jpeg[..20],
            .. Segment(0xE2, [.. Encoding.ASCII.GetBytes("ICC_PROFILE\0"), 1, 1, 9, 9, 9, 9]),
            .. Jpeg[20..],
        ];

        Assert.Equal(profiled, ImageMetadata.Strip(profiled)!.Bytes);
    }

    [Fact]
    public void AThumbnailBesideTheHeaderDoesNotTravelWithIt()
    {
        byte[] thumbnailed =
        [
            .. Jpeg[..20],
            .. Segment(0xE0, [.. Encoding.ASCII.GetBytes("JFXX\0"), 0x10, .. Encoding.ASCII.GetBytes(Coordinates)]),
            .. Jpeg[20..],
        ];

        Assert.Equal(Jpeg, ImageMetadata.Strip(thumbnailed)!.Bytes);
    }

    [Fact]
    public void APictureCutShortIsPassedOnAsFarAsItGoes()
    {
        // An upload that broke off mid-scan still decodes to its top half, and
        // the reader can make of it what it can.
        var half = FromACamera(Jpeg)[..^(Appended.Length + 10)];

        var clean = ImageMetadata.Strip(half)!;

        Unmarked(clean.Bytes);
        Assert.Equal(Jpeg[..^10], clean.Bytes);
    }

    [Fact]
    public void AHeaderWithNoPictureAfterItIsNotAPicture()
    {
        Assert.Null(ImageMetadata.Strip([.. FromACamera(Jpeg)[..60]]));
        Assert.Null(ImageMetadata.Strip([0xFF, 0xD8, 0xFF, 0xD9]));
    }

    // ==== PNG, WebP, GIF ====

    [Fact]
    public void APngKeepsItsPictureAndLosesItsNotes()
    {
        // Text, a timestamp and an EXIF block, put where encoders put them:
        // between the header and the pixels, and one more after them.
        var header = Png[..33];
        var rest = Png[33..^12];
        var end = Png[^12..];

        byte[] noted =
        [
            .. header,
            .. Chunk("tEXt", "Comment\0" + Coordinates),
            .. Chunk("iTXt", "XML:com.adobe.xmp\0\0\0\0\0<x:xmpmeta>" + Phone + "</x:xmpmeta>"),
            .. Chunk("eXIf", "MM\0*" + Coordinates),
            .. Chunk("tIME", "\u0007ê\u000b\u001c\u0017)\u0007"),
            .. rest,
            .. Chunk("zTXt", "Location\0\0" + Coordinates),
            .. end,
            .. Encoding.ASCII.GetBytes(Phone),
        ];

        var clean = ImageMetadata.Strip(noted)!;

        Assert.Equal("image/png", clean.MediaType);
        Assert.Equal(Png, clean.Bytes);
    }

    [Fact]
    public void AWebpKeepsItsPictureAndLosesItsNotes()
    {
        var picture = Webp[12..];

        // The extended layout, announcing EXIF and XMP in its header's flags.
        byte[] header = [0x0C, 0, 0, 0, 7, 0, 0, 5, 0, 0];

        var noted = Riff(
        [
            .. Piece("VP8X", header),
            .. picture,
            .. Piece("EXIF", Encoding.ASCII.GetBytes(Coordinates)),
            .. Piece("XMP ", Encoding.ASCII.GetBytes("<x:xmpmeta>" + Phone + "</x:xmpmeta>")),
        ]);

        var clean = ImageMetadata.Strip(noted)!;

        Assert.Equal("image/webp", clean.MediaType);

        // The same header with the two flags down, the same pixels, and a
        // length that is true of what is left.
        Assert.Equal(Riff([.. Piece("VP8X", [0, 0, 0, 0, 7, 0, 0, 5, 0, 0]), .. picture]), clean.Bytes);
    }

    [Fact]
    public void AGifKeepsItsFramesAndLosesItsComment()
    {
        byte[] screen = [.. Encoding.ASCII.GetBytes("GIF89a"), 1, 0, 1, 0, 0x80, 0, 0, 0, 0, 0, 255, 255, 255];
        byte[] timing = [0x21, 0xF9, 4, 0, 10, 0, 0, 0];
        byte[] loop = [0x21, 0xFF, 11, .. Encoding.ASCII.GetBytes("NETSCAPE2.0"), 3, 1, 0, 0, 0];
        byte[] frame = [0x2C, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, 0x44, 0x01, 0];

        var said = Encoding.ASCII.GetBytes(Coordinates);
        byte[] comment = [0x21, 0xFE, (byte)said.Length, .. said, 0];
        byte[] program = [0x21, 0xFF, 11, .. Encoding.ASCII.GetBytes("XMP DataXMP"), 5, .. Encoding.ASCII.GetBytes("Phone"), 0];

        byte[] noted = [.. screen, .. comment, .. loop, .. program, .. timing, .. frame, 0x3B, .. said];

        var clean = ImageMetadata.Strip(noted)!;

        Assert.Equal("image/gif", clean.MediaType);
        Assert.Equal([.. screen, .. loop, .. timing, .. frame, 0x3B], clean.Bytes);
    }

    // ==== The pieces ====

    private static PhotoImportService Reader(OutsideCalls outside)
        => new(
            Options.Create(new ImportOptions { ApiKey = "a key the reader is never asked to honour" }),
            outside,
            NullLogger<PhotoImportService>.Instance,
            new Uncounted());

    /// <summary>No daily limit here: PhotoReaderOutageOverHttpTests counts against the database.</summary>
    private sealed class Uncounted : IPhotoReadingCount
    {
        public Task<bool> TakeAsync(int userId, DateOnly day, int limit, CancellationToken ct) => Task.FromResult(true);

        public Task GiveBackAsync(int userId, DateOnly day, CancellationToken ct) => Task.CompletedTask;
    }

    /// <summary>The reader's answer, in the envelope it answers in.</summary>
    private static string Said(string text)
        => JsonSerializer.Serialize(new { content = new[] { new { type = "text", text } } });

    /// <summary>The picture inside a request, and what it was announced as.</summary>
    private static (byte[] Bytes, string MediaType) Photo(OutsideCalls.Call call)
    {
        using var document = JsonDocument.Parse(call.Body);

        var source = document.RootElement
            .GetProperty("messages")[0]
            .GetProperty("content")[0]
            .GetProperty("source");

        return (
            Convert.FromBase64String(source.GetProperty("data").GetString()!),
            source.GetProperty("media_type").GetString()!);
    }

    /// <summary>Nothing of the place, the phone or the hour is anywhere in the bytes, in any segment or after them.</summary>
    private static void Unmarked(byte[] image)
    {
        var text = Encoding.Latin1.GetString(image);

        Assert.DoesNotContain("GPS", text);
        Assert.DoesNotContain(Coordinates, text);
        Assert.DoesNotContain(Phone, text);
        Assert.DoesNotContain("2026:11:28", text);
        Assert.DoesNotContain("xmpmeta", text);
        Assert.DoesNotContain("Photoshop", text);
    }

    /// <summary>
    /// The same picture as a phone hands it over: an EXIF block with the make,
    /// the model, the minute and the coordinates, an XMP packet repeating
    /// them, an editor's own block, a comment, and a second file after the end.
    /// </summary>
    private static byte[] FromACamera(byte[] jpeg, ushort? orientation = null, bool little = false)
        =>
        [
            .. jpeg[..20],
            .. Segment(0xE1, [.. Encoding.ASCII.GetBytes("Exif\0\0"), .. Tiff(orientation, little)]),
            .. Segment(0xE1, Encoding.ASCII.GetBytes(
                "http://ns.adobe.com/xap/1.0/\0<x:xmpmeta><exif:GPSLatitude>" + Coordinates
                + "</exif:GPSLatitude><tiff:Model>" + Phone + "</tiff:Model></x:xmpmeta>")),
            .. Segment(0xED, Encoding.ASCII.GetBytes("Photoshop 3.0\08BIM" + Coordinates)),
            .. Segment(0xFE, Encoding.ASCII.GetBytes("taken on a " + Phone)),
            .. jpeg[20..],
            .. Appended,
        ];

    private static byte[] Segment(byte marker, byte[] body)
    {
        var length = new byte[2];

        BinaryPrimitives.WriteUInt16BigEndian(length, (ushort)(body.Length + 2));

        return [0xFF, marker, .. length, .. body];
    }

    /// <summary>A small TIFF directory as cameras write it: the tags in order, long values after them, and the GPS directory hanging off its own pointer.</summary>
    private static byte[] Tiff(ushort? orientation, bool little)
    {
        byte[] Short(ushort value)
        {
            var bytes = new byte[2];

            if (little) BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
            else BinaryPrimitives.WriteUInt16BigEndian(bytes, value);

            return bytes;
        }

        byte[] Long(uint value)
        {
            var bytes = new byte[4];

            if (little) BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
            else BinaryPrimitives.WriteUInt32BigEndian(bytes, value);

            return bytes;
        }

        var make = Encoding.ASCII.GetBytes("Phone Maker\0");
        var model = Encoding.ASCII.GetBytes(Phone + "\0");
        var taken = Encoding.ASCII.GetBytes("2026:11:28 23:41:07\0");
        var where = Encoding.ASCII.GetBytes("GPS " + Coordinates + "\0");

        var count = orientation is null ? 4 : 5;
        var after = (uint)(8 + 2 + (count * 12) + 4);

        List<byte> directory = [.. Short((ushort)count)];
        List<byte> values = [];

        void Ascii(ushort tag, byte[] value)
        {
            directory.AddRange([.. Short(tag), .. Short(2), .. Long((uint)value.Length), .. Long(after + (uint)values.Count)]);
            values.AddRange(value);
        }

        Ascii(0x010F, make);
        Ascii(0x0110, model);

        if (orientation is { } way)
            directory.AddRange([.. Short(0x0112), .. Short(3), .. Long(1), .. Short(way), 0, 0]);

        Ascii(0x0132, taken);

        // The pointer to the GPS directory, which holds one tag of text here:
        // enough to be found by anything looking for coordinates.
        var gps = after + (uint)values.Count;

        directory.AddRange([.. Short(0x8825), .. Short(4), .. Long(1), .. Long(gps)]);
        directory.AddRange(Long(0));

        values.AddRange([.. Short(1), .. Short(0x001B), .. Short(7), .. Long((uint)where.Length), .. Long(gps + 18), .. Long(0)]);
        values.AddRange(where);

        return
        [
            .. Encoding.ASCII.GetBytes(little ? "II" : "MM"),
            .. Short(42),
            .. Long(8),
            .. directory,
            .. values,
        ];
    }

    /// <summary>A PNG chunk. The checksum is left at zero: nothing here verifies it, and a chunk is dropped or kept whole.</summary>
    private static byte[] Chunk(string name, string data)
    {
        var body = Encoding.Latin1.GetBytes(data);
        var length = new byte[4];

        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)body.Length);

        return [.. length, .. Encoding.ASCII.GetBytes(name), .. body, 0, 0, 0, 0];
    }

    /// <summary>A WebP chunk, padded to an even length as the format asks.</summary>
    private static byte[] Piece(string name, byte[] data)
    {
        var length = new byte[4];

        BinaryPrimitives.WriteUInt32LittleEndian(length, (uint)data.Length);

        return data.Length % 2 == 0
            ? [.. Encoding.ASCII.GetBytes(name), .. length, .. data]
            : [.. Encoding.ASCII.GetBytes(name), .. length, .. data, 0];
    }

    private static byte[] Riff(byte[] chunks)
    {
        var length = new byte[4];

        BinaryPrimitives.WriteUInt32LittleEndian(length, (uint)(chunks.Length + 4));

        return [.. Encoding.ASCII.GetBytes("RIFF"), .. length, .. Encoding.ASCII.GetBytes("WEBP"), .. chunks];
    }
}
