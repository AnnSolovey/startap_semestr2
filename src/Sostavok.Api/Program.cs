using Sostavok.Api.Controllers;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;
using Sostavok.Api.Data;
using Sostavok.Api.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse("10.0.0.0/8"));
    options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse("172.16.0.0/12"));
    options.ForwardLimit = 1;
});
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi(options => options.AddDocumentTransformer((document, _, _) =>
{
    document.Components ??= new OpenApiComponents();
    var securitySchemes = document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
    securitySchemes["Bearer"] = new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        Description = "Access token из ответа /api/v1/auth/login."
    };
    securitySchemes["AccessCookie"] = new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Cookie,
        Name = "access_token",
        Description = "HttpOnly cookie access_token, устанавливаемая при входе."
    };

    foreach (var (path, pathItem) in document.Paths)
    {
        if (pathItem is null || path == "/health"
            || path.StartsWith("/api/v1/auth/", StringComparison.Ordinal) && path != "/api/v1/auth/logout")
        {
            continue;
        }

        if (pathItem.Operations is not { } operations)
        {
            continue;
        }

        foreach (var operation in operations.Values)
        {
            if (operation is null)
            {
                continue;
            }

            operation.Security ??= [];
            operation.Security.Add(new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("Bearer", document)] = []
            });
            operation.Security.Add(new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("AccessCookie", document)] = []
            });
        }
    }

    return Task.CompletedTask;
}));
builder.Services.AddAuthorization();
builder.Services.AddDbContext<AppDbContext>((services, options) =>
{
    var configuration = services.GetRequiredService<IConfiguration>();
    var connectionString = configuration.GetConnectionString("Sostavok")
        ?? throw new InvalidOperationException("Configure ConnectionStrings:Sostavok.");
    options.UseNpgsql(connectionString);
});

builder.Services.AddIdentityCore<AppUser>(options =>
{
    options.User.RequireUniqueEmail = true;
    options.Password.RequiredLength = 8;
    options.Password.RequireNonAlphanumeric = false;
    options.Password.RequireDigit = false;
    options.Password.RequireUppercase = false;
    options.Password.RequireLowercase = false;
})
    .AddEntityFrameworkStores<AppDbContext>()
    .AddSignInManager();

builder.Services.AddAuthentication(IdentityConstants.BearerScheme)
    .AddBearerToken(IdentityConstants.BearerScheme, options =>
    {
        options.BearerTokenExpiration = TimeSpan.FromMinutes(15);
        options.RefreshTokenExpiration = TimeSpan.FromDays(7);
    });

var dataProtection = builder.Services.AddDataProtection().SetApplicationName("Sostavok");
if (builder.Environment.IsEnvironment("Testing"))
{
    dataProtection.UseEphemeralDataProtectionProvider();
}
else if (builder.Configuration["DataProtection:KeyDirectory"] is { Length: > 0 } keyDirectory)
{
    dataProtection.PersistKeysToFileSystem(new DirectoryInfo(
        Path.GetFullPath(keyDirectory, builder.Environment.ContentRootPath)));
}

builder.Services.AddHttpClient("OpenFoodFacts", (services, client) =>
{
    var configuration = services.GetRequiredService<IConfiguration>();
    client.BaseAddress = new Uri("https://world.openfoodfacts.org/");
    client.Timeout = TimeSpan.FromSeconds(8);
    client.DefaultRequestHeaders.UserAgent.ParseAdd(configuration["OpenFoodFacts:UserAgent"]
        ?? "Sostavok/1.0 (https://github.com/RudeAnt/sostavok)");
});
builder.Services.AddScoped<CatalogService>();
builder.Services.AddScoped<ProductChecks>();
builder.Services.AddSingleton<RequestThrottle>();

var origins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? [];
if (origins.Length > 0)
{
    builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
        policy.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod()));
}

var app = builder.Build();
app.UseExceptionHandler();
app.UseForwardedHeaders();
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api", out var remainder)
        && !remainder.StartsWithSegments("/v1"))
    {
        context.Items[AuthController.LegacyApiRequest] = true;
        context.Request.Path = new PathString("/api/v1").Add(remainder);
    }

    await next();
});
app.UseRouting();
app.Use(async (context, next) =>
{
    if (!context.Request.Headers.ContainsKey("Authorization")
        && context.Request.Cookies.TryGetValue("access_token", out var accessToken))
    {
        context.Request.Headers.Authorization = $"Bearer {accessToken}";
    }

    await next();
});

if (origins.Length > 0)
{
    app.UseCors();
}

app.UseAuthentication();
app.Use(async (context, next) =>
{
    var path = context.Request.Path;
    var anonymousAuthRoute = path == "/api/v1/auth/register" || path == "/api/v1/auth/login"
        || path == "/api/v1/auth/refresh";
    if (!anonymousAuthRoute && context.User.Identity?.IsAuthenticated == true)
    {
        var signIn = context.RequestServices.GetRequiredService<SignInManager<AppUser>>();
        if (await signIn.ValidateSecurityStampAsync(context.User) is null)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }
    }

    await next();
});
app.UseAuthorization();
app.MapControllers();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUI(options =>
    {
        options.DocumentTitle = "СоставОК API";
        options.SwaggerEndpoint("/openapi/v1.json", "СоставОК API v1");
    });
}

if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.OpenConnectionAsync();
    var connection = db.Database.GetDbConnection();
    await using (var acquire = connection.CreateCommand())
    {
        acquire.CommandText = "SELECT pg_advisory_lock(735104219)";
        await acquire.ExecuteScalarAsync();
    }

    try
    {
        await db.Database.MigrateAsync();
    }
    finally
    {
        await using var release = connection.CreateCommand();
        release.CommandText = "SELECT pg_advisory_unlock(735104219)";
        await release.ExecuteScalarAsync();
        await db.Database.CloseConnectionAsync();
    }
}

app.Run();

public partial class Program;
