using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sostavok.Api.Data;

namespace Sostavok.Api.Services;

public sealed class CatalogService(AppDbContext db, IHttpClientFactory clients, ILogger<CatalogService> logger)
{
    private const string Fields = "product_name,product_name_ru,brands,image_front_url,image_url,"
        + "ingredients_text_ru,ingredients_text,allergens_tags,traces_tags,categories_tags,nutriments";

    public static DateTimeOffset FreshAfter => DateTimeOffset.UtcNow.AddDays(-1);

    public static bool IsBarcode(string code) => code.Length is > 0 and <= 64
        && code is not ("." or "..")
        && code.All(c => c is >= ' ' and <= '~');

    public async Task<Product?> FindForScan(string barcode, CancellationToken cancellationToken)
    {
        var cached = await db.Products.AsNoTracking()
            .SingleOrDefaultAsync(product => product.Barcode == barcode, cancellationToken);
        if (cached is not null && (cached.Source == DemoCatalog.Source || cached.UpdatedAt >= FreshAfter))
        {
            return cached;
        }

        Product? product;
        try
        {
            product = await FetchWithRetries(barcode, cancellationToken);
        }
        catch (CatalogUnavailableException) when (cached is not null)
        {
            return cached;
        }
        if (product is null)
        {
            return null;
        }

        if (cached is null)
        {
            db.Products.Add(product);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return await db.Products.AsNoTracking()
                    .SingleAsync(item => item.Barcode == barcode, cancellationToken);
            }
            catch (DbUpdateException error) when (AppDbContext.IsUniqueViolation(error))
            {
                db.Entry(product).State = EntityState.Detached;
            }
        }
        else
        {
            var updated = await db.Products.Where(item => item.Barcode == barcode && item.UpdatedAt == cached.UpdatedAt)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.Name, product.Name)
                    .SetProperty(item => item.Brand, product.Brand)
                    .SetProperty(item => item.Image, product.Image)
                    .SetProperty(item => item.Category, product.Category)
                    .SetProperty(item => item.Ingredients, product.Ingredients)
                    .SetProperty(item => item.Allergens, product.Allergens)
                    .SetProperty(item => item.Traces, product.Traces)
                    .SetProperty(item => item.Kcal, product.Kcal)
                    .SetProperty(item => item.Proteins, product.Proteins)
                    .SetProperty(item => item.Fat, product.Fat)
                    .SetProperty(item => item.Carbs, product.Carbs)
                    .SetProperty(item => item.UpdatedAt, product.UpdatedAt), cancellationToken);
            if (updated != 0)
            {
                return await db.Products.AsNoTracking()
                    .SingleAsync(item => item.Barcode == barcode, cancellationToken);
            }
        }

        return await db.Products.AsNoTracking()
            .SingleAsync(item => item.Barcode == barcode, cancellationToken);
    }

    private async Task<Product?> FetchWithRetries(string barcode, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await Fetch(barcode, cancellationToken);
            }
            catch (CatalogUnavailableException) when (attempt < 3)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100 * (attempt + 1)), cancellationToken);
            }
        }
    }

    private async Task<Product?> Fetch(string barcode, CancellationToken cancellationToken)
    {
        try
        {
            using var client = clients.CreateClient("OpenFoodFacts");
            using var response = await client.GetAsync(
                $"api/v3/product/{Uri.EscapeDataString(barcode)}?fields={Fields}", cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }

            response.EnsureSuccessStatusCode();
            using var document = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            var root = document.RootElement;
            var status = ReadString(root, "status");
            if (status is not ("success" or "success_with_warnings" or "success_with_errors")
                || !root.TryGetProperty("product", out var source) || source.ValueKind != JsonValueKind.Object)
            {
                throw new JsonException("Open Food Facts returned an unexpected product response.");
            }

            var nutrition = source.TryGetProperty("nutriments", out var nutrients) ? nutrients : default;
            return new Product
            {
                Barcode = barcode,
                Name = ReadString(source, "product_name_ru") ?? ReadString(source, "product_name") ?? "Товар без названия",
                Brand = ReadString(source, "brands") ?? "",
                Image = HttpsUrl(ReadString(source, "image_front_url")) ?? HttpsUrl(ReadString(source, "image_url")),
                Category = ReadStrings(source, "categories_tags").FirstOrDefault() ?? "other",
                Ingredients = ReadString(source, "ingredients_text_ru") ?? ReadString(source, "ingredients_text") ?? "",
                Allergens = string.Join(' ', ReadStrings(source, "allergens_tags")),
                Traces = string.Join(' ', ReadStrings(source, "traces_tags")),
                Kcal = ReadNumber(nutrition, "energy-kcal_100g"),
                Proteins = ReadNumber(nutrition, "proteins_100g"),
                Fat = ReadNumber(nutrition, "fat_100g"),
                Carbs = ReadNumber(nutrition, "carbohydrates_100g"),
                Source = "openFoodFacts",
                UpdatedAt = DateTimeOffset.UtcNow
            };
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested
            && error is HttpRequestException or OperationCanceledException or JsonException)
        {
            logger.LogWarning(error, "Open Food Facts lookup failed.");
            throw new CatalogUnavailableException(error);
        }
    }

    private static string? ReadString(JsonElement value, string key)
    {
        if (value.ValueKind != JsonValueKind.Object
            || !value.TryGetProperty(key, out var property) || property.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var text = property.GetString()?.Replace("\0", "", StringComparison.Ordinal).Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private static IEnumerable<string> ReadStrings(JsonElement value, string key) =>
        value.TryGetProperty(key, out var array) && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String)
                .Select(item => item.GetString()!.Replace("\0", "", StringComparison.Ordinal).Trim())
                .Where(item => item.Length != 0)
            : [];

    private static decimal? ReadNumber(JsonElement value, string key)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(key, out var property))
        {
            return null;
        }

        if (property.ValueKind == JsonValueKind.Number && property.TryGetDecimal(out var number)
            || property.ValueKind == JsonValueKind.String && decimal.TryParse(
                property.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number))
        {
            return number >= 0 ? Math.Round(number, 1) : null;
        }

        return null;
    }

    private static string? HttpsUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? url : null;
}

public sealed class CatalogUnavailableException(Exception inner) : Exception("Catalog unavailable.", inner);
