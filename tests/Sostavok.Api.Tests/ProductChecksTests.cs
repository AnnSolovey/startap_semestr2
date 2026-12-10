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
    [Theory]
    [InlineData("без молока, соль", "", "", "молоко", "noMatches")]
    [InlineData("не содержит сахара и пшеницы", "", "", "сахар", "insufficientData")]
    [InlineData("вода, сироп топинамбура", "", "", "сахар", "noMatches")]
    [InlineData("начинка (пшеничной муки, соль)", "", "", "пшеница", "matches")]
    [InlineData("соль, недоступно", "", "", "рыба", "insufficientData")]
    [InlineData("маслом арахиса, соль", "", "", "арахис", "matches")]
    [InlineData("мука, ...", "", "", "молоко", "insufficientData")]
    public void HandlesNegationAndIncompleteLabels(
        string ingredients, string allergens, string traces, string term, string expected)
    {
        var result = ProductChecks.Assess(new Product
        {
            Barcode = "1", Name = "Товар", Source = "demo",
            Ingredients = ingredients, Allergens = allergens, Traces = traces
        }, [new ListDto(Guid.NewGuid(), "Проверка", [term])]);

        Assert.Equal(expected, result.Status);
    }
    [Theory]
    [InlineData("соль", "", "en:milk", false, true, "available")]
    [InlineData("соль. Может содержать следы: орехи, молоко.", "", "", false, true, "available")]
    [InlineData("соль. Не содержит следов молока.", "", "", false, false, "available")]
    [InlineData("соль. Содержит казеинат натрия.", "", "", true, false, "available")]
    [InlineData("соль, ...", "en:milk", "", true, false, "partial")]
    [InlineData("состав не указан", "", "en:milk", false, true, "missing")]
    [InlineData("молоко (в составе начинки). Может содержать молоко.", "", "", true, true, "available")]
    public void SeparatesDeclaredIngredientsAndPossibleTraces(
        string ingredients, string allergens, string traces, bool direct, bool possible, string composition)
    {
        var result = ProductChecks.Assess(new Product
        {
            Barcode = "1", Name = "Товар", Source = "demo",
            Ingredients = ingredients, Allergens = allergens, Traces = traces
        }, [new ListDto(Guid.NewGuid(), "Проверка", ["молоко"])]);
        var list = Assert.Single(result.Lists);

        Assert.Equal(composition, result.CompositionData);
        Assert.Equal(direct ? new[] { "молоко" } : [], list.DirectMatches);
        Assert.Equal(possible ? new[] { "молоко" } : [], list.TraceMatches);
        Assert.Equal(direct || possible ? "matches" : "noMatches", result.Status);
        Assert.Contains("Проверьте упаковку", result.Message);
        if (!direct && !possible)
            Assert.Contains("не подтверждает безопасность", result.Message);
    }
}
