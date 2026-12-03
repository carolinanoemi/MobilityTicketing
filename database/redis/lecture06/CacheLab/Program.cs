using System.Text.Json;
using StackExchange.Redis;

var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);

// --- Connect ---
var options = ConfigurationOptions.Parse("127.0.0.1:6379");
options.AbortOnConnectFail = false;
options.ConnectTimeout = 500;
options.AsyncTimeout = 500;
options.ConnectRetry = 1;

using var redis = await ConnectionMultiplexer.ConnectAsync(options);
var cache = redis.GetDatabase();
var source = new MongoJourneySearch();
var search = new CachedJourneySearch(source, cache);

// --- Requests ---
var morning = new SearchRequest("CPH", "STOP-NORREPORT", "STOP-AIRPORT",
    DateTimeOffset.Parse("2026-10-02T06:00:00Z"),
    DateTimeOffset.Parse("2026-10-02T07:00:00Z"));

var evening = new SearchRequest("CPH", "STOP-NORREPORT", "STOP-AIRPORT",
    DateTimeOffset.Parse("2026-10-02T18:00:00Z"),
    DateTimeOffset.Parse("2026-10-02T19:00:00Z"));

// ============================================================
// Section 2: Incomplete key demo
// ============================================================
Console.WriteLine("=== Section 2: Incomplete key ===\n");

// Store morning result under incomplete key
var morningDirect = await source.Fetch(morning);
var incompleteKey = "search:LAB06:CPH:STOP-NORREPORT:STOP-AIRPORT";
await cache.StringSetAsync(incompleteKey,
    JsonSerializer.Serialize(morningDirect, jsonOptions),
    TimeSpan.FromMinutes(5));
Console.WriteLine($"Stored morning result under incomplete key: {incompleteKey}");
Console.WriteLine($"Morning trips: [{string.Join(", ", morningDirect.Select(j => j.TripId))}]");

// Evening uncached search
var eveningDirect = await source.Fetch(evening);
Console.WriteLine($"Evening uncached search: [{string.Join(", ", eveningDirect.Select(j => j.TripId))}]");

// Read incomplete key — still has morning result
var stale = await cache.StringGetAsync(incompleteKey);
Console.WriteLine($"Incomplete key still returns: {stale}");
Console.WriteLine("Problem: the key doesn't include time, so evening gets morning's result.\n");

// Show complete keys
Console.WriteLine($"Complete morning key: {CachedJourneySearch.BuildKey(morning)}");
Console.WriteLine($"Complete evening key: {CachedJourneySearch.BuildKey(evening)}");

// Key checks
var reversed = new SearchRequest("CPH", "STOP-AIRPORT", "STOP-NORREPORT",
    DateTimeOffset.Parse("2026-10-02T06:00:00Z"),
    DateTimeOffset.Parse("2026-10-02T07:00:00Z"));
Console.WriteLine($"Reversed key:         {CachedJourneySearch.BuildKey(reversed)}");

var sameInstant = new SearchRequest("CPH", "STOP-NORREPORT", "STOP-AIRPORT",
    DateTimeOffset.Parse("2026-10-02T08:00:00+02:00"),
    DateTimeOffset.Parse("2026-10-02T09:00:00+02:00"));
Console.WriteLine($"Same instant (+02):   {CachedJourneySearch.BuildKey(sameInstant)}");
Console.WriteLine($"Same as morning?      {CachedJourneySearch.BuildKey(morning) == CachedJourneySearch.BuildKey(sameInstant)}");

// Clean up incomplete key
await cache.KeyDeleteAsync(incompleteKey);

// ============================================================
// Section 4: Test the cached search
// ============================================================
Console.WriteLine("\n=== Section 4: Test A — Repeat a search ===\n");

await cache.KeyDeleteAsync(CachedJourneySearch.BuildKey(morning));
source = new MongoJourneySearch();
search = new CachedJourneySearch(source, cache);

