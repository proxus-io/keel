using Keel.Metadata;

namespace Keel.Runtime.Audit;

/// <summary><c>Keel:Audit:Mode</c>: <see cref="OptIn"/> audits <c>[Audited]</c> entities; <see cref="All"/> every stored entity except <c>[Audited(false)]</c>.</summary>
public enum AuditScope : byte { OptIn, All }

/// <summary>Which entities are audited and who may read their history by default (<c>Keel:Audit:*</c>).</summary>
/// <param name="Mode">Opt-in (default) or all.</param>
/// <param name="HistoryForReaders">True (default): every caller who can read an object may read its history (roles can deny it per entity).</param>
public sealed record AuditPolicy(AuditScope Mode = AuditScope.OptIn, bool HistoryForReaders = true)
{
    public static readonly AuditPolicy Default = new();

    /// <summary>Is <paramref name="entity"/> audited? Only stored (PostgreSQL) entities with a key can be.</summary>
    public bool IsAudited(EntityDescriptor entity) =>
        entity.Kind == EntityKind.Entity && entity.Key is not null
        && (entity.Audit == AuditMode.On || (Mode == AuditScope.All && entity.Audit != AuditMode.Off));
}
