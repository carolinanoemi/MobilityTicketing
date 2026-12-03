-- Query 1: upcoming trips
select
    t.id,
    t.scheduled_departure_utc,
    t.status
from trips t
where t.route_id = :route_id
  and t.scheduled_departure_utc >= :after_utc
order by t.scheduled_departure_utc
limit 20;

-- Query 2: ordered route stops
-- TODO: join route_stops to stops and order by stop_sequence.

select
    rs.route_id,
    rs.stop_id,
    s.name as stop_name,
    rs.stop_sequence
from route_stops rs
join stops s on rs.stop_id = s.id
where rs.route_id = :route_id
order by rs.stop_sequence;


-- Query 3: routes and trip count, including routes with zero trips
-- TODO: preserve routes with no matching trips for the supplied service date.

select
    r.id as route_id,
    r.short_name as route_name,
    count(t.id) as trip_count
from routes r
left join trips t 
    on r.id = t.route_id 
    and t.service_date = :service_date
group by r.id, r.short_name
order by r.short_name;

