using Laundry.Identity.Domain;

namespace Laundry.Tests.Identity.Domain;

public class AccountIdTests
{
    [Fact]
    public void New_ReturnsNonEmptyId()
    {
        Assert.NotEqual(Guid.Empty, AccountId.New().Value);
    }

    [Fact]
    public void New_ReturnsDifferentIds()
    {
        Assert.NotEqual(AccountId.New(), AccountId.New());
    }

    [Fact]
    public void New_ReturnsVersion7Guid()
    {
        Assert.Equal(7, AccountId.New().Value.Version);
    }

    [Fact]
    public void ToString_ReturnsGuidText()
    {
        var guid = Guid.NewGuid();

        Assert.Equal(guid.ToString(), new AccountId(guid).ToString());
    }
}
