using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Gigs;
using Shifter.Domain.Entities;

using Xunit;

namespace Shifter.Tests;

public class GigRulesTests
{
    [Theory]
    [InlineData("bartender", GigCategory.Bartender)]
    [InlineData("cook-hot", GigCategory.CookHot)]
    [InlineData("  Pizzaiolo ", GigCategory.Pizzaiolo)]
    [InlineData("floor-manager", GigCategory.FloorManager)]
    public void Categories_parse_by_wire_name(string wire, GigCategory expected)
        => Assert.Equal(expected, GigRules.ParseCategory(wire));

    [Fact]
    public void An_unknown_trade_is_refused_not_guessed()
        => Assert.Throws<ValidationException>(() => GigRules.ParseCategory("astronaut"));

    [Fact]
    public void Every_category_has_a_wire_name()
    {
        foreach (GigCategory category in Enum.GetValues<GigCategory>())
            Assert.True(GigRules.CategoryNames.ContainsKey(category), category.ToString());
    }

    [Theory]
    [InlineData("hour")]
    [InlineData("SHIFT")]
    public void Pay_period_accepts_its_two_words(string value)
        => Assert.Equal(value.ToLowerInvariant(), GigRules.ParsePayPeriod(value));

    [Fact]
    public void Pay_period_refuses_anything_else()
        => Assert.Throws<ValidationException>(() => GigRules.ParsePayPeriod("year"));

    [Fact]
    public void A_slot_keeps_its_edges_and_refuses_a_zero_minute_gig()
    {
        var (start, end) = GigRules.ParseSlot("18:00", "02:00");

        Assert.Equal(new TimeOnly(18, 0), start);
        Assert.Equal(new TimeOnly(2, 0), end);
        Assert.Throws<ValidationException>(() => GigRules.ParseSlot("12:00", "12:00"));
    }

    [Fact]
    public void A_reply_without_any_contact_is_refused()
        => Assert.Throws<ValidationException>(() => GigRules.CleanContacts("  ", null));

    [Fact]
    public void One_contact_is_enough_and_gets_trimmed()
    {
        var (phone, telegram) = GigRules.CleanContacts(null, " @vania ");

        Assert.Null(phone);
        Assert.Equal("@vania", telegram);
    }

    [Theory]
    [InlineData("chef", GigCategory.Chef)]
    [InlineData("sous-chef", GigCategory.SousChef)]
    [InlineData("busser", GigCategory.Busser)]
    [InlineData("storekeeper", GigCategory.Storekeeper)]
    public void The_widened_taxonomy_parses_too(string wire, GigCategory expected)
        => Assert.Equal(expected, GigRules.ParseCategory(wire));

    [Fact]
    public void Employment_defaults_to_freelance_and_reads_both_words()
    {
        Assert.Equal(GigEmployment.Freelance, GigRules.ParseEmployment(null));
        Assert.Equal(GigEmployment.Freelance, GigRules.ParseEmployment("freelance"));
        Assert.Equal(GigEmployment.Permanent, GigRules.ParseEmployment("Permanent"));
        Assert.Throws<ValidationException>(() => GigRules.ParseEmployment("intern"));
    }

    [Fact]
    public void Month_pay_joins_the_vocabulary()
        => Assert.Equal("month", GigRules.ParsePayPeriod("month"));

    private static string Photo(int size = 100)
        => "data:image/jpeg;base64," + new string('A', size);

    [Fact]
    public void Fewer_than_three_photos_is_no_listing()
        => Assert.Throws<ValidationException>(() => GigRules.CleanPhotos([Photo(), Photo()]));

    [Fact]
    public void Three_good_photos_come_out_as_their_bytes()
    {
        var entries = GigRules.CleanPhotos([Photo(), Photo(), Photo()]);

        Assert.Equal(3, entries.Length);
        Assert.All(entries, entry =>
        {
            Assert.Null(entry.Key);
            Assert.Equal(75, entry.Data!.Length);
        });
    }

    private const string Key = "0123456789abcdef0123456789abcdef";

    /// <summary>A listing being edited sends back the addresses it was given for the photos it keeps, in whatever form
    /// the client holds them, instead of the pictures.</summary>
    [Fact]
    public void A_kept_photo_is_named_by_its_address()
    {
        var entries = GigRules.CleanPhotos(
        [
            $"https://shifter.ink/shifter/v1/gigs/photos/{Key}",
            $"/shifter/v1/gigs/photos/{Key}",
            Key,
            Photo(),
        ]);

        Assert.Equal([Key, Key, Key, null], entries.Select(entry => entry.Key));
        Assert.Null(entries[0].Data);
        Assert.NotNull(entries[3].Data);
    }

