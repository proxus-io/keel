namespace Keel;

/// <summary>
/// The entity's changes are written to <c>keel.audit_log</c> in the commit transaction (append-only, per-tenant hash chain). With
/// <c>Keel:Audit:Mode = all</c> every stored entity is audited and <c>[Audited(false)]</c> opts one out.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class AuditedAttribute(bool enabled = true) : Attribute
{
    public bool Enabled { get; } = enabled;
}

/// <summary>
/// A secret member: its values never reach the audit log, outbox payloads, logs or (by default) exports. A change is recorded as
/// "changed" without values. Readability is still decided by member permissions only.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class SensitiveAttribute : Attribute;
