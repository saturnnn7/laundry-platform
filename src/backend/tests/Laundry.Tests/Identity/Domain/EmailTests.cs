using Laundry.BuildingBlocks.Domain;
using Laundry.Identity.Domain;

namespace Laundry.Tests.Identity.Domain;

public class EmailTests
{
    private static string Address(int local, params int[] labels) =>
        new string('a', local) + "@" + string.Join('.', labels.Select(n => new string('b', n)));

    private static void AssertInvalid(string? input)
    {
        var result = Email.Create(input);

        Assert.True(result.IsFailure);
        Assert.Equal("email-invalid", result.Error.Code);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
        Assert.False(string.IsNullOrWhiteSpace(result.Error.Description));
        if (!string.IsNullOrWhiteSpace(input))
        {
            Assert.DoesNotContain(input.Trim(), result.Error.Description);
        }
    }

    [Theory]
    [InlineData("user@example.com", "user@example.com")]
    [InlineData("  User@Example.COM  ", "user@example.com")]
    [InlineData("\tA.B+tag@Mail.Example.Org\n", "a.b+tag@mail.example.org")]
    public void Create_ValidAddress_TrimsAndLowerCases(string input, string expected)
    {
        var result = Email.Create(input);

        Assert.True(result.IsSuccess);
        Assert.Equal(expected, result.Value.Value);
        Assert.Equal(expected, result.Value.ToString());
    }

    [Fact]
    public void Create_SameAddressInDifferentCase_IsEqual()
    {
        Assert.Equal(Email.Create("A@b.co").Value, Email.Create(" a@B.CO").Value);
    }

    [Fact]
    public void Create_AtAllLimits_Succeeds()
    {
        // 64 + 1 + 63 + 1 + 63 + 1 + 61 = 254
        var input = Address(64, 63, 63, 61);

        Assert.Equal(254, input.Length);
        Assert.True(Email.Create(input).IsSuccess);
    }

    [Fact]
    public void Create_LocalPartOverLimit_Fails() => AssertInvalid(Address(65, 10, 10));

    [Fact]
    public void Create_LabelOverLimit_Fails() => AssertInvalid(Address(5, 64, 10));

    [Fact]
    public void Create_TotalLengthOverLimit_Fails()
    {
        // 64 + 1 + 63 + 1 + 63 + 1 + 62 = 255
        var input = Address(64, 63, 63, 62);

        Assert.Equal(255, input.Length);
        AssertInvalid(input);
    }

    [Fact]
    public void Create_LabelAtLimit_Succeeds() => Assert.True(Email.Create(Address(5, 63, 2)).IsSuccess);

    [Fact]
    public void Create_LocalPartAtLimit_Succeeds() => Assert.True(Email.Create(Address(64, 3, 2)).IsSuccess);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    public void Create_NullEmptyOrWhitespace_Fails(string? input) => AssertInvalid(input);

    [Theory]
    [InlineData("userexample.com")]
    [InlineData("a@b@example.com")]
    [InlineData("@@example.com")]
    public void Create_NotExactlyOneAt_Fails(string input) => AssertInvalid(input);

    [Theory]
    [InlineData("@example.com")]
    public void Create_EmptyLocalPart_Fails(string input) => AssertInvalid(input);

    [Theory]
    [InlineData("user@")]
    [InlineData("user@localhost")]
    [InlineData("user@.example.com")]
    [InlineData("user@example.com.")]
    [InlineData("user@example..com")]
    [InlineData("user@.")]
    public void Create_BadDomain_Fails(string input) => AssertInvalid(input);

    [Theory]
    [InlineData("us er@example.com")]
    [InlineData("user@exa mple.com")]
    [InlineData("us\ter@example.com")]
    [InlineData("us\u0001er@example.com")]
    [InlineData("us\u007Fer@example.com")]
    [InlineData("us<er@example.com")]
    [InlineData("us>er@example.com")]
    [InlineData("us(er@example.com")]
    [InlineData("us)er@example.com")]
    [InlineData("us[er@example.com")]
    [InlineData("us]er@example.com")]
    [InlineData("us,er@example.com")]
    [InlineData("us;er@example.com")]
    [InlineData("us:er@example.com")]
    [InlineData("us\\er@example.com")]
    [InlineData("us\"er@example.com")]
    [InlineData("user@exam,ple.com")]
    public void Create_ForbiddenCharacter_Fails(string input) => AssertInvalid(input);
}
