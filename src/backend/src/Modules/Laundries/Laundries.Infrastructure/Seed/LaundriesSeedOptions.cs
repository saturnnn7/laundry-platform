namespace Laundry.Laundries.Infrastructure.Seed;

// Section "Seed:Laundries". The default id is the location id of the simulator machines
// (Seed:Resources:LocationId), so the machines of the seed belong to this laundry.
internal sealed class LaundriesSeedOptions
{
    public const string SectionName = "Seed:Laundries";

    // An account id that belongs to no account: nobody can sign in as it. The laundry has an Admin
    // row for it only so that a laundry never has no Admin.
    public static readonly Guid AdminAccountId = Guid.Parse("00000000-0000-4000-8000-000000005eed");

    public Guid LaundryId { get; set; } = Guid.Parse("0f1e2d3c-4b5a-4968-8777-665544332211");
}
