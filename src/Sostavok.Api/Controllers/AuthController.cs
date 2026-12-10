using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Sostavok.Api.Data;
using Sostavok.Api.Services;

namespace Sostavok.Api.Controllers;

[ApiController]
[Route("api/v1/auth")]
public sealed class AuthController(
    AppDbContext db,
    UserManager<AppUser> users,
    SignInManager<AppUser> signIn,
    IOptionsMonitor<BearerTokenOptions> bearerOptions,
    RequestThrottle throttle) : ControllerBase
{
    internal const string LegacyApiRequest = "LegacyApiRequest";
    private const string AuthPath = "/api/v1/auth";
    private const string LegacyAuthPath = "/api/auth";

    [HttpPost("register")]
    [ProducesResponseType<ProfileDto>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Register(RegisterRequest request, CancellationToken cancellationToken)
    {
        var email = request.Email.Trim().ToLowerInvariant();
        var user = new AppUser
        {
            UserName = email,
            Email = email,
            Name = request.Name.Trim(),
            Surname = request.Surname.Trim()
        };

        try
        {
            var result = await users.CreateAsync(user, request.Password);
            if (!result.Succeeded)
            {
                if (result.Errors.Any(error => error.Code is "DuplicateEmail" or "DuplicateUserName"))
                {
                    return Problem(statusCode: 409, title: "Email already in use");
                }

                foreach (var error in result.Errors)
                {
                    ModelState.AddModelError(error.Code, error.Description);
                }
                return ValidationProblem(ModelState);
            }

            Response.Headers.Location = "/api/v1/me";
            return await IssueTokens(user, Guid.NewGuid(), includeProfile: true, statusCode: StatusCodes.Status201Created,
                cancellationToken);
        }
        catch (DbUpdateException error) when (AppDbContext.IsUniqueViolation(error))
        {
            return Problem(statusCode: 409, title: "Email already in use");
        }
    }

    [HttpPost("login")]
    [ProducesResponseType<AccessTokenResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Login(LoginRequest request, CancellationToken cancellationToken)
    {
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        if (await throttle.RetryAfterSeconds(db, $"login:{ip}", 10, TimeSpan.FromMinutes(1), cancellationToken)
            is { } retryAfter)
        {
            Response.Headers.RetryAfter = retryAfter.ToString();
            return Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "Too many login attempts");
        }

        var email = request.Email.Trim().ToLowerInvariant();
        var user = await users.FindByEmailAsync(email);
        if (user is null
            || !(await signIn.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: false)).Succeeded)
        {
            return Problem(statusCode: 401, title: "Invalid email or password");
        }

        return await IssueTokens(user, Guid.NewGuid(), cancellationToken: cancellationToken);
    }

    [Authorize]
    [HttpPost("logout")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        var user = await users.GetUserAsync(User);
        if (user is null)
        {
            return Unauthorized();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var result = await users.UpdateSecurityStampAsync(user);
        if (!result.Succeeded)
        {
            foreach (var error in result.Errors)
            {
                ModelState.AddModelError(error.Code, error.Description);
            }
            return ValidationProblem(ModelState);
        }

        var now = DateTimeOffset.UtcNow;
        await db.RefreshTokens.Where(token => token.UserId == user.Id && token.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(token => token.RevokedAt, now), cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        ClearSessionCookies(Response);
        return NoContent();
    }

    [HttpPost("refresh")]
    [ProducesResponseType<AccessTokenResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Refresh(RefreshRequest request, CancellationToken cancellationToken)
    {
        var token = request.RefreshToken ?? Request.Cookies["refresh_token"];
        if (string.IsNullOrWhiteSpace(token))
        {
            return Problem(statusCode: 401, title: "Invalid or expired refresh token");
        }

        var tokenHash = Hash(token);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // Lock the account before the token, in the same order as cascading account deletion.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT account."Id"
            FROM "AspNetUsers" account
            JOIN "RefreshTokens" token ON token."UserId" = account."Id"
            WHERE token."TokenHash" = {tokenHash}
            FOR KEY SHARE OF account
            """, cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT \"TokenHash\" FROM \"RefreshTokens\" WHERE \"TokenHash\" = {tokenHash} FOR UPDATE",
            cancellationToken);

        var stored = await db.RefreshTokens.SingleOrDefaultAsync(item => item.TokenHash == tokenHash, cancellationToken);
        if (stored is null)
        {
            await transaction.CommitAsync(cancellationToken);
            return Problem(statusCode: 401, title: "Invalid or expired refresh token");
        }

        if (stored.UsedAt is not null || stored.RevokedAt is not null || stored.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            await RevokeFamily(stored.FamilyId, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Problem(statusCode: 401, title: "Refresh token reuse detected");
        }

        var options = bearerOptions.Get(IdentityConstants.BearerScheme);
        var ticket = options.RefreshTokenProtector.Unprotect(token);
        var user = ticket?.Properties.ExpiresUtc is { } expires && expires > DateTimeOffset.UtcNow
            ? await signIn.ValidateSecurityStampAsync(ticket.Principal)
            : null;
        if (user is null || user.Id != stored.UserId)
        {
            await RevokeFamily(stored.FamilyId, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Problem(statusCode: 401, title: "Invalid or expired refresh token");
        }

        stored.UsedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        var response = await IssueTokens(user, stored.FamilyId, cancellationToken: cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return response;
    }

    private async Task<IActionResult> IssueTokens(AppUser user, Guid familyId, bool includeProfile = false,
        int statusCode = StatusCodes.Status200OK, CancellationToken cancellationToken = default)
    {
        var originalBody = Response.Body;
        await using var buffer = new MemoryStream();
        Response.Body = buffer;
        try
        {
            await HttpContext.SignInAsync(IdentityConstants.BearerScheme,
                await signIn.CreateUserPrincipalAsync(user));
        }
        finally
        {
            Response.Body = originalBody;
        }

        var tokenPayload = JsonNode.Parse(buffer.ToArray())?.AsObject()
            ?? throw new InvalidOperationException("Bearer token response was empty.");
        var accessToken = tokenPayload["accessToken"]?.GetValue<string>()
            ?? throw new InvalidOperationException("Bearer access token was not issued.");
        var refreshToken = tokenPayload["refreshToken"]?.GetValue<string>()
            ?? throw new InvalidOperationException("Bearer refresh token was not issued.");
        var refreshLifetime = TimeSpan.FromDays(7);

        db.RefreshTokens.Add(new RefreshTokenRecord
        {
            TokenHash = Hash(refreshToken),
            FamilyId = familyId,
            UserId = user.Id,
            ExpiresAt = DateTimeOffset.UtcNow.Add(refreshLifetime)
        });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (AppDbContext.IsForeignKeyViolation(error))
        {
            return Problem(statusCode: 401, title: "Account is no longer available");
        }

        Response.Cookies.Append("access_token", accessToken, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            Expires = DateTimeOffset.UtcNow.AddMinutes(15)
        });
        Response.Cookies.Append("refresh_token", refreshToken, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Lax,
            Path = HttpContext.Items.ContainsKey(LegacyApiRequest) ? LegacyAuthPath : AuthPath,
            Expires = DateTimeOffset.UtcNow.Add(refreshLifetime)
        });

        if (includeProfile)
        {
            tokenPayload["id"] = user.Id;
            tokenPayload["name"] = user.Name;
            tokenPayload["surname"] = user.Surname;
            tokenPayload["email"] = user.Email;
        }

        Response.StatusCode = statusCode;
        Response.ContentType = "application/json; charset=utf-8";
        await Response.WriteAsJsonAsync(tokenPayload, cancellationToken);
        return new EmptyResult();
    }

    private async Task RevokeFamily(Guid familyId, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        await db.RefreshTokens.Where(item => item.FamilyId == familyId && item.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.RevokedAt, now), cancellationToken);
    }

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    internal static void ClearSessionCookies(HttpResponse response)
    {
        response.Cookies.Delete("access_token", new CookieOptions
        {
            HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, Path = "/"
        });
        response.Cookies.Delete("refresh_token", new CookieOptions
        {
            HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, Path = AuthPath
        });
        response.Cookies.Delete("refresh_token", new CookieOptions
        {
            HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, Path = LegacyAuthPath
        });
    }
}
