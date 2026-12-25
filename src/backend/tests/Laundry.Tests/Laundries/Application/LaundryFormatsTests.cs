using Laundry.BuildingBlocks.Domain;
using Laundry.Laundries.Application;
using Laundry.Laundries.Domain;

namespace Laundry.Tests.Laundries.Application;

public class LaundryFormatsTests
{
    [Theory]
    [InlineData("00:00", 0, 0)]
    [InlineData("08:30", 8, 30)]
    [InlineData("23:59", 23, 59)]
    public void ParseTime_AcceptsHHmm(string text, int hour, int minute)
    {
        var result = LaundryFormats.ParseTime(text);

        Assert.True(result.IsSuccess);
        Assert.Equal(new TimeOnly(hour, minute), result.Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("8:00")]
    [InlineData("08:5")]
    [InlineData("08:00:00")]
    [InlineData("08:00:30")]
    [InlineData("24:00")]
    [InlineData("12:60")]
    [InlineData("8.00")]
    [InlineData("0800")]
    [InlineData(" 08:00")]
    [InlineData("08:00 ")]
    [InlineData("08:00 AM")]
    [InlineData("-1:00")]
    public void ParseTime_RefusesEverythingElse(string? text)
    {
        var result = LaundryFormats.ParseTime(text);

        Assert.True(result.IsFailure);
        Assert.Equal("laundry-time-format-invalid", result.Error.Code);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
    }

    [Fact]
    public void FormatTime_WritesTwoDigitsAndNoCultureSeparators() =>
        Assert.Equal("07:05", LaundryFormats.FormatTime(new TimeOnly(7, 5)));

    [Theory]
    [InlineData("public", Visibility.Public)]
    [InlineData("Public", Visibility.Public)]
    [InlineData("PUBLIC", Visibility.Public)]
    [InlineData("private", Visibility.Private)]
    [InlineData("Private", Visibility.Private)]
    public void ParseVisibility_AcceptsTheTwoWordsInAnyCase(string text, Visibility expected) =>
        Assert.Equal(expected, LaundryFormats.ParseVisibility(text).Value);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" public")]
    [InlineData("public ")]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("secret")]
    public void ParseVisibility_RefusesEverythingElse(string? text)
    {
        var result = LaundryFormats.ParseVisibility(text);

        Assert.True(result.IsFailure);
        Assert.Equal("laundry-visibility-invalid", result.Error.Code);
    }


    [Theory]
    [InlineData("resident", LaundryRole.Resident)]
    [InlineData("Technician", LaundryRole.Technician)]
    [InlineData("ADMIN", LaundryRole.Admin)]
    public void ParseRole_AcceptsTheThreeWordsInAnyCase(string text, LaundryRole expected) =>
        Assert.Equal(expected, LaundryFormats.ParseRole(text).Value);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" admin")]
    [InlineData("owner")]
    [InlineData("0")]
    [InlineData("2")]
    public void ParseRole_RefusesEverythingElse(string? text)
    {
        var result = LaundryFormats.ParseRole(text);

        Assert.True(result.IsFailure);
        Assert.Equal("role-invalid", result.Error.Code);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
    }
    [Fact]
    public void Enums_AreWrittenInLowerCase()
    {
        Assert.Equal("public", LaundryFormats.Format(Visibility.Public));
        Assert.Equal("private", LaundryFormats.Format(Visibility.Private));
        Assert.Equal("resident", LaundryFormats.Format(LaundryRole.Resident));
        Assert.Equal("technician", LaundryFormats.Format(LaundryRole.Technician));
        Assert.Equal("admin", LaundryFormats.Format(LaundryRole.Admin));
    }
}
