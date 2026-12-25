using Laundry.BuildingBlocks.Domain;
using Laundry.Laundries.Application;
using Laundry.Laundries.Domain;

namespace Laundry.Tests.Laundries.Application;

public class InviteCodesTests
{
    [Fact]
    public void Alphabet_Has32CharactersWithoutTheOnesThatLookAlike()
    {
        Assert.Equal("23456789ABCDEFGHJKLMNPQRSTUVWXYZ", InviteCodes.Alphabet);
        Assert.Equal(32, InviteCodes.Alphabet.Length);
        Assert.Equal(32, InviteCodes.Alphabet.Distinct().Count());
        Assert.DoesNotContain('0', InviteCodes.Alphabet);
        Assert.DoesNotContain('1', InviteCodes.Alphabet);
        Assert.DoesNotContain('I', InviteCodes.Alphabet);
        Assert.DoesNotContain('O', InviteCodes.Alphabet);
        Assert.Equal(InviteCodes.Alphabet.Order().ToArray(), InviteCodes.Alphabet.ToArray());
    }

    [Fact]
    public void Generate_MakesTenCharactersFromTheAlphabet()
    {
        for (var i = 0; i < 500; i++)
        {
            var code = InviteCodes.Generate();

            Assert.Equal(10, code.Length);
            Assert.Equal(InviteCodes.Length, code.Length);
            Assert.All(code, c => Assert.Contains(c, InviteCodes.Alphabet));
        }
    }

    [Fact]
    public void Generate_GivesADifferentCodeEachTime()
    {
        var codes = Enumerable.Range(0, 2000).Select(_ => InviteCodes.Generate()).ToHashSet();

        Assert.Equal(2000, codes.Count);
    }

    [Fact]
    public void Generate_UsesEveryCharacterOfTheAlphabet_AtAboutTheSameRate()
    {
        // 32000 draws: each of the 32 characters is expected 1000 times. A bias such as a
        // remainder (a modulo of a byte over 32 would be even, but of 26 or 33 would not) would
        // show far outside this window.
        var counts = new Dictionary<char, int>();
        for (var i = 0; i < 3200; i++)
        {
            foreach (var c in InviteCodes.Generate())
            {
                counts[c] = counts.GetValueOrDefault(c) + 1;
            }
        }

        Assert.Equal(32, counts.Count);
        Assert.All(counts.Values, n => Assert.InRange(n, 800, 1200));
    }

