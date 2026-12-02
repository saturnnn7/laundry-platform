using Laundry.Resources.Domain;

namespace Laundry.Tests.Resources.Domain;

public class MachineIdTests
{
    [Fact]
    public void New_CreatesDifferentNonEmptyIds()
    {
        var first = MachineId.New();
        var second = MachineId.New();

        Assert.NotEqual(Guid.Empty, first.Value);
        Assert.NotEqual(first, second);
        Assert.Equal(first.Value.ToString(), first.ToString());
    }
}
