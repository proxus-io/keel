using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.Security;

namespace Keel.Runtime.Data;

/// <summary>One element of an aggregated collection in a parent body: new (no <c>Id</c>), changed (<c>Id</c> + members) or deleted
/// (<c>Id</c> + <c>"$delete": true</c>). <see cref="Index"/> is the position in the submitted array (error paths <c>Lines[2].X</c>).</summary>
public sealed record AggregatedItem(int Index, Guid? Id, bool Delete, EntityBody? Body)
{
    public string Path(CollectionDescriptor collection) => collection.Name + "[" + Index.ToString(System.Globalization.CultureInfo.InvariantCulture) + "]";
}

/// <summary>The submitted elements of one aggregated collection (<c>"Lines": [..]</c>) of a parent create / update body.</summary>
public sealed record AggregatedBody(CollectionDescriptor Collection, EntityDescriptor Element, IReadOnlyList<AggregatedItem> Items)
{
    /// <summary>At most this many elements per collection and request.</summary>
    public const int MaxItems = 1000;

    /// <summary>The aggregated collection named <paramref name="name"/> (exact, or with a lower-case first letter), else null.</summary>
    public static CollectionDescriptor? Find(EntityDescriptor entity, string name)
    {
        foreach (var c in entity.Collections)
        {
            if (!c.IsAggregated || name.Length != c.Name.Length) continue;
            if (name == c.Name || (char.ToLowerInvariant(c.Name[0]) == name[0] && string.CompareOrdinal(name, 1, c.Name, 1, name.Length - 1) == 0))
                return c;
        }
        return null;
    }

    /// <summary>
    /// Reads the array at the reader's position (strict): every element is an object; <c>Id</c> (GUID) selects an existing element,
    /// <c>"$delete": true</c> (with <c>Id</c> only) deletes it; the other properties are a create (no Id) or update body of the element
    /// entity under the caller's element permissions (<see cref="EntityBodyReader"/>). The inverse reference is set by the server
    /// and must not be sent. Body errors are reported with the element's path (<c>Lines[2].Quantity</c>).
    /// </summary>
    public static AggregatedBody Read(ref Utf8JsonReader reader, CollectionDescriptor collection, EffectivePermissions permissions)
    {
        var elementPermissions = permissions.For(collection.ElementEntityId);
        var element = elementPermissions.Entity;
        var inverse = element.FindMember(collection.InverseMember!)!;
        if (reader.TokenType != JsonTokenType.StartArray)
            throw new KeelQueryException($"'{collection.Name}' must be an array of objects.") { Field = collection.Name };
        var items = new List<AggregatedItem>();
        var ids = new HashSet<Guid>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            var index = items.Count;
            var path = collection.Name + "[" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + "]";
            if (index == MaxItems) throw new KeelQueryException($"'{collection.Name}' has more than {MaxItems} elements.") { Field = collection.Name };
            if (reader.TokenType != JsonTokenType.StartObject)
                throw new KeelQueryException($"'{collection.Name}' must be an array of objects.") { Field = path };
            using var doc = JsonDocument.ParseValue(ref reader);
            Guid? id = null;
            var delete = false;
            var rest = new System.Buffers.ArrayBufferWriter<byte>();
            var members = 0;
            using (var w = new Utf8JsonWriter(rest))
            {
                w.WriteStartObject();
                foreach (var p in doc.RootElement.EnumerateObject())
                {
                    if (p.NameEquals("$delete"))
                    {
                        if (p.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                            throw new KeelQueryException("'$delete' must be true or false.") { Field = path };
                        delete = p.Value.ValueKind == JsonValueKind.True;
                        continue;
                    }
                    if (EntityBodyReader.Find(element, p.Name) is { } m)
                    {
                        if (m.IsKey)
                        {
                            if (p.Value.ValueKind != JsonValueKind.String || !p.Value.TryGetGuid(out var g) || g == Guid.Empty)
                                throw new KeelQueryException($"Field '{m.Name}' must be a GUID.") { Field = path + "." + m.Name };
                            if (!ids.Add(g)) throw new KeelQueryException($"'{collection.Name}' contains the same element twice.") { Field = path };
                            id = g;
                            continue;
                        }
                        if (ReferenceEquals(m, inverse))
                            throw new KeelQueryException($"Field '{m.Name}' is set by the server for elements of '{collection.Name}'.") { Field = path + "." + m.Name };
                    }
                    p.WriteTo(w);
                    members++;
                }
                w.WriteEndObject();
            }
            if (delete)
            {
                if (id is null) throw new KeelQueryException("'$delete' requires the element's 'Id'.") { Field = path };
                if (members > 0) throw new KeelQueryException("A deleted element must not contain other fields.") { Field = path };
                items.Add(new AggregatedItem(index, id, true, null));
                continue;
            }
            if (id is not null && members == 0)
            {
                items.Add(new AggregatedItem(index, id, false, null)); // unchanged element (allowed: clients may send every row)
                continue;
            }
            EntityBody body;
            try
            {
                body = EntityBodyReader.Read(rest.WrittenSpan, element, elementPermissions, id is null ? BodyMode.Create : BodyMode.Update,
                    applyDefaults: false);
            }
            catch (KeelQueryException ex) when (ex is not KeelValidationException)
            {
                throw new KeelQueryException(ex.Message, ex) { Field = ex.Field is null ? path : path + "." + ex.Field };
            }
            items.Add(new AggregatedItem(index, id, false, body));
        }
        return new AggregatedBody(collection, element, items);
    }
}
