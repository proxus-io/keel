using System.Globalization;
using System.Text;
using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.Query;
using Keel.Runtime.Text;
using Keel.Runtime.Security;

namespace Keel.Runtime.Data;

/// <summary>
/// Parses and validates a JSON object body for create/update (handwritten, reflection-free).
/// <list type="bullet">
/// <item>Property names: member name, or member name with a lower-case first letter ("name" for Name).</item>
/// <item>Unknown property (incl. <c>tenant_id</c>/<c>tenantId</c>), or a member the caller can neither read nor write ⇒ 400 "Unknown or inaccessible field".</item>
/// <item>Key on update (the key comes from the URL) ⇒ 400. Auto-numbered member (<c>keel.forbidden.autoNumber</c>), ReadOnly member
/// or a member the caller may not write ⇒ 403.</item>
/// <item>Types: String (MaxLength), Int32/Int64/Decimal/Double (number; Int64/Decimal also numeric strings; Range; decimal precision/scale),
/// Boolean, Guid/DateTime(ISO-8601, UTC)/Date(yyyy-MM-dd) strings, Enum by declared name or number, Json any value (raw passthrough).</item>
/// <item>Create: key optional (Guid.CreateVersion7() when absent); absent Required members ⇒ 400; absent non-nullable
/// numeric/boolean/enum members default to 0/false/first enum value; absent non-nullable Guid/DateTime/Date/Json ⇒ 400.
/// Absent ReadOnly or non-creatable members stay absent (server code or database defaults).</item>
/// </list>
/// </summary>
public static class EntityBodyReader
{
    public static EntityBody Read(string json, EntityDescriptor entity, EntityPermissions permissions, BodyMode mode) =>
        Read(Encoding.UTF8.GetBytes(json), entity, permissions, mode);

    /// <param name="applyDefaults">Create only: false leaves absent members absent (no key generation, no defaults, no required
    /// check) — the session fills them from <c>EntityLogic.OnCreated</c> and validates the whole object on commit.</param>
    /// <param name="aggregated">Accept arrays of the entity's aggregated collections (<see cref="EntityBody.Collections"/>).</param>
    public static EntityBody Read(ReadOnlySpan<byte> utf8Json, EntityDescriptor entity, EntityPermissions permissions, BodyMode mode,
        bool applyDefaults = true, bool aggregated = false)
    {
        var reader = new Utf8JsonReader(utf8Json, new JsonReaderOptions { MaxDepth = 64 });
        try
        {
            return Read(ref reader, entity, permissions, mode, applyDefaults, aggregated);
        }
        catch (JsonException ex)
        {
            throw new KeelQueryException("Malformed JSON body.", ex);
        }
    }

    public static EntityBody Read(ref Utf8JsonReader reader, EntityDescriptor entity, EntityPermissions permissions, BodyMode mode,
        bool applyDefaults = true, bool aggregated = false)
    {
        if (!ReferenceEquals(permissions.Entity, entity))
            throw new ArgumentException($"Permissions are for '{permissions.Entity.Id}', not '{entity.Id}'.", nameof(permissions));
        if (mode == BodyMode.Create ? !permissions.CanCreate : !permissions.CanWrite)
            throw KeelForbiddenException.For(mode == BodyMode.Create ? I18n.MessageCodes.ForbiddenCreate : I18n.MessageCodes.ForbiddenWrite, entity);

        var n = entity.Members.Count;
        var values = new object?[n];
        var present = new bool[n];
        List<AggregatedBody>? collections = null;
        if (reader.TokenType == JsonTokenType.None && !reader.Read())
            throw new KeelQueryException("Empty body.");
        if (reader.TokenType != JsonTokenType.StartObject)
            throw new KeelQueryException("The body must be a JSON object.");

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var name = GetString(ref reader, null);
            if (aggregated && AggregatedBody.Find(entity, name) is { } collection)
            {
                collections ??= [];
                if (collections.Exists(c => ReferenceEquals(c.Collection, collection)))
                    throw new KeelQueryException($"Duplicate field '{collection.Name}'.");
                if (!reader.Read()) throw new KeelQueryException("Malformed JSON body.");
                collections.Add(AggregatedBody.Read(ref reader, collection, permissions.Owner));
                continue;
            }
            var m = Find(entity, name);
            var writable = m is not null && (mode == BodyMode.Create ? permissions.CanCreateMember(m.Index) : permissions.CanWriteMember(m.Index));
            if (m is null || (!writable && !permissions.CanReadMember(m.Index)))
                throw KeelQueryException.Inaccessible(name.Length > 64 ? name[..64] : name);
            if (present[m.Index])
                throw new KeelQueryException($"Duplicate field '{m.Name}'.");
            // The key of an update comes from the URL; a key in the body is a malformed request, not a permission question.
            if (m.IsKey && mode == BodyMode.Update)
                throw new KeelQueryException($"Field '{m.Name}' cannot be changed: the key is taken from the URL.");
            if (m.AutoNumber is not null && !writable)
                throw KeelForbiddenException.ForMember(I18n.MessageCodes.AutoNumberMember, m);
            if (m.ReadOnly && !m.IsKey)
                throw KeelForbiddenException.ForMember(I18n.MessageCodes.ReadOnlyMember, m);
            if (!writable && permissions.IsStateMember(m.Index))
                throw KeelForbiddenException.ForMember(I18n.MessageCodes.StateMember, m);
            if (!writable)
                throw KeelForbiddenException.ForMember(I18n.MessageCodes.ForbiddenMember, m);
            if (!reader.Read())
                throw new KeelQueryException("Malformed JSON body.");
            values[m.Index] = ReadValue(ref reader, m);
            present[m.Index] = true;
        }
        if (reader.TokenType != JsonTokenType.EndObject)
            throw new KeelQueryException("Malformed JSON body.");

