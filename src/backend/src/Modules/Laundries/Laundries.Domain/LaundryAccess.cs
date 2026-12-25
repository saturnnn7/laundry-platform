namespace Laundry.Laundries.Domain;

// The one place that decides who may see and who may manage a laundry. The caller's role is null
// when the caller is not a member. Both the read side and the command side use these two methods.
public static class LaundryAccess
{
    // A Public laundry is visible to everyone who is signed in. A Private one only to its members.
    public static bool CanSee(Visibility visibility, LaundryRole? role) =>
        visibility == Visibility.Public || role is not null;

    // Only an Admin changes the settings.
    public static bool CanManage(LaundryRole? role) => role == LaundryRole.Admin;
}
