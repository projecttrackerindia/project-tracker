using Microsoft.EntityFrameworkCore;
using ProjectTracker.Api.Data;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Api.Features;

public record PickedHoliday(string Name, DateOnly Date, string? FestivalKey);
public record PickedHolidays(Guid? OfficeId, PickedHoliday[]? Days);

/// <summary>Holiday lists by state, to pick from instead of typing.</summary>
public static class HolidayEndpoints
{
    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization("member");
        g.MapGet("/holidays/lists", (CurrentMember me) => me.Refuse(Perm.ManagePlaces) is { } no ? no : Results.Ok(HolidayLists.All));

        g.MapPost("/holidays/many", async (PickedHolidays req, CurrentMember me, AppDbContext db, Audit audit, CancellationToken ct) =>
        {
            if (me.Refuse(Perm.ManagePlaces) is { } no) return no;
            if (!await Refs.OfficeAsync(db, req.OfficeId, ct)) return Refs.Invalid("officeId", "That office doesn't exist.");
            var days = (req.Days ?? []).Where(d => !string.IsNullOrWhiteSpace(d.Name)).DistinctBy(d => (d.Date, d.Name)).ToList();
            if (days.Count is 0 or > 60 || days.Any(d => d.Date.Year is < 2000 or > 2100)) return Refs.Invalid("days", "Pick between 1 and 60 days.");
            var dates = days.Select(d => d.Date).ToList();
            // A day that is already off for these people isn't added twice, whatever it is called there.
            var had = await db.Holidays.Where(h => dates.Contains(h.Date) && h.IsDayOff && (h.OfficeId == null || h.OfficeId == req.OfficeId)).Select(h => h.Date).ToListAsync(ct);
            var add = days.Where(d => !had.Contains(d.Date)).GroupBy(d => d.Date).Select(x => new Holiday
            {
                Name = Validation.Clean(string.Join(" and ", x.Select(d => d.Name)), 80), Date = x.Key, OfficeId = req.OfficeId, FestivalKey = x.Select(d => FestivalCatalog.Find(d.FestivalKey)?.Key).FirstOrDefault(k => k is not null),
            }).ToList();
            db.Holidays.AddRange(add);
            if (add.Count > 0) audit.Log(me.UserId, "holidays.added", "Office", req.OfficeId, $"{add.Count} days");
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { added = add.Count, skipped = days.Count(d => had.Contains(d.Date)) });
        });
    }
}
