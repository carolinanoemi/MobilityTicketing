const m = db.getSiblingDB("mobility");

print("=== Broken query (separate conditions) ===");

const brokenQuery = {
  cityId: "CPH",
  fromStopId: "STOP-NORREPORT",
  toStopId: "STOP-AIRPORT",
  "departures.status": "Scheduled",
  "departures.departureUtc": {
    $gte: ISODate("2026-10-02T06:00:00Z"),
    $lt: ISODate("2026-10-02T07:00:00Z"),
  },
};

const brokenResults = m.journey_search.find(brokenQuery).toArray();
print("Documents found: " + brokenResults.length);
brokenResults.forEach((doc) => {
  print("  " + doc._id + " (route: " + doc.routeId + ")");
  doc.departures.forEach((dep) => {
    print("    " + dep.tripId + " | status: " + dep.status + " | departure: " + dep.departureUtc.toISOString());
  });
});

// Document B matches because:
//   LAB05-T-B1: status=Scheduled, departureUtc=05:50 (OUTSIDE time window)
//   LAB05-T-B2: status=Cancelled, departureUtc=06:15 (INSIDE time window)
// MongoDB checks each condition against ANY array element, not the SAME one.

print("\n=== Fixed query (using $elemMatch) ===");

const fixedQuery = {
  cityId: "CPH",
  fromStopId: "STOP-NORREPORT",
  toStopId: "STOP-AIRPORT",
  departures: {
    $elemMatch: {
      status: "Scheduled",
      departureUtc: {
        $gte: ISODate("2026-10-02T06:00:00Z"),
        $lt: ISODate("2026-10-02T07:00:00Z"),
      },
    },
  },
};

const fixedResults = m.journey_search.find(fixedQuery).toArray();
print("Documents found: " + fixedResults.length);
fixedResults.forEach((doc) => {
  print("  " + doc._id + " (route: " + doc.routeId + ")");
});

print("\n=== Conclusion ===");
print("The broken query matched document B because MongoDB checked each condition");
print("against any array element. $elemMatch forces both conditions to match the SAME element.");
