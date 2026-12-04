-- Final implementation of lab09.book
-- Uses conditional UPDATE for capacity protection and handles repeated requests.
-- The function runs inside the caller's transaction; it does not COMMIT.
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
    v_existing RECORD;
BEGIN
    -- 1. Check for an existing booking with this request_id
    SELECT id, passenger_id, trip_id
    INTO v_existing
    FROM lab09.bookings
    WHERE request_id = p_request_id;

    IF FOUND THEN
        -- Exact replay: same request_id, same passenger, same trip → return original
        IF v_existing.passenger_id = p_passenger_id
           AND v_existing.trip_id = p_trip_id THEN
            RETURN v_existing.id;
        END IF;
        -- Conflict: same request_id but different passenger or trip → reject
        RAISE EXCEPTION 'Request ID % already used for a different booking',
            p_request_id;
    END IF;

    -- 2. Reserve a seat with a conditional update.
    --    The WHERE clause checks status and capacity atomically.
    --    A concurrent writer on the same row will block here until the
    --    other transaction commits or rolls back, then re-evaluate.
    UPDATE lab09.trips
    SET reserved_seats = reserved_seats + 1
    WHERE id = p_trip_id
      AND status = 'Scheduled'
      AND reserved_seats < capacity;

    IF NOT FOUND THEN
        -- Could be: trip missing, cancelled, or full.
        -- Distinguish for a clear error message.
        PERFORM id FROM lab09.trips WHERE id = p_trip_id;
        IF NOT FOUND THEN
            RAISE EXCEPTION 'Trip % does not exist', p_trip_id;
        END IF;
        RAISE EXCEPTION 'Trip % is not available (full or cancelled)', p_trip_id;
    END IF;

    -- 3. Insert the booking. The UNIQUE constraint on request_id protects
    --    against a concurrent insert with the same request_id that raced
    --    past the SELECT above.
    BEGIN
        INSERT INTO lab09.bookings (request_id, passenger_id, trip_id)
        VALUES (p_request_id, p_passenger_id, p_trip_id)
        RETURNING id INTO v_booking_id;
    EXCEPTION WHEN unique_violation THEN
        -- Another transaction inserted this request_id concurrently.
        -- Undo the seat reservation (the caller's transaction is still open).
        UPDATE lab09.trips
        SET reserved_seats = reserved_seats - 1
        WHERE id = p_trip_id;
        -- Look up the concurrent insert and verify it matches
        SELECT id, passenger_id, trip_id
        INTO v_existing
        FROM lab09.bookings
        WHERE request_id = p_request_id;
        IF FOUND THEN
            IF v_existing.passenger_id = p_passenger_id
               AND v_existing.trip_id = p_trip_id THEN
                RETURN v_existing.id;
            END IF;
            RAISE EXCEPTION 'Request ID % already used for a different booking',
                p_request_id;
        END IF;
        -- The concurrent insert was rolled back; re-raise
        RAISE;
    END;

    RETURN v_booking_id;
END;
$$;
