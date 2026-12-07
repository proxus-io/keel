using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Keel.Runtime.Ai;

namespace DemoCenter.Host;

/// <summary>
/// Offline stand-in for the Claude API (<c>Keel:Ai:Provider = "fake"</c>, Development only, see Program.cs): maps the Demo Center's sample
/// sentences (English and Turkish) to fixed structured answers, so the natural-language filter demo and its e2e run without a key or
/// network. The answers go through exactly the same server-side validation as a real model's — which is why the employee salary sample
/// is a 422 for the viewer, who cannot read Salary. Any other sentence gets an empty answer (422 <c>ai.noFilter</c>).
/// </summary>
public sealed class DemoAiClient : IKeelAiClient
{
    /// <summary>Sample sentences by entity name; the UI's suggestion chips use the same texts.</summary>
    public static readonly IReadOnlyList<(string Entity, string[] Texts, Func<DateOnly, bool, string> Answer)> Samples =
    [
        ("Order", ["paid orders over 1000 from the last 30 days", "son 30 günde ödenmiş, toplamı 1000'den büyük siparişler"],
            (_, tr) => Answer("all",
                [Cond("Status", "in", values: ["Paid"]), Cond("Total", "gt", 1000), Cond("OrderedOn", "inPeriod", "lastNDays", valueTo: 30)],
                tr ? "Son 30 günde verilmiş, toplamı 1.000'den büyük ödenmiş siparişler." : "Paid orders with a total above 1,000 ordered in the last 30 days.")),
        // Relative periods stay tokens (feature i18n.time-zones): resolved per request in the viewer's zone, never frozen into dates.
        ("Order", ["orders from this week", "bu haftaki siparişler"],
            (_, tr) => Answer("all", [Cond("OrderedOn", "inPeriod", "thisWeek")],
                tr ? "Bu hafta verilen siparişler." : "Orders placed this week.")),
        ("Order", ["orders from last month", "geçen ay verilen siparişler"],
            (_, tr) => Answer("all", [Cond("OrderedOn", "inPeriod", "lastMonth")],
                tr ? "Geçen ay verilen siparişler." : "Orders placed last month.")),
        ("Order", ["cancelled or shipped orders in the north region", "kuzey bölgesindeki iptal edilmiş veya kargolanmış siparişler"],
            (_, tr) => Answer("all", [Cond("Status", "in", values: ["Cancelled", "Shipped"]), Cond("Region", "in", values: ["North"])],
                tr ? "Kuzey bölgesindeki iptal edilmiş veya kargolanmış siparişler." : "Cancelled or shipped orders of the North region.")),
        ("Employee", ["employees earning more than 50000", "maaşı 50000'den fazla olan çalışanlar"],
            (_, tr) => Answer("all", [Cond("Salary", "gt", 50000)], tr ? "Maaşı 50.000'den yüksek çalışanlar." : "Employees with a salary above 50,000.")),
        ("Employee", ["developers hired since 2022", "2022'den beri işe alınan yazılımcılar"],
            (_, tr) => Answer("all", [Cond("JobTitle", "eq", "Developer"), Cond("HiredOn", "ge", "2022-01-01")],
                tr ? "1 Ocak 2022'den itibaren işe alınan yazılımcılar." : "Developers hired on or after 1 January 2022.",
                [tr ? "Unvan tam eşleşmeyle arandı." : "Matched the job title exactly."])),
        // Relations (feature model.relation-filters): the answer names relation ends of Demo.Machine; the server re-validates them for the
        // caller, so for the "lines" persona (FeedsId and manuals unreadable) only the "installed in" sample is accepted.
        ("Machine", ["machines installed in Line 1", "makineler: Line 1'de kurulu olanlar"],
            (_, tr) => Answer("all", [], tr ? "Line 1'de kurulu makineler." : "Machines installed in Line 1.",
                relations: [Rel("installedIn", "any", Cond("Name", "eq", "Line 1"))])),
        ("Machine", ["machines that feed a welder", "bir kaynak makinesini besleyen makineler"],
            (_, tr) => Answer("all", [], tr ? "Adı \"Welder\" içeren bir makineyi besleyen makineler." : "Machines feeding a machine whose name contains \"Welder\".",
                relations: [Rel("feeds", "any", Cond("Name", "contains", "Welder"))])),
        ("Machine", ["machines without a manual", "kılavuzu olmayan makineler"],
            (_, tr) => Answer("all", [], tr ? "Hiç kılavuzu olmayan makineler." : "Machines that are not documented by any manual.",
                relations: [Rel("documentedBy", "none")])),
        // Object sets (feature model.object-sets): the answer names the code set Demo.CriticalWelders, offered in the user turn only when the
        // caller may see and evaluate it.
        ("Machine", ["machines in the 'Critical welders' set", "'Kritik kaynak makineleri' kümesindeki makineler"],
            (_, tr) => Answer("all", [], tr ? "\"Kritik kaynak makineleri\" kümesindeki makineler." : "Machines in the \"Critical welders\" set.",
                sets: ["Demo.CriticalWelders"])),
    ];

