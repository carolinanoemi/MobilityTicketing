const m = db.getSiblingDB("mobility");

const original = m.journey_search.findOne({ _id: "LAB05:A" });

function measureGrowth(count) {
  const growth = {
    ...original,
    _id: "LAB05:GROWTH",
  };

  growth.departures = Array.from({ length: count }, (_, i) => ({
    ...original.departures[0],
    tripId: `LAB05-GROWTH-${i}`,
  }));

  m.journey_search.deleteOne({ _id: "LAB05:GROWTH" });
  m.journey_search.insertOne(growth);

  const result = m.journey_search
    .aggregate([
      { $match: { _id: "LAB05:GROWTH" } },
      {
        $project: {
          _id: 0,
          bytes: { $bsonSize: "$$ROOT" },
          departures: { $size: "$departures" },
        },
      },
    ])
    .toArray();

  return result[0];
}

// --- 100 departures ---
print("=== 100 departures ===");
const size100 = measureGrowth(100);
printjson(size100);

// --- 1,000 departures ---
print("\n=== 1,000 departures ===");
const size1000 = measureGrowth(1000);
printjson(size1000);

// --- Comparison ---
print("\n=== Comparison ===");
print("100 departures:  " + size100.bytes + " bytes");
print("1000 departures: " + size1000.bytes + " bytes");
print("Growth factor:   " + (size1000.bytes / size100.bytes).toFixed(1) + "x");
print(
  "Per departure:   ~" +
    Math.round((size1000.bytes - size100.bytes) / 900) +
    " bytes",
);

// --- Strategy to limit growth ---
print("\n=== Strategy to limit growth ===");
print(
  "Split documents by serviceDate so each document only holds one day of departures.",
);
print(
  "If a single day still has too many, limit to a rolling window (e.g. next 200 departures).",
);
print("MongoDB's 16 MB document limit would be hit at roughly 100,000+ departures.");

// Clean up
m.journey_search.deleteOne({ _id: "LAB05:GROWTH" });
