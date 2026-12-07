namespace Keel.Metadata;

/// <summary>Entity audit flag: <see cref="Inherit"/> follows <c>Keel:Audit:Mode</c> (opt-in: not audited; all: audited).</summary>
public enum AuditMode : byte { Inherit = 0, On, Off }

/// <summary>What the audit log records for a member: values, only that it changed (<c>[Sensitive]</c>), or nothing (<c>Audit = false</c>).</summary>
public enum MemberAudit : byte { Values = 0, ChangeOnly, None }
