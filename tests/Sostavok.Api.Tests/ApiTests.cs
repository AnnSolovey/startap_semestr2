using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sostavok.Api.Data;
using Xunit;

namespace Sostavok.Api.Tests;

public sealed class ApiTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private const string Password = "Course-demo-123!";
    private const string Milk = "4600000000011";

    [Fact]
    public async Task RegistrationLoginRefreshAndProfile()
    {
        using var client = fixture.CreateClient();
        var email = NewEmail();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me")).StatusCode);
        var profile = await Register(client, email);
        Assert.Equal("Анна", profile.GetProperty("name").GetString());
        Assert.Equal("Лебедева", profile.GetProperty("surname").GetString());
        Assert.False(profile.TryGetProperty("password", out _));
        var duplicate = await client.PostAsJsonAsync("/api/auth/register",
            new { email = email.ToUpperInvariant(), password = Password, name = "Анна", surname = "Лебедева" });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(
            "/api/auth/login", new { email, password = "wrong" })).StatusCode);
        var token = await Login(client, email.ToUpperInvariant());
        Authorize(client, await Read(await client.PostAsJsonAsync("/api/auth/refresh",
            new { refreshToken = token.GetProperty("refreshToken").GetString() })));
        var me = await Read(await client.GetAsync("/api/me"));
        Assert.Equal(profile.GetProperty("id").GetGuid(), me.GetProperty("id").GetGuid());
        var updated = await Read(await client.PatchAsJsonAsync("/api/me", new { name = "Мария", surname = "Иванова" }));
        Assert.Equal("Мария", updated.GetProperty("name").GetString());

        var change = await client.PutAsJsonAsync("/api/me/password",
            new { currentPassword = Password, newPassword = "New-password-456!" });
        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/auth/refresh",
            new { refreshToken = token.GetProperty("refreshToken").GetString() })).StatusCode);
        await Login(client, email, "New-password-456!");
    }

    [Fact]
    public async Task ListsRejectDuplicatesAndProtectTheirOwner()
    {
        using var owner = await NewUser();
        using var other = await NewUser();
        Assert.Equal(0, (await Read(await owner.GetAsync("/api/lists"))).GetArrayLength());
        var list = await Read(await owner.PostAsJsonAsync("/api/lists", new { name = "  Я  " }));
        Assert.Equal("Я", list.GetProperty("name").GetString());
        var path = $"/api/lists/{list.GetProperty("id").GetGuid()}";
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync("/api/lists", new { name = "я" })).StatusCode);
        var updated = await AddIngredient(owner, path, " Молоко ");
        Assert.Equal("Молоко", updated.GetProperty("items")[0].GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(
            path + "/items", new { name = "молоко" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync(
            path + "/items", new { name = "Соя" })).StatusCode);
        Assert.Equal(0, (await Read(await other.GetAsync("/api/lists"))).GetArrayLength());
        var afterRemoval = await Read(await owner.DeleteAsync(path + "/items?name=" + Uri.EscapeDataString("молоко")));
        Assert.Equal(0, afterRemoval.GetProperty("items").GetArrayLength());
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync(path)).StatusCode);
    }

    [Fact]
    public async Task ScanUsesListsAndHistoryKeepsOneRecentEntryPerProduct()
    {
        using var owner = await NewUser();
        using var other = await NewUser();
        var path = await CreateList(owner, "Я", "Молоко");
        await CreateList(owner, "Мама", "Глютен");
        var milk = await Scan(owner, Milk);
        Assert.Equal("matches", Status(milk));
        var checks = milk.GetProperty("assessment").GetProperty("lists");
        Assert.Equal("Молоко", checks.EnumerateArray().Single(x => x.GetProperty("name").GetString() == "Я")
            .GetProperty("found")[0].GetString());
        Assert.Equal("noMatches", Status(await Scan(owner, "4600000000042")));
        var repeated = await Scan(owner, Milk);
        var id = milk.GetProperty("id").GetGuid();
        Assert.Equal(id, repeated.GetProperty("id").GetGuid());
        var history = await Read(await owner.GetAsync("/api/history"));
        Assert.Equal(2, history.GetArrayLength());
        Assert.Equal(id, history[0].GetProperty("id").GetGuid());
        var found = await Read(await owner.GetAsync("/api/history?q=" + Uri.EscapeDataString("МОЛОКО")));
        Assert.Equal(1, found.GetArrayLength());
        Assert.Equal(0, (await Read(await other.GetAsync("/api/history"))).GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"/api/history/{id}")).StatusCode);

        (await owner.DeleteAsync(path)).EnsureSuccessStatusCode();
        Assert.Equal("noMatches", Status((await Read(await owner.GetAsync("/api/history")))[0]));
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/history/{id}")).StatusCode);
        Assert.Equal(1, (await Read(await owner.GetAsync("/api/history"))).GetArrayLength());
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync("/api/history")).StatusCode);
        Assert.Equal(0, (await Read(await owner.GetAsync("/api/history"))).GetArrayLength());
    }

    [Fact]
    public async Task CatalogDistinguishesMissingProductsTimeoutsAndIncompleteIngredients()
    {
        using var client = await NewUser();
        await CreateList(client, "Я", "Молоко");
        var found = await Scan(client, "00012345678905");
        var product = found.GetProperty("product");
        Assert.Equal("00012345678905", product.GetProperty("barcode").GetString());
        Assert.Equal("Напиток", product.GetProperty("name").GetString());
        Assert.Equal("вода, молоко", product.GetProperty("ingredients").GetString());
        Assert.Equal(2.5m, product.GetProperty("nutrition").GetProperty("proteins").GetDecimal());
        Assert.Equal(JsonValueKind.Null, product.GetProperty("nutrition").GetProperty("kcal").ValueKind);
        Assert.Equal("matches", Status(found));
        Assert.Equal("insufficientData", Status(await Scan(client, "00012345678906")));
        Assert.Equal("matches", Status(await Scan(client, "00012345678908")));
        Assert.Equal(HttpStatusCode.NotFound, (await ScanResponse(client, "00012345678901")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await ScanResponse(client, "00012345678907")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await ScanResponse(client, "00012345678909")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ScanResponse(client, " ")).StatusCode);
        Assert.Equal(3, (await Read(await client.GetAsync("/api/history"))).GetArrayLength());
    }

    [Fact]
    public async Task CardAndRecommendationsDoNotRecordScans()
    {
        using var client = await NewUser();
        await CreateList(client, "Я", "Молоко");
        var card = await Read(await client.GetAsync($"/api/products?barcode={Milk}"));
        Assert.Equal("matches", Status(card));
        var recommendations = await Read(await client.GetAsync($"/api/products/recommendations?barcode={Milk}"));
        Assert.NotEmpty(recommendations.EnumerateArray());
        Assert.All(recommendations.EnumerateArray(), item =>
        {
            Assert.NotEqual(Milk, item.GetProperty("product").GetProperty("barcode").GetString());
            Assert.Equal("noMatches", Status(item));
        });
        Assert.Equal(0, (await Read(await client.GetAsync("/api/history"))).GetArrayLength());
    }

    [Fact]
    public async Task ConcurrentScansOfNewProductKeepASingleHistoryEntry()
    {
        using var client = await NewUser();
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Scan(client, "00012345678910")));
        var ids = results.Select(result => result.GetProperty("id").GetGuid());
        Assert.Single(ids.Distinct());
        Assert.Single((await Read(await client.GetAsync("/api/history"))).EnumerateArray());
    }

    [Fact]
    public async Task HistoryPrunesTheOldestEntryAfterTheLimit()
    {
        using var client = await NewUser();
        var profile = await Read(await client.GetAsync("/api/me"));
        var userId = profile.GetProperty("id").GetGuid();
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var past = DateTimeOffset.UtcNow.AddDays(-1);
        var products = Enumerable.Range(0, 200).Select(index => new Product
        {
            Barcode = $"TEST-HISTORY-{index:D3}", Name = $"Тестовый товар {index}", Source = "test"
        }).ToArray();
        db.Products.AddRange(products);
        db.History.AddRange(products.Select((product, index) => new HistoryEntry
        {
            UserId = userId, Barcode = product.Barcode, Date = past.AddSeconds(index)
        }));
        await db.SaveChangesAsync();

        var latest = await Scan(client, Milk);
        var history = await Read(await client.GetAsync("/api/history"));
        Assert.Equal(200, history.GetArrayLength());
        Assert.Equal(latest.GetProperty("id").GetGuid(), history[0].GetProperty("id").GetGuid());
        Assert.Equal(200, await db.History.CountAsync(entry => entry.UserId == userId));
        Assert.False(await db.History.AnyAsync(entry => entry.UserId == userId && entry.Barcode == products[0].Barcode));
    }

    [Fact]
    public async Task EmailChangeRequiresTheCurrentPasswordAndKeepsTheSameAccount()
    {
        using var client = await NewUser();
        var original = await Read(await client.GetAsync("/api/me"));
        var email = NewEmail();
        var invalid = await client.PatchAsJsonAsync("/api/me", new { name = "Анна", surname = "Лебедева", email });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var updated = await Read(await client.PatchAsJsonAsync("/api/me",
            new { name = "Анна", surname = "Лебедева", email, currentPassword = Password }));
        Assert.Equal(email, updated.GetProperty("email").GetString());
        Authorize(client, await Login(client, email));
        var loggedIn = await Read(await client.GetAsync("/api/me"));
        Assert.Equal(original.GetProperty("id").GetGuid(), loggedIn.GetProperty("id").GetGuid());
    }

    private async Task<HttpClient> NewUser()
    {
        var client = fixture.CreateClient();
        var email = NewEmail();
        await Register(client, email);
        Authorize(client, await Login(client, email));
        return client;
    }

    private static string NewEmail() => $"{Guid.NewGuid():N}@example.test";

    private static async Task<JsonElement> Register(HttpClient client, string email) =>
        await Read(await client.PostAsJsonAsync("/api/auth/register",
            new { email, password = Password, name = "Анна", surname = "Лебедева" }));

    private static async Task<JsonElement> Login(HttpClient client, string email, string password = Password) =>
        await Read(await client.PostAsJsonAsync("/api/auth/login", new { email, password }));

    private static void Authorize(HttpClient client, JsonElement token) =>
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", token.GetProperty("accessToken").GetString());

    private static async Task<string> CreateList(HttpClient client, string listName, string ingredient)
    {
        var list = await Read(await client.PostAsJsonAsync("/api/lists", new { name = listName }));
        var path = $"/api/lists/{list.GetProperty("id").GetGuid()}";
        await AddIngredient(client, path, ingredient);
        return path;
    }

    private static async Task<JsonElement> AddIngredient(HttpClient client, string path, string name) =>
        await Read(await client.PostAsJsonAsync(path + "/items", new { name }));

    private static Task<HttpResponseMessage> ScanResponse(HttpClient client, string barcode) =>
        client.PostAsJsonAsync("/api/scans", new { barcode });

    private static async Task<JsonElement> Scan(HttpClient client, string barcode) =>
        await Read(await ScanResponse(client, barcode));

    private static string? Status(JsonElement entry) => entry.GetProperty("assessment").GetProperty("status").GetString();

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        using (response)
        {
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode} {body}");
            using var document = JsonDocument.Parse(body);
            return document.RootElement.Clone();
        }
    }
}
