const m = db.getSiblingDB("mobility");

// --- Test 1: departureUtc as string instead of Date ---
const invalid1 = m.journey_search.findOne({ _id: "LAB05:A" });
invalid1._id = "LAB05:INVALID-1";
invalid1.departures[0].departureUtc = "2026-10-02T06:20:00Z"; // string, not Date

print("Test 1: departureUtc as string (should fail with error 121)");
try {
  m.journey_search.insertOne(invalid1);
  print("  UNEXPECTED: insert succeeded");
} catch (e) {
  print("  Expected error: " + e.codeName + " (code " + e.code + ")");
}

// --- Test 2: negative availableSeats ---
const invalid2 = m.journey_search.findOne({ _id: "LAB05:A" });
invalid2._id = "LAB05:INVALID-2";
invalid2.departures[0].availableSeats = NumberInt(-1);

print("\nTest 2: availableSeats = -1 (should fail with error 121)");
try {
  m.journey_search.insertOne(invalid2);
  print("  UNEXPECTED: insert succeeded");
} catch (e) {
  print("  Expected error: " + e.codeName + " (code " + e.code + ")");
}

// Clean up in case any got through
m.journey_search.deleteMany({ _id: /^LAB05:INVALID/ });
