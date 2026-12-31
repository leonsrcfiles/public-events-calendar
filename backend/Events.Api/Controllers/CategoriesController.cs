using Events.Api.Auth;
using Events.Api.Contracts;
using Events.Api.Data;
using Events.Api.Models;
using Events.Api.Services.Bot;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Events.Api.Controllers;

[ApiController]
[Route("api/categories")]
public class CategoriesController(EventsDbContext db, ILogger<CategoriesController> logger) : ControllerBase
{
    // Public: the filter bar shows these, in this order.
    [HttpGet]
    [AllowAnonymous]
    public async Task<ActionResult<IEnumerable<CategoryResponse>>> List(CancellationToken ct)
    {
        var categories = await db.Categories.AsNoTracking()
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Name)
            .ToListAsync(ct);
        return Ok(categories.Select(CategoryResponse.From));
    }

    [HttpPost]
    [Authorize(Policy = AuthPolicies.Admin)]
    public async Task<ActionResult<CategoryResponse>> Create(CategoryRequest request, CancellationToken ct)
    {
        var name = EventLimits.NormalizeCategory(request.Name);
        if (await db.Categories.AnyAsync(c => c.Name == name, ct))
        {
            return Conflict(new ProblemDetails { Title = $"There's already a category called {name}." });
        }

        var nextOrder = await db.Categories.AnyAsync(ct) ? await db.Categories.MaxAsync(c => c.SortOrder, ct) + 1 : 0;
        var category = new Category
        {
            Name = name,
            Color = request.Color.ToLowerInvariant(),
            GradientColor = request.NormalizedGradientColor,
            MiddleColor = request.MiddleColorToSave(null),
            SortOrder = nextOrder,
            Keywords = request.NormalizedKeywords,
            Group = await ExistingGroupSpellingAsync(request.Group, ct),
        };
        db.Categories.Add(category);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Category {Name} created by {User}", name, CurrentUser());

        return Ok(CategoryResponse.From(category));
    }

    // Rename and/or recolor (including the optional gradient color). Events in the category follow the new name, and events still
    // using the old category color get the new color.
    [HttpPut("{id:int}")]
    [Authorize(Policy = AuthPolicies.Admin)]
    public async Task<ActionResult<CategoryResponse>> Update(int id, CategoryRequest request, CancellationToken ct)
    {
        var category = await db.Categories.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (category is null) return NotFound();

        var name = EventLimits.NormalizeCategory(request.Name);
        var color = request.Color.ToLowerInvariant();
        if (name != category.Name && await db.Categories.AnyAsync(c => c.Name == name, ct))
        {
            return Conflict(new ProblemDetails { Title = $"There's already a category called {name}. Merge them instead." });
        }

        foreach (var e in await EventsWithAsync(category.Name, ct))
        {
            // Only events painted by this category take its new color.
            if (e.Category == category.Name && e.Color == category.Color) e.Color = color;
            EventCategories.Rename(e, category.Name, name);
            e.UpdatedUtc = DateTime.UtcNow;
        }

        var oldName = category.Name;
        if (name != oldName) await ReplaceOnPlacesAsync(oldName, name, ct);
        category.Name = name;
        category.Color = color;
        category.MiddleColor = request.MiddleColorToSave(category.MiddleColor);
        category.GradientColor = request.NormalizedGradientColor;
        // Older clients don't send keywords: keep the ones already saved.
        if (request.Keywords is not null) category.Keywords = request.NormalizedKeywords;
        // Older clients don't send a group: keep the saved one.
        if (request.Group is not null) category.Group = await ExistingGroupSpellingAsync(request.Group, ct);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Category {OldName} updated to {Name} by {User}", oldName, name, CurrentUser());

        return Ok(CategoryResponse.From(category));
    }

    // Rename a group on every category in it; renaming to an existing group joins them. To = '' ungroups them.
    [HttpPost("groups/rename")]
    [Authorize(Policy = AuthPolicies.Admin)]
    public async Task<ActionResult<IEnumerable<CategoryResponse>>> RenameGroup(CategoryGroupRenameRequest request, CancellationToken ct)
    {
        var from = EventLimits.NormalizeGroup(request.From);
        if (from.Length == 0) return BadRequestMessage("Pick the group to rename.");
        var categories = await db.Categories.ToListAsync(ct);
        var members = categories.Where(c => EventLimits.SameGroup(c.Group, from)).ToList();
        if (members.Count == 0) return NotFound();

        // Joining another group keeps that group's spelling.
        var to = EventLimits.NormalizeGroup(request.To);
        var existing = categories.FirstOrDefault(c => !members.Contains(c) && EventLimits.SameGroup(c.Group, to));
        if (existing is not null) to = existing.Group;
        foreach (var c in members) c.Group = to;
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Category group {From} renamed to {To} by {User}", from, to, CurrentUser());

        return Ok(categories.OrderBy(c => c.SortOrder).ThenBy(c => c.Name).Select(CategoryResponse.From));
    }

    [HttpPut("order")]
    [Authorize(Policy = AuthPolicies.Admin)]
    public async Task<ActionResult<IEnumerable<CategoryResponse>>> Reorder(CategoryOrderRequest request, CancellationToken ct)
    {
        var categories = await db.Categories.ToListAsync(ct);
        if (request.Ids.Count != categories.Count || request.Ids.Distinct().Count() != categories.Count
            || categories.Any(c => !request.Ids.Contains(c.Id)))
        {
            return BadRequestMessage("Send every category id exactly once.");
        }

        for (var i = 0; i < request.Ids.Count; i++)
        {
            categories.First(c => c.Id == request.Ids[i]).SortOrder = i;
        }
        await db.SaveChangesAsync(ct);

        return Ok(categories.OrderBy(c => c.SortOrder).Select(CategoryResponse.From));
    }

    [HttpPost("merge")]
    [Authorize(Policy = AuthPolicies.Admin)]
    public async Task<ActionResult<CategoryResponse>> Merge(CategoryMergeRequest request, CancellationToken ct)
    {
        var target = await db.Categories.FirstOrDefaultAsync(c => c.Id == request.Into, ct);
        if (target is null) return NotFound();

        var from = EventLimits.NormalizeCategory(request.From);
        if (from == target.Name) return BadRequestMessage("Pick a different category to merge into.");

        var source = await db.Categories.FirstOrDefaultAsync(c => c.Name == from, ct);
        var events = await EventsWithAsync(from, ct);
        foreach (var e in events)
        {
            if (e.Category == from && (source is null || e.Color == source.Color)) e.Color = target.Color;
            EventCategories.Rename(e, from, target.Name);
            e.UpdatedUtc = DateTime.UtcNow;
        }
        await ReplaceOnPlacesAsync(from, target.Name, ct);
        if (source is not null)
        {
            // The merged category's keywords now find events for the target.
            var keywords = CategoryKeywords.Normalize($"{target.Keywords}, {source.Keywords}");
            if (keywords.Length <= CategoryKeywords.MaxLength) target.Keywords = keywords;
            db.Categories.Remove(source);
        }

        await db.SaveChangesAsync(ct);
        logger.LogInformation("Category {From} merged into {Into} ({Count} events) by {User}",
            from, target.Name, events.Count, CurrentUser());

        return Ok(CategoryResponse.From(target));
    }

    // Events in the deleted category are kept without it (an event whose color category it was is painted by
    // its next category, if it has one).
    [HttpDelete("{id:int}")]
    [Authorize(Policy = AuthPolicies.Admin)]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var category = await db.Categories.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (category is null) return NotFound();

        var events = await EventsWithAsync(category.Name, ct);
        foreach (var e in events)
        {
            EventCategories.Remove(e, category.Name);
            e.UpdatedUtc = DateTime.UtcNow;
        }
        await ReplaceOnPlacesAsync(category.Name, null, ct);
        db.Categories.Remove(category);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Category {Name} deleted by {User} ({Count} events uncategorized)",
            category.Name, CurrentUser(), events.Count);

        return NoContent();
    }

    // A group name as stored: an existing group's spelling when it matches ignoring case, else tidied ('' = none).
    private async Task<string> ExistingGroupSpellingAsync(string? group, CancellationToken ct)
    {
        var name = EventLimits.NormalizeGroup(group);
        if (name.Length == 0) return string.Empty;
        var groups = await db.Categories.Select(c => c.Group).Distinct().ToListAsync(ct);
        return groups.FirstOrDefault(g => EventLimits.SameGroup(g, name)) ?? name;
    }

    // Events that have this category (as their color category or one of their others).
    private async Task<List<CalendarEvent>> EventsWithAsync(string name, CancellationToken ct) =>
        (await db.Events.Where(x => x.Category == name || x.Categories.Contains(name)).ToListAsync(ct))
            .Where(x => EventCategories.Has(x, name))
            .ToList();

    // Locations and sources that add this category to their events follow a rename or merge, or lose it when it's deleted (to = null).
    private async Task ReplaceOnPlacesAsync(string from, string? to, CancellationToken ct)
    {
        foreach (var l in await db.Locations.Where(x => x.Categories != "").ToListAsync(ct))
        {
            var names = EventCategories.Parse(l.Categories);
            if (!names.Contains(from)) continue;
            l.Categories = string.Join(',', EventCategories.Clean(names.Select(n => n == from ? to : n)));
        }
        foreach (var s in await db.Sources.Where(x => x.Categories != "").ToListAsync(ct))
        {
            var names = EventCategories.Parse(s.Categories);
            if (!names.Contains(from)) continue;
            s.Categories = string.Join(',', EventCategories.Clean(names.Select(n => n == from ? to : n)));
        }
    }

    private ActionResult BadRequestMessage(string message)
    {
        ModelState.AddModelError(string.Empty, message);
        return ValidationProblem(ModelState);
    }

    private string CurrentUser() =>
        User.FindFirst("preferred_username")?.Value ?? User.FindFirst("oid")?.Value ?? "unknown";
}
