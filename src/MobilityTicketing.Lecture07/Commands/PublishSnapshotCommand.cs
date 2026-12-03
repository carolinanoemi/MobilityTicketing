using Microsoft.EntityFrameworkCore;
using MobilityTicketing.Lecture07.Contracts;
using MobilityTicketing.Lecture07.Data;
using MobilityTicketing.Lecture07.Queries;

namespace MobilityTicketing.Lecture07.Commands;

public static class PublishSnapshotCommand
{
    public static async Task<PublishResult> ExecuteAsync(
        string connection, string snapshotId, TimeWindow window,
        TimeProvider clock, ApplicationHooks hooks, CancellationToken ct = default)
    {
        DatabaseSession.RequireText(snapshotId, "snapshotId");
        window.Validate();

        return await DatabaseSession.WriteAsync(connection, snapshotId, async db =>
        {
            // Check if this snapshot ID already exists.
            var existing = await db.Set<PublishedPlan>()
                .SingleOrDefaultAsync(p => p.Id == snapshotId, ct);

            if (existing is not null)
            {
                // Same window -> idempotent retry.
                if (existing.FromUtc == window.FromUtc && existing.ToUtc == window.ToUtc)
                    return PublishResult.AlreadyPublished;
                // Different window -> conflict.
                throw new SnapshotConflictException(snapshotId);
            }

            // Read the current live board values.
            var rows = await EagerRouteOverviewQuery.ExecuteAsync(db, window.FromUtc, window.ToUtc, ct);

            var now = clock.GetUtcNow().UtcDateTime;
            var truncated = new DateTime(now.Ticks / 10 * 10, DateTimeKind.Utc);

            var plan = new PublishedPlan
            {
                Id = snapshotId,
                FromUtc = window.FromUtc,
                ToUtc = window.ToUtc,
                PublishedAtUtc = truncated
            };
            db.Set<PublishedPlan>().Add(plan);

            foreach (var row in rows)
            {
                db.Set<PublishedPlanRoute>().Add(new PublishedPlanRoute
                {
                    PlanId = snapshotId,
                    RouteId = row.RouteId,
                    RouteName = row.RouteName,
                    ScheduledTripCount = row.ScheduledTripCount,
                    NextDepartureUtc = row.NextDepartureUtc
                });
            }

            return PublishResult.Published;
        }, ct, beforeCommit: hooks.BeforePublishCommit);
    }
}
