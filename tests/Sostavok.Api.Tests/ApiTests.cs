using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sostavok.Api.Data;
using Sostavok.Api.Services;
using Xunit;
using Xunit.Abstractions;

namespace Sostavok.Api.Tests;

public sealed class ApiTests(ApiFixture fixture, ITestOutputHelper output) : IClassFixture<ApiFixture>
{
    private const string Password = "Course-demo-123!";
    private const string Milk = "4600000000011";

    [Fact]
    public async Task RegistrationLoginRefreshAndProfile()
    {
        using var client = fixture.CreateTestClient();
        var email = NewEmail();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/me")).StatusCode);
        var profile = await Register(client, email);
        Assert.Equal("Анна", profile.GetProperty("name").GetString());
        Assert.Equal("Лебедева", profile.GetProperty("surname").GetString());
        Assert.False(profile.TryGetProperty("password", out _));
        var duplicate = await client.PostAsJsonAsync("/api/v1/auth/register",
            new { email = email.ToUpperInvariant(), password = Password, name = "Анна", surname = "Лебедева" });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(
            "/api/v1/auth/login", new { email, password = "wrong" })).StatusCode);
        var token = await Login(client, email.ToUpperInvariant());
        var oldRefresh = token.GetProperty("refreshToken").GetString();
        var refreshed = await Read(await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = oldRefresh }));
        Authorize(client, refreshed);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/refresh",
            new { refreshToken = oldRefresh })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/refresh",
            new { refreshToken = refreshed.GetProperty("refreshToken").GetString() })).StatusCode);
        var me = await Read(await client.GetAsync("/api/v1/me"));
        Assert.Equal(profile.GetProperty("id").GetGuid(), me.GetProperty("id").GetGuid());
        var updated = await Read(await client.PatchAsJsonAsync("/api/v1/me", new { name = "Мария", surname = "Иванова" }));
        Assert.Equal("Мария", updated.GetProperty("name").GetString());

        var change = await client.PutAsJsonAsync("/api/v1/me/password",
            new { currentPassword = Password, newPassword = "New-password-456!" });
        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/refresh",
            new { refreshToken = token.GetProperty("refreshToken").GetString() })).StatusCode);
        await Login(client, email, "New-password-456!");
    }

    [Fact]
    public async Task ListsRejectDuplicatesAndProtectTheirOwner()
    {
        using var owner = await NewUser();
        using var other = await NewUser();
        Assert.Empty((await Read(await owner.GetAsync("/api/v1/lists"))).EnumerateArray());
        var list = await Read(await owner.PostAsJsonAsync("/api/v1/lists", new { name = "  Работа  " }));
        Assert.Equal("Работа", list.GetProperty("name").GetString());
        var path = $"/api/v1/lists/{list.GetProperty("id").GetGuid()}";
        foreach (var name in new[] { "Школа", "Поездки", "Питание" })
        {
            Assert.Equal(HttpStatusCode.Created,
                (await owner.PostAsJsonAsync("/api/v1/lists", new { name })).StatusCode);
        }
        Assert.Equal(4, (await Read(await owner.GetAsync("/api/v1/lists"))).GetArrayLength());
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync("/api/v1/lists", new { name = "работа" })).StatusCode);
        var renamed = await owner.PutAsJsonAsync(path, new { name = "Новая работа" });
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        Assert.Equal("Новая работа", (await Read(renamed)).GetProperty("name").GetString());
        var updated = await AddIngredient(owner, path, " Молоко ");
        Assert.Equal("Молоко", updated.GetProperty("items")[0].GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(
            path + "/items", new { name = "молоко" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(
            path + "/items", new { name = "молОко" })).StatusCode);
        await AddIngredient(owner, path, "Ёжевика");
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(
            path + "/items", new { name = "ежевика" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync(
            path + "/items", new { name = "Соя" })).StatusCode);
        Assert.Empty((await Read(await other.GetAsync("/api/v1/lists"))).EnumerateArray());
        var afterRemoval = await Read(await owner.DeleteAsync(path + "/items?name=" + Uri.EscapeDataString("молоко")));
        Assert.Equal(new[] { "Ёжевика" }, afterRemoval.GetProperty("items").EnumerateArray().Select(x => x.GetString()).ToArray());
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
        var assessment = milk.GetProperty("assessment");
        var milkList = assessment.GetProperty("lists").EnumerateArray()
            .Single(x => x.GetProperty("name").GetString() == "Я");
        Assert.Equal("Молоко", milkList.GetProperty("found")[0].GetString());
        Assert.Equal("Молоко", milkList.GetProperty("directMatches")[0].GetString());
        Assert.Empty(milkList.GetProperty("traceMatches").EnumerateArray());
        Assert.Equal("available", assessment.GetProperty("compositionData").GetString());
        var unrelated = await Scan(owner, "4600000000042");
        Assert.Equal("noMatches", Status(unrelated));
        Assert.Contains("не подтверждает безопасность", unrelated.GetProperty("assessment").GetProperty("message").GetString());
        var repeated = await Scan(owner, Milk);
        var id = milk.GetProperty("id").GetGuid();
        Assert.Equal(id, repeated.GetProperty("id").GetGuid());
        Assert.Equal(2, repeated.GetProperty("scanCount").GetInt32());
        var history = await Read(await owner.GetAsync("/api/v1/history"));
        Assert.Equal(2, history.GetArrayLength());
        Assert.Equal(id, history[0].GetProperty("id").GetGuid());
        var found = await Read(await owner.GetAsync("/api/v1/history?q=" + Uri.EscapeDataString("МОЛОКО")));
        Assert.Equal(1, found.GetArrayLength());
        Assert.Equal(0, (await Read(await other.GetAsync("/api/v1/history"))).GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"/api/v1/history/{id}")).StatusCode);

        (await owner.DeleteAsync(path)).EnsureSuccessStatusCode();
        Assert.Equal("noMatches", Status((await Read(await owner.GetAsync("/api/v1/history")))[0]));
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/v1/history/{id}")).StatusCode);
        Assert.Equal(1, (await Read(await owner.GetAsync("/api/v1/history"))).GetArrayLength());
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync("/api/v1/history")).StatusCode);
        Assert.Equal(0, (await Read(await owner.GetAsync("/api/v1/history"))).GetArrayLength());
    }

    [Fact]
    public async Task SessionRevocationLeavesTheAccountAndListsIntact()
    {
        using var client = fixture.CreateTestClient();
        var email = NewEmail();
        var response = await client.PostAsJsonAsync("/api/v1/auth/register",
            new { email, password = Password, name = "Анна", surname = "Лебедева" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var profile = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var userId = profile.RootElement.GetProperty("id").GetGuid();
        var cookies = response.Headers.GetValues("Set-Cookie").ToArray();
        var accessCookie = Assert.Single(cookies, value => value.Contains("access_token=")
            && value.Contains("httponly", StringComparison.OrdinalIgnoreCase)
            && value.Contains("secure", StringComparison.OrdinalIgnoreCase)
            && value.Contains("samesite=lax", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(cookies, value => value.Contains("refresh_token=")
            && value.Contains("path=/api/v1/auth", StringComparison.OrdinalIgnoreCase));
        client.DefaultRequestHeaders.Add("Cookie", accessCookie.Split(';', 2)[0]);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/me")).StatusCode);
        client.DefaultRequestHeaders.Remove("Cookie");
        Authorize(client, profile.RootElement);
        var listPath = await CreateList(client, "Избегать", "Молоко");
        var updated = await client.PatchAsJsonAsync("/api/v1/me", new { name = "Мария", surname = "Лебедева" });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);

        var refreshToken = profile.RootElement.GetProperty("refreshToken").GetString();
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/v1/auth/logout", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/refresh",
            new { refreshToken })).StatusCode);

        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.True(await db.Users.AnyAsync(user => user.Id == userId));
        Assert.True(await db.Lists.AnyAsync(list => list.UserId == userId && list.Name == "Избегать"));

        var token = await Login(client, email);
        Authorize(client, token);
        Assert.Equal("Мария", (await Read(await client.GetAsync("/api/v1/me"))).GetProperty("name").GetString());
        var persistedList = await Read(await client.GetAsync(listPath));
        Assert.Equal(new[] { "Молоко" }, persistedList.GetProperty("items").EnumerateArray()
            .Select(item => item.GetString()).ToArray());
    }

    [Fact]
    public async Task AccountDeletionRequiresPasswordAndRemovesOnlyTheOwnersData()
    {
        using var owner = fixture.CreateTestClient();
        using var secondSession = fixture.CreateTestClient();
        using var other = await NewUser();
        var email = NewEmail();
        Assert.Equal(HttpStatusCode.Unauthorized, (await DeleteAccount(owner, Password)).StatusCode);
        var account = await Register(owner, email);
        var userId = account.GetProperty("id").GetGuid();
        Authorize(owner, account);
        var secondToken = await Login(secondSession, email);
        Authorize(secondSession, secondToken);
        var listPath = await CreateList(owner, "Мой список", "Молоко");
        var listId = Guid.Parse(listPath.Split('/')[^1]);
        var otherList = await CreateList(other, "Другой список", "Молоко");
        await Scan(owner, Milk);
        await Scan(other, Milk);

        Assert.Equal(HttpStatusCode.BadRequest, (await DeleteAccount(owner, "wrong")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync(listPath)).StatusCode);

        using var deleted = await DeleteAccount(owner, Password);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        var cookies = deleted.Headers.GetValues("Set-Cookie").ToArray();
        Assert.Contains(cookies, value => value.StartsWith("access_token=;"));
        Assert.Contains(cookies, value => value.StartsWith("refresh_token=;") && value.Contains("path=/api/v1/auth"));
        Assert.Contains(cookies, value => value.StartsWith("refresh_token=;") && value.Contains("path=/api/auth"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await owner.GetAsync("/api/v1/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await secondSession.GetAsync("/api/v1/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await secondSession.PostAsJsonAsync("/api/v1/auth/refresh",
            new { refreshToken = secondToken.GetProperty("refreshToken").GetString() })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await owner.PostAsJsonAsync("/api/v1/auth/login",
            new { email, password = Password })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync(otherList)).StatusCode);
        Assert.Equal(1, (await Read(await other.GetAsync("/api/v1/history"))).GetArrayLength());

        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.Users.AnyAsync(user => user.Id == userId));
        Assert.False(await db.RefreshTokens.AnyAsync(token => token.UserId == userId));
        Assert.False(await db.Lists.AnyAsync(list => list.UserId == userId));
        Assert.False(await db.ListItems.AnyAsync(item => item.ListId == listId));
        Assert.False(await db.History.AnyAsync(entry => entry.UserId == userId));
        Assert.True(await db.Products.AnyAsync(product => product.Barcode == Milk));

        var replacement = await Register(owner, email);
        Assert.NotEqual(userId, replacement.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task ConcurrentAccountDeletionAndRefreshCannotLeaveAnActiveSession()
    {
        using var owner = fixture.CreateTestClient();
        using var secondSession = fixture.CreateTestClient();
        var account = await Register(owner, NewEmail());
        var userId = account.GetProperty("id").GetGuid();
        var refreshToken = account.GetProperty("refreshToken").GetString();
        Authorize(owner, account);

        var results = await Task.WhenAll(DeleteAccount(owner, Password),
            secondSession.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken }));
        using var deleted = results[0];
        using var refreshed = results[1];
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Contains(refreshed.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Unauthorized });
        if (refreshed.StatusCode == HttpStatusCode.OK)
        {
            var token = await Read(refreshed);
            Authorize(secondSession, token);
            Assert.Equal(HttpStatusCode.Unauthorized, (await secondSession.GetAsync("/api/v1/me")).StatusCode);
        }

        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.RefreshTokens.AnyAsync(token => token.UserId == userId));
    }

    [Fact]
    public async Task LoginAndScanLimitsReturn429AndResetAfterRetryWindow()
    {
        using var client = fixture.CreateTestClient();
        var email = NewEmail();
        var registration = await Register(client, email);
        Authorize(client, registration);

        for (var attempt = 0; attempt < 10; attempt++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/login",
                new { email, password = "wrong-password" })).StatusCode);
        }
        var loginLimit = await client.PostAsJsonAsync("/api/v1/auth/login",
            new { email, password = "wrong-password" });
        Assert.Equal(HttpStatusCode.TooManyRequests, loginLimit.StatusCode);
        Assert.True(int.TryParse(loginLimit.Headers.RetryAfter?.ToString(), out var loginRetryAfter));
        Assert.InRange(loginRetryAfter, 1, 60);

        for (var scan = 0; scan < 30; scan++)
        {
            Assert.Equal(HttpStatusCode.OK, (await ScanResponse(client, Milk)).StatusCode);
        }
        var scanLimit = await ScanResponse(client, Milk);
        Assert.Equal(HttpStatusCode.TooManyRequests, scanLimit.StatusCode);
        Assert.True(int.TryParse(scanLimit.Headers.RetryAfter?.ToString(), out var scanRetryAfter));
        Assert.InRange(scanRetryAfter, 1, 60);

        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE \"RequestRateLimits\" SET \"WindowStartedAt\" = {DateTimeOffset.UtcNow.AddMinutes(-2)}");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/login",
            new { email, password = "wrong-password" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ScanResponse(client, Milk)).StatusCode);
    }

    [Fact]
    public async Task CachedScansMeetTheTC13ResponseTimeTarget()
    {
        using var client = fixture.CreateTestClient();
        var registration = await Register(client, NewEmail());
        Authorize(client, registration);

        var scanTimes = new List<double>();
        for (var scan = 0; scan < 20; scan++)
        {
            var timer = Stopwatch.StartNew();
            Assert.Equal(HttpStatusCode.OK, (await ScanResponse(client, Milk)).StatusCode);
            timer.Stop();
            scanTimes.Add(timer.Elapsed.TotalMilliseconds);
        }
        scanTimes.Sort();
        var p95 = scanTimes[(int)Math.Ceiling(.95 * scanTimes.Count) - 1];
        Assert.True(p95 <= 300, $"Cached scan p95 exceeded 300 ms: {p95:F2} ms.");
        output.WriteLine($"TC-13 cached scan p95: {p95:F2} ms over {scanTimes.Count} requests.");
    }

    [Fact]
    public async Task CatalogDistinguishesMissingProductsTimeoutsAndIncompleteIngredients()
    {
        using var client = await NewUser();
        await CreateList(client, "Я", "Молоко");
        var found = await Scan(client, "00012345678905");
        var cached = await Scan(client, "00012345678905");
        Assert.Equal(1, fixture.CatalogRequestCount("00012345678905"));
        Assert.Equal(2, cached.GetProperty("scanCount").GetInt32());
        Assert.Equal(found.GetProperty("product").GetProperty("updatedAt").GetDateTimeOffset(),
            cached.GetProperty("product").GetProperty("updatedAt").GetDateTimeOffset());
        _ = await Scan(client, "00012345678905");
        Assert.Equal(1, fixture.CatalogRequestCount("00012345678905"));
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
        Assert.Equal(4, fixture.CatalogRequestCount("00012345678907"));
        Assert.Equal(4, fixture.CatalogRequestCount("00012345678909"));
        Assert.Equal(HttpStatusCode.BadRequest, (await ScanResponse(client, " ")).StatusCode);
        Assert.Equal(3, (await Read(await client.GetAsync("/api/v1/history"))).GetArrayLength());

        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var staleAt = DateTimeOffset.UtcNow.AddDays(-2);
        db.Products.Add(new Product
        {
            Barcode = "00012345678911", Name = "Старая карточка", Source = "openFoodFacts",
            Ingredients = "вода", UpdatedAt = staleAt
        });
        await db.SaveChangesAsync();
        var stale = await Scan(client, "00012345678911");
        Assert.Equal("Старая карточка", stale.GetProperty("product").GetProperty("name").GetString());
        Assert.Equal(4, fixture.CatalogRequestCount("00012345678911"));
    }

    [Fact]
    public async Task CardAndRecommendationsDoNotRecordScans()
    {
        using var client = await NewUser();
        await CreateList(client, "Я", "Молоко");
        var card = await Read(await client.GetAsync($"/api/v1/products?barcode={Milk}"));
        Assert.Equal("matches", Status(card));
        var recommendations = await Read(await client.GetAsync($"/api/v1/products/recommendations?barcode={Milk}"));
        Assert.NotEmpty(recommendations.EnumerateArray());
        Assert.All(recommendations.EnumerateArray(), item =>
        {
            Assert.NotEqual(Milk, item.GetProperty("product").GetProperty("barcode").GetString());
            Assert.Equal("noMatches", Status(item));
        });
        Assert.Equal(0, (await Read(await client.GetAsync("/api/v1/history"))).GetArrayLength());
    }

    [Fact]
    public async Task ConcurrentScansOfNewProductKeepASingleHistoryEntry()
    {
        using var client = await NewUser();
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Scan(client, "00012345678910")));
        var ids = results.Select(result => result.GetProperty("id").GetGuid());
        Assert.Single(ids.Distinct());
        Assert.Single((await Read(await client.GetAsync("/api/v1/history"))).EnumerateArray());
    }

    [Fact]
    public async Task HistoryPrunesTheOldestEntryAfterTheLimit()
    {
        using var client = await NewUser();
        var profile = await Read(await client.GetAsync("/api/v1/me"));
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
        var history = await Read(await client.GetAsync("/api/v1/history"));
        Assert.Equal(200, history.GetArrayLength());
        Assert.Equal(latest.GetProperty("id").GetGuid(), history[0].GetProperty("id").GetGuid());
        var historyTimes = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            var samples = new List<double>();
            for (var request = 0; request < 5; request++)
            {
                var timer = Stopwatch.StartNew();
                var firstPage = await Read(await client.GetAsync("/api/v1/history?page=1&pageSize=20"));
                timer.Stop();
                Assert.Equal(20, firstPage.GetArrayLength());
                samples.Add(timer.Elapsed.TotalMilliseconds);
            }
            return samples;
        }));
        var ordered = historyTimes.SelectMany(samples => samples).Order().ToArray();
        var p95 = ordered[(int)Math.Ceiling(.95 * ordered.Length) - 1];
        Assert.True(p95 <= 200, $"History page p95 exceeded 200 ms: {p95:F2} ms.");
        output.WriteLine($"TC-13 history page p95: {p95:F2} ms over {ordered.Length} requests.");
        Assert.Equal(200, await db.History.CountAsync(entry => entry.UserId == userId));
        Assert.False(await db.History.AnyAsync(entry => entry.UserId == userId && entry.Barcode == products[0].Barcode));
    }

    [Fact]
    public async Task EmailChangeRequiresTheCurrentPasswordAndKeepsTheSameAccount()
    {
        using var client = await NewUser();
        var original = await Read(await client.GetAsync("/api/v1/me"));
        var email = NewEmail();
        var invalid = await client.PatchAsJsonAsync("/api/v1/me", new { name = "Анна", surname = "Лебедева", email });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var updated = await Read(await client.PatchAsJsonAsync("/api/v1/me",
            new { name = "Анна", surname = "Лебедева", email, currentPassword = Password }));
        Assert.Equal(email, updated.GetProperty("email").GetString());
        Authorize(client, await Login(client, email));
        var loggedIn = await Read(await client.GetAsync("/api/v1/me"));
        Assert.Equal(original.GetProperty("id").GetGuid(), loggedIn.GetProperty("id").GetGuid());
    }

    private async Task<HttpClient> NewUser()
    {
        var client = fixture.CreateTestClient();
        var email = NewEmail();
        await Register(client, email);
        Authorize(client, await Login(client, email));
        return client;
    }

    private static string NewEmail() => $"{Guid.NewGuid():N}@example.test";

    private static async Task<HttpResponseMessage> DeleteAccount(HttpClient client, string password)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, "/api/v1/me")
        {
            Content = JsonContent.Create(new { currentPassword = password })
        };
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> Register(HttpClient client, string email) =>
        await Read(await client.PostAsJsonAsync("/api/v1/auth/register",
            new { email, password = Password, name = "Анна", surname = "Лебедева" }));

    private static async Task<JsonElement> Login(HttpClient client, string email, string password = Password) =>
        await Read(await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password }));

    private static void Authorize(HttpClient client, JsonElement token) =>
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", token.GetProperty("accessToken").GetString());

    private static async Task<string> CreateList(HttpClient client, string listName, string ingredient)
    {
        var existing = await Read(await client.GetAsync("/api/v1/lists"));
        var list = existing.EnumerateArray().FirstOrDefault(x => x.GetProperty("name").GetString() == listName);
        if (list.ValueKind == JsonValueKind.Undefined)
        {
            list = await Read(await client.PostAsJsonAsync("/api/v1/lists", new { name = listName }));
        }
        var path = $"/api/v1/lists/{list.GetProperty("id").GetGuid()}";
        await AddIngredient(client, path, ingredient);
        return path;
    }

    private static async Task<JsonElement> AddIngredient(HttpClient client, string path, string name) =>
        await Read(await client.PostAsJsonAsync(path + "/items", new { name }));

    private static Task<HttpResponseMessage> ScanResponse(HttpClient client, string barcode) =>
        client.PostAsJsonAsync("/api/v1/scans", new { barcode });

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
