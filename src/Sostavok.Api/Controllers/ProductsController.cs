using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sostavok.Api.Data;
using Sostavok.Api.Services;

namespace Sostavok.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1")]
public sealed class ProductsController(AppDbContext db, CatalogService catalog, ProductChecks checks,
    RequestThrottle throttle) : ControllerBase
{
    private const int HistoryLimit = 200;
    private Guid UserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpPost("scans")]
    public async Task<ActionResult<HistoryDto>> Scan(ScanRequest request, CancellationToken cancellationToken)
    {
        if (await throttle.RetryAfterSeconds(db, $"scan:{UserId}", 30, TimeSpan.FromMinutes(1), cancellationToken)
            is { } retryAfter)
        {
            Response.Headers.RetryAfter = retryAfter.ToString();
            return Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "Too many scans");
        }

        var barcode = request.Barcode.Trim();
        if (!CatalogService.IsBarcode(barcode))
        {
            return BadBarcode();
        }

        Product? product;
        try
        {
            product = await catalog.FindForScan(barcode, cancellationToken);
        }
        catch (CatalogUnavailableException)
        {
            return Problem(statusCode: 503, title: "Product catalog is temporarily unavailable");
        }

        if (product is null)
        {
            return Problem(statusCode: 404, title: "Product not found");
        }

        var lists = await checks.LoadLists(UserId, cancellationToken);
        var entry = await RecordScan(barcode, cancellationToken);
        return new HistoryDto(entry.Id, entry.Date, ProductDto.From(product), ProductChecks.Assess(product, lists), entry.ScanCount);
    }

    [HttpGet("products")]
    public async Task<ActionResult<ProductView>> GetProduct([FromQuery] string barcode, CancellationToken cancellationToken)
    {
        if (!CatalogService.IsBarcode(barcode.Trim()))
        {
            return BadBarcode();
        }

        var product = await db.Products.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Barcode == barcode.Trim(), cancellationToken);
        if (product is null)
        {
            return NotFound();
        }

        var lists = await checks.LoadLists(UserId, cancellationToken);
        return new ProductView(ProductDto.From(product), ProductChecks.Assess(product, lists));
    }

    [HttpGet("products/recommendations")]
    public async Task<ActionResult<ProductView[]>> GetRecommendations([FromQuery] string barcode, CancellationToken cancellationToken)
    {
        if (!CatalogService.IsBarcode(barcode.Trim()))
        {
            return BadBarcode();
        }

        var current = await db.Products.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Barcode == barcode.Trim(), cancellationToken);
        if (current is null)
        {
            return NotFound();
        }

        var cutoff = CatalogService.FreshAfter;
        var products = await db.Products.AsNoTracking()
            .Where(item => item.Barcode != current.Barcode && item.Ingredients != ""
                && (item.Source == DemoCatalog.Source || item.UpdatedAt >= cutoff))
            .OrderByDescending(item => item.Category == current.Category)
            .ThenBy(item => item.Name).ThenBy(item => item.Barcode).Take(100)
            .ToListAsync(cancellationToken);
        var lists = await checks.LoadLists(UserId, cancellationToken);

        return products.Select(product => new ProductView(ProductDto.From(product), ProductChecks.Assess(product, lists)))
            .Where(view => view.Assessment.Status == "noMatches").Take(20).ToArray();
    }

    [HttpGet("history")]
    public async Task<ActionResult<HistoryDto[]>> GetHistory([FromQuery] string? q, [FromQuery] int page = 1,
        [FromQuery] int pageSize = 200, [FromQuery] int? limit = null, [FromQuery] int? offset = null,
        CancellationToken cancellationToken = default)
    {
        if (q?.Length > 100)
        {
            ModelState.AddModelError("q", "Use up to 100 characters.");
            return ValidationProblem(ModelState);
        }

        var take = limit ?? pageSize;
        var skip = offset ?? (page > 0 && take > 0 ? (long)(page - 1) * take : -1);
        if (take is < 1 or > HistoryLimit || skip < 0 || skip > int.MaxValue)
        {
            ModelState.AddModelError("page", $"Use page >= 1 and pageSize from 1 to {HistoryLimit}.");
            return ValidationProblem(ModelState);
        }

        var query = OwnedHistory.AsNoTracking().Include(entry => entry.Product).AsQueryable();
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
            query = query.Where(entry => EF.Functions.ILike(entry.Product.Name, $"%{term}%", "\\"));
        }

        var entries = await query.OrderByDescending(entry => entry.Date).ThenByDescending(entry => entry.Id)
            .Skip((int)skip).Take(take).ToListAsync(cancellationToken);
        var lists = await checks.LoadLists(UserId, cancellationToken);
        return entries.Select(entry => new HistoryDto(
            entry.Id, entry.Date, ProductDto.From(entry.Product), ProductChecks.Assess(entry.Product, lists), entry.ScanCount)).ToArray();
    }

    [HttpDelete("history/{id:guid}")]
    public async Task<IActionResult> DeleteHistoryEntry(Guid id, CancellationToken cancellationToken)
    {
        var deleted = await DeleteHistory(OwnedHistory.Where(entry => entry.Id == id), cancellationToken);
        return deleted == 0 ? NotFound() : NoContent();
    }

    [HttpDelete("history")]
    public async Task<IActionResult> ClearHistory(CancellationToken cancellationToken)
    {
        await DeleteHistory(OwnedHistory, cancellationToken);
        return NoContent();
    }

    private IQueryable<HistoryEntry> OwnedHistory => db.History.Where(entry => entry.UserId == UserId);

    private async Task<int> DeleteHistory(IQueryable<HistoryEntry> entries, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockHistory(cancellationToken);
        var deleted = await entries.ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return deleted;
    }

    private async Task<HistoryEntry> RecordScan(string barcode, CancellationToken cancellationToken)
    {
        var userId = UserId;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockHistory(cancellationToken);

        var entry = await OwnedHistory.SingleOrDefaultAsync(item => item.Barcode == barcode, cancellationToken);
        if (entry is null)
        {
            entry = new HistoryEntry { UserId = userId, Barcode = barcode, ScanCount = 1 };
            db.History.Add(entry);
        }
        else
        {
            entry.ScanCount++;
        }

        entry.Date = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);

        var excess = OwnedHistory.OrderByDescending(item => item.Date).ThenByDescending(item => item.Id)
            .Skip(HistoryLimit).Select(item => item.Id);
        await OwnedHistory.Where(item => excess.Contains(item.Id)).ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return entry;
    }

    // Serialize scans and deletions for the same user, including pruning.
    private Task LockHistory(CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"""SELECT "Id" FROM "AspNetUsers" WHERE "Id" = {UserId} FOR NO KEY UPDATE""", cancellationToken);

    private ActionResult BadBarcode()
    {
        ModelState.AddModelError("barcode", "Enter a barcode with up to 64 printable ASCII characters.");
        return ValidationProblem(ModelState);
    }
}
