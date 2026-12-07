namespace Keel;

/// <summary>
/// Declares a Kanban board of an <see cref="EntityAttribute"/> class (repeatable): one column per value of a non-nullable enum member, in
/// enum order, with cards showing the display member and up to four <see cref="CardMembers"/>. The list view offers the board next to
/// the grid (same filters and search). Moving a card runs the state machine transition when the member is a state member (the server
/// decides: guards, permissions, required reasons), otherwise it saves the member like a form save (optimistic concurrency, validation,
/// audit). A board is UI metadata only: it is trimmed by the caller's permissions (no board when the member is unreadable, unreadable card
/// members disappear) and moving is offered only when the caller may run the transition or write the member. Validated by the generator
/// (KEEL042).
/// <code>
/// [Kanban(nameof(Status), CardMembers = [nameof(Priority), nameof(Assignee)], WipLimits = ["InProgress:3"], Default = true)]
/// [Kanban(nameof(Priority), Name = "ByPriority")]
/// </code>
/// </summary>
/// <param name="member">The grouping member: a non-nullable enum member that is filterable and groupable.</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = true)]
public sealed class KanbanAttribute(string member) : Attribute
{
    /// <summary>Largest number of <see cref="CardMembers"/>.</summary>
    public const int MaxCardMembers = 4;
    /// <summary>Largest WIP limit of a column.</summary>
    public const int MaxWipLimit = 10_000;

    public string Member { get; } = member;
    /// <summary>Board id within the entity: a C# identifier (also the translation key <c>kanban:{EntityId}.{Name}</c>). Default: the member name.</summary>
    public string? Name { get; set; }
    /// <summary>Caption of the board in the view switch; default: the member caption.</summary>
    public string? Caption { get; set; }
    /// <summary>Stored members shown on the cards below the display member (at most four; not the grouping member, json or file members).</summary>
    public string[] CardMembers { get; set; } = [];
    /// <summary>
    /// Work-in-progress limits per column: <c>"EnumValueName:limit"</c> (1..10000). The column header shows the count against the limit and
    /// turns into a warning when the column exceeds it; moves are not blocked (the limit is a signal, not a rule).
    /// </summary>
    public string[] WipLimits { get; set; } = [];
    /// <summary>The list opens as this board until the user picks another view (at most one default board per entity).</summary>
    public bool Default { get; set; }
}
