using System.Globalization;
using System.Text.Json;

namespace Tuesday.Web.Mcp;

public sealed partial class MainAgent
{
    // The same field definitions drive discovery and server-side checks.
    private sealed record Field(string Key, string Kind, bool Required, int Max, string Hint, string[]? Choices = null)
    {
        internal Dictionary<string, object> Schema()
        {
            var data = new Dictionary<string, object> { ["type"] = Kind is "uuid" or "date" or "time" ? "string" : Kind };
            if (Hint != "") data["description"] = Hint;
            if (Kind is "uuid" or "date") data["format"] = Kind;
            if (Kind == "string") data["maxLength"] = Max;
            if (Kind == "integer") { data["minimum"] = Key == "take" ? 1 : 0; data["maximum"] = Max; }
            if (Choices != null) data["enum"] = Choices;
            return data;
        }
        internal bool Valid(JsonElement v)
        {
            if (Kind == "integer") return v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n)
                && n >= (Key == "take" ? 1 : 0) && n <= Max;
            if (Kind == "number") return v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out _);
            if (Kind == "boolean") return v.ValueKind is JsonValueKind.True or JsonValueKind.False;
            if (v.ValueKind != JsonValueKind.String) return false;
            var text = v.GetString()!;
            if (Required && string.IsNullOrWhiteSpace(text)) return false;
            return Kind switch
            {
                "uuid" => Guid.TryParseExact(text, "D", out var id) && id != Guid.Empty,
                "date" => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
                "time" => TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
                _ => text.Length <= Max && (Choices == null || Choices.Contains(text))
            };
        }
    }
    private static Field S(string key, int max, bool required = false, string hint = "") => new(key, "string", required, max, hint);
    private static Field Id(string key = "id", bool required = true) => new(key, "uuid", required, 0, "UUID from a previous result");
    private static Field Choice(string key, string[] values, bool required = false) => new(key, "string", required, 100, "", values);
    private static Field N(string key, int max = int.MaxValue, bool required = false) => new(key, "integer", required, max, "");
    private static Field Flag(string key) => new(key, "boolean", false, 0, "");
    private static Field Money(string key) => new(key, "number", false, 0, "Amount in ZAR");
    private static Field Date(string key) => new(key, "date", false, 0, "YYYY-MM-DD");
    private static readonly Field Time = new("time", "time", false, 0, "HH:mm in South African time (UTC+2)");
    private static readonly Field Take = N("take", 50), Offset = N("offset", 1000000);
    private static readonly Field Revision = new("revision", "integer", true, int.MaxValue, "0 for new, otherwise the current revision");
    private static readonly Field Agent = S("agent", 60, true, "Agent name from tuesday_list_agents");
    private static readonly Field Search = S("query", 120, false, "Filter by name or title");

    private sealed class Args
    {
        private readonly JsonElement data;
        public Args(JsonElement input, Field[] fields)
        {
            data = input;
            Check(input.ValueKind == JsonValueKind.Object, "Arguments must be an object.");
            foreach (var property in input.EnumerateObject())
                Check(fields.Any(x => x.Key == property.Name), "Unknown field. Check tools/list.");
            foreach (var f in fields)
            {
                if (!input.TryGetProperty(f.Key, out var v)) Check(!f.Required, $"Missing {f.Key}.");
                else Check(f.Valid(v), $"Invalid {f.Key}. Check the tool schema. {f.Hint}");
            }
        }
        public bool Has(string k) => data.TryGetProperty(k, out _);
        public string Text(string k, string fallback = "") => Str(data, k)?.Trim() ?? fallback;
        public string Term => Text("query").ToLowerInvariant();
        public Guid? Optional(string k) => Has(k) ? data.GetProperty(k).GetGuid() : null;
        public Guid Key(string k = "id") => Optional(k) ?? throw new ToolException($"Missing {k}.");
        public int Int(string k, int fallback = 0) => Has(k) ? data.GetProperty(k).GetInt32() : fallback;
        public bool Bool(string k, bool fallback = false) => Has(k) ? data.GetProperty(k).GetBoolean() : fallback;
        public decimal? Amount(string k) => Has(k) ? data.GetProperty(k).GetDecimal() : null;
        public DateOnly? Day(string k) => Has(k) ? DateOnly.ParseExact(Text(k), "yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
        public int Skip => Int("offset");
        public int Limit => Int("take", 15);
        public object Page<T>(IEnumerable<T> records)
        {
            var items = records.Take(Limit + 1).ToList();
            return new { items = items.Take(Limit), nextOffset = items.Count > Limit ? Skip + Limit : (int?)null };
        }
    }
}
