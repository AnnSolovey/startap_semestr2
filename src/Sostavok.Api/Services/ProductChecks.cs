using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Sostavok.Api.Data;

namespace Sostavok.Api.Services;

public sealed class ProductChecks(AppDbContext db)
{
    private static readonly Regex Words = new(@"[\p{L}\p{Nd}]+", RegexOptions.CultureInvariant);

    // An asterisk matches inflected forms of these specific Russian terms.
    private static readonly Dictionary<string, string[]> Aliases = new(StringComparer.Ordinal)
    {
        ["молоко"] = ["молок*", "молочный белок", "молочного белка", "молочный жир", "молочный порошок",
            "milk", "lait", "лактоз*", "сливк*", "казеин*", "сыворотк*", "whey"],
        ["лактоза"] = ["лактоз*", "lactose"],
        ["сахар"] = ["сахара", "сахару", "сахаром", "сахаров", "сахароз*", "sugar", "sucre", "сироп*", "паток*"],
        ["глютен"] = ["глютен*", "gluten", "пшен*", "ржан*", "ячмен*", "wheat", "rye", "barley"],
        ["пшеница"] = ["пшен*", "wheat"],
        ["орех"] = ["орех*", "арахис*", "фундук*", "миндал*", "кешью", "nut", "nuts", "peanut", "peanuts", "hazelnut", "hazelnuts", "almond", "almonds", "cashew"],
        ["арахис"] = ["арахис*", "peanut", "peanuts"],
        ["соя"] = ["соев*", "сои", "soy", "soya", "soybean", "soybeans"],
        ["яйцо"] = ["яйц*", "яичн*", "egg", "eggs"],
        ["рыба"] = ["рыб*", "fish"],
        ["мед"] = ["мед", "меда", "honey"],
        ["кунжут"] = ["кунжут*", "sesame"],
        ["горчица"] = ["горчиц*", "mustard"],
        ["пальмовое масло"] = ["пальмов*", "palm"]
    };

    public async Task<ListDto[]> LoadLists(Guid userId, CancellationToken cancellationToken)
    {
        var lists = await db.Lists.AsNoTracking().Where(list => list.UserId == userId)
            .Include(list => list.Items).OrderBy(list => list.Name).ThenBy(list => list.Id)
            .ToListAsync(cancellationToken);
        return lists.Select(ListDto.From).ToArray();
    }

    public static AssessmentDto Assess(Product product, IReadOnlyList<ListDto> lists)
    {
        var ingredients = Normalize(product.Ingredients);
        var text = $" {Normalize($"{product.Ingredients} {product.Allergens} {product.Traces}")} ";
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var results = lists.Select(list => new ListAssessment(list.Id, list.Name,
            list.Items.Where(item => Contains(text, words, Normalize(item))).ToArray())).ToArray();

        if (results.Any(list => list.Found.Length > 0))
        {
            return new AssessmentDto("matches", results);
        }

        return new AssessmentDto(ingredients.Length == 0 ? "insufficientData" : "noMatches", results);
    }

    private static string Normalize(string value) => string.Join(' ',
        Words.Matches(value.ToLowerInvariant().Replace('ё', 'е')).Select(match => match.Value));

    private static bool Contains(string text, string[] words, string ingredient)
    {
        if (ingredient.Length == 0)
        {
            return false;
        }

        if (text.Contains($" {ingredient} ", StringComparison.Ordinal))
        {
            return true;
        }

        ingredient = ingredient switch { "орехи" => "орех", "яйца" => "яйцо", _ => ingredient };
        return Aliases.TryGetValue(ingredient, out var aliases) && aliases.Any(alias =>
            alias.EndsWith('*')
                ? words.Any(word => word.StartsWith(alias[..^1], StringComparison.Ordinal))
                : text.Contains($" {alias} ", StringComparison.Ordinal));
    }
}
