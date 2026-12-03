-- Snapshot storage for published dispatch plans.
-- A header row holds the plan identity, window and publication time.
-- Detail rows hold the displayed values per route at the moment of publication.

create table lab07.published_plans (
    id              text        primary key,
    from_utc        timestamptz not null,
    to_utc          timestamptz not null,
    published_at_utc timestamptz not null
);

create table lab07.published_plan_routes (
    plan_id             text    not null references lab07.published_plans(id),
    route_id            text    not null,
    route_name          text    not null,
    scheduled_trip_count int    not null,
    next_departure_utc  timestamptz,
    primary key (plan_id, route_id)
);
