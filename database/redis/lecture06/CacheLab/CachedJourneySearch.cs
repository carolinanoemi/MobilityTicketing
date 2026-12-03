using System.Diagnostics;
using System.Text.Json;
using StackExchange.Redis;

public sealed class CachedJourneySearch
{
    private readonly MongoJourneySearch source;
    private readonly IDatabase cache;
    private readonly JsonSerializerOptions jsonOptions =
        new(JsonSerializerDefaults.Web);

    public TimeSpan Expiry { get; set; } = TimeSpan.FromSeconds(20);

    public CachedJourneySearch(MongoJourneySearch source, IDatabase cache)
    {
        this.source = source;
        this.cache = cache;
    }

    // --- Key builder (section 2) ---

    private static string Part(string value) => Uri.EscapeDataString(value);

    private static string Instant(DateTimeOffset value) =>
        value.UtcDateTime.ToString("O",
            System.Globalization.CultureInfo.InvariantCulture);

    public static string BuildKey(SearchRequest q)
    {
        if (string.IsNullOrEmpty(q.CityId))
            throw new ArgumentException("CityId is empty");
        if (string.IsNullOrEmpty(q.FromStopId))
            throw new ArgumentException("FromStopId is empty");
        if (string.IsNullOrEmpty(q.ToStopId))
            throw new ArgumentException("ToStopId is empty");
        if (q.End <= q.Start)
            throw new ArgumentException("End must be after Start");

        return string.Join(":",
            "search", "LAB06", "v2",
            Part(q.CityId),
            Part(q.FromStopId),
            Part(q.ToStopId),
            Instant(q.Start),
            Instant(q.End));
    }

    // --- Cache envelope ---

    private record CacheEnvelope(
        int SchemaVersion,
        string CachedAtUtc,
        List<Journey> Items);

    private bool TryDeserialize(string json, out List<Journey> items)
    {
        items = [];
        try
        {
            var envelope = JsonSerializer.Deserialize<CacheEnvelope>(json, jsonOptions);
            if (envelope is null) return false;
            if (envelope.SchemaVersion != 2) return false;
            if (string.IsNullOrEmpty(envelope.CachedAtUtc)) return false;
            if (!DateTimeOffset.TryParse(envelope.CachedAtUtc, out _)) return false;
            if (envelope.Items is null) return false;
            items = envelope.Items;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private string Serialize(List<Journey> items)
    {
        var envelope = new CacheEnvelope(
            SchemaVersion: 2,
            CachedAtUtc: Instant(DateTimeOffset.UtcNow),
            Items: items);
        return JsonSerializer.Serialize(envelope, jsonOptions);
    }

    // --- Cache-aside search (section 3) ---

    public async Task<List<Journey>> Search(SearchRequest request)
    {
        var key = BuildKey(request);
        var sw = Stopwatch.StartNew();

        // 1. Try Redis
        try
        {
            var cached = await cache.StringGetAsync(key);
            if (cached.HasValue)
            {
                if (TryDeserialize(cached!, out var items))
                {
                    sw.Stop();
                    Console.WriteLine($"  hit   | key={key} | {items.Count} trip(s) | {sw.ElapsedMilliseconds}ms");
                    return items;
                }
                Console.WriteLine($"  invalid | key={key}");
            }
            else
            {
                Console.WriteLine($"  miss  | key={key}");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  cache unavailable | {ex.Message}");
        }

        // 2. Fetch from MongoDB
        List<Journey> result;
        try
        {
            result = await source.Fetch(request);
        }
        catch (Exception ex)
        {
            sw.Stop();
            Console.WriteLine($"  search error | {ex.Message} | {sw.ElapsedMilliseconds}ms");
            throw;
        }

        // 3. Store in Redis (best-effort)
        try
        {
            var json = Serialize(result);
            await cache.StringSetAsync(key, json, Expiry);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  cache write failed | {ex.Message}");
        }

        sw.Stop();
        var tripIds = string.Join(", ", result.Select(j => j.TripId));
        Console.WriteLine($"  fetched | {result.Count} trip(s): [{tripIds}] | mongo calls={source.Calls} | {sw.ElapsedMilliseconds}ms");
        return result;
    }
}
