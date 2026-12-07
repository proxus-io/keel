using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.Query;

namespace Keel.Runtime.Data;

/// <summary>
/// Reads the parameters object of a popup action (<see cref="EntityKind.Parameters"/>) from JSON: property names as in entity bodies
/// (member name or camelCase), values with the entity body rules. Members not supplied keep the parameters class's initializer values.
/// An unknown property is a 400 (no mass assignment); value and annotation failures are collected into one
/// <see cref="KeelValidationException"/> keyed by member name.
/// </summary>
public static class ParametersReader
{
    public static object Read(ReadOnlySpan<byte> utf8Json, EntityDescriptor parameters)
    {
        if (parameters.Kind != EntityKind.Parameters || parameters.Type is null)
            throw new ArgumentException($"'{parameters.Id}' is not a parameters object.", nameof(parameters));
        var reader = new Utf8JsonReader(utf8Json, new JsonReaderOptions { MaxDepth = 64 });
        var values = ObjectJson.Snapshot(parameters, parameters.Type.New());
        var present = new bool[values.Length];
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                throw new KeelQueryException("'parameters' must be a JSON object.");
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                var name = EntityBodyReader.GetString(ref reader, null);
                var m = EntityBodyReader.Find(parameters, name)
                    ?? throw new KeelQueryException($"Unknown parameter '{(name.Length > 64 ? name[..64] : name)}'.");
                if (present[m.Index]) throw new KeelQueryException($"Duplicate parameter '{m.Name}'.");
                present[m.Index] = true;
                if (!reader.Read()) throw new KeelQueryException("Malformed JSON body.");
                try
                {
                    values[m.Index] = TypedValue.FromObject(m.DataType, EntityBodyReader.ReadValue(ref reader, m));
                }
                catch (KeelQueryException ex) when (ex.Field is not null)
                {
                    errors[m.Name] = [ex.Message];
                    if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray) reader.Skip();
                }
            }
        }
        catch (JsonException ex)
        {
            throw new KeelQueryException("Malformed JSON body.", ex);
        }
        foreach (var m in parameters.Members)
        {
            if (errors.ContainsKey(m.Name)) continue;
            if (MemberRules.Check(m, values[m.Index].ToObject(), isNew: true) is { } message) errors[m.Name] = [message];
        }
        if (errors.Count > 0) throw new KeelValidationException(errors);
        return ObjectJson.Materialize(parameters, values);
    }
}