    public Task<AiResponse> CompleteAsync(AiRequest request, CancellationToken cancellationToken)
    {
        var context = request.System.Count > 1 ? request.System[^1].Text : "";
        var today = Today(request.User) ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var text = Normalize(Between(request.User, "<request>\n", "\n</request>"));
        var turkish = request.User.Contains("Reply language: tr.", StringComparison.Ordinal);
        foreach (var (entity, texts, answer) in Samples)
            if (context.Contains($"\"entity\":\"{entity}\"", StringComparison.Ordinal) && texts.Any(t => Normalize(t) == text))
                return Task.FromResult(new AiResponse(AiStopReason.EndTurn, answer(today, turkish), default, "demo-fake"));
        return Task.FromResult(new AiResponse(AiStopReason.EndTurn,
            Answer("all", [], "", ["The offline demo assistant only knows the sample sentences."]), default, "demo-fake"));
    }

    private static DateOnly? Today(string user) =>
        user.StartsWith("Today is ", StringComparison.Ordinal) && user.Length >= 19
        && DateOnly.TryParseExact(user[9..19], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    private static string Between(string s, string start, string end)
    {
        var i = s.IndexOf(start, StringComparison.Ordinal);
        var j = s.LastIndexOf(end, StringComparison.Ordinal);
        return i >= 0 && j > i ? s[(i + start.Length)..j] : "";
    }

    /// <summary>Lower-case (invariant), trailing punctuation and repeated whitespace removed.</summary>
    internal static string Normalize(string s)
    {
        var builder = new StringBuilder();
        foreach (var c in s.Trim().TrimEnd('.', '!', '?').ToLowerInvariant())
            if (!char.IsWhiteSpace(c) || (builder.Length > 0 && builder[^1] != ' ')) builder.Append(char.IsWhiteSpace(c) ? ' ' : c);
        return builder.ToString().Trim();
    }

    private sealed record Condition(string Field, string Op, object? Value, string[]? Values, int? ValueTo = null);

    private static Condition Cond(string field, string op, object? value = null, string[]? values = null, int? valueTo = null) =>
        new(field, op, value, values, valueTo);

    private sealed record Relation(string Name, string Op, Condition[] Conditions);

    private static Relation Rel(string name, string op, params Condition[] conditions) => new(name, op, conditions);

    private static string Answer(string match, Condition[] conditions, string explanation, string[]? warnings = null, Relation[]? relations = null,
        string[]? sets = null)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("match", match);
            Conditions(w, conditions);
            w.WriteStartArray("relations");
            foreach (var r in relations ?? [])
            {
                w.WriteStartObject();
                w.WriteString("relation", r.Name);
                w.WriteString("op", r.Op);
                w.WriteNumber("depth", 1);
                w.WriteString("match", "all");
                Conditions(w, r.Conditions);
                w.WriteStartArray("relations");
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteStartArray("sets");
            foreach (var s in sets ?? []) w.WriteStringValue(s);
            w.WriteEndArray();
            w.WriteStartArray("groups");
            w.WriteEndArray();
            w.WriteString("explanation", explanation);
            w.WriteStartArray("warnings");
            foreach (var warning in warnings ?? []) w.WriteStringValue(warning);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void Conditions(Utf8JsonWriter w, Condition[] conditions)
    {
        w.WriteStartArray("conditions");
        foreach (var c in conditions)
        {
            w.WriteStartObject();
            w.WriteString("field", c.Field);
            w.WriteString("op", c.Op);
            w.WritePropertyName("value");
            switch (c.Value)
            {
                case null: w.WriteNullValue(); break;
                case int i: w.WriteNumberValue(i); break;
                case string s: w.WriteStringValue(s); break;
                default: throw new InvalidOperationException("Unsupported demo value.");
            }
            if (c.ValueTo is { } to) w.WriteNumber("valueTo", to); else w.WriteNull("valueTo");
            w.WriteStartArray("values");
            foreach (var v in c.Values ?? []) w.WriteStringValue(v);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }
}
