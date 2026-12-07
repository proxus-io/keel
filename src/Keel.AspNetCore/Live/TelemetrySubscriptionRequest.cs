using System.Text.Json;
using Keel.Runtime;

namespace Keel.AspNetCore.Live;

/// <summary>One item of <c>PUT /api/live/subscriptions</c> (wire: <c>LiveSubscription</c> in keel-react <c>dashboards/model/wire.ts</c>).</summary>
public sealed record TelemetrySubscriptionItem
{
    public required string Key { get; init; }
    public required string Entity { get; init; }
    /// <summary>The raw JSON of the criteria filter (telemetry only), or null.</summary>
    public string? Filter { get; init; }
    public IReadOnlyList<string> Fields { get; init; } = [];
    public IReadOnlyList<Guid>? Ids { get; init; }
    public string? SplitBy { get; init; }
    public bool Window { get; init; }
    public double MaxHz { get; init; } = TelemetrySubscriptionRequest.DefaultMaxHz;

    /// <summary>Canonical text of everything that shapes the subscription (an identical re-sent item keeps its running instance).</summary>
    public string Signature => string.Join('\u001f', Entity, Window ? "w" : "l",
        MaxHz.ToString("R", System.Globalization.CultureInfo.InvariantCulture), string.Join(',', Fields),
        Ids is null ? "-" : string.Join(',', Ids), SplitBy ?? "-", Filter ?? "-");
}

/// <summary>
/// Body of <c>PUT /api/live/subscriptions</c>: <c>{"connection":"…","items":[{"key","entity","filter"?,"fields"?,"ids"?,"splitBy"?,
/// "mode":"last|window","maxHz"?}]}</c>, validated at the boundary (unknown properties, wrong types and oversized values are 400; the
/// semantic checks of each item — entity, fields, rights, filter — reject only that item, see <see cref="TelemetrySubscriptions"/>).
/// </summary>
public sealed record TelemetrySubscriptionRequest(string Connection, IReadOnlyList<TelemetrySubscriptionItem> Items)
{
    public const double DefaultMaxHz = 2, MaxHzLimit = 10;
    public const int MaxItems = 1000, MaxKeyLength = 128, MaxFields = 50, MaxIds = 200;

    public static TelemetrySubscriptionRequest Parse(ReadOnlySpan<byte> utf8Json)
    {
        var reader = new Utf8JsonReader(utf8Json, new JsonReaderOptions { MaxDepth = 64 });
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) throw Bad("The body must be a JSON object.");
            string? connection = null;
            List<TelemetrySubscriptionItem>? items = null;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var name = reader.GetString();
                reader.Read();
                switch (name)
                {
                    case "connection":
                        connection = reader.TokenType == JsonTokenType.String ? reader.GetString() : throw Bad("'connection' must be a string.");
                        break;
                    case "items":
                        if (reader.TokenType != JsonTokenType.StartArray) throw Bad("'items' must be an array.");
                        items = [];
                        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                        {
                            if (items.Count == MaxItems) throw Bad($"At most {MaxItems} items.");
                            items.Add(ReadItem(ref reader));
                        }
                        break;
                    default:
                        throw Bad($"Unknown property '{Short(name)}'.");
                }
            }
            if (connection is not { Length: > 0 and <= 64 } || items is null) throw Bad("'connection' and 'items' are required.");
            if (reader.Read()) throw Bad("The body must be a single JSON object.");
            return new TelemetrySubscriptionRequest(connection, items);
        }
        catch (JsonException ex)
        {
            throw new KeelQueryException("Malformed JSON body.", ex);
        }
    }

    private static TelemetrySubscriptionItem ReadItem(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.StartObject) throw Bad("Every item must be an object.");
        string? key = null, entity = null, filter = null, splitBy = null;
        List<string> fields = [];
        List<Guid>? ids = null;
        var window = false;
        var maxHz = DefaultMaxHz;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var name = reader.GetString();
            reader.Read();
            switch (name)
            {
                case "key": key = String(ref reader, name, MaxKeyLength); break;
                case "entity": entity = String(ref reader, name, 200); break;
                case "splitBy": splitBy = reader.TokenType == JsonTokenType.Null ? null : String(ref reader, name, 200); break;
                case "filter":
                    if (reader.TokenType == JsonTokenType.Null) break;
                    using (var doc = JsonDocument.ParseValue(ref reader)) filter = doc.RootElement.GetRawText();
                    break;
                case "fields":
                    if (reader.TokenType == JsonTokenType.Null) break;
                    if (reader.TokenType != JsonTokenType.StartArray) throw Bad("'fields' must be an array of names.");
                    while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                    {
                        if (fields.Count == MaxFields) throw Bad($"At most {MaxFields} fields per subscription.");
                        fields.Add(String(ref reader, "fields", 200));
                    }
                    break;
                case "ids":
                    if (reader.TokenType == JsonTokenType.Null) break;
                    if (reader.TokenType != JsonTokenType.StartArray) throw Bad("'ids' must be an array of GUIDs.");
                    ids = [];
                    while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                    {
                        if (ids.Count == MaxIds) throw Bad($"At most {MaxIds} ids per subscription.");
                        if (reader.TokenType != JsonTokenType.String || !reader.TryGetGuid(out var id)) throw Bad("'ids' must be an array of GUIDs.");
                        ids.Add(id);
                    }
                    break;
                case "mode":
                    window = String(ref reader, name, 16) switch
                    {
                        "last" => false,
                        "window" => true,
                        _ => throw Bad("'mode' must be 'last' or 'window'."),
                    };
                    break;
                case "maxHz":
                    if (reader.TokenType != JsonTokenType.Number || !reader.TryGetDouble(out maxHz) || !(maxHz > 0) || !double.IsFinite(maxHz))
                        throw Bad("'maxHz' must be a positive number.");
                    maxHz = Math.Min(maxHz, MaxHzLimit);
                    break;
                default:
                    throw Bad($"Unknown property '{Short(name)}'.");
            }
        }
        if (key is not { Length: > 0 } || entity is not { Length: > 0 }) throw Bad("Every item needs 'key' and 'entity'.");
        return new TelemetrySubscriptionItem
        {
            Key = key, Entity = entity, Filter = filter, Fields = fields, Ids = ids, SplitBy = splitBy, Window = window, MaxHz = maxHz,
        };
    }

    private static string String(ref Utf8JsonReader reader, string? name, int max) =>
        reader.TokenType == JsonTokenType.String && reader.GetString() is { Length: > 0 } s && s.Length <= max
            ? s
            : throw Bad($"'{Short(name)}' must be a non-empty string of at most {max} characters.");

    private static string Short(string? name) => name is { Length: > 64 } ? name[..64] : name ?? "";

    private static KeelQueryException Bad(string message) => new(message);
}
