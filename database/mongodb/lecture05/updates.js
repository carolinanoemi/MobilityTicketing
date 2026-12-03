const m = db.getSiblingDB("mobility");

// Helper: run journey search to verify results
function search(fromStopId, toStopId) {
  return m.journey_search
    .aggregate([
      {
        $match: {
          cityId: "CPH",
          fromStopId,
          toStopId,
        },
      },
      {
        $project: {
          departures: {
            $filter: {
              input: "$departures",
              as: "dep",
              cond: { $eq: ["$$dep.status", "Scheduled"] },
            },
          },
        },
      },
      { $unwind: "$departures" },
      {
        $project: {
          _id: 1,
          tripId: "$departures.tripId",
          status: "$departures.status",
          departureUtc: "$departures.departureUtc",
        },
      },
    ])
    .toArray();
}

// ============================================================
// 4a. Cancel LAB05-T-OK everywhere
// ============================================================
print("=== 4a. Cancel LAB05-T-OK in all documents ===\n");

const cancelResult = m.journey_search.updateMany(
  {
    _id: /^LAB05:/,
    "departures.tripId": "LAB05-T-OK",
  },
  {
    $set: {
      "departures.$[trip].status": "Cancelled",
    },
  },
  {
    arrayFilters: [{ "trip.tripId": "LAB05-T-OK" }],
  },
);
printjson(cancelResult);

print("\nSearch after cancel (LAB05-T-OK should NOT appear):");
printjson(search("STOP-NORREPORT", "STOP-AIRPORT"));

// Run the update again
print("\n=== Run cancel again (matchedCount > 0, modifiedCount = 0) ===");
const cancelAgain = m.journey_search.updateMany(
  {
    _id: /^LAB05:/,
    "departures.tripId": "LAB05-T-OK",
  },
  {
    $set: {
      "departures.$[trip].status": "Cancelled",
    },
  },
  {
    arrayFilters: [{ "trip.tripId": "LAB05-T-OK" }],
  },
);
printjson(cancelAgain);
print(
  "matchedCount is still > 0 because the query matches documents containing",
);
print(
  "LAB05-T-OK, but modifiedCount is 0 because the status is already Cancelled.",
);

// ============================================================
// 4b. Make data inconsistent
// ============================================================
print("\n=== 4b. Reset and cancel only in document A ===\n");

// Reset fixture
load("/scripts/lecture05/reset.js");

// Cancel only in document A
m.journey_search.updateOne(
  { _id: "LAB05:A", "departures.tripId": "LAB05-T-OK" },
  { $set: { "departures.$[trip].status": "Cancelled" } },
  { arrayFilters: [{ "trip.tripId": "LAB05-T-OK" }] },
);

print("Nørreport → Airport (document A — LAB05-T-OK should be gone):");
printjson(search("STOP-NORREPORT", "STOP-AIRPORT"));

print("\nNørreport → Central (document C — LAB05-T-OK still Scheduled):");
printjson(search("STOP-NORREPORT", "STOP-CENTRAL"));

print("\nThe same trip has different statuses in different documents.");
print("This is the trade-off of duplicated data.\n");

// Repair: cancel in remaining copies too
print("=== Repair: cancel LAB05-T-OK everywhere ===");
m.journey_search.updateMany(
  { _id: /^LAB05:/, "departures.tripId": "LAB05-T-OK" },
  { $set: { "departures.$[trip].status": "Cancelled" } },
  { arrayFilters: [{ "trip.tripId": "LAB05-T-OK" }] },
);

print("Nørreport → Central after repair:");
printjson(search("STOP-NORREPORT", "STOP-CENTRAL"));

// ============================================================
// 4c. Move the departure
// ============================================================
print("\n=== 4c. Move LAB05-T-OK to 07:05–07:25 ===\n");

// Reset fixture
load("/scripts/lecture05/reset.js");

m.journey_search.updateMany(
  { _id: /^LAB05:/, "departures.tripId": "LAB05-T-OK" },
  {
    $set: {
      "departures.$[trip].departureUtc": ISODate("2026-10-02T07:05:00Z"),
      "departures.$[trip].arrivalUtc": ISODate("2026-10-02T07:25:00Z"),
    },
  },
  { arrayFilters: [{ "trip.tripId": "LAB05-T-OK" }] },
);

print("Search 06:00–07:00 (should NOT find LAB05-T-OK):");
printjson(
  m.journey_search
    .aggregate([
      {
        $match: {
          cityId: "CPH",
          fromStopId: "STOP-NORREPORT",
          toStopId: "STOP-AIRPORT",
        },
      },
      {
        $project: {
          departures: {
            $filter: {
              input: "$departures",
              as: "dep",
              cond: {
                $and: [
                  { $eq: ["$$dep.status", "Scheduled"] },
                  {
                    $gte: [
                      "$$dep.departureUtc",
                      ISODate("2026-10-02T06:00:00Z"),
                    ],
                  },
                  {
                    $lt: [
                      "$$dep.departureUtc",
                      ISODate("2026-10-02T07:00:00Z"),
                    ],
                  },
                ],
              },
            },
          },
        },
      },
      { $match: { "departures.0": { $exists: true } } },
      { $unwind: "$departures" },
      { $project: { _id: 1, tripId: "$departures.tripId" } },
    ])
    .toArray(),
);

print("\nSearch 07:00–08:00 (should find LAB05-T-OK):");
printjson(
  m.journey_search
    .aggregate([
      {
        $match: {
          cityId: "CPH",
          fromStopId: "STOP-NORREPORT",
          toStopId: "STOP-AIRPORT",
        },
      },
      {
        $project: {
          departures: {
            $filter: {
              input: "$departures",
              as: "dep",
              cond: {
                $and: [
                  { $eq: ["$$dep.status", "Scheduled"] },
                  {
                    $gte: [
                      "$$dep.departureUtc",
                      ISODate("2026-10-02T07:00:00Z"),
                    ],
                  },
                  {
                    $lt: [
                      "$$dep.departureUtc",
                      ISODate("2026-10-02T08:00:00Z"),
                    ],
                  },
                ],
              },
            },
          },
        },
      },
      { $match: { "departures.0": { $exists: true } } },
      { $unwind: "$departures" },
      { $project: { _id: 1, tripId: "$departures.tripId" } },
    ])
    .toArray(),
);

// ============================================================
// 4d. Change displayed price for CPH / LINE-M2
// ============================================================
print("\n=== 4d. Change price to 40.00 DKK for CPH/LINE-M2 ===\n");

// Reset fixture
load("/scripts/lecture05/reset.js");

const priceResult = m.journey_search.updateMany(
  { _id: /^LAB05:/, cityId: "CPH", routeId: "LINE-M2" },
  { $set: { price: NumberDecimal("40.00") } },
);
printjson(priceResult);

print("\nAll documents after price change:");
m.journey_search
  .find({ _id: /^LAB05:/ }, { _id: 1, cityId: 1, routeId: 1, price: 1 })
  .forEach((doc) => {
    print(
      "  " +
        doc._id +
        " | city: " +
        doc.cityId +
        " | route: " +
        doc.routeId +
        " | price: " +
        doc.price,
    );
  });

print("\nDocuments A, C, E, F should be 40.00 (CPH + LINE-M2).");
print("Document B: different route (LAB-OTHER-ROUTE) → unchanged.");
print(
  "Document D: different city (LAB-OTHER-CITY) → unchanged, even though same route.",
);
print(
  "The price belongs to the MongoDB search model. It does not change tickets in PostgreSQL.",
);
