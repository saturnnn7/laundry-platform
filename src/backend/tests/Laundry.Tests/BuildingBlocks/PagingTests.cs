using Laundry.BuildingBlocks.Domain;
using Laundry.Telemetry.Application.Machines;

namespace Laundry.Tests.BuildingBlocks;

public class PagingTests
{
    private static readonly Guid Id = Guid.Parse("0f1e2d3c-4b5a-4968-8777-665544332211");

    [Fact]
    public void Cursor_RoundTrips()
    {
        var text = GuidCursor.Encode(Id);

        Assert.Equal(22, text.Length);
        Assert.True(GuidCursor.TryDecode(text, out var decoded));
        Assert.Equal(Id, decoded);
    }

    [Fact]
    public void Cursor_TheSameIdAlwaysGivesTheSameText() =>
        Assert.Equal(GuidCursor.Encode(Id), GuidCursor.Encode(Id));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("0f1e2d3c-4b5a-4968-8777-665544332211")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAB")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("AAAAAAAAAAAAAAAAAAAA+/")]
    public void Cursor_ATextThatEncodeDidNotMake_IsRefused(string? text)
    {
        Assert.False(GuidCursor.TryDecode(text, out var id));
        Assert.Equal(Guid.Empty, id);
    }

    [Fact]
    public void Cursor_SortsLikeTheDatabaseSortsUuids()
    {
        var low = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var high = Guid.Parse("ff000000-0000-0000-0000-000000000000");

        Assert.True(GuidCursor.TryDecode(GuidCursor.Encode(high), out var back));
        Assert.Equal(high, back);
        Assert.True(low.ToByteArray(bigEndian: true).AsSpan().SequenceCompareTo(high.ToByteArray(bigEndian: true)) < 0);
    }

    [Fact]
    public void MachineCursor_StillAcceptsAndMakesTheSameText()
    {
        Assert.Equal(GuidCursor.Encode(Id), MachineCursor.Encode(Id));
        Assert.True(MachineCursor.TryDecode(GuidCursor.Encode(Id), out var id));
        Assert.Equal(Id, id);
    }

    [Theory]
    [InlineData(null, 50)]
    [InlineData(1, 1)]
    [InlineData(50, 50)]
    [InlineData(100, 100)]
    public void Limit_InsideTheRange_IsKept(int? given, int expected)
    {
        var result = Paging.ResolveLimit(given);

        Assert.True(result.IsSuccess);
        Assert.Equal(expected, result.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(101)]
    [InlineData(int.MaxValue)]
    [InlineData(int.MinValue)]
    public void Limit_OutsideTheRange_IsInvalidLimit(int given)
    {
        var result = Paging.ResolveLimit(given);

        Assert.True(result.IsFailure);
        Assert.Equal("invalid-limit", result.Error.Code);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
    }

    [Fact]
    public void Cursor_NoneMeansTheFirstPage()
    {
        var result = Paging.ResolveCursor(null);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value);
    }

    [Fact]
    public void Cursor_AGoodOneGivesItsId()
    {
        var result = Paging.ResolveCursor(GuidCursor.Encode(Id));

        Assert.True(result.IsSuccess);
        Assert.Equal(Id, result.Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("garbage")]
    public void Cursor_ABadOne_IsInvalidCursor(string text)
    {
        var result = Paging.ResolveCursor(text);

        Assert.True(result.IsFailure);
        Assert.Equal("invalid-cursor", result.Error.Code);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
    }
}
