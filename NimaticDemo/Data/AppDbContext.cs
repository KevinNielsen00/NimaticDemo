using Microsoft.EntityFrameworkCore;
using Backend.Models;

namespace Backend.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
    {
    }

    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<Dealer> Dealers => Set<Dealer>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Unit> Units => Set<Unit>();
    public DbSet<Measurement> Measurements => Set<Measurement>();
    public DbSet<UnitDeviceState> UnitDeviceStates => Set<UnitDeviceState>();
    public DbSet<UserSettings> UserSettings => Set<UserSettings>();
    public DbSet<NotificationSettings> NotificationSettings => Set<NotificationSettings>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Account>()
            .Property(a => a.Role)
            .HasConversion<string>();

        modelBuilder.Entity<Account>()
            .Property(a => a.IsActive)
            .HasDefaultValue(true);

        modelBuilder.Entity<Account>()
            .Property(a => a.TokenVersion)
            .HasDefaultValue(1L)
            .IsConcurrencyToken();

        modelBuilder.Entity<Account>().ToTable(t =>
            t.HasCheckConstraint("CK_Accounts_TokenVersion_Positive", "\"TokenVersion\" > 0"));

        modelBuilder.Entity<Account>()
            .HasOne(a => a.Dealer)
            .WithMany(d => d.Accounts)
            .HasForeignKey(a => a.DealerId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<Account>()
            .HasOne(a => a.Customer)
            .WithMany(c => c.Accounts)
            .HasForeignKey(a => a.CustomerId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<Dealer>()
            .HasMany(d => d.Customers)
            .WithOne(c => c.Dealer)
            .HasForeignKey(c => c.DealerId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<Account>()
            .HasMany(a => a.Units)
            .WithOne(u => u.Account)
            .HasForeignKey(u => u.AccountId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<Unit>()
            .HasOne(u => u.Dealer)
            .WithMany()
            .HasForeignKey(u => u.DealerId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Unit>()
            .HasOne(u => u.SalespersonAccount)
            .WithMany()
            .HasForeignKey(u => u.SalespersonAccountId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<Unit>()
            .HasIndex(u => u.MacAddress)
            .IsUnique();

        modelBuilder.Entity<Unit>()
            .Property(u => u.TankContent)
            .HasMaxLength(120);

        modelBuilder.Entity<Measurement>()
            .HasOne(m => m.Unit)
            .WithMany(u => u.Measurements)
            .HasForeignKey(m => m.UnitId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<Measurement>()
            .HasIndex(m => new { m.UnitId, m.MeasuredAt, m.Id })
            .IsDescending(false, true, true);

        modelBuilder.Entity<UnitDeviceState>(state =>
        {
            state.HasKey(s => s.UnitId);
            state.Property(s => s.UnitId).ValueGeneratedNever();

            state.HasOne(s => s.Unit)
                .WithOne(u => u.DeviceState)
                .HasForeignKey<UnitDeviceState>(s => s.UnitId)
                .OnDelete(DeleteBehavior.Cascade);

            state.Property(s => s.ModeConfiguration).HasColumnType("jsonb");
            state.Property(s => s.TimingConfiguration).HasColumnType("jsonb");
        });

        modelBuilder.Entity<UserSettings>()
            .HasOne(s => s.Account)
            .WithOne()
            .HasForeignKey<UserSettings>(s => s.AccountId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<UserSettings>()
            .HasIndex(s => s.AccountId)
            .IsUnique();

        modelBuilder.Entity<NotificationSettings>()
            .HasOne(s => s.Account)
            .WithOne()
            .HasForeignKey<NotificationSettings>(s => s.AccountId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<NotificationSettings>()
            .HasIndex(s => s.AccountId)
            .IsUnique();
    }
}
