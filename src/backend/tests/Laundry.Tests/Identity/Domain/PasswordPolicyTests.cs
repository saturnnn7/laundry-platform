using Laundry.BuildingBlocks.Domain;
using Laundry.Identity.Domain;

namespace Laundry.Tests.Identity.Domain;

public class PasswordPolicyTests
{
    [Fact]
    public void Limits_AreTenAndOneHundredTwentyEight()
    {
        Assert.Equal(10, PasswordPolicy.MinLength);
        Assert.Equal(128, PasswordPolicy.MaxLength);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(128)]
    public void Validate_LengthInRange_Succeeds(int length)
    {
        var result = PasswordPolicy.Validate(new string('a', length));

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Validate_HasNoCharacterClassRules()
    {
        Assert.True(PasswordPolicy.Validate("aaaaaaaaaa").IsSuccess);
        Assert.True(PasswordPolicy.Validate("1111111111").IsSuccess);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("          ")]
    [InlineData("123456789")]
    public void Validate_TooShortOrBlank_FailsWithTooShort(string? password)
    {
        var result = PasswordPolicy.Validate(password);

        Assert.True(result.IsFailure);
        Assert.Equal("password-too-short", result.Error.Code);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
        Assert.Contains(PasswordPolicy.MinLength.ToString(), result.Error.Description);
    }

    [Fact]
    public void Validate_NineCharacters_FailsWithTooShort()
    {
        Assert.Equal("password-too-short", PasswordPolicy.Validate(new string('a', 9)).Error.Code);
    }

    [Theory]
    [InlineData(129)]
    [InlineData(500)]
    public void Validate_TooLong_FailsWithTooLong(int length)
    {
        var result = PasswordPolicy.Validate(new string('a', length));

        Assert.True(result.IsFailure);
        Assert.Equal("password-too-long", result.Error.Code);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
        Assert.Contains(PasswordPolicy.MaxLength.ToString(), result.Error.Description);
    }
}
