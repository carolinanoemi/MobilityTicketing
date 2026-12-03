using MobilityTicketing.Lecture07.Contracts;
using MobilityTicketing.Lecture07.Data;
using Xunit;

namespace MobilityTicketing.Lecture07.Tests;

[Trait("Category", "Student")]
public class StudentTests : Fixture
{
    /// <summary>
    /// Booking a trip and then cancelling it must keep the receipt accessible.
    /// A new booking attempt for the same trip should return Cancelled,
    /// but the original receipt is still returned on idempotent retry.
    /// Protects against implementations that delete bookings on cancellation.
    /// </summary>
    [Fact]
    public async Task Booking_survives_subsequent_cancellation_and_retry_returns_original_receipt()
    {
        var first = await App.BookTripAsync("T102", "survive");
        Assert.Equal(BookingStatus.Booked, first.Status);

        await App.CancelTripAsync("T102");

        // Retry with same request ID -> original receipt preserved.
        var retry = await App.BookTripAsync("T102", "survive");
        Assert.Equal(BookingStatus.AlreadyBooked, retry.Status);
        Assert.Equal(first.Receipt, retry.Receipt);

        // New request for the cancelled trip -> rejected.
        var fresh = await App.BookTripAsync("T102", "new-attempt");
        Assert.Equal(BookingStatus.Cancelled, fresh.Status);
    }

    /// <summary>
    /// Two snapshots for different windows must coexist independently.
    /// Cancelling a trip after publishing the first must only affect the second.
    /// Protects against snapshots sharing mutable state with the live board.
    /// </summary>
    [Fact]
    public async Task Snapshots_for_different_windows_are_independent_of_later_changes()
    {
        await App.PublishSnapshotAsync("early", TimeWindow.Morning);
        await App.CancelTripAsync("T102");
        await App.PublishSnapshotAsync("late", TimeWindow.Morning);

        var early = await App.ReadSnapshotAsync("early");
        var late = await App.ReadSnapshotAsync("late");

        // The early snapshot preserves the pre-cancellation count.
        Assert.Equal(2, early.Routes[0].ScheduledTripCount);
        // The late snapshot reflects the cancellation.
        Assert.Equal(1, late.Routes[0].ScheduledTripCount);
    }

    /// <summary>
    /// Publishing with a hook that throws must leave no trace:
    /// neither the plan header nor its detail rows should exist.
    /// Concurrent retries after a failed publish must all succeed as Published.
    /// Protects against partial writes surviving a rolled-back transaction.
    /// </summary>
    [Fact]
    public async Task Failed_publish_followed_by_concurrent_retries_produces_exactly_one_snapshot()
    {
        var failing = new StudentApplication(Connection, Clock, new ApplicationHooks
        {
            BeforePublishCommit = () => throw new InvalidOperationException("simulated failure")
        });

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => failing.PublishSnapshotAsync("retry-test", TimeWindow.Morning));

        // The failed publish must not leave partial data.
        await Assert.ThrowsAsync<SnapshotNotFoundException>(
            () => App.ReadSnapshotAsync("retry-test"));

        // Concurrent retries should produce exactly one Published result.
        var results = await Task.WhenAll(
            Enumerable.Range(0, 4).Select(_ => App.PublishSnapshotAsync("retry-test", TimeWindow.Morning)));

        Assert.Equal(1, results.Count(r => r == PublishResult.Published));
        Assert.Equal(3, results.Count(r => r == PublishResult.AlreadyPublished));

        var saved = await App.ReadSnapshotAsync("retry-test");
        AssertRows(Baseline, saved.Routes);
    }

    /// <summary>
    /// Renaming a route must not affect already-published snapshots.
    /// The live board must show the new name while the saved plan keeps the old one.
    /// Protects against snapshot detail rows referencing the live route table.
    /// </summary>
    [Fact]
    public async Task Rename_after_publish_does_not_alter_saved_snapshot()
    {
        await App.PublishSnapshotAsync("pre-rename", TimeWindow.Morning);

        await App.RenameRouteAsync("R2", "Student Express");

        var live = await App.ReadOverviewAsync(TimeWindow.Morning);
        Assert.Equal("Student Express", live[1].RouteName);

        var saved = await App.ReadSnapshotAsync("pre-rename");
        Assert.Equal("Campus Line", saved.Routes[1].RouteName);
    }
}
