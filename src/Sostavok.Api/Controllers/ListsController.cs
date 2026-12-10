using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sostavok.Api.Data;

namespace Sostavok.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/lists")]
public sealed class ListsController(AppDbContext db) : ControllerBase
{
    private Guid UserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet]
    public async Task<ListDto[]> GetLists(CancellationToken cancellationToken)
    {
        var lists = await OwnedLists.AsNoTracking().Include(list => list.Items)
            .OrderBy(list => list.Name).ThenBy(list => list.Id).ToListAsync(cancellationToken);
        return lists.Select(ListDto.From).ToArray();
    }

    [HttpPost]
    [ProducesResponseType<ListDto>(StatusCodes.Status201Created)]
    public async Task<IActionResult> CreateList(NameRequest request, CancellationToken cancellationToken)
    {
        var name = request.Name.Trim();
        var list = new IngredientList { UserId = UserId, Name = name, NormalizedName = Normalize(name) };
        db.Lists.Add(list);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (AppDbContext.IsUniqueViolation(error))
        {
            return Problem(statusCode: 409, title: "List already exists");
        }

        return CreatedAtAction(nameof(GetList), new { id = list.Id }, ListDto.From(list));
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ListDto>> GetList(Guid id, CancellationToken cancellationToken)
    {
        var list = await OwnedLists.AsNoTracking().Include(list => list.Items)
            .SingleOrDefaultAsync(list => list.Id == id, cancellationToken);
        return list is null ? NotFound() : ListDto.From(list);
    }

    [HttpPut("{id:guid}")]
    [HttpPatch("{id:guid}")]
    public async Task<ActionResult<ListDto>> RenameList(Guid id, NameRequest request, CancellationToken cancellationToken)
    {
        var list = await OwnedLists.Include(item => item.Items)
            .SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (list is null)
        {
            return NotFound();
        }

        list.Name = request.Name.Trim();
        list.NormalizedName = Normalize(list.Name);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return ListDto.From(list);
        }
        catch (DbUpdateException error) when (AppDbContext.IsUniqueViolation(error))
        {
            return Problem(statusCode: 409, title: "List already exists");
        }
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> DeleteList(Guid id, CancellationToken cancellationToken)
    {
        var deleted = await OwnedLists.Where(list => list.Id == id).ExecuteDeleteAsync(cancellationToken);
        return deleted == 0 ? NotFound() : NoContent();
    }

    [HttpPost("{id:guid}/items")]
    public async Task<ActionResult<ListDto>> AddItem(Guid id, NameRequest request, CancellationToken cancellationToken)
    {
        if (!await OwnedLists.AnyAsync(list => list.Id == id, cancellationToken))
        {
            return NotFound();
        }

        var name = request.Name.Trim();
        db.ListItems.Add(new ListItem { ListId = id, Name = name, NormalizedName = Normalize(name) });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (AppDbContext.IsUniqueViolation(error))
        {
            return Problem(statusCode: 409, title: "Ingredient already exists in this list");
        }
        catch (DbUpdateException error) when (AppDbContext.IsForeignKeyViolation(error))
        {
            return NotFound();
        }

        return await GetList(id, cancellationToken);
    }

    [HttpDelete("{id:guid}/items")]
    public async Task<ActionResult<ListDto>> DeleteItem(Guid id, [FromQuery] string name, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 80)
        {
            ModelState.AddModelError("name", "Enter an ingredient name of up to 80 characters.");
            return ValidationProblem(ModelState);
        }

        var normalizedName = Normalize(name);
        var deleted = await db.ListItems.Where(item => item.ListId == id && item.NormalizedName == normalizedName
            && OwnedLists.Any(list => list.Id == item.ListId)).ExecuteDeleteAsync(cancellationToken);
        return deleted == 0 ? NotFound() : await GetList(id, cancellationToken);
    }

    private IQueryable<IngredientList> OwnedLists => db.Lists.Where(list => list.UserId == UserId);

    private static string Normalize(string value) => value.Trim().Replace('ё', 'е').Replace('Ё', 'Е').ToUpperInvariant();
}
