using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sostavok.Api.Data;

namespace Sostavok.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/me")]
public sealed class ProfileController(UserManager<AppUser> users) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<ProfileDto>> GetProfile()
    {
        var user = await users.GetUserAsync(User);
        return user is null ? Unauthorized() : ProfileDto.From(user);
    }

    [HttpPatch]
    public async Task<ActionResult<ProfileDto>> UpdateProfile(ProfileRequest request)
    {
        var user = await users.GetUserAsync(User);
        if (user is null)
        {
            return Unauthorized();
        }

        var email = request.Email?.Trim().ToLowerInvariant();
        if (email is not null && !string.Equals(email, user.Email, StringComparison.OrdinalIgnoreCase))
        {
            if (request.CurrentPassword is null || !await users.CheckPasswordAsync(user, request.CurrentPassword))
            {
                ModelState.AddModelError("currentPassword", "Enter the current password to change email.");
                return ValidationProblem(ModelState);
            }

            user.UserName = email;
            user.Email = email;
            user.EmailConfirmed = false;
        }

        user.Name = request.Name.Trim();
        user.Surname = request.Surname.Trim();
        try
        {
            var result = await users.UpdateAsync(user);
            return result.Succeeded ? ProfileDto.From(user) : IdentityError(result);
        }
        catch (DbUpdateException error) when (AppDbContext.IsUniqueViolation(error))
        {
            return Problem(statusCode: 409, title: "Email already in use");
        }
    }

    [HttpPut("password")]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request)
    {
        var user = await users.GetUserAsync(User);
        if (user is null)
        {
            return Unauthorized();
        }

        var result = await users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
        return result.Succeeded ? NoContent() : IdentityError(result);
    }

    [HttpDelete]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DeleteAccount([FromBody] DeleteAccountRequest request)
    {
        var user = await users.GetUserAsync(User);
        if (user is null)
        {
            return Unauthorized();
        }

        if (!await users.CheckPasswordAsync(user, request.CurrentPassword))
        {
            ModelState.AddModelError("currentPassword", "Enter the current password to delete the account.");
            return ValidationProblem(ModelState);
        }

        var result = await users.DeleteAsync(user);
        if (!result.Succeeded)
        {
            return IdentityError(result);
        }

        AuthController.ClearSessionCookies(Response);
        return NoContent();
    }

    private ActionResult IdentityError(IdentityResult result)
    {
        if (result.Errors.Any(error => error.Code is "DuplicateEmail" or "DuplicateUserName"))
        {
            return Problem(statusCode: 409, title: "Email already in use");
        }

        if (result.Errors.Any(error => error.Code == "ConcurrencyFailure"))
        {
            return Problem(statusCode: 409, title: "Profile changed during the request");
        }

        foreach (var error in result.Errors)
        {
            ModelState.AddModelError(error.Code, error.Description);
        }
        return ValidationProblem(ModelState);
    }
}
