using Keel.Criteria;
using Keel.Metadata;

namespace Keel.Runtime.Security;

/// <summary>
/// Effective permissions of one role set on one entity type. Predicates are permission criteria (variables unresolved)
/// already simplified to <see cref="ConstantNode.True"/>/<see cref="ConstantNode.False"/> where possible; the SQL compiler
/// injects them before filtering, grouping, aggregation and paging. Immutable and shared across users with the same roles.
/// </summary>
public sealed partial class EntityPermissions
{
    private readonly bool[] _readMembers;
    private readonly bool[] _writeMembers;
    private readonly bool[] _createMembers;
    private readonly bool[]? _stateMembers;

    internal EntityPermissions(EffectivePermissions owner, EntityDescriptor entity, bool canCreate, bool canNavigate,
        CriteriaNode read, CriteriaNode write, CriteriaNode delete, bool[] readMembers, bool[] writeMembers, bool[] createMembers,
        bool[]? stateMembers = null, bool[]? readSeries = null)
    {
        _stateMembers = stateMembers;
        _readSeries = readSeries;
        Owner = owner;
        Entity = entity;
        CanCreate = canCreate;
        CanNavigate = canNavigate;
        ReadPredicate = read;
        WritePredicate = write;
        DeletePredicate = delete;
        _readMembers = readMembers;
        _writeMembers = writeMembers;
        _createMembers = createMembers;
    }

    /// <summary>The role set these permissions belong to (resolves permissions of referenced entities).</summary>
    public EffectivePermissions Owner { get; }
    public EntityDescriptor Entity { get; }

    /// <summary>True if some objects may be read (type-level allow, object rule or member-only allow).</summary>
    public bool CanRead => ReadPredicate is not ConstantNode { Value: false };
    /// <summary>True if some objects may be written.</summary>
    public bool CanWrite => WritePredicate is not ConstantNode { Value: false };
    public bool CanDelete => DeletePredicate is not ConstantNode { Value: false };
    public bool CanCreate { get; }
    public bool CanNavigate { get; }

    /// <summary>Rows the caller may read (excluding the tenant predicate).</summary>
    public CriteriaNode ReadPredicate { get; }
    /// <summary>Rows the caller may update.</summary>
    public CriteriaNode WritePredicate { get; }
    /// <summary>Rows the caller may delete.</summary>
    public CriteriaNode DeletePredicate { get; }

    public bool CanReadMember(int index) => (uint)index < (uint)_readMembers.Length && _readMembers[index];
    /// <summary>May the member be changed on update (permission only; <see cref="MemberDescriptor.ReadOnly"/> is checked separately).</summary>
    public bool CanWriteMember(int index) => (uint)index < (uint)_writeMembers.Length && _writeMembers[index];
    /// <summary>May the member be supplied on create (requires <see cref="CanCreate"/>; member write denies apply).</summary>
    public bool CanCreateMember(int index) => (uint)index < (uint)_createMembers.Length && _createMembers[index];

    /// <summary>Is the member the state member of a state machine (changed through its transitions; writable only with <c>$setState</c>)?</summary>
    public bool IsStateMember(int index) => _stateMembers is { } s && (uint)index < (uint)s.Length && s[index];

    /// <summary>Is the member numbered by the server (<see cref="MemberDescriptor.AutoNumber"/>; never writable for callers)?</summary>
    public bool IsAutoNumberMember(int index) => (uint)index < (uint)Entity.Members.Count && Entity.Members[index].AutoNumber is not null;

    public bool CanReadMember(string name) => Entity.FindMember(name) is { } m && CanReadMember(m.Index);
    public bool CanWriteMember(string name) => Entity.FindMember(name) is { } m && CanWriteMember(m.Index);

    /// <summary>A calculated member is readable only when every member it depends on is readable (it would leak them otherwise).</summary>
    public bool CanReadCalculated(CalculatedMemberDescriptor calculated)
    {
        if (!CanRead) return false;
        foreach (var name in calculated.DependsOn)
            if (!CanReadMember(name)) return false;
        return true;
    }

    public override string ToString() => $"{Entity.Id} [{string.Join(",", Owner.Roles)}]";
}
