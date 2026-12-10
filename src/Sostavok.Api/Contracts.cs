using System.ComponentModel.DataAnnotations;
using Sostavok.Api.Data;

namespace Sostavok.Api;

public sealed record RegisterRequest(
    [Required, StringLength(80)] string Name,
    [Required, StringLength(80)] string Surname,
    [Required, EmailAddress, StringLength(256)] string Email,
    [Required, StringLength(128, MinimumLength = 8)] string Password);

public sealed record LoginRequest(
    [Required, EmailAddress, StringLength(256)] string Email,
    [Required, StringLength(128)] string Password);

public sealed record RefreshRequest([StringLength(8192)] string? RefreshToken);

public sealed record ProfileRequest(
    [Required, StringLength(80)] string Name,
    [Required, StringLength(80)] string Surname,
    [EmailAddress, StringLength(256)] string? Email,
    [StringLength(128)] string? CurrentPassword);

public sealed record ChangePasswordRequest(
    [Required, StringLength(128)] string CurrentPassword,
    [Required, StringLength(128, MinimumLength = 8)] string NewPassword);

public sealed record DeleteAccountRequest([Required, StringLength(128)] string CurrentPassword);

public sealed record ProfileDto(Guid Id, string Name, string Surname, string Email)
{
    public static ProfileDto From(AppUser user) => new(user.Id, user.Name, user.Surname, user.Email!);
}

public sealed record NameRequest([Required, StringLength(80)] string Name);

public sealed record ScanRequest([Required, StringLength(64)] string Barcode);

public sealed record ListDto(Guid Id, string Name, string[] Items)
{
    public static ListDto From(IngredientList list) => new(list.Id, list.Name,
        list.Items.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).Select(item => item.Name).ToArray());
}

public sealed record NutritionDto(decimal? Kcal, decimal? Proteins, decimal? Fat, decimal? Carbs);

public sealed record ProductDto(string Barcode, string Name, string Brand, string? Image, string Category,
    string Emoji, string Ingredients, string Allergens, string Traces, NutritionDto Nutrition,
    string Source, DateTimeOffset? UpdatedAt)
{
    public static ProductDto From(Product product) => new(
        product.Barcode, product.Name, product.Brand, product.Image, product.Category, product.Emoji,
        product.Ingredients, product.Allergens, product.Traces,
        new(product.Kcal, product.Proteins, product.Fat, product.Carbs), product.Source, product.UpdatedAt);
}

public sealed record ListAssessment(Guid ListId, string Name, string[] Found,
    string[] DirectMatches, string[] TraceMatches);

public sealed record AssessmentDto(string Status, ListAssessment[] Lists, string CompositionData, string Message);

public sealed record ProductView(ProductDto Product, AssessmentDto Assessment);

public sealed record HistoryDto(Guid Id, DateTimeOffset Date, ProductDto Product, AssessmentDto Assessment, int ScanCount);
