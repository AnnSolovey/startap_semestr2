using Microsoft.AspNetCore.Identity;

namespace Sostavok.Api.Data;

public sealed class AppUser : IdentityUser<Guid>
{
    public string Name { get; set; } = "";
    public string Surname { get; set; } = "";
}

public sealed class RefreshTokenRecord
{
    public required string TokenHash { get; set; }
    public Guid FamilyId { get; set; }
    public Guid UserId { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

public sealed class RateLimitEntry
{
    public required string Key { get; set; }
    public DateTimeOffset WindowStartedAt { get; set; }
    public int Count { get; set; }
}

public sealed class IngredientList
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public required string Name { get; set; }
    public required string NormalizedName { get; set; }
    public List<ListItem> Items { get; set; } = [];
}

public sealed class ListItem
{
    public Guid Id { get; set; }
    public Guid ListId { get; set; }
    public required string Name { get; set; }
    public required string NormalizedName { get; set; }
}

public sealed class Product
{
    public required string Barcode { get; set; }
    public required string Name { get; set; }
    public string Brand { get; set; } = "";
    public string? Image { get; set; }
    public string Category { get; set; } = "other";
    public string Emoji { get; set; } = "🛒";
    public string Ingredients { get; set; } = "";
    public string Allergens { get; set; } = "";
    public string Traces { get; set; } = "";
    public decimal? Kcal { get; set; }
    public decimal? Proteins { get; set; }
    public decimal? Fat { get; set; }
    public decimal? Carbs { get; set; }
    public required string Source { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
}

public sealed class HistoryEntry
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public required string Barcode { get; set; }
    public Product Product { get; set; } = null!;
    public DateTimeOffset Date { get; set; }
    public int ScanCount { get; set; } = 1;
}
