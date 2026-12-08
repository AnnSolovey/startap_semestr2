using Sostavok.Api.Data;
using Sostavok.Api.Services;
using Xunit;

namespace Sostavok.Api.Tests;

public sealed class ProductChecksTests
{
    [Theory]
    [InlineData("молока, соль", "", "", "Молоко", "matches")]
    [InlineData("сухое цельное молоко, лактоза", "", "", "Молоко", "matches")]
    [InlineData("сухое цельное молоко, лактоза", "", "", "лактоза", "matches")]
    [InlineData("вода", "en:milk", "", "Молоко", "matches")]
    [InlineData("", "", "en:milk", "Молоко", "matches")]
    [InlineData("", "en:eggs", "", "Молоко", "insufficientData")]
    [InlineData("вода, лецитин (соевый)", "", "", "Соя", "matches")]
    [InlineData("Мёд, соль", "", "", "  мед ", "matches")]
    [InlineData("масло какао, соль", "", "", "масло какао", "matches")]
    [InlineData("молочная кислота, сахарин", "", "", "Молоко", "noMatches")]
    [InlineData("молочная кислота, сахарин", "", "", "сахар", "noMatches")]
    [InlineData("подсолнечное масло, лук", "", "", "соль", "noMatches")]
    public void UsesWholeWordsAndRecognizesKnownTerms(
        string ingredients, string allergens, string traces, string term, string expected)
    {
        var id = Guid.NewGuid();
        var result = ProductChecks.Assess(new Product
        {
            Barcode = "1",
            Name = "Товар",
            Source = "demo",
            Ingredients = ingredients,
            Allergens = allergens,
            Traces = traces
        }, [new ListDto(id, "Я", [term])]);

        Assert.Equal(expected, result.Status);
        Assert.Equal(id, Assert.Single(result.Lists).ListId);
        if (expected == "matches")
        {
            Assert.Equal(term, Assert.Single(result.Lists[0].Found));
        }
        else
        {
            Assert.Empty(result.Lists[0].Found);
        }
    }
}
