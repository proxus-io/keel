using Keel.Criteria;

namespace Keel.Views;

/// <summary>Direction a traversal step of an object set must have (an end name already implies one; this only asserts it).</summary>
public enum ObjectSetDirection : byte { Any, Out, In }

/// <summary>One hop of an object set's traversal: the relation end <see cref="Relation"/> of the current entity (e.g. <c>documentedBy</c>).</summary>
public sealed record ObjectSetStep(string Relation, ObjectSetDirection Direction = ObjectSetDirection.Any);

/// <summary>
/// A code-declared object set as recorded by <see cref="ObjectSetBuilder"/> (strings only; validated against the model at startup):
/// the objects of the declaring entity matching <see cref="Criteria"/>, optionally followed along <see cref="Traverse"/> to another entity.
/// </summary>
public sealed record ObjectSetSpec(string Name, string? Caption, CriteriaNode? Criteria, IReadOnlyList<ObjectSetStep> Traverse,
    IReadOnlyList<ViewSort> Sort);

public sealed partial class ViewsBuilder
{
    private readonly List<ObjectSetSpec> _sets = [];

    /// <summary>Object sets declared with <see cref="ObjectSet"/>.</summary>
    public IReadOnlyList<ObjectSetSpec> ObjectSets => _sets;

    /// <summary>
    /// Declares a named object set of this entity (read-only for users; id <c>{Module}.{name}</c>), usable as <c>{"inSet":"{Module}.{name}"}</c>
    /// in every filter, through <c>/api/object-sets</c>, MCP and the natural-language filter:
    /// <code>v.ObjectSet("CriticalWelders", s =&gt; s.Caption("Critical welders").Where(Crit.Contains(Machine.Fields.Name, "Welder")));</code>
    /// It is evaluated with each caller's permissions. Declaring a name again replaces it.
    /// </summary>
    public ViewsBuilder ObjectSet(string name, Action<ObjectSetBuilder> configure)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new ObjectSetBuilder();
        configure(builder);
        _sets.RemoveAll(s => s.Name == name);
        _sets.Add(new ObjectSetSpec(name, builder.CaptionText, builder.CriteriaNode, [.. builder.Steps], [.. builder.SortItems]));
        return this;
    }
}

/// <summary>Builds a code-declared object set (<see cref="ViewsBuilder.ObjectSet"/>).</summary>
public sealed class ObjectSetBuilder
{
    internal string? CaptionText { get; private set; }
    internal CriteriaNode? CriteriaNode { get; private set; }
    internal List<ObjectSetStep> Steps { get; } = [];
    internal List<ViewSort> SortItems { get; } = [];

    /// <summary>The caption (translation key <c>objectSet:{Module}.{name}</c>).</summary>
    public ObjectSetBuilder Caption(string caption) { CaptionText = caption; return this; }

    /// <summary>The criteria the objects of the declaring entity must match (none = every readable object).</summary>
    public ObjectSetBuilder Where(CriteriaNode criteria) { CriteriaNode = criteria; return this; }

    /// <summary>Follows the relation end <paramref name="relation"/> from the matched objects (at most two steps): the set then yields the related objects.</summary>
    public ObjectSetBuilder Traverse(string relation, ObjectSetDirection direction = ObjectSetDirection.Any)
    {
        Steps.Add(new ObjectSetStep(relation, direction));
        return this;
    }

    /// <summary>Default sort of the set's rows (members of the final entity).</summary>
    public ObjectSetBuilder SortBy(string member, bool descending = false)
    {
        SortItems.Add(new ViewSort(member, descending));
        return this;
    }
}
