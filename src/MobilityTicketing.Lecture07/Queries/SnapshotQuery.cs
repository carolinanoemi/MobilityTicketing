using Microsoft.EntityFrameworkCore;
using MobilityTicketing.Lecture07.Contracts;
using MobilityTicketing.Lecture07.Data;

namespace MobilityTicketing.Lecture07.Queries;

public static class SnapshotQuery
{
    public static async Task<PublishedSnapshot> ExecuteAsync(
        LectureDbContext db, string snapshotId, CancellationToken ct = default)
    {
        DatabaseSession.RequireText(snapshotId, "snapshotId");

        // Single query: load the plan header with its detail rows in one round-trip.
        // Uses a raw SQL query so that no Route or Trip entities are materialized.
        var rows = await db.Database.SqlQueryRaw<SnapshotRow>(
            @"select p.id, p.from_utc, p.to_utc, p.published_at_utc,
                     r.route_id, r.route_name, r.scheduled_trip_count, r.next_departure_utc
              from lab07.published_plans p
              join lab07.published_plan_routes r on r.plan_id = p.id
              where p.id = {0}
              order by r.route_id", snapshotId)
            .ToListAsync(ct);

        if (rows.Count == 0)
            throw new SnapshotNotFoundException(snapshotId);

        var first = rows[0];
        var window = new TimeWindow(
            DateTime.SpecifyKind(first.from_utc, DateTimeKind.Utc),
            DateTime.SpecifyKind(first.to_utc, DateTimeKind.Utc));

        var routes = rows.Select(r => new RouteOverviewDto(
            r.route_id,
            r.route_name,
            r.scheduled_trip_count,
            r.next_departure_utc.HasValue
                ? DateTime.SpecifyKind(r.next_departure_utc.Value, DateTimeKind.Utc)
                : null)).ToList();

        return new PublishedSnapshot(
            first.id,
            window,
            DateTime.SpecifyKind(first.published_at_utc, DateTimeKind.Utc),
            routes);
    }

    // Internal row shape for the raw SQL projection.
    private class SnapshotRow
    {
        public string id { get; set; } = "";
        public DateTime from_utc { get; set; }
        public DateTime to_utc { get; set; }
        public DateTime published_at_utc { get; set; }
        public string route_id { get; set; } = "";
        public string route_name { get; set; } = "";
        public int scheduled_trip_count { get; set; }
        public DateTime? next_departure_utc { get; set; }
    }
}
