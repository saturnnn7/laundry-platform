using Laundry.BuildingBlocks.Domain;
using Laundry.Resources.Domain;

namespace Laundry.Tests.Resources.Domain;

public class MachineProgramTests
{
    private static readonly Guid Location = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    private static Result<MachineProgram> Make(string? key = "cotton-40", MachineKind kind = MachineKind.Washer, string? name = "Cotton 40", int? minutes = 60) =>
        MachineProgram.Create(Location, key, kind, name, minutes);

    private static void AssertInvalid<T>(Result<T> result, string code)
    {
        Assert.True(result.IsFailure);
        Assert.Equal(code, result.Error.Code);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
    }

    [Fact]
    public void Create_ValidInput_Succeeds()
    {
        var program = Make().Value;

        Assert.NotEqual(Guid.Empty, program.Id.Value);
        Assert.Equal(Location, program.LocationId);
        Assert.Equal("cotton-40", program.Key);
        Assert.Equal(MachineKind.Washer, program.Kind);
        Assert.Equal("Cotton 40", program.Name);
        Assert.Equal(60, program.Minutes);
    }

    [Fact]
    public void Create_EmptyLocation_Fails() =>
        AssertInvalid(MachineProgram.Create(Guid.Empty, "a", MachineKind.Washer, "A", 10), "program-location-invalid");

    // ---- key

    [Theory]
    [InlineData("a")]
    [InlineData("0")]
    [InlineData("cotton-40")]
    [InlineData("a-b-c")]
    [InlineData("40")]
    [InlineData("eco-1-2-3")]
    public void Key_Valid_Passes(string key) => Assert.True(Make(key).IsSuccess);

    [Fact]
    public void Key_AtSixtyFourCharacters_Passes_AtSixtyFive_Fails()
    {
        Assert.True(Make(new string('a', 64)).IsSuccess);
        AssertInvalid(Make(new string('a', 65)), "program-key-invalid");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("Cotton")]
    [InlineData("cOtton")]
    [InlineData("cotton_40")]
    [InlineData("cotton 40")]
    [InlineData("-cotton")]
    [InlineData("cotton-")]
    [InlineData("cotton--40")]
    [InlineData("-")]
    [InlineData("cotton.40")]
    [InlineData("cotton/40")]
    [InlineData("cotton\n")]
    [InlineData(" cotton")]
    [InlineData("caf\u00e9")]
    [InlineData("\u0661\u0662")]
    public void Key_Invalid_Fails(string? key) => AssertInvalid(Make(key), "program-key-invalid");

    // ---- name

    [Fact]
    public void Name_AtOneAndFortyCharacters_Passes_AtFortyOne_Fails()
    {
        Assert.True(Make(name: "a").IsSuccess);
        Assert.True(Make(name: new string('a', 40)).IsSuccess);
        AssertInvalid(Make(name: new string('a', 41)), "program-name-invalid");
    }

    [Fact]
    public void Name_IsTrimmed_BeforeTheLengthIsCounted()
    {
        Assert.Equal("Eco", Make(name: "  Eco\t").Value.Name);
        Assert.True(Make(name: " " + new string('a', 40) + " ").IsSuccess);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" \t\n ")]
    [InlineData("a\u0001b")]
    [InlineData("a\tb")]
    [InlineData("a\nb")]
    [InlineData("a\u007Fb")]
    public void Name_BlankOrWithControlCharacters_Fails(string? name) =>
        AssertInvalid(Make(name: name), "program-name-invalid");

    // ---- minutes

    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(239)]
    [InlineData(240)]
    public void Minutes_InRange_Passes(int minutes) => Assert.Equal(minutes, Make(minutes: minutes).Value.Minutes);

    [Theory]
    [InlineData(null)]
    [InlineData(int.MinValue)]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(241)]
    [InlineData(int.MaxValue)]
    public void Minutes_OutOfRange_Fails(int? minutes) => AssertInvalid(Make(minutes: minutes), "program-minutes-invalid");

    [Fact]
    public void Kind_Unknown_Fails() => AssertInvalid(Make(kind: (MachineKind)99), "program-kind-invalid");

    [Fact]
    public void Create_WhenManyFieldsAreWrong_TheOrderIsKeyKindNameMinutes()
    {
        AssertInvalid(MachineProgram.Create(Location, "BAD", (MachineKind)99, " ", 1), "program-key-invalid");
        AssertInvalid(MachineProgram.Create(Location, "ok", (MachineKind)99, " ", 1), "program-kind-invalid");
        AssertInvalid(MachineProgram.Create(Location, "ok", MachineKind.Dryer, " ", 1), "program-name-invalid");
        AssertInvalid(MachineProgram.Create(Location, "ok", MachineKind.Dryer, "Ok", 1), "program-minutes-invalid");
    }

    // ---- change

    [Fact]
    public void Change_NullValues_LeaveTheProgramAsItIs()
    {
        var program = Make().Value;

        Assert.True(program.Change(null, null).IsSuccess);

        Assert.Equal("Cotton 40", program.Name);
        Assert.Equal(60, program.Minutes);
    }

    [Fact]
    public void Change_SetsOneOrBothFields_AndTrimsTheName()
    {
        var program = Make().Value;

        Assert.True(program.Change("  Eco  ", null).IsSuccess);
        Assert.Equal(("Eco", 60), (program.Name, program.Minutes));
        Assert.True(program.Change(null, 90).IsSuccess);
        Assert.Equal(("Eco", 90), (program.Name, program.Minutes));
        Assert.True(program.Change("Quick", 5).IsSuccess);
        Assert.Equal(("Quick", 5), (program.Name, program.Minutes));
    }

    [Theory]
    [InlineData("", 90, "program-name-invalid")]
    [InlineData("  ", 90, "program-name-invalid")]
    [InlineData("a\u0001b", 90, "program-name-invalid")]
    [InlineData("New", 4, "program-minutes-invalid")]
    [InlineData("New", 241, "program-minutes-invalid")]
    [InlineData("New", 0, "program-minutes-invalid")]
    public void Change_AnInvalidValue_FailsAndChangesNothing(string name, int minutes, string code)
    {
        var program = Make().Value;

        var result = program.Change(name, minutes);

        Assert.True(result.IsFailure);
        Assert.Equal(code, result.Error.Code);
        Assert.Equal(("Cotton 40", 60), (program.Name, program.Minutes));
    }
}
