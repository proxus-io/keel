using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Keel.Runtime.Audit;

/// <summary>One <c>keel.audit_log</c> row as hashed and written (hashes excluded).</summary>
public sealed record AuditRow(Guid TenantId, Guid Id, DateTimeOffset At, Guid UserId, string UserName, AuditOp Op, string EntityId,
    Guid ObjectId, string? RootEntityId, Guid? RootId, string Changes, string? Reason, string? TraceId, string? Channel = null);

/// <summary>
/// Row hashes of the audit chain: <c>SHA-256(canon)</c> where <c>canon</c> concatenates <c>"{utf8Length}:{utf8};"</c> per field
/// (<c>"-;"</c> for null) in the order: <c>keel.audit.v1</c>, tenant, id, at (<c>yyyy-MM-ddTHH:mm:ss.ffffffZ</c>), user id, user name,
/// op, entity id, object id, root entity id, root id, changes, reason, trace id and — only when set — the channel (e.g. <c>mcp</c>; rows
/// without a channel hash exactly as before it existed). Guids use the <c>D</c> format. The block hash
/// (<c>sha256(previous || rowHash_1 || .. || rowHash_n)</c>) is computed by PostgreSQL under the per-tenant head row lock.
/// </summary>
public static class AuditHash
{
    public const string Version = "keel.audit.v1";
    public const int Size = 32;

    /// <summary><paramref name="at"/> truncated to microseconds (PostgreSQL timestamptz precision), UTC.</summary>
    public static DateTimeOffset Truncate(DateTimeOffset at)
    {
        var utc = at.ToUniversalTime();
        return new DateTimeOffset(utc.Ticks - utc.Ticks % 10, TimeSpan.Zero);
    }

    public static string FormatAt(DateTimeOffset at) =>
        at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);

    public static byte[] Row(AuditRow r)
    {
        var sb = new StringBuilder(256 + r.Changes.Length);
        Field(sb, Version);
        Field(sb, r.TenantId.ToString("D"));
        Field(sb, r.Id.ToString("D"));
        Field(sb, FormatAt(r.At));
        Field(sb, r.UserId.ToString("D"));
        Field(sb, r.UserName);
        Field(sb, ((short)r.Op).ToString(CultureInfo.InvariantCulture));
        Field(sb, r.EntityId);
        Field(sb, r.ObjectId.ToString("D"));
        Field(sb, r.RootEntityId);
        Field(sb, r.RootId?.ToString("D"));
        Field(sb, r.Changes);
        Field(sb, r.Reason);
        Field(sb, r.TraceId);
        if (r.Channel is not null) Field(sb, r.Channel);
        return SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
    }

    /// <summary>The next chain hash: <c>SHA-256(previous || rowHashes)</c> (what the database computes per block).</summary>
    public static byte[] Chain(ReadOnlySpan<byte> previous, IReadOnlyList<byte[]> rowHashes)
    {
        var data = new byte[previous.Length + rowHashes.Count * Size];
        previous.CopyTo(data);
        for (var i = 0; i < rowHashes.Count; i++) rowHashes[i].CopyTo(data, previous.Length + i * Size);
        return SHA256.HashData(data);
    }

    private static void Field(StringBuilder sb, string? value)
    {
        if (value is null) { sb.Append("-;"); return; }
        sb.Append(Encoding.UTF8.GetByteCount(value).ToString(CultureInfo.InvariantCulture)).Append(':').Append(value).Append(';');
    }
}
