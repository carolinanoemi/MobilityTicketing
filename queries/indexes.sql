-- Drop any previous experimental index, then create the chosen one.
-- The primary-key index (trips_pkey) is part of the starting schema and must stay.
drop index if exists lab08.idx_trips_route;
drop index if exists lab08.idx_trips_route_dep;
create index idx_trips_route_dep
    on lab08.trips (route_id, scheduled_departure_utc, id)
    where status = 'Scheduled';
