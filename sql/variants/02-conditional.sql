-- Variant 02: Conditional update
-- The UPDATE itself decides whether capacity is available.
-- A zero-row RETURNING means the seat was not reserved.
CREATE OR REPLACE FUNCTION lab09.book(
    p_request_id text,
    p_passenger_id text,
    p_trip_id text
)
RETURNS bigint
LANGUAGE plpgsql
AS $$
DECLARE
    v_booking_id bigint;
BEGIN
    -- Attempt to reserve a seat atomically.
    -- The WHERE clause checks status and capacity so the row is updated
    -- only when a seat is genuinely available.
    UPDATE lab09.trips
    SET reserved_seats = reserved_seats + 1
    WHERE id = p_trip_id
      AND status = 'Scheduled'
      AND reserved_seats < capacity;

    IF NOT FOUND THEN
        RAISE EXCEPTION 'No available seat on trip %', p_trip_id;
    END IF;

    INSERT INTO lab09.bookings (request_id, passenger_id, trip_id)
    VALUES (p_request_id, p_passenger_id, p_trip_id)
    RETURNING id INTO v_booking_id;

    RETURN v_booking_id;
END;
$$;
