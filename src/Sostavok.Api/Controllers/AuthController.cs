using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Sostavok.Api.Data;

namespace Sostavok.Api.Controllers;

[ApiController]
[Route("api/auth")]
public sealed class AuthController(
    UserManager<AppUser> users,
    SignInManager<AppUser> signIn,
    IOptionsMonitor<BearerTokenOptions> bearerOptions) : ControllerBase
{
    [HttpPost("register")]
    [ProducesResponseType<ProfileDto>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Register(RegisterRequest request)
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
            if (result.Succeeded)
            {
                return CreatedAtAction(nameof(ProfileController.GetProfile), "Profile", null, ProfileDto.From(user));
            }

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
        catch (DbUpdateException error) when (AppDbContext.IsUniqueViolation(error))
        {
            return Problem(statusCode: 409, title: "Email already in use");
        }
    }

    [HttpPost("login")]
    [ProducesResponseType<AccessTokenResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Login(LoginRequest request)
    {
        var user = await users.FindByEmailAsync(request.Email.Trim());
        if (user is null || !(await signIn.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true)).Succeeded)
        {
            return Problem(statusCode: 401, title: "Invalid email or password");
        }

        return await IssueTokens(user);
    }

    [HttpPost("refresh")]
    [ProducesResponseType<AccessTokenResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Refresh(RefreshRequest request)
    {
        var options = bearerOptions.Get(IdentityConstants.BearerScheme);
        var ticket = options.RefreshTokenProtector.Unprotect(request.RefreshToken);
        if (ticket?.Properties.ExpiresUtc is not { } expires || expires <= DateTimeOffset.UtcNow
            || await signIn.ValidateSecurityStampAsync(ticket.Principal) is not { } user)
        {
            return Problem(statusCode: 401, title: "Invalid or expired refresh token");
        }

        return await IssueTokens(user);
    }

    private async Task<IActionResult> IssueTokens(AppUser user)
    {
        await HttpContext.SignInAsync(IdentityConstants.BearerScheme, await signIn.CreateUserPrincipalAsync(user));
        return new EmptyResult();
    }
}
