using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Sostavok.Api.Data;

namespace Sostavok.Api.Services;

public sealed class ProductChecks(AppDbContext db)
{
    private static readonly Regex Words = new(@"[\p{L}\p{Nd}]+", RegexOptions.CultureInvariant);

    private static readonly Regex Clauses = new(@"[;.!?\r\n]+", RegexOptions.CultureInvariant);
    private static readonly Regex Markers = new(
        @"(?<![\p{L}\p{Nd}])(?:(?<trace>(?:мож(?:ет|ут)\s+содержать\s+(?:следы\s+)?|возможн(?:о|ы)\s+(?:наличие\s+)?(?:следы|следов)\s*|следы\s+|may\s+contain\s+(?:traces?\s+of\s+)?))|(?<negative>без\s+|не\s+содерж(?:ит|ат)\s+|не\s+входит\s+в\s+состав\s+|free\s+from\s+|no\s+))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex MissingText = new(
        @"^(?:состав\s+)?(?:не\s+указан\w*|неизвест\w*|недоступ\w*|нет\s+(?:данных|информации)|unknown|not\s+(?:available|provided)|n\s+a|na)$",
        RegexOptions.CultureInvariant);

    // An asterisk matches inflected forms of these specific Russian terms.
    private static readonly Dictionary<string, string[]> Aliases = new(StringComparer.Ordinal)
    {
        ["молоко"] = ["молок*", "молочный белок", "молочного белка", "молочный жир", "молочный порошок",
            "milk", "lait", "лактоз*", "сливк*", "казеин*", "казеинат*", "сыворотк*", "сухое молоко", "whey", "casein", "caseinate"],
        ["лактоза"] = ["лактоз*", "lactose"],
        ["сахар"] = ["сахара", "сахару", "сахаром", "сахаров", "сахароз*", "sugar", "sucre", "сахарный сироп", "сахарного сиропа"],
        ["глютен"] = ["глютен*", "gluten", "пшен*", "ржан*", "ячмен*", "wheat", "rye", "barley"],
        ["пшеница"] = ["пшен*", "wheat"],
        ["орех"] = ["орех*", "фундук*", "миндал*", "кешью", "nut", "nuts", "hazelnut", "hazelnuts", "almond", "almonds", "cashew"],
        ["арахис"] = ["арахис*", "peanut", "peanuts"],
        ["соя"] = ["соев*", "сои", "soy", "soya", "soybean", "soybeans"],
        ["яйцо"] = ["яйц*", "яиц", "яичн*", "альбумин", "альбумина", "egg", "eggs"],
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
        var ingredients = ReadEvidence(product.Ingredients);
        var allergens = ReadEvidence(product.Allergens);
        var traces = ReadEvidence(product.Traces);
        var direct = new Evidence(ingredients.Direct.Concat(allergens.Direct));
        var possible = new Evidence(ingredients.Possible.Concat(allergens.Possible)
            .Concat(traces.Direct).Concat(traces.Possible));

        var results = lists.Select(list =>
        {
            var directMatches = list.Items.Where(item => direct.Matches(Normalize(item))).ToArray();
            var traceMatches = list.Items.Where(item => possible.Matches(Normalize(item))).ToArray();
            return new ListAssessment(list.Id, list.Name,
                list.Items.Where(item => directMatches.Contains(item) || traceMatches.Contains(item)).ToArray(),
                directMatches, traceMatches);
        }).ToArray();

        var composition = ingredients.Direct.Count == 0 ? "missing" : ingredients.Incomplete ? "partial" : "available";
        var hasDirect = results.Any(list => list.DirectMatches.Length > 0);
        var hasTraces = results.Any(list => list.TraceMatches.Length > 0);
        var status = hasDirect || hasTraces ? "matches" : composition == "available" ? "noMatches" : "insufficientData";
        var message = (hasDirect, hasTraces, composition) switch
        {
            (true, true, _) => "Указаны ингредиенты и возможные следы. Проверьте упаковку.",
            (true, false, _) => "Найдены совпадения в составе или списке аллергенов. Проверьте упаковку.",
            (false, true, _) => "Указаны возможные следы. Проверьте упаковку.",
            (false, false, "available") => "В доступных данных совпадений нет. Это не подтверждает безопасность продукта. Проверьте упаковку.",
            _ => "Данных о составе недостаточно. Проверьте упаковку."
        };
        return new AssessmentDto(status, results, composition, message);
    }

    private static (List<string> Direct, List<string> Possible, bool Incomplete) ReadEvidence(string value)
    {
        var direct = new List<string>();
        var possible = new List<string>();
        var incomplete = value.Contains("...", StringComparison.Ordinal) || value.Contains('…');
        foreach (var clause in Clauses.Split(value))
        {
            var start = 0;
            var kind = "direct";
            foreach (Match marker in Markers.Matches(clause))
            {
                Add(clause[start..marker.Index], kind);
                kind = marker.Groups["trace"].Success ? "trace" : "negative";
                start = marker.Index + marker.Length;
            }
            Add(clause[start..], kind);
        }
        return (direct, possible, incomplete);

        void Add(string chunk, string kind)
        {
            if (kind == "negative")
            {
                // A comma can begin a separate ingredient after a negative phrase.
                var comma = chunk.IndexOf(',');
                if (comma >= 0)
                {
                    Add(chunk[(comma + 1)..], "direct");
                }
                return;
            }

            foreach (var part in chunk.Split(','))
            {
                var text = Normalize(part);
                if (text.Length == 0)
                {
                    continue;
                }
                if (MissingText.IsMatch(text) || !text.Any(char.IsLetter))
                {
                    incomplete = true;
                    continue;
                }
                (kind == "trace" ? possible : direct).Add(text);
            }
        }
    }

    private sealed class Evidence(IEnumerable<string> parts)
    {
        private readonly string[] phrases = parts.Select(part => $" {part} ").ToArray();

        public bool Matches(string ingredient) =>
            phrases.Any(phrase => Contains(phrase, phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries), ingredient));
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

        ingredient = ingredient switch { "орехи" or "орехов" => "орех", "яйца" or "яиц" => "яйцо",
            "молока" or "молоком" => "молоко", "арахиса" => "арахис", _ => ingredient };
        return Aliases.TryGetValue(ingredient, out var aliases) && aliases.Any(alias =>
            alias.EndsWith('*')
                ? words.Any(word => word.StartsWith(alias[..^1], StringComparison.Ordinal))
                : text.Contains($" {alias} ", StringComparison.Ordinal));
    }
}
