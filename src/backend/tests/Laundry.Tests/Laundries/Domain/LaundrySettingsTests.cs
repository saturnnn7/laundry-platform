using Laundry.BuildingBlocks.Domain;
using Laundry.Laundries.Domain;
using static Laundry.Tests.Laundries.Domain.LaundryData;

namespace Laundry.Tests.Laundries.Domain;

public class LaundrySettingsTests
{
    [Fact]
    public void Create_WithValidInput_SetsEverythingAndMakesTheCreatorAdmin()
    {
        var result = TryCreate(
            creator: Account(7),
            name: "  Campus Laundry  ",
            city: " Warsaw ",
            currency: "pln",
            opensAt: new TimeOnly(6, 30),
            closesAt: new TimeOnly(23, 59),
            visibility: Visibility.Private);

        Assert.True(result.IsSuccess);
        var laundry = result.Value;
        Assert.NotEqual(Guid.Empty, laundry.Id.Value);
        Assert.Equal("Campus Laundry", laundry.Name);
        Assert.Equal("Warsaw", laundry.City);
        Assert.Equal("Europe/Warsaw", laundry.TimeZoneId);
        Assert.Equal("PLN", laundry.Currency);
        Assert.Equal(new TimeOnly(6, 30), laundry.OpensAt);
        Assert.Equal(new TimeOnly(23, 59), laundry.ClosesAt);
        Assert.Equal(Visibility.Private, laundry.Visibility);
        Assert.Equal(Now, laundry.CreatedAt);
        Assert.Equal(1, laundry.Version);

        var member = Assert.Single(laundry.Memberships);
        Assert.Equal(laundry.Id, member.LaundryId);
        Assert.Equal(Account(7), member.AccountId);
        Assert.Equal(LaundryRole.Admin, member.Role);
        Assert.Equal(Now, member.JoinedAt);
    }

    [Fact]
    public void Create_WithALocalTime_StoresUtc()
    {
        var local = new DateTimeOffset(2027, 1, 10, 14, 0, 0, TimeSpan.FromHours(2));

        var laundry = TryCreate(now: local).Value;

        Assert.Equal(TimeSpan.Zero, laundry.CreatedAt.Offset);
        Assert.Equal(Now, laundry.CreatedAt);
        Assert.Equal(TimeSpan.Zero, laundry.Memberships.Single().JoinedAt.Offset);
    }

    [Fact]
    public void Create_TwoLaundries_HaveDifferentIds() =>
        Assert.NotEqual(NewLaundry().Id, NewLaundry().Id);

    [Fact]
    public void Create_WithAnEmptyCreator_IsRejected() =>
        AssertError(TryCreate(creator: new AccountId(Guid.Empty)), "account-invalid", ErrorType.Validation);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    public void Create_WithAnEmptyName_IsRejected(string? name) =>
        AssertError(TryCreate(name: name), "laundry-name-invalid", ErrorType.Validation);

    [Fact]
    public void Create_Name_AcceptsExactlyTheLimit()
    {
        Assert.True(TryCreate(name: new string('a', 100)).IsSuccess);
        AssertError(TryCreate(name: new string('a', 101)), "laundry-name-invalid", ErrorType.Validation);
    }

