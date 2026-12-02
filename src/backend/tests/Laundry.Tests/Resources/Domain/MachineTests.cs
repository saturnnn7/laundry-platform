using Laundry.BuildingBlocks.Domain;
using Laundry.Resources.Domain;

namespace Laundry.Tests.Resources.Domain;

public class MachineTests
{
    private static readonly Guid Location = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    private static DeviceId Device(string value = "washer-01") => DeviceId.Create(value).Value;

    private static void AssertInvalid<T>(Result<T> result, string code)
    {
        Assert.True(result.IsFailure);
        Assert.Equal(code, result.Error.Code);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
    }

    [Fact]
    public void Create_ValidInput_Succeeds()
    {
        var result = Machine.Create(Location, Device(), MachineKind.Washer, "Washer 1");

        Assert.True(result.IsSuccess);
        var machine = result.Value;
        Assert.NotEqual(Guid.Empty, machine.Id.Value);
        Assert.Equal(Location, machine.LocationId);
        Assert.Equal(Device(), machine.DeviceId);
        Assert.Equal(MachineKind.Washer, machine.Kind);
        Assert.Equal("Washer 1", machine.Name);
    }

    [Fact]
    public void Create_TrimsName() =>
        Assert.Equal("Dryer 2", Machine.Create(Location, Device(), MachineKind.Dryer, "  Dryer 2\t").Value.Name);

    [Fact]
    public void Create_NameAtLimits_Succeeds()
    {
        Assert.True(Machine.Create(Location, Device(), MachineKind.Washer, "a").IsSuccess);
        Assert.True(Machine.Create(Location, Device(), MachineKind.Washer, new string('a', 80)).IsSuccess);
        Assert.True(Machine.Create(Location, Device(), MachineKind.Washer, " " + new string('a', 80) + " ").IsSuccess);
    }

    [Fact]
    public void Create_EmptyLocationId_Fails() =>
        AssertInvalid(Machine.Create(Guid.Empty, Device(), MachineKind.Washer, "Washer 1"), "machine-location-invalid");

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_EmptyName_Fails(string? name) =>
        AssertInvalid(Machine.Create(Location, Device(), MachineKind.Washer, name), "machine-name-invalid");

    [Fact]
    public void Create_NameTooLong_Fails() =>
        AssertInvalid(Machine.Create(Location, Device(), MachineKind.Washer, new string('a', 81)), "machine-name-invalid");

    [Fact]
    public void Create_UnknownKind_Fails() =>
        AssertInvalid(Machine.Create(Location, Device(), (MachineKind)99, "Washer 1"), "machine-kind-invalid");

    [Fact]
    public void Create_TwoMachines_HaveDifferentIds()
    {
        var first = Machine.Create(Location, Device("washer-01"), MachineKind.Washer, "A").Value;
        var second = Machine.Create(Location, Device("washer-02"), MachineKind.Washer, "B").Value;

        Assert.NotEqual(first.Id, second.Id);
    }

    [Fact]
    public void ChangeKind_ChangesTheKind()
    {
        var machine = Machine.Create(Location, Device(), MachineKind.Washer, "Washer 1").Value;

        var result = machine.ChangeKind(MachineKind.Dryer);

        Assert.True(result.IsSuccess);
        Assert.Equal(MachineKind.Dryer, machine.Kind);
    }

    [Fact]
    public void ChangeKind_UnknownKind_FailsAndKeepsTheKind()
    {
        var machine = Machine.Create(Location, Device(), MachineKind.Washer, "Washer 1").Value;

        var result = machine.ChangeKind((MachineKind)0);

        Assert.True(result.IsFailure);
        Assert.Equal("machine-kind-invalid", result.Error.Code);
        Assert.Equal(MachineKind.Washer, machine.Kind);
    }
}
