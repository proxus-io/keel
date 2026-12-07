using Keel.Metadata;
using Keel.Runtime.Data;
using Keel.Runtime.Query;

namespace Keel.Data.Postgres;

/// <summary>State of a tracked object.</summary>
public enum SessionObjectState : byte { New, Loaded, Deleted }

/// <summary>
/// One tracked object of a <see cref="KeelSession"/>: snapshots (typed values by member index, captured with the generated
/// <c>Write</c>) drive change detection — no proxies, no reflection.
/// </summary>
public sealed class SessionEntry
{
    internal SessionEntry(EntityDescriptor entity, object obj, Guid key, SessionObjectState state, TypedValue[] baseline, bool trustedOrigin)
    {
        Entity = entity;
        Object = obj;
        Key = key;
        State = state;
        Baseline = baseline;
        Forced = new bool[entity.Members.Count];
        TrustedOrigin = trustedOrigin;
    }

    public EntityDescriptor Entity { get; }
    /// <summary>The tracked instance. Replaced by <see cref="KeelSession.Apply"/> (the host's body overlay), by
    /// <see cref="KeelSession.Revert"/> and failed flushes (restored values), and by a successful <see cref="KeelSession.FlushAsync"/> when
    /// the stored values differ from the instance (database defaults or normalization); re-read it from the entry after those.</summary>
    public object Object { get; internal set; }
    public Guid Key { get; }
    public SessionObjectState State { get; internal set; }
    /// <summary>True for new objects that were deleted before the commit (never written).</summary>
    internal bool Discarded { get; set; }

    /// <summary>Loaded values, or for new objects the values after OnCreated (the "unchanged" state).</summary>
    internal TypedValue[] Baseline { get; set; }
    /// <summary>New objects: values right after construction (before OnCreated): OnCreated changes are trusted.</summary>
    internal TypedValue[]? Pristine { get; set; }
    /// <summary>Members supplied by a request body: always written (and permission/reference checked), even when unchanged.</summary>
    internal bool[] Forced { get; }
    /// <summary>Per member: a value granted by a state machine (transition target or initial state). When the final value equals it,
    /// the change is trusted (the member is owned by the machine and not writable by the caller).</summary>
    internal TypedValue?[]? Granted { get; set; }
    /// <summary>The transition granted by <see cref="KeelSession.AllowTransition"/> (numbers <see cref="AutoNumberWhen.OnTransition"/> members).</summary>
    internal TransitionDescriptor? GrantedTransition { get; set; }
    /// <summary>Loaded or created by entity logic during the commit: all of its changes are trusted.</summary>
    internal bool TrustedOrigin { get; set; }
    /// <summary>Snapshot at the start of CommitAsync: changes before it are the caller's, after it the logic's.</summary>
    internal TypedValue[]? AtCommit { get; set; }
    /// <summary>The caller's write / delete predicates hold for the loaded row.</summary>
    public bool CanWrite { get; internal set; } = true;
    public bool CanDelete { get; internal set; } = true;
    /// <summary>Values of the <c>SessionLoad.Flags</c> the object was loaded with (e.g. action TargetCriteria).</summary>
    public IReadOnlyList<bool> Flags { get; internal set; } = [];
    /// <summary>Values stored by the commit (RETURNING, including database defaults).</summary>
    public TypedValue[]? Stored { get; internal set; }
    internal bool Saved { get; set; }
    /// <summary>Row version (PostgreSQL <c>xmin</c>) when loaded or after the commit stored it; null for unsaved objects.</summary>
    public long? Version { get; internal set; }
    /// <summary>A version the caller expects (<c>If-Match</c>): the UPDATE / DELETE must match it, else 409.</summary>
    internal long? ExpectedVersion { get; set; }
    /// <summary>
    /// Error key prefix of this object's validation errors, e.g. <c>Lines[2]</c> for the third element of an aggregated collection
    /// in a request body: member errors become <c>Lines[2].Quantity</c>, object-level ones <c>Lines[2]</c>.
    /// </summary>
    public string? ErrorPath { get; set; }
    /// <summary>Order in which objects were marked deleted (cascades mark dependents later): deletes run newest first.</summary>
    internal int DeleteOrder { get; set; }

    /// <summary>The unchanged values (loaded, or after OnCreated for new objects).</summary>
    public IReadOnlyList<TypedValue> BaselineValues => Baseline;

    internal TypedValue[] Current() => ObjectJson.Snapshot(Entity, Object);

    /// <summary>After a successful flush: <paramref name="stored"/> is the new unchanged state of a loaded object.</summary>
    internal void Rebase(TypedValue[] stored, long? version)
    {
        Baseline = stored;
        Stored = stored;
        Version = version;
        State = SessionObjectState.Loaded;
        Array.Clear(Forced);
        Pristine = null;
        Granted = null;
        AtCommit = null;
        ExpectedVersion = null;
        TrustedOrigin = false;
    }

    /// <summary>The mutable state of the entry (values included), restored when a flush fails.</summary>
    internal Snapshot Capture() => new(Current(), Baseline, Pristine, (bool[])Forced.Clone(), Granted is null ? null : (TypedValue?[])Granted.Clone(),
        TrustedOrigin, AtCommit, CanWrite, CanDelete, Flags, Stored, Saved, Version, ExpectedVersion, State, Discarded, DeleteOrder);

    /// <summary>Restores <paramref name="s"/>; the object is re-created from the captured values (logic may have mutated the instance).</summary>
    internal void Restore(Snapshot s)
    {
        Object = ObjectJson.Materialize(Entity, s.Values);
        Baseline = s.Baseline;
        Pristine = s.Pristine;
        s.Forced.CopyTo(Forced, 0);
        Granted = s.Granted;
        TrustedOrigin = s.TrustedOrigin;
        AtCommit = s.AtCommit;
        CanWrite = s.CanWrite;
        CanDelete = s.CanDelete;
        Flags = s.Flags;
        Stored = s.Stored;
        Saved = s.Saved;
        Version = s.Version;
        ExpectedVersion = s.ExpectedVersion;
        State = s.State;
        Discarded = s.Discarded;
        DeleteOrder = s.DeleteOrder;
    }

    internal sealed record Snapshot(TypedValue[] Values, TypedValue[] Baseline, TypedValue[]? Pristine, bool[] Forced, TypedValue?[]? Granted,
        bool TrustedOrigin, TypedValue[]? AtCommit, bool CanWrite, bool CanDelete, IReadOnlyList<bool> Flags, TypedValue[]? Stored, bool Saved,
        long? Version, long? ExpectedVersion, SessionObjectState State, bool Discarded, int DeleteOrder);

    internal bool IsChanged() => !Same(Baseline, Current());

    /// <summary>Names of the persistent members whose value differs from <see cref="Baseline"/>.</summary>
    internal IReadOnlyCollection<string> ChangedMembers(TypedValue[] current)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < current.Length; i++)
            if (!current[i].Equals(Baseline[i]) || Forced[i]) names.Add(Entity.Members[i].Name);
        return names;
    }

    internal static bool Same(TypedValue[] a, TypedValue[] b)
    {
        for (var i = 0; i < a.Length; i++)
            if (!a[i].Equals(b[i])) return false;
        return true;
    }
}