    [Fact]
    public void Create_Name_IsMeasuredAfterTrimming()
    {
        var result = TryCreate(name: "  " + new string('a', 100) + "  ");

        Assert.True(result.IsSuccess);
        Assert.Equal(100, result.Value.Name.Length);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_WithAnEmptyCity_IsRejected(string? city) =>
        AssertError(TryCreate(city: city), "laundry-city-invalid", ErrorType.Validation);

    [Theory]
    [InlineData("A\0B")]
    [InlineData("A\tB")]
    [InlineData("A\nB")]
    [InlineData("A\u007fB")]
    [InlineData("A\u0085B")]
    public void Create_WithAControlCharacterInside_IsRejected(string text)
    {
        AssertError(TryCreate(name: text), "laundry-name-invalid", ErrorType.Validation);
        AssertError(TryCreate(city: text), "laundry-city-invalid", ErrorType.Validation);
    }

    [Fact]
    public void Create_ControlWhitespaceAtTheEnds_IsTrimmedAway()
    {
        var result = TryCreate(name: "\tCampus\n", city: "\nWarsaw\t");

        Assert.True(result.IsSuccess);
        Assert.Equal("Campus", result.Value.Name);
        Assert.Equal("Warsaw", result.Value.City);
    }

    [Fact]
    public void Create_City_AcceptsExactlyTheLimit()
    {
        Assert.True(TryCreate(city: new string('a', 100)).IsSuccess);
        AssertError(TryCreate(city: new string('a', 101)), "laundry-city-invalid", ErrorType.Validation);
        Assert.Equal(100, TryCreate(city: "  " + new string('a', 100) + " ").Value.City.Length);
    }

    [Theory]
    [InlineData("Europe/Warsaw")]
    [InlineData("America/New_York")]
    [InlineData("Asia/Kolkata")]
    [InlineData("Australia/Lord_Howe")]
    [InlineData("Pacific/Auckland")]
    [InlineData("Etc/GMT+1")]
    [InlineData("UTC")]
    public void Create_WithAnIanaTimeZone_IsAccepted(string id)
    {
        var result = TryCreate(timeZoneId: id);

        Assert.True(result.IsSuccess);
        Assert.Equal(id, result.Value.TimeZoneId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("Central European Standard Time")]
    [InlineData("W. Europe Standard Time")]
    [InlineData("Eastern Standard Time")]
    [InlineData("+01:00")]
    [InlineData("-05:00")]
    [InlineData("UTC+01:00")]
    [InlineData("GMT+1")]
    [InlineData("Europe/Nowhere")]
    [InlineData("Nowhere")]
    [InlineData("Local")]
    [InlineData("europe/warsaw")]
    [InlineData("EUROPE/WARSAW")]
    [InlineData("Europe/warsaw")]
    [InlineData("utc")]
    [InlineData("Europe/Warsaw ")]
    [InlineData(" Europe/Warsaw")]
    [InlineData("Europe//Warsaw")]
    [InlineData("../Europe/Warsaw")]
    [InlineData("Europe/Warsaw/")]
    [InlineData("Europe")]
    [InlineData("posixrules")]
    [InlineData("Europe/Warsaw\0")]
    public void Create_WithAnythingButAnExactIanaTimeZone_IsRejected(string? id) =>
        AssertError(TryCreate(timeZoneId: id), "laundry-time-zone-invalid", ErrorType.Validation);

    [Fact]
    public void Create_TimeZoneLongerThanTheColumn_IsRejected() =>
        AssertError(TryCreate(timeZoneId: "Europe/" + new string('a', 60)), "laundry-time-zone-invalid", ErrorType.Validation);

    [Theory]
    [InlineData("PLN", "PLN")]
    [InlineData("eur", "EUR")]
    [InlineData("UsD", "USD")]
    [InlineData("ZZZ", "ZZZ")]
    public void Create_Currency_IsStoredUpperCase(string given, string stored) =>
        Assert.Equal(stored, TryCreate(currency: given).Value.Currency);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("PL")]
    [InlineData("PLNN")]
    [InlineData("P1N")]
    [InlineData("123")]
    [InlineData("P-N")]
    [InlineData("PL ")]
    [InlineData(" PLN")]
    [InlineData("P\u0141N")]
    [InlineData("\u00c9UR")]
    public void Create_WithABadCurrency_IsRejected(string? currency) =>
        AssertError(TryCreate(currency: currency), "laundry-currency-invalid", ErrorType.Validation);

    [Fact]
    public void Create_Hours_AcceptTheFullDayAndTheShortestOpening()
    {
        Assert.True(TryCreate(opensAt: new TimeOnly(0, 0), closesAt: new TimeOnly(23, 59)).IsSuccess);
        Assert.True(TryCreate(opensAt: new TimeOnly(8, 0), closesAt: new TimeOnly(8, 1)).IsSuccess);
    }

    [Fact]
    public void Create_OpeningAtTheClosingTime_IsRejected() =>
        AssertError(
            TryCreate(opensAt: new TimeOnly(8, 0), closesAt: new TimeOnly(8, 0)),
            "laundry-hours-invalid",
            ErrorType.Validation);

    [Fact]
    public void Create_ClosingBeforeOpening_IsRejected() =>
        AssertError(
            TryCreate(opensAt: new TimeOnly(22, 0), closesAt: new TimeOnly(8, 0)),
            "laundry-hours-invalid",
            ErrorType.Validation);

    [Fact]
    public void Create_OneMinuteTooLate_IsRejected() =>
        AssertError(
            TryCreate(opensAt: new TimeOnly(8, 1), closesAt: new TimeOnly(8, 0)),
            "laundry-hours-invalid",
            ErrorType.Validation);

    [Fact]
    public void Create_HoursWithSeconds_AreRejected()
    {
        AssertError(
            TryCreate(opensAt: new TimeOnly(8, 0, 30), closesAt: new TimeOnly(22, 0)),
            "laundry-hours-not-whole-minutes",
            ErrorType.Validation);
        AssertError(
            TryCreate(opensAt: new TimeOnly(8, 0), closesAt: new TimeOnly(22, 0, 1)),
            "laundry-hours-not-whole-minutes",
            ErrorType.Validation);
    }

    [Fact]
    public void Create_HoursWithAFractionOfASecond_AreRejected()
    {
        AssertError(
            TryCreate(opensAt: new TimeOnly(8, 0).Add(TimeSpan.FromTicks(1)), closesAt: new TimeOnly(22, 0)),
            "laundry-hours-not-whole-minutes",
            ErrorType.Validation);
        AssertError(
            TryCreate(opensAt: new TimeOnly(8, 0), closesAt: TimeOnly.MaxValue),
            "laundry-hours-not-whole-minutes",
            ErrorType.Validation);
    }

    [Fact]
    public void Create_WithAnUnknownVisibility_IsRejected() =>
        AssertError(TryCreate(visibility: (Visibility)99), "laundry-visibility-invalid", ErrorType.Validation);

    [Fact]
    public void UpdateSettings_ChangesEverySetting()
    {
        var laundry = NewLaundryWithMembers();

        var result = laundry.UpdateSettings(
            " Dorm 5 ", " Krakow ", "America/New_York", "usd", new TimeOnly(7, 15), new TimeOnly(23, 45), Visibility.Private);

        Assert.True(result.IsSuccess);
        Assert.Equal("Dorm 5", laundry.Name);
        Assert.Equal("Krakow", laundry.City);
        Assert.Equal("America/New_York", laundry.TimeZoneId);
        Assert.Equal("USD", laundry.Currency);
        Assert.Equal(new TimeOnly(7, 15), laundry.OpensAt);
        Assert.Equal(new TimeOnly(23, 45), laundry.ClosesAt);
        Assert.Equal(Visibility.Private, laundry.Visibility);
    }

    [Fact]
    public void UpdateSettings_RaisesTheVersionOnceAndKeepsTheMembersAndTheCreationTime()
    {
        var laundry = NewLaundryWithMembers();
        var members = laundry.Memberships.Select(m => (m.AccountId, m.Role)).ToList();

        laundry.UpdateSettings("New name", "Gdansk", "UTC", "EUR", Opens, Closes, Visibility.Private);

        Assert.Equal(2, laundry.Version);
        Assert.Equal(Now, laundry.CreatedAt);
        Assert.Equal(members, laundry.Memberships.Select(m => (m.AccountId, m.Role)).ToList());
    }

    [Theory]
    [InlineData("Other name", "Warsaw", "Europe/Warsaw", "PLN", 8, 22, Visibility.Public)]
    [InlineData("Campus Laundry", "Krakow", "Europe/Warsaw", "PLN", 8, 22, Visibility.Public)]
    [InlineData("Campus Laundry", "Warsaw", "UTC", "PLN", 8, 22, Visibility.Public)]
    [InlineData("Campus Laundry", "Warsaw", "Europe/Warsaw", "EUR", 8, 22, Visibility.Public)]
    [InlineData("Campus Laundry", "Warsaw", "Europe/Warsaw", "PLN", 9, 22, Visibility.Public)]
    [InlineData("Campus Laundry", "Warsaw", "Europe/Warsaw", "PLN", 8, 21, Visibility.Public)]
    [InlineData("Campus Laundry", "Warsaw", "Europe/Warsaw", "PLN", 8, 22, Visibility.Private)]
    public void UpdateSettings_ChangingAnyOneValue_RaisesTheVersionByOne(
        string name, string city, string timeZone, string currency, int opens, int closes, Visibility visibility)
    {
        var laundry = NewLaundry();

        var result = laundry.UpdateSettings(name, city, timeZone, currency, new TimeOnly(opens, 0), new TimeOnly(closes, 0), visibility);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, laundry.Version);
    }

