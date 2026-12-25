using Laundry.Laundries.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;
using LaundryAggregate = Laundry.Laundries.Domain.Laundry;

namespace Laundry.Laundries.Infrastructure.Persistence;

internal sealed class LaundriesDbContext(DbContextOptions<LaundriesDbContext> options) : DbContext(options)
{
    public const string Schema = "laundries";
    public const string MigrationsHistoryTable = "__EFMigrationsHistory";
    public const string UsedCountCheck = "ck_invites_used_count";

    private const int EnumMaxLength = 16;

    public DbSet<LaundryAggregate> Laundries => Set<LaundryAggregate>();

    public DbSet<Membership> Memberships => Set<Membership>();

    public DbSet<Invite> Invites => Set<Invite>();

    public static void ConfigureNpgsql(NpgsqlDbContextOptionsBuilder npgsql) =>
        npgsql.MigrationsHistoryTable(MigrationsHistoryTable, Schema);

    protected override void ConfigureConventions(ModelConfigurationBuilder configuration)
    {
        configuration.Properties<LaundryId>().HaveConversion<LaundryIdConverter>();
        configuration.Properties<AccountId>().HaveConversion<AccountIdConverter>();
        configuration.Properties<InviteId>().HaveConversion<InviteIdConverter>();
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.HasDefaultSchema(Schema);

        builder.Entity<LaundryAggregate>(laundry =>
        {
            laundry.ToTable("laundries");
            laundry.HasKey(l => l.Id);
            laundry.Property(l => l.Id).ValueGeneratedNever();
            laundry.Property(l => l.Name).HasMaxLength(LaundryAggregate.NameMaxLength).IsRequired();
            laundry.Property(l => l.City).HasMaxLength(LaundryAggregate.CityMaxLength).IsRequired();
            laundry.Property(l => l.TimeZoneId).HasMaxLength(LaundryAggregate.TimeZoneIdMaxLength).IsRequired();
            laundry.Property(l => l.Currency).HasMaxLength(LaundryAggregate.CurrencyLength).IsRequired();
            laundry.Property(l => l.OpensAt).IsRequired();
            laundry.Property(l => l.ClosesAt).IsRequired();
            laundry.Property(l => l.Visibility).HasConversion<string>().HasMaxLength(EnumMaxLength).IsRequired();
            laundry.Property(l => l.CreatedAt).IsRequired();

            // Every real role change or removal raises it. The save fails when another save got there first.
            laundry.Property(l => l.Version).IsConcurrencyToken();

            laundry.HasMany(l => l.Memberships)
                .WithOne()
                .HasForeignKey(m => m.LaundryId)
                .OnDelete(DeleteBehavior.Cascade);
            laundry.Navigation(l => l.Memberships).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        builder.Entity<Membership>(membership =>
        {
            membership.ToTable("memberships");
            membership.HasKey(m => new { m.LaundryId, m.AccountId });
            membership.Property(m => m.Role).HasConversion<string>().HasMaxLength(EnumMaxLength).IsRequired();
            membership.Property(m => m.JoinedAt).IsRequired();

            membership.HasIndex(m => m.AccountId);
        });

        builder.Entity<Invite>(invite =>
        {
            invite.ToTable("invites", table =>
                table.HasCheckConstraint(UsedCountCheck, "\"UsedCount\" >= 0 AND \"UsedCount\" <= \"MaxUses\""));
            invite.HasKey(i => i.Id);
            invite.Property(i => i.Id).ValueGeneratedNever();
            invite.Property(i => i.CodeHash).HasMaxLength(Invite.CodeHashMaxLength).IsRequired();
            invite.Property(i => i.Role).HasConversion<string>().HasMaxLength(EnumMaxLength).IsRequired();
            invite.Property(i => i.MaxUses).IsRequired();
            invite.Property(i => i.UsedCount).IsRequired();
            invite.Property(i => i.ExpiresAt).IsRequired();
            invite.Property(i => i.CreatedAt).IsRequired();

            invite.HasIndex(i => i.CodeHash).IsUnique();

            invite.HasOne<LaundryAggregate>()
                .WithMany()
                .HasForeignKey(i => i.LaundryId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
