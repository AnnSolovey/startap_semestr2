using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Sostavok.Api.Data;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<AppUser, Microsoft.AspNetCore.Identity.IdentityRole<Guid>, Guid>(options)
{
    public DbSet<IngredientList> Lists => Set<IngredientList>();
    public DbSet<ListItem> ListItems => Set<ListItem>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<HistoryEntry> History => Set<HistoryEntry>();
    public DbSet<RefreshTokenRecord> RefreshTokens => Set<RefreshTokenRecord>();
    public DbSet<RateLimitEntry> RequestRateLimits => Set<RateLimitEntry>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);

        model.Entity<AppUser>(user =>
        {
            user.Property(x => x.Name).HasMaxLength(80);
            user.Property(x => x.Surname).HasMaxLength(80);
        });
        model.Entity<RefreshTokenRecord>(token =>
        {
            token.HasKey(x => x.TokenHash);
            token.Property(x => x.TokenHash).HasMaxLength(64);
            token.HasIndex(x => x.FamilyId);
            token.HasIndex(x => x.UserId);
            token.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId);
        });
        model.Entity<RateLimitEntry>(limit =>
        {
            limit.HasKey(x => x.Key);
            limit.Property(x => x.Key).HasMaxLength(320);
        });
        model.Entity<IngredientList>(list =>
        {
            list.Property(x => x.Name).HasMaxLength(80);
            list.Property(x => x.NormalizedName).HasMaxLength(80);
            list.HasIndex(x => new { x.UserId, x.NormalizedName }).IsUnique();
            list.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId);
        });
        model.Entity<ListItem>(item =>
        {
            item.Property(x => x.Name).HasMaxLength(80);
            item.Property(x => x.NormalizedName).HasMaxLength(80);
            item.HasIndex(x => new { x.ListId, x.NormalizedName }).IsUnique();
            item.HasOne<IngredientList>().WithMany(x => x.Items).HasForeignKey(x => x.ListId);
        });
        model.Entity<Product>(product =>
        {
            product.HasKey(x => x.Barcode);
            product.Property(x => x.Barcode).HasMaxLength(64);
            product.HasIndex(x => x.Category);
            product.HasData(DemoCatalog.Products);
        });
        model.Entity<HistoryEntry>(entry =>
        {
            entry.Property(x => x.ScanCount).HasDefaultValue(1);
            entry.HasIndex(x => new { x.UserId, x.Barcode }).IsUnique();
            entry.HasIndex(x => new { x.UserId, x.Date });
            entry.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId);
            entry.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.Barcode)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }

    public static bool IsUniqueViolation(DbUpdateException error) =>
        error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    public static bool IsForeignKeyViolation(DbUpdateException error) =>
        error.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation };
}
