using Microsoft.EntityFrameworkCore;
using MobilityTicketing.Lecture07.Contracts;
using MobilityTicketing.Lecture07.Data;

namespace MobilityTicketing.Lecture07.Queries;

public static class EagerRouteOverviewQuery
{
    public static async Task<List<RouteOverviewDto>> ExecuteAsync(
        LectureDbContext db, DateTime fromUtc, DateTime toUtc, CancellationToken ct = default)
    {
        LabWindow.Validate(fromUtc, toUtc);

        // Single query: left join routes with their scheduled trips in the window,
        // group by route, count and find the earliest departure.
        var rows = await db.Routes
            .GroupJoin(
                db.Trips.Where(t =>
                    t.Status == "Scheduled" &&
                    t.DepartureUtc >= fromUtc &&
                    t.DepartureUtc < toUtc),
                route => route.Id,
                trip => trip.RouteId,
                (route, trips) => new RouteOverviewDto(
                    route.Id,
                    route.Name,
                    trips.Count(),
                    trips.Min(t => (DateTime?)t.DepartureUtc)))
            .OrderBy(r => r.RouteId)
            .ToListAsync(ct);

        return rows;
    }
}