    [Theory]
    [InlineData("https://shifter.ink/shifter/v1/gigs/photos/0123")]
    [InlineData("https://elsewhere.example/cat.jpg")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF")]
    [InlineData("data:image/jpeg;base64,not base64 at all!")]
    public void Anything_else_is_not_a_photo(string photo)
    {
        var thrown = Assert.Throws<ValidationException>(() => GigRules.CleanPhotos([photo, Photo(), Photo()]));

        Assert.Equal(GigRules.PhotoFormat, thrown.Code);
    }

    [Fact]
    public void A_png_or_an_oversized_photo_is_refused()
    {
        var png = "data:image/png;base64," + new string('A', 100);

        Assert.Throws<ValidationException>(() => GigRules.CleanPhotos([png, Photo(), Photo()]));
        Assert.Throws<ValidationException>(
            () => GigRules.CleanPhotos([Photo(300_000), Photo(), Photo()]));
    }

    /// <summary>The one-pixel JPEG a listing was actually posted with.</summary>
    private const string OnePixel =
        "data:image/jpeg;base64,/9j/4AAQSkZJRgABAQEAYABgAAD/2wBDAAgGBgcGBQgHBwcJCQgKDBQNDAsLDBkSEw8UHRof"
        + "Hh0aHBwgJC4nICIsIxwcKDcpLDAxNDQ0Hyc5PTgyPC4zNDL/wAALCAABAAEBAREA/8QAFAABAAAAAAAAAAAAAAAAAAAA"
        + "Cf/EABQQAQAAAAAAAAAAAAAAAAAAAAD/2gAIAQEAAD8AKp//2Q==";

    /// <summary>A JPEG header saying it is that many pixels each way.</summary>
    private static string JpegOf(int side)
    {
        var bytes = new List<byte> { 0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x11, 0x08 };

        bytes.Add((byte)(side >> 8));
        bytes.Add((byte)(side & 0xFF));
        bytes.Add((byte)(side >> 8));
        bytes.Add((byte)(side & 0xFF));
        bytes.AddRange(new byte[] { 0x03, 0x01, 0x22, 0x00, 0x02, 0x11, 0x01, 0x03, 0x11, 0x01, 0xFF, 0xD9 });

        return "data:image/jpeg;base64," + Convert.ToBase64String(bytes.ToArray());
    }

    /// <summary>A listing was posted whose three photos were one black pixel each, and every client filled its card with a…</summary>
    [Fact]
    public void A_photo_of_one_pixel_is_not_a_photo_of_a_place()
    {
        var thrown = Assert.Throws<ValidationException>(
            () => GigRules.CleanPhotos([OnePixel, OnePixel, OnePixel]));

        Assert.Contains("1px", thrown.Message);
    }

    [Fact]
    public void A_picture_somebody_can_look_at_passes()
    {
        var entries = GigRules.CleanPhotos([JpegOf(64), JpegOf(800), JpegOf(1200)]);

        Assert.Equal(3, entries.Count(entry => entry.Data is not null));
    }

    [Fact]
    public void A_photo_whose_size_cannot_be_read_is_left_alone()
    {
        // The count and the budget still hold; a picture nobody can measure is
        // not by itself a reason to refuse somebody's listing.
        var entries = GigRules.CleanPhotos([Photo(), Photo(), Photo()]);

        Assert.Equal(3, entries.Length);
    }

    [Fact]
    public void Chips_keep_only_their_directions_vocabulary()
    {
        Assert.Equal("punctual,fast", GigRules.CleanChips(["punctual", "fast", "pays-on-time", "made-up"], byEmployer: true));
        Assert.Equal("pays-on-time", GigRules.CleanChips(["pays-on-time", "punctual"], byEmployer: false));
        Assert.Null(GigRules.CleanChips(["nonsense"], byEmployer: true));
        Assert.Null(GigRules.CleanChips(null, byEmployer: false));
    }

    [Fact]
    public void Pay_is_a_base_a_percent_or_both_but_never_neither()
    {
        Assert.Null(GigRules.ValidatePay(250, null));
        Assert.Equal(5m, GigRules.ValidatePay(25_000, 5m));
        Assert.Equal(7.5m, GigRules.ValidatePay(0, 7.46m));
        Assert.Throws<ValidationException>(() => GigRules.ValidatePay(0, null));
        Assert.Throws<ValidationException>(() => GigRules.ValidatePay(-1, 5m));
        Assert.Throws<ValidationException>(() => GigRules.ValidatePay(100, 0m));
        Assert.Throws<ValidationException>(() => GigRules.ValidatePay(100, 101m));
    }

    [Fact]
    public void Every_category_also_has_a_human_name()
    {
        foreach (GigCategory category in Enum.GetValues<GigCategory>())
            Assert.True(GigRules.CategoryRu.ContainsKey(category), category.ToString());
    }
}

