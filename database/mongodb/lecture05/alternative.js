const m = db.getSiblingDB("mobility");

// ============================================================
// 6a. Build the alternative model: one departure per document
// ============================================================

if (!m.getCollectionNames().includes("journey_search_by_trip")) {
  m.createCollection("journey_search_by_trip");
} else {
  m.journey_search_by_trip.deleteMany({
    $or: [{ _id: /^LAB05:/ }, { tripId: /^LAB05-/ }],
  });
}

const journeys = m.journey_search.find({ _id: /^LAB05:/ }).toArray();
const docs = [];

for (const journey of journeys) {
  for (const departure of journey.departures) {
    // Deterministic _id: city + route + origin + destination + trip
    const docId = [
      journey.cityId,
      journey.routeId,
      journey.fromStopId,
      journey.toStopId,
      departure.tripId,
    ].join(":");

    docs.push({
      _id: docId,
      cityId: journey.cityId,
      routeId: journey.routeId,
      fromStopId: journey.fromStopId,
      toStopId: journey.toStopId,
      tripId: departure.tripId,
      departureUtc: departure.departureUtc,
      arrivalUtc: departure.arrivalUtc,
      status: departure.status,
      availableSeats: departure.availableSeats,
      price: journey.price,
      currency: journey.currency,
      schemaVersion: NumberInt(1),
    });
  }
}

m.journey_search_by_trip.insertMany(docs);
print("Inserted " + docs.length + " documents into journey_search_by_trip");

// ============================================================
// 6b. Implement search against the alternative model
// ============================================================

function searchByTrip(cityId, fromStopId, toStopId, start, end) {
  if (!cityId || !fromStopId || !toStopId) return [];
  if (end <= start) return [];

  return m.journey_search_by_trip
    .find({
      cityId,
      fromStopId,
      toStopId,
      status: "Scheduled",
      departureUtc: { $gte: start, $lt: end },
    })
    .sort({ departureUtc: 1 })
    .project({
      _id: 0,
      cityId: 1,
      routeId: 1,
      fromStopId: 1,
      toStopId: 1,
      tripId: 1,
      departureUtc: 1,
      arrivalUtc: 1,
      availableSeats: 1,
      price: 1,
      currency: 1,
    })
    .toArray();
}

// ============================================================
// 6c. Run the same test cases
// ============================================================

const start1 = ISODate("2026-10-02T06:00:00Z");
const end1 = ISODate("2026-10-02T07:00:00Z");

print("\n=== Test cases against journey_search_by_trip ===\n");

print("Nørreport → Airport, 06:00–07:00 (should find LAB05-T-OK):");
printjson(searchByTrip("CPH", "STOP-NORREPORT", "STOP-AIRPORT", start1, end1));

print("\nEnd at 06:20 (should be empty):");
printjson(
  searchByTrip(
    "CPH",
    "STOP-NORREPORT",
    "STOP-AIRPORT",
    start1,
    ISODate("2026-10-02T06:20:00Z"),
  ),
);

print("\nStart at 06:20 (should find LAB05-T-OK):");
printjson(
  searchByTrip(
    "CPH",
    "STOP-NORREPORT",
    "STOP-AIRPORT",
    ISODate("2026-10-02T06:20:00Z"),
    end1,
  ),
);

print("\nAirport → Nørreport (should find LAB05-T-E):");
printjson(searchByTrip("CPH", "STOP-AIRPORT", "STOP-NORREPORT", start1, end1));

print("\n3 October (should find LAB05-T-F):");
printjson(
  searchByTrip(
    "CPH",
    "STOP-NORREPORT",
    "STOP-AIRPORT",
    ISODate("2026-10-03T06:00:00Z"),
    ISODate("2026-10-03T07:00:00Z"),
  ),
);

print("\nDestination STOP-NO-MATCH (should be empty):");
printjson(
  searchByTrip("CPH", "STOP-NORREPORT", "STOP-NO-MATCH", start1, end1),
);

// ============================================================
// 6d. Cancel LAB05-T-OK in the alternative model
// ============================================================

print("\n=== Cancel LAB05-T-OK in alternative model ===\n");

const cancelAlt = m.journey_search_by_trip.updateMany(
  { tripId: "LAB05-T-OK" },
  { $set: { status: "Cancelled" } },
);
printjson(cancelAlt);

print(
  "\nIn the original model, we had to use arrayFilters to reach inside arrays.",
);
print(
  "In this model, each departure is its own document, so a simple updateMany works.",
);
print("No risk of forgetting an array element.\n");

// ============================================================
// 6e. Compare the two models
// ============================================================

print("=== Comparison ===\n");
print("journey_search (array model):");
print("  + Search returns all departures for a journey in one read");
print("  + Fewer documents to store");
print("  - Array queries are tricky ($elemMatch needed to avoid false matches)");
print("  - Updates need arrayFilters to target specific departures");
print("  - Documents grow as departures are added (risk of hitting 16MB limit)");
print(
  "  - Duplicated trips (same trip in multiple docs) can become inconsistent",
);
print("");
print("journey_search_by_trip (flat model):");
print("  + Simple queries — no $unwind, $filter or $elemMatch needed");
print("  + Updates are straightforward (each departure is its own document)");
print("  + Document size is constant and predictable");
print("  - More documents to store");
print(
  "  - Trip data is still duplicated across stop-pair combinations (same trade-off)",
);
print("  - Price changes still need updateMany across multiple documents");
print("");
print(
  "Choice: I would continue with journey_search_by_trip (flat model) because",
);
print(
  "the simpler queries and predictable document size outweigh the extra storage.",
);
print(
  "The array model's growth risk and $elemMatch pitfalls make it harder to maintain.",
);