    [Theory]
    [InlineData("Campus Laundry", "pln")]
    [InlineData("  Campus Laundry  ", "PLN")]
    public void UpdateSettings_WithTheSameValues_LeavesTheVersionAlone(string name, string currency)
    {
        var laundry = NewLaundry();

        var result = laundry.UpdateSettings(name, "Warsaw", "Europe/Warsaw", currency, Opens, Closes, Visibility.Public);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, laundry.Version);
    }

    [Fact]
    public void UpdateSettings_ThatIsRefused_LeavesTheVersionAlone()
    {
        var laundry = NewLaundry();

        var result = laundry.UpdateSettings("", "Warsaw", "Europe/Warsaw", "PLN", Opens, Closes, Visibility.Public);

        Assert.True(result.IsFailure);
        Assert.Equal(1, laundry.Version);
    }

    [Fact]
    public void Create_WithAGivenId_UsesIt()
    {
        var id = new LaundryId(Guid.Parse("0f1e2d3c-4b5a-4968-8777-665544332211"));

        var laundry = TryCreate(id: id).Value;

        Assert.Equal(id, laundry.Id);
        Assert.Equal(laundry.Id, laundry.Memberships.Single().LaundryId);
        Assert.Equal(1, laundry.Version);
    }

    [Fact]
    public void Create_WithoutAnId_MakesANewOneEachTime()
    {
        Assert.NotEqual(TryCreate().Value.Id, TryCreate().Value.Id);
        Assert.NotEqual(Guid.Empty, TryCreate().Value.Id.Value);
    }

    [Fact]
    public void Create_WithAnEmptyId_IsRefused()
    {
        var result = TryCreate(id: new LaundryId(Guid.Empty));

        Assert.True(result.IsFailure);
        Assert.Equal("laundry-id-invalid", result.Error.Code);
    }

    [Theory]
    [InlineData("", "Gdansk", "UTC", "EUR", "laundry-name-invalid")]
    [InlineData("New name", " ", "UTC", "EUR", "laundry-city-invalid")]
    [InlineData("New name", "Gdansk", "europe/warsaw", "EUR", "laundry-time-zone-invalid")]
    [InlineData("New name", "Gdansk", "UTC", "EU", "laundry-currency-invalid")]
    public void UpdateSettings_WithABadValue_FailsAndChangesNothing(string name, string city, string zone, string currency, string code)
    {
        var laundry = NewLaundry();

        var result = laundry.UpdateSettings(name, city, zone, currency, new TimeOnly(9, 0), new TimeOnly(21, 0), Visibility.Private);

        AssertError(result, code, ErrorType.Validation);
        Assert.Equal("Campus Laundry", laundry.Name);
        Assert.Equal("Warsaw", laundry.City);
        Assert.Equal("Europe/Warsaw", laundry.TimeZoneId);
        Assert.Equal("PLN", laundry.Currency);
        Assert.Equal(Opens, laundry.OpensAt);
        Assert.Equal(Closes, laundry.ClosesAt);
        Assert.Equal(Visibility.Public, laundry.Visibility);
    }

    [Fact]
    public void UpdateSettings_WithBadHours_FailsAndChangesNothing()
    {
        var laundry = NewLaundry();

        AssertError(
            laundry.UpdateSettings("Other", "Other", "UTC", "EUR", new TimeOnly(22, 0), new TimeOnly(8, 0), Visibility.Private),
            "laundry-hours-invalid",
            ErrorType.Validation);
        AssertError(
            laundry.UpdateSettings("Other", "Other", "UTC", "EUR", new TimeOnly(8, 0, 5), new TimeOnly(22, 0), Visibility.Private),
            "laundry-hours-not-whole-minutes",
            ErrorType.Validation);
        AssertError(
            laundry.UpdateSettings("Other", "Other", "UTC", "EUR", Opens, Closes, (Visibility)7),
            "laundry-visibility-invalid",
            ErrorType.Validation);

        Assert.Equal("Campus Laundry", laundry.Name);
        Assert.Equal(Opens, laundry.OpensAt);
        Assert.Equal(Visibility.Public, laundry.Visibility);
    }
}
