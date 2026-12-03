using Microsoft.EntityFrameworkCore;
using MobilityTicketing.Lecture07.Contracts;
using MobilityTicketing.Lecture07.Data;

namespace MobilityTicketing.Lecture07.Commands;

public static class BookTripCommand
{
    public static async Task<BookingResult> ExecuteAsync(
        string connection, string tripId, string requestId, TimeProvider clock, CancellationToken ct = default)
    {
        DatabaseSession.RequireText(tripId, "tripId");
        DatabaseSession.RequireText(requestId, "requestId");

        return await DatabaseSession.WriteAsync(connection, requestId, async db =>
        {
            // Check for an existing booking with this request ID.
            var existing = await db.Bookings.SingleOrDefaultAsync(b => b.RequestId == requestId, ct);
            if (existing is not null)
            {
                // Idempotent retry: same trip -> return original receipt.
                if (existing.TripId == tripId)
                    return new BookingResult(BookingStatus.AlreadyBooked,
                        new BookingReceipt(existing.RequestId, existing.TripId, existing.BookedAtUtc));
                // Conflict: request ID already used for a different trip.
                return new BookingResult(BookingStatus.RequestConflict);
            }

            // Lock and check the trip.
            var trip = await DatabaseSession.LockTripAsync(db, tripId, ct);
            if (trip is null) return new BookingResult(BookingStatus.NotFound);
            if (trip.Status == "Cancelled") return new BookingResult(BookingStatus.Cancelled);

            // Truncate the timestamp to microsecond precision so the receipt
            // matches the value PostgreSQL stores and returns on retry.
            var now = clock.GetUtcNow().UtcDateTime;
            var truncated = new DateTime(now.Ticks / 10 * 10, DateTimeKind.Utc);

            var booking = new Booking
            {
                RequestId = requestId,
                TripId = tripId,
                BookedAtUtc = truncated
            };
            db.Bookings.Add(booking);

            return new BookingResult(BookingStatus.Booked,
                new BookingReceipt(requestId, tripId, truncated));
        }, ct);
    }
}
