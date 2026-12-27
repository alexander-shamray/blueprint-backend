using System.Text;
using Shouldly;
using Web.Bff.Assistant;
using Xunit;

namespace Web.Bff.Tests;

/// <summary><see cref="CleanJpeg"/> leaves a photo its picture and nothing a camera wrote beside it.</summary>
public sealed class CleanJpegTests
{
    private static readonly byte[] Jfif = Segment(0xE0, "JFIF");

    private static readonly byte[] Adobe = Segment(0xEE, "Adobe");

    private static readonly byte[] Table = Segment(0xDB, "table");

    // A stuffed 0xFF, a restart marker, and an end marker's second byte that follows no 0xFF.
    private static readonly byte[] Picture = [.. Segment(0xDA, "scan"), 1, 0xFF, 0x00, 2, 0xFF, 0xD0, 3, 0xD9];

    [Fact]
    public void Every_metadata_segment_and_comment_goes_and_the_picture_stays_as_it_was()
    {
        byte[] photo = Jpeg(
            Jfif,
            Segment(0xE1, "Exif GPS 51.5N"),
            Segment(0xE2, "MPF"),
            Segment(0xED, "IPTC"),
            Adobe,
            Segment(0xFE, "a comment"),
            Table,
            Picture);

        CleanJpeg.Of(photo)!.Value.ToArray().ShouldBe(Jpeg(Jfif, Adobe, Table, Picture));
    }

    [Fact]
    public void Metadata_between_two_scans_of_a_progressive_picture_goes_too()
    {
        CleanJpeg.Of(Jpeg(Table, Picture, Segment(0xE1, "Exif"), Table, Picture))!.Value.ToArray()
            .ShouldBe(Jpeg(Table, Picture, Table, Picture));
    }

    [Fact]
    public void What_follows_the_picture_is_dropped()
    {
        byte[] second = Jpeg(Segment(0xE1, "Exif GPS"), Picture);

        CleanJpeg.Of([.. Jpeg(Picture), .. second])!.Value.ToArray().ShouldBe(Jpeg(Picture));
    }

    [Fact]
    public void Padding_before_a_marker_is_read_past()
    {
        CleanJpeg.Of([0xFF, 0xD8, 0xFF, 0xFF, .. Segment(0xE1, "Exif"), .. Picture, 0xFF, 0xD9])!.Value.ToArray()
            .ShouldBe(Jpeg(Picture));
    }

    [Fact]
    public void Bytes_that_are_not_one_whole_jpeg_are_refused()
    {
        byte[] whole = Jpeg(Jfif, Table, Picture);

        for (int length = 0; length < whole.Length; length++)
            CleanJpeg.Of(whole.AsSpan(0, length)).ShouldBeNull($"cut at {length}");

        CleanJpeg.Of(Jpeg(Jfif)).ShouldBeNull("it holds no picture");
        CleanJpeg.Of("\u0089PNG\r\n\u001a\n and more"u8).ShouldBeNull();
        CleanJpeg.Of([0xFF, 0xD8, 0xFF, 0xE1, 0, 0, 0xFF, 0xD9]).ShouldBeNull("a segment counts its own length");
        CleanJpeg.Of([0xFF, 0xD8, 0xFF, 0xE1, 0xFF, 0xFF, 0xFF, 0xD9]).ShouldBeNull("a segment past the end");
    }

    internal static byte[] Jpeg(params byte[][] parts) => [0xFF, 0xD8, .. parts.SelectMany(p => p), 0xFF, 0xD9];

    internal static byte[] Segment(byte marker, string text)
    {
        byte[] body = Encoding.ASCII.GetBytes(text);

        return [0xFF, marker, 0, (byte)(body.Length + 2), .. body];
    }
}
