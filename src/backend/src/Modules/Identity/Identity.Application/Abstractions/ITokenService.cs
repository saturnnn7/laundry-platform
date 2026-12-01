namespace Laundry.Identity.Application;

public interface ITokenService
{
    AccessToken Issue(AccountInfo account);
}