        foreach (var m in entity.Members)
        {
            if (present[m.Index])
            {
                if (values[m.Index] is null)
                {
                    if (m.IsKey && mode == BodyMode.Create) { present[m.Index] = false; }
                    else if (m.IsRequired) throw Required(m);
                    else if (!m.IsNullable) throw Violation(m, new(I18n.MessageCodes.NotNull));
                }
                else if (m.IsRequired && values[m.Index] is string s && string.IsNullOrWhiteSpace(s))
                {
                    throw Required(m);
                }
            }
            if (mode == BodyMode.Create && applyDefaults && !present[m.Index])
                Default(m, values, present, permissions);
        }
        return new EntityBody(entity, mode, values, present) { Collections = collections ?? [] };
    }

    private static void Default(MemberDescriptor m, object?[] values, bool[] present, EntityPermissions permissions)
    {
        if (m.IsKey)
        {
            values[m.Index] = Guid.CreateVersion7();
            present[m.Index] = true;
            return;
        }
        if (m.ReadOnly || !permissions.CanCreateMember(m.Index)) return;
        if (m.IsRequired) throw Required(m);
        if (m.IsNullable) return;
        object? value = m.DataType switch
        {
            DataType.Int32 => 0,
            DataType.Int64 => 0L,
            DataType.Decimal => 0m,
            DataType.Double => 0d,
            DataType.Boolean => false,
            DataType.Enum => m.EnumValues.Count > 0 ? (int)m.EnumValues[0].Value : 0,
            _ => throw Required(m),
        };
        values[m.Index] = value;
        present[m.Index] = true;
    }

    private static KeelQueryException Required(MemberDescriptor m) =>
        new(MemberRules.RequiredMessage(m)) { Field = m.Name, Code = I18n.MessageCodes.Required, Args = [MessageArg.Member(m)] };

    internal static MemberDescriptor? Find(EntityDescriptor entity, string name)
    {
        if (name.Length == 0) return null;
        if (entity.FindMember(name) is { } exact) return exact;
        if (!char.IsLower(name[0])) return null;
        var pascal = string.Create(name.Length, name, static (span, n) =>
        {
            n.AsSpan().CopyTo(span);
            span[0] = char.ToUpperInvariant(span[0]);
        });
        return entity.FindMember(pascal);
    }

    internal static object? ReadValue(ref Utf8JsonReader reader, MemberDescriptor m)
    {
        if (m.DataType == DataType.Json)
        {
            if (reader.TokenType == JsonTokenType.Null) return null;
            using var doc = JsonDocument.ParseValue(ref reader);
            CheckStorable(doc.RootElement, m);
            return doc.RootElement.GetRawText();
        }
        if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
        {
            reader.Skip();
            throw Invalid(m);
        }
        if (reader.TokenType == JsonTokenType.Null) return null;

        var inv = CultureInfo.InvariantCulture;
        var token = reader.TokenType;
        switch (m.DataType)
        {
            case DataType.String:
                var s = token == JsonTokenType.String ? GetString(ref reader, m) : throw Invalid(m);
                if (!KeelText.IsStorable(s))
                    throw NotStorable(m);
                if (m.MaxLength is { } max && s.Length > max)
                    throw Violation(m, new(I18n.MessageCodes.MaxLength, Max: max.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                // A cleared zone / calendar field means "inherit" (no zone of its own): stored as null, not as "".
                if ((m.TimeZone || m.WorkCalendar) && m.IsNullable && string.IsNullOrWhiteSpace(s)) return null;
                return s;
            case DataType.Int32:
                return token == JsonTokenType.Number && reader.TryGetInt32(out var i) ? CheckRange(m, i, i) : throw Invalid(m);
            case DataType.Int64:
                if (token == JsonTokenType.Number && reader.TryGetInt64(out var l)) return CheckRange(m, l, l);
                if (token == JsonTokenType.String && long.TryParse(GetString(ref reader, m), NumberStyles.AllowLeadingSign, inv, out l)) return CheckRange(m, l, l);
                throw Invalid(m);
            case DataType.Decimal:
                if (!((token == JsonTokenType.Number && reader.TryGetDecimal(out var d))
                      || (token == JsonTokenType.String && decimal.TryParse(GetString(ref reader, m), NumberStyles.Float, inv, out d))))
                    throw Invalid(m);
                CheckPrecision(m, d);
                return CheckRange(m, d, (double)d);
            case DataType.Double:
                return token == JsonTokenType.Number && reader.TryGetDouble(out var x) && double.IsFinite(x) ? CheckRange(m, x, x) : throw Invalid(m);
            case DataType.Boolean:
                return token switch { JsonTokenType.True => true, JsonTokenType.False => false, _ => throw Invalid(m) };
            case DataType.Guid:
                return token == JsonTokenType.String && Guid.TryParse(GetString(ref reader, m), out var g) ? g : throw Invalid(m);
            case DataType.DateTime:
                return token == JsonTokenType.String && OperandConverter.TryParseDateTime(GetString(ref reader, m), out var dt) ? dt : throw Invalid(m);
            case DataType.Date:
                return token == JsonTokenType.String && DateOnly.TryParseExact(GetString(ref reader, m), "yyyy-MM-dd", inv, DateTimeStyles.None, out var date)
                    ? date : throw Invalid(m);
            case DataType.Enum:
                if (token == JsonTokenType.Number && reader.TryGetInt64(out var e))
                {
                    foreach (var v in m.EnumValues)
                        if (v.Value == e) return (int)e;
                }
                else if (token == JsonTokenType.String)
                {
                    var text = GetString(ref reader, m);
                    foreach (var v in m.EnumValues)
                        if (string.Equals(v.Name, text, StringComparison.Ordinal)) return (int)v.Value;
                }
                throw Invalid(m);
            default:
                throw Invalid(m);
        }
    }

    private static object CheckRange<T>(MemberDescriptor m, T value, double numeric) where T : notnull
    {
        if ((m.RangeMin is { } min && numeric < min) || (m.RangeMax is { } max && numeric > max))
            throw new KeelQueryException(MemberRules.RangeMessage(m))
            {
                Field = m.Name, Code = I18n.MessageCodes.Range,
                Args = [MessageArg.Member(m), new("min", m.RangeMin?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-∞"),
                    new("max", m.RangeMax?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "∞")],
            };
        return value;
    }

    private static void CheckPrecision(MemberDescriptor m, decimal value)
    {
        var scale = m.Scale ?? 4;
        var precision = m.Precision ?? 18;
        if (decimal.Round(value, scale) != value)
            throw Violation(m, new(I18n.MessageCodes.Scale, Scale: scale.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var limit = 1m;
        for (var i = 0; i < precision - scale; i++) limit *= 10m;
        if (Math.Abs(value) >= limit)
            throw Violation(m, new(I18n.MessageCodes.OutOfRange));
    }

    /// <summary><see cref="Utf8JsonReader.GetString"/> of a property name (<paramref name="m"/> null) or value; an escaped unpaired
    /// surrogate (<c>"\ud800"</c>) makes GetString throw InvalidOperationException, which is a client error here (400).</summary>
    internal static string GetString(ref Utf8JsonReader reader, MemberDescriptor? m)
    {
        try
        {
            return reader.GetString()!;
        }
        catch (InvalidOperationException ex)
        {
            throw m is null ? new KeelQueryException(KeelText.NotStorableMessage, ex) : NotStorable(m);
        }
    }

    /// <summary>Rejects JSON values whose strings or property names PostgreSQL <c>jsonb</c> cannot store (U+0000, unpaired surrogates).</summary>
    private static void CheckStorable(JsonElement element, MemberDescriptor m)
    {
        try
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.String:
                    if (!KeelText.IsStorable(element.GetString())) throw NotStorable(m);
                    break;
                case JsonValueKind.Array:
                    foreach (var item in element.EnumerateArray()) CheckStorable(item, m);
                    break;
                case JsonValueKind.Object:
                    foreach (var property in element.EnumerateObject())
                    {
                        if (!KeelText.IsStorable(property.Name)) throw NotStorable(m);
                        CheckStorable(property.Value, m);
                    }
                    break;
            }
        }
        catch (InvalidOperationException)
        {
            throw NotStorable(m);
        }
    }

    private static KeelQueryException NotStorable(MemberDescriptor m) => Violation(m, new(I18n.MessageCodes.NotStorable));

    /// <summary>A coded, field-level 400 (translated by the host through <c>msg:{code}</c> with the member's caption).</summary>
    private static KeelQueryException Violation(MemberDescriptor m, MemberViolation v) => new(MemberRules.Format(v, m, null))
    {
        Field = m.Name, Code = v.Code,
        Args = [MessageArg.Member(m), new("max", v.Max ?? ""), new("min", v.Min ?? ""), new("scale", v.Scale ?? "")],
    };

    private static KeelQueryException Invalid(MemberDescriptor m) =>
        new($"Invalid value for field '{m.Name}': expected {Expected(m)}.") { Field = m.Name };

    private static string Expected(MemberDescriptor m) => m.DataType switch
    {
        DataType.String => "a string",
        DataType.Int32 or DataType.Int64 => "an integer",
        DataType.Decimal or DataType.Double => "a number",
        DataType.Boolean => "a boolean",
        DataType.Guid => "a GUID",
        DataType.DateTime => "an ISO-8601 date-time",
        DataType.Date => "a date (yyyy-MM-dd)",
        DataType.Enum => "a declared enum value",
        _ => "a value",
    };
}
