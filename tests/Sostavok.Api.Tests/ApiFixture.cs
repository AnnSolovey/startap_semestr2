using System.Net;
using System.Net.Http.Json;
using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Sostavok.Api.Tests;

public sealed class ApiFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly string schema = $"sostavok_test_{Guid.NewGuid():N}";
    private readonly string connectionString =
        Environment.GetEnvironmentVariable("SOSTAVOK_TEST_DB")
        ?? "Host=127.0.0.1;Port=55432;Database=sostavok_test;Username=postgres;Password=sostavok_test";
    private readonly ConcurrentDictionary<string, int> catalogRequests = new(StringComparer.Ordinal);
    private int testClientIp;

    public int CatalogRequestCount(string barcode) => catalogRequests.GetValueOrDefault(barcode);

    public HttpClient CreateTestClient()
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add("X-Forwarded-For", $"10.201.0.{Interlocked.Increment(ref testClientIp)}");
        return client;
    }

    public Task InitializeAsync() => ExecuteSchemaCommandAsync($"CREATE SCHEMA {schema}");

    async Task IAsyncLifetime.DisposeAsync()
    {
        await base.DisposeAsync();
        await ExecuteSchemaCommandAsync($"DROP SCHEMA {schema} CASCADE");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var isolated = new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = schema };
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:Sostavok"] = isolated.ConnectionString,
                ["Database:MigrateOnStartup"] = "true"
            }));
        builder.ConfigureServices(services => services.AddHttpClient("OpenFoodFacts")
            .ConfigurePrimaryHttpMessageHandler(() => new CatalogStub(catalogRequests)));
    }

    private async Task ExecuteSchemaCommandAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class CatalogStub(ConcurrentDictionary<string, int> requestCounts) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var code = request.RequestUri!.Segments[^1].TrimEnd('/');
            requestCounts.AddOrUpdate(code, 1, (_, count) => count + 1);
            var response = code switch
            {
                "00012345678905" => Product(new
                {
                    product_name = "English name",
                    product_name_ru = "Напиток",
                    ingredients_text = "milk",
                    ingredients_text_ru = "вода, молоко",
                    allergens_tags = new[] { "en:milk" },
                    nutriments = new { proteins_100g = 2.5 }
                }),
                "00012345678906" => Product(new { product_name = "Нет состава" }),
                "00012345678907" => new HttpResponseMessage(HttpStatusCode.TooManyRequests),
                "00012345678908" => Product(new
                {
                    product_name = "Есть данные об аллергене",
                    allergens_tags = new[] { "en:milk" }
                }),
                "00012345678909" => throw new TaskCanceledException("Upstream timeout"),
                "00012345678911" => throw new TaskCanceledException("Upstream timeout"),
                "00012345678910" => Product(new { product_name = "Новый товар", ingredients_text = "salt" }),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
            return Task.FromResult(response);
        }

        private static HttpResponseMessage Product(object product) => new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new { status = "success", product })
        };
    }
}
