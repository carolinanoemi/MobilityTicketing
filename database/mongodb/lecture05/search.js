const m = db.getSiblingDB("mobility");

function search(cityId, fromStopId, toStopId, start, end) {
  if (!cityId || !fromStopId || !toStopId) {
    print("Error: empty stop ID or city ID");
    return [];
  }
  if (end <= start) {
    print("Error: end must be after start");
    return [];
  }

  return m.journey_search
    .aggregate([
      { $match: { cityId, fromStopId, toStopId } },
      {
        $project: {
          cityId: 1, routeId: 1, fromStopId: 1, toStopId: 1, price: 1, currency: 1,
          departures: {
            $filter: {
              input: "$departures",
              as: "dep",
              cond: {
                $and: [
                  { $eq: ["$$dep.status", "Scheduled"] },
                  { $gte: ["$$dep.departureUtc", start] },
                  { $lt: ["$$dep.departureUtc", end] },
                ],
              },
            },
          },
        },
      },
      { $match: { "departures.0": { $exists: true } } },
      { $unwind: "$departures" },
      {
        $project: {
          _id: 0, cityId: 1, routeId: 1, fromStopId: 1, toStopId: 1,
          tripId: "$departures.tripId",
          departureUtc: "$departures.departureUtc",
          arrivalUtc: "$departures.arrivalUtc",
          availableSeats: "$departures.availableSeats",
          price: 1, currency: 1,
        },
      },
      { $sort: { departureUtc: 1 } },
    ])
    .toArray();
}

print("=== Search: Norreport to Airport, 06:00-07:00 ===");
printjson(search("CPH", "STOP-NORREPORT", "STOP-AIRPORT", ISODate("2026-10-02T06:00:00Z"), ISODate("2026-10-02T07:00:00Z")));

print("\n=== End at 06:20 (exclusive, should be empty) ===");
printjson(search("CPH", "STOP-NORREPORT", "STOP-AIRPORT", ISODate("2026-10-02T06:00:00Z"), ISODate("2026-10-02T06:20:00Z")));

print("\n=== Start at 06:20 (inclusive, should find LAB05-T-OK) ===");
printjson(search("CPH", "STOP-NORREPORT", "STOP-AIRPORT", ISODate("2026-10-02T06:20:00Z"), ISODate("2026-10-02T07:00:00Z")));

print("\n=== Airport to Norreport (should find LAB05-T-E) ===");
printjson(search("CPH", "STOP-AIRPORT", "STOP-NORREPORT", ISODate("2026-10-02T06:00:00Z"), ISODate("2026-10-02T07:00:00Z")));

print("\n=== 3 October (should find LAB05-T-F) ===");
printjson(search("CPH", "STOP-NORREPORT", "STOP-AIRPORT", ISODate("2026-10-03T06:00:00Z"), ISODate("2026-10-03T07:00:00Z")));

print("\n=== Destination STOP-NO-MATCH (should be empty) ===");
printjson(search("CPH", "STOP-NORREPORT", "STOP-NO-MATCH", ISODate("2026-10-02T06:00:00Z"), ISODate("2026-10-02T07:00:00Z")));

print("\n=== Invalid: end <= start ===");
printjson(search("CPH", "STOP-NORREPORT", "STOP-AIRPORT", ISODate("2026-10-02T07:00:00Z"), ISODate("2026-10-02T06:00:00Z")));

print("\n=== Invalid: empty stop ID ===");
printjson(search("CPH", "", "STOP-AIRPORT", ISODate("2026-10-02T06:00:00Z"), ISODate("2026-10-02T07:00:00Z")));
