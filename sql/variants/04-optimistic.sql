-- Variant 04: Optimistic check
-- Read reserved_seats, then update only if the count has not changed.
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
    v_observed integer;
    v_status text;
    v_capacity integer;
BEGIN
    -- Read current state without locking
    SELECT status, capacity, reserved_seats
    INTO v_status, v_capacity, v_observed
    FROM lab09.trips
    WHERE id = p_trip_id;

    IF NOT FOUND THEN
        RAISE EXCEPTION 'Trip % does not exist', p_trip_id;
    END IF;

    IF v_status <> 'Scheduled' THEN
        RAISE EXCEPTION 'Trip % is not scheduled', p_trip_id;
    END IF;

    IF v_observed >= v_capacity THEN
        RAISE EXCEPTION 'No available seat on trip %', p_trip_id;
    END IF;

    -- Optimistic update: only succeeds if reserved_seats still equals observed
    UPDATE lab09.trips
    SET reserved_seats = reserved_seats + 1
    WHERE id = p_trip_id
      AND status = 'Scheduled'
      AND reserved_seats = v_observed
      AND reserved_seats < capacity;

    IF NOT FOUND THEN
        RAISE EXCEPTION 'Optimistic check failed on trip % (stale read)', p_trip_id;
    END IF;

    INSERT INTO lab09.bookings (request_id, passenger_id, trip_id)
    VALUES (p_request_id, p_passenger_id, p_trip_id)
    RETURNING id INTO v_booking_id;

    RETURN v_booking_id;
END;
$$;
