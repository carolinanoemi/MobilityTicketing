-- Rewritten: replace the ::date cast with a UTC range so the planner
-- can use an index on scheduled_departure_utc directly.
select id, route_id, scheduled_departure_utc, status
from lab08.trips
where route_id = :'route_id'
  and status = 'Scheduled'
  and scheduled_departure_utc >= (:'query_day'::date)::timestamptz
  and scheduled_departure_utc <  (:'query_day'::date + 1)::timestamptz
order by scheduled_departure_utc, id
limit :result_limit;
