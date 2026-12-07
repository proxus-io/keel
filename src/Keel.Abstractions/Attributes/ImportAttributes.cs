namespace Keel;

/// <summary>
/// Import (CSV/XLSX) opt-out. On a class: the entity has no import. On a property: the member is never mapped by an import.
/// Stored entities are importable by default; aggregated parts, telemetry and [File]/Json/ReadOnly/key members never are.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, Inherited = false)]
public sealed class ImportableAttribute(bool importable = true) : Attribute
{
    public bool Importable { get; } = importable;
}

/// <summary>
/// The member that matches import rows to existing objects (update instead of create): the key, or a member with a single-member
/// <see cref="UniqueAttribute"/> (no <c>Group</c>) of type string, int, long or Guid. Without it, rows match by an "Id" column when the
/// file has one; otherwise every row creates.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ImportKeyAttribute(string member) : Attribute
{
    public string Member { get; } = member;
}