    [Theory]
    [InlineData("abc234", "ABC234")]
    [InlineData("  abc234  ", "ABC234")]
    [InlineData("\tAbC234\n", "ABC234")]
    [InlineData("ABC234", "ABC234")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    public void Normalize_TrimsAndUpperCases(string text, string expected) =>
        Assert.Equal(expected, InviteCodes.Normalize(text));

    [Fact]
    public void Normalize_OfNull_IsEmpty() => Assert.Equal(string.Empty, InviteCodes.Normalize(null));

    [Fact]
    public void Normalize_KeepsTheSpacesInsideTheCode() => Assert.Equal("AB C", InviteCodes.Normalize(" ab c "));

    [Fact]
    public void Hash_IsTheSha256OfTheNormalizedCodeInLowerCaseHex()
    {
        // SHA-256 of the three bytes "ABC".
        const string expected = "b5d4045c3f466fa91fe2cc6abe79232a1a57cdf104f7a26e716e0a1e2789df78";

        Assert.Equal(expected, InviteCodes.Hash("ABC"));
        Assert.Equal(expected, InviteCodes.Hash("abc"));
        Assert.Equal(expected, InviteCodes.Hash("  aBc \n"));
    }

    [Fact]
    public void Hash_IsStableAndDiffersForDifferentCodes()
    {
        var a = InviteCodes.Generate();
        var b = InviteCodes.Generate();

        Assert.Equal(InviteCodes.Hash(a), InviteCodes.Hash(a));
        Assert.NotEqual(InviteCodes.Hash(a), InviteCodes.Hash(b));
        Assert.Equal(64, InviteCodes.Hash(a).Length);
        Assert.Matches("^[0-9a-f]{64}$", InviteCodes.Hash(a));
    }

    [Fact]
    public void Hash_DoesNotContainTheCode()
    {
        var code = InviteCodes.Generate();

        Assert.DoesNotContain(code, InviteCodes.Hash(code), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Hash_FitsTheInviteAndIsNotRefusedByTheDomain()
    {
        var invite = Invite.Create(
            LaundryId.New(),
            InviteCodes.Hash(InviteCodes.Generate()),
            LaundryRole.Resident,
            1,
            DateTimeOffset.UtcNow.AddDays(1),
            DateTimeOffset.UtcNow);

        Assert.True(invite.IsSuccess);
        Assert.True(InviteCodes.Hash("x").Length <= Invite.CodeHashMaxLength);
    }

    [Theory]
    [InlineData("2099-01-20T12:00:00Z", 12)]
    [InlineData("2099-01-20T12:00Z", 12)]
    [InlineData("2099-01-20T12:00:00.123Z", 12)]
    [InlineData("2099-01-20T14:00:00+02:00", 12)]
    [InlineData("2099-01-20T07:00:00-05:00", 12)]
    public void ParseExpiresAt_AcceptsATimeWithZOrAnOffset(string text, int utcHour)
    {
        var result = LaundryFormats.ParseExpiresAt(text);

        Assert.True(result.IsSuccess);
        Assert.Equal(utcHour, result.Value.UtcDateTime.Hour);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("2099-01-20")]
    [InlineData("2099-01-20T12:00")]
    [InlineData("2099-01-20T12:00:00")]
    [InlineData("2099-01-20T12:00:00.5")]
    [InlineData("2099-01-20 12:00:00Z")]
    [InlineData("2099-01-20T12:00:00z")]
    [InlineData("2099-01-20T12:00:00+0200")]
    [InlineData("2099-01-20T12:00:00+02")]
    [InlineData("2099-13-20T12:00:00Z")]
    [InlineData("2099-01-32T12:00:00Z")]
    [InlineData("2099-01-20T25:00:00Z")]
    [InlineData(" 2099-01-20T12:00:00Z")]
    [InlineData("2099-01-20T12:00:00Z ")]
    [InlineData("tomorrow")]
    [InlineData("1750000000")]
    public void ParseExpiresAt_RefusesEverythingElse(string? text)
    {
        var result = LaundryFormats.ParseExpiresAt(text);

        Assert.True(result.IsFailure);
        Assert.Equal("invite-expires-at-format-invalid", result.Error.Code);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
    }

    [Fact]
    public void InviteStates_AreWrittenAsWords()
    {
        Assert.Equal("active", LaundryFormats.Format(InviteState.Active));
        Assert.Equal("expired", LaundryFormats.Format(InviteState.Expired));
        Assert.Equal("revoked", LaundryFormats.Format(InviteState.Revoked));
        Assert.Equal("used-up", LaundryFormats.Format(InviteState.UsedUp));
    }

    [Fact]
    public void StateOf_AgreesWithGetState()
    {
        var now = new DateTimeOffset(2027, 1, 10, 12, 0, 0, TimeSpan.Zero);
        var invite = Invite.Create(LaundryId.New(), InviteCodes.Hash("ABC"), LaundryRole.Resident, 2, now.AddDays(1), now).Value;

        Assert.Equal(invite.GetState(now), Invite.StateOf(null, 0, 2, now.AddDays(1), now));
        Assert.Equal(invite.GetState(now.AddDays(2)), Invite.StateOf(null, 0, 2, now.AddDays(1), now.AddDays(2)));
        Assert.Equal(InviteState.Revoked, Invite.StateOf(now, 2, 2, now.AddDays(-1), now));
        Assert.Equal(InviteState.UsedUp, Invite.StateOf(null, 2, 2, now.AddDays(-1), now));
        Assert.Equal(InviteState.Expired, Invite.StateOf(null, 1, 2, now, now));
    }
}
