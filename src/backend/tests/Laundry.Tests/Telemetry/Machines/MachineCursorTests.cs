using Laundry.Telemetry.Application.Machines;

namespace Laundry.Tests.Telemetry.Machines;

public class MachineCursorTests
{
    private static readonly Guid Id = Guid.Parse("0f1e2d3c-4b5a-4968-8777-665544332211");

    [Fact]
    public void Encode_ThenDecode_GivesTheSameId()
    {
        var cursor = MachineCursor.Encode(Id);

        Assert.True(MachineCursor.TryDecode(cursor, out var decoded));
        Assert.Equal(Id, decoded);
    }

    [Fact]
    public void Encode_IsUrlSafe_AndHas22Characters()
    {
        for (var i = 0; i < 200; i++)
        {
            var cursor = MachineCursor.Encode(Guid.NewGuid());

            Assert.Equal(22, cursor.Length);
            Assert.DoesNotContain('+', cursor);
            Assert.DoesNotContain('/', cursor);
            Assert.DoesNotContain('=', cursor);
            Assert.True(MachineCursor.TryDecode(cursor, out _));
        }
    }

    [Fact]
    public void Encode_IsStable_ForTheSameId() =>
        Assert.Equal(MachineCursor.Encode(Id), MachineCursor.Encode(Id));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("abc")]
    [InlineData("!!!!!!!!!!!!!!!!!!!!!!")]
    [InlineData("0f1e2d3c-4b5a-4968-8777-665544332211")]
    [InlineData("DwEtPEtaSWiHd2ZVRDMiEQ==")]
    [InlineData("DwEtPEtaSWiHd2ZVRDMiEQAA")]
    [InlineData("DwEtPEtaSWiHd2ZVRDMi")]
    [InlineData("DwEtPEtaSWiHd2ZVRDM+EQ")]
    [InlineData("DwEtPEtaSWiHd2ZVRDM/EQ")]
    [InlineData(" DwEtPEtaSWiHd2ZVRDMiEQ")]
    public void TryDecode_BadInput_Fails(string? cursor) => Assert.False(MachineCursor.TryDecode(cursor, out _));

    [Fact]
    public void TryDecode_OnlyAcceptsTheExactTextOfEncode()
    {
        var cursor = MachineCursor.Encode(Id);
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";

        foreach (var c in alphabet)
        {
            var variant = cursor[..^1] + c;
            if (MachineCursor.TryDecode(variant, out var decoded))
            {
                Assert.Equal(variant, MachineCursor.Encode(decoded));
            }
        }
    }

    [Fact]
    public void TryDecode_FailureLeavesAnEmptyId()
    {
        Assert.False(MachineCursor.TryDecode("nope", out var id));
        Assert.Equal(Guid.Empty, id);
    }
}
