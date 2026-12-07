using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Keel.Runtime.Alarms;

/// <summary>
/// The engine's memory of one rule in one tenant (<c>keel.alarm_rule_state.state</c>): the watermark (event time up to which buckets were
/// evaluated), the fleet horizon (newest reading of any scope object) and per scope object the condition, the on-delay start, the last
/// bucket value / start and the last reading. Serialized with <see cref="Utf8JsonWriter"/> / <see cref="Utf8JsonReader"/> (no reflection):
/// <c>{"v":1,"w":ms,"f":ms,"s":{"&lt;scope&gt;":[active,pending,value,bucket,seen]}}</c>. A malformed document parses as a fresh state.
/// </summary>
public sealed class AlarmRuleState
{
    public sealed class ScopeTrack
    {
        public bool Active { get; set; }
        public long? PendingSinceMs { get; set; }
        public double? LastValue { get; set; }
        public long? LastBucketMs { get; set; }
        public long? LastSeenMs { get; set; }
    }

    public long? WatermarkMs { get; set; }
    public long? FleetHorizonMs { get; set; }
    public Dictionary<Guid, ScopeTrack> Scopes { get; } = [];

    public string ToJson()
    {
        var buffer = new ArrayBufferWriter<byte>(64 + Scopes.Count * 96);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteNumber("v", 1);
            if (WatermarkMs is { } wm) w.WriteNumber("w", wm);
            if (FleetHorizonMs is { } f) w.WriteNumber("f", f);
            w.WriteStartObject("s");
            foreach (var (scope, t) in Scopes.OrderBy(kv => kv.Key))
            {
                w.WriteStartArray(scope.ToString("D"));
                w.WriteNumberValue(t.Active ? 1 : 0);
                Number(w, t.PendingSinceMs);
                if (t.LastValue is { } v && double.IsFinite(v)) w.WriteNumberValue(v); else w.WriteNullValue();
                Number(w, t.LastBucketMs);
                Number(w, t.LastSeenMs);
                w.WriteEndArray();
            }
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void Number(Utf8JsonWriter w, long? value)
    {
        if (value is { } v) w.WriteNumberValue(v); else w.WriteNullValue();
    }

    public static AlarmRuleState Parse(string? json)
    {
        var state = new AlarmRuleState();
        if (string.IsNullOrEmpty(json)) return state;
        try
        {
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json));
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return new AlarmRuleState();
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var name = reader.GetString();
                reader.Read();
                switch (name)
                {
                    case "w": state.WatermarkMs = reader.GetInt64(); break;
                    case "f": state.FleetHorizonMs = reader.GetInt64(); break;
                    case "s":
                        if (reader.TokenType != JsonTokenType.StartObject) return new AlarmRuleState();
                        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                        {
                            if (!Guid.TryParse(reader.GetString(), CultureInfo.InvariantCulture, out var scope)) return new AlarmRuleState();
                            reader.Read();
                            if (reader.TokenType != JsonTokenType.StartArray) return new AlarmRuleState();
                            var t = new ScopeTrack();
                            reader.Read(); t.Active = reader.GetInt32() == 1;
                            reader.Read(); t.PendingSinceMs = Long(ref reader);
                            reader.Read(); t.LastValue = reader.TokenType == JsonTokenType.Null ? null : reader.GetDouble();
                            reader.Read(); t.LastBucketMs = Long(ref reader);
                            reader.Read(); t.LastSeenMs = Long(ref reader);
                            if (!reader.Read() || reader.TokenType != JsonTokenType.EndArray) return new AlarmRuleState();
                            state.Scopes[scope] = t;
                        }
                        break;
                    default: reader.Skip(); break;
                }
            }
            return state;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return new AlarmRuleState();
        }
    }

    private static long? Long(ref Utf8JsonReader reader) => reader.TokenType == JsonTokenType.Null ? null : reader.GetInt64();
}