Console.WriteLine("First morning search:");
var r1 = await search.Search(morning);
Console.WriteLine("Second morning search:");
var r2 = await search.Search(morning);
Console.WriteLine($"MongoDB calls: {source.Calls}");
Console.WriteLine($"Same result? {JsonSerializer.Serialize(r1, jsonOptions) == JsonSerializer.Serialize(r2, jsonOptions)}");

Console.WriteLine("\n=== Section 4: Test B — Cache empty result ===\n");

await cache.KeyDeleteAsync(CachedJourneySearch.BuildKey(evening));
Console.WriteLine("First evening search:");
var e1 = await search.Search(evening);
Console.WriteLine("Second evening search:");
var e2 = await search.Search(evening);
Console.WriteLine($"Both empty? {e1.Count == 0 && e2.Count == 0}");

Console.WriteLine("\n=== Section 4: Test C — Expire a result ===\n");

var morningKey = CachedJourneySearch.BuildKey(morning);
await cache.KeyExpireAsync(morningKey, TimeSpan.FromSeconds(1));
Console.WriteLine("Set TTL to 1 second, waiting...");
await Task.Delay(2000);
Console.WriteLine("After expiry:");
await search.Search(morning);

Console.WriteLine("\n=== Section 4: Test D — Invalid cached values ===\n");

// Not-JSON
await cache.StringSetAsync(morningKey, "not-json", TimeSpan.FromSeconds(20));
Console.WriteLine("Stored 'not-json':");
await search.Search(morning);

// Wrong schemaVersion
await cache.StringSetAsync(morningKey,
    """{"schemaVersion":1,"cachedAtUtc":"2026-10-09T08:00:00Z","items":[]}""",
    TimeSpan.FromSeconds(20));
Console.WriteLine("Stored wrong schemaVersion:");
await search.Search(morning);

// Missing items
await cache.StringSetAsync(morningKey,
    """{"schemaVersion":2,"cachedAtUtc":"2026-10-09T08:00:00Z"}""",
    TimeSpan.FromSeconds(20));
Console.WriteLine("Stored missing items:");
await search.Search(morning);

// ============================================================
// Section 5: Cancel a cached departure
// ============================================================
Console.WriteLine("\n=== Section 5: Cancel a cached departure ===\n");

// (Reset MongoDB data before running this section)
await cache.KeyDeleteAsync(morningKey);
search.Expiry = TimeSpan.FromMinutes(5); // Temporarily longer

Console.WriteLine("Cache the morning search:");
await search.Search(morning);

Console.WriteLine("\nCancel LAB05-T-OK in MongoDB (run reset.js + cancel manually),");
Console.WriteLine("then re-run this section to see stale data.\n");

search.Expiry = TimeSpan.FromSeconds(20); // Restore

// ============================================================
// Section 7: Concurrent searches
// ============================================================
Console.WriteLine("=== Section 7: Concurrent searches ===\n");

await cache.KeyDeleteAsync(morningKey);
source = new MongoJourneySearch();
source.DelayMilliseconds = 200;
search = new CachedJourneySearch(source, cache);

Console.WriteLine("Batch 1 — 10 concurrent requests (cold cache):");
await Task.WhenAll(
    Enumerable.Range(0, 10).Select(_ => search.Search(morning)));
Console.WriteLine($"MongoDB calls: {source.Calls}\n");

Console.WriteLine("Batch 2 — 10 concurrent requests (warm cache):");
source = new MongoJourneySearch();
source.DelayMilliseconds = 200;
search = new CachedJourneySearch(source, cache);
await Task.WhenAll(
    Enumerable.Range(0, 10).Select(_ => search.Search(morning)));
Console.WriteLine($"MongoDB calls: {source.Calls}");

Console.WriteLine("\nThe first batch can call MongoDB more than once because multiple");
Console.WriteLine("requests check Redis before any of them has written the result back.");
Console.WriteLine("This is the thundering-herd / cache-stampede problem.");
