using Laundry.BuildingBlocks.Domain;
using Laundry.Resources.Domain;

namespace Laundry.Tests.Resources.Domain;

public class DeviceIdTests
{
    [Theory]
    [InlineData("abc")]
    [InlineData("washer-01")]
    [InlineData("Dryer_A7")]
    [InlineData("ABC-123_xyz")]
    public void Create_ValidValue_Succeeds(string input)
    {
        var result = DeviceId.Create(input);

        Assert.True(result.IsSuccess);
        Assert.Equal(input, result.Value.Value);
        Assert.Equal(input, result.Value.ToString());
    }

    [Fact]
    public void Create_AtLengthLimits_Succeeds()
    {
        Assert.True(DeviceId.Create(new string('a', 3)).IsSuccess);
        Assert.True(DeviceId.Create(new string('a', 64)).IsSuccess);
    }

    [Fact]
    public void Create_IsCaseSensitive()
    {
        Assert.NotEqual(DeviceId.Create("Washer1").Value, DeviceId.Create("washer1").Value);
        Assert.Equal(DeviceId.Create("Washer1").Value, DeviceId.Create("Washer1").Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ab")]
    [InlineData("a")]
    [InlineData("washer 1")]
    [InlineData("washer/1")]
    [InlineData("washer.1")]
    [InlineData("washer#1")]
    [InlineData("washer+1")]
    [InlineData(" washer1")]
    [InlineData("washer1\n")]
    [InlineData("w\u00E4sher1")]
    public void Create_Invalid_Fails(string? input)
    {
        var result = DeviceId.Create(input);

        Assert.True(result.IsFailure);
        Assert.Equal("device-id-invalid", result.Error.Code);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
    }

    [Fact]
    public void Create_TooLong_Fails()
    {
        var result = DeviceId.Create(new string('a', 65));

        Assert.True(result.IsFailure);
        Assert.Equal("device-id-invalid", result.Error.Code);
    }
}
