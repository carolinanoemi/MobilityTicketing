-- Variant 03c: Advisory lock with pg_advisory_xact_lock
-- Namespace 9009; trip keys: T-LAST=1, T-TWO=2, T-CANCELLED=3, T-OTHER=4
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
    v_trip RECORD;
    v_lock_key integer;
BEGIN
    -- Map trip IDs to numeric lock keys
    v_lock_key := CASE p_trip_id
        WHEN 'T-LAST' THEN 1
        WHEN 'T-TWO' THEN 2
        WHEN 'T-CANCELLED' THEN 3
        WHEN 'T-OTHER' THEN 4
        ELSE NULL
    END;

    IF v_lock_key IS NULL THEN
        RAISE EXCEPTION 'Trip % does not exist', p_trip_id;
    END IF;

    -- Acquire advisory lock for this trip
    PERFORM pg_advisory_xact_lock(9009, v_lock_key);

    SELECT id, status, capacity, reserved_seats
    INTO v_trip
    FROM lab09.trips
    WHERE id = p_trip_id;

    IF NOT FOUND THEN
        RAISE EXCEPTION 'Trip % does not exist', p_trip_id;
    END IF;

    IF v_trip.status <> 'Scheduled' THEN
        RAISE EXCEPTION 'Trip % is not scheduled', p_trip_id;
    END IF;

    IF v_trip.reserved_seats >= v_trip.capacity THEN
        RAISE EXCEPTION 'No available seat on trip %', p_trip_id;
    END IF;

    UPDATE lab09.trips
    SET reserved_seats = reserved_seats + 1
    WHERE id = p_trip_id;

    INSERT INTO lab09.bookings (request_id, passenger_id, trip_id)
    VALUES (p_request_id, p_passenger_id, p_trip_id)
    RETURNING id INTO v_booking_id;

    RETURN v_booking_id;
END;
$$;
