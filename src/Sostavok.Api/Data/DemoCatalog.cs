namespace Sostavok.Api.Data;

internal static class DemoCatalog
{
    public const string Source = "demo";

    public static readonly Product[] Products =
    [
        Create("4600000000011", "Молоко 3,2%", "Простое", "🥛", "dairy",
            "молоко нормализованное", 58, 2.9m, 3.2m, 4.7m),
        Create("4600000000028", "Шоколад молочный", "Сладкий день", "🍫", "sweets",
            "сахар, какао-масло, молоко сухое цельное, какао тёртое, лактоза, эмульгатор (лецитин соевый), ароматизатор ванилин",
            547, 6.2m, 32, 57),
        Create("4600000000035", "Хлеб Бородинский", "Пекарня №1", "🍞", "bakery",
            "мука ржаная, вода, мука пшеничная, сахар, патока, солод ржаной, соль, дрожжи, кориандр",
            208, 6.8m, 1.3m, 40),
        Create("4600000000042", "Хлебцы гречневые", "Хрустим", "🍘", "bakery",
            "крупа гречневая, соль", 330, 12, 3, 64),
        Create("4600000000059", "Йогурт греческий", "Эллада", "🥣", "dairy",
            "молоко нормализованное, закваска йогуртовых культур", 75, 8, 2, 4),
        Create("4600000000066", "Горький шоколад 85%", "Какао Плюс", "🍫", "sweets",
            "какао тёртое, какао-масло, эритрит, какао-порошок", 560, 11, 46, 18),
        Create("4600000000073", "Батончик ореховый", "Энергия", "🥜", "sweets",
            "арахис, фундук, мёд, глюкозный сироп, соль", 498, 15, 30, 42),
        Create("4600000000080", "Овсяное молоко", "Зерно", "🌾", "dairy",
            "вода, овёс, масло подсолнечное, соль", 46, 1.5m, 2, 6)
    ];

    private static Product Create(string barcode, string name, string brand, string emoji, string category,
        string ingredients, decimal kcal, decimal proteins, decimal fat, decimal carbs) => new()
    {
        Barcode = barcode, Name = name, Brand = brand, Emoji = emoji, Category = category,
        Ingredients = ingredients, Kcal = kcal, Proteins = proteins, Fat = fat, Carbs = carbs, Source = Source
    };
}
