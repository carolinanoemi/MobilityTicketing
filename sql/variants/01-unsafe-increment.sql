-- Variant 01: unsafe write modified to use reserved_seats + 1
-- instead of the stale absolute value. The CHECK constraint
-- catches the double-increment, but the booking insert is NOT
-- protected unless both are in the same transaction.
\if :can_book
UPDATE lab09.trips
SET reserved_seats = reserved_seats + 1
WHERE id = :'trip_id';

INSERT INTO lab09.bookings (request_id, passenger_id, trip_id)
VALUES (:'request_id', :'passenger_id', :'trip_id')
RETURNING id;
\else
\echo The read found no available seat. No booking was written.
\endif
