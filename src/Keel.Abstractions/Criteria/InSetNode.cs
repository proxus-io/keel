namespace Keel.Criteria;

/// <summary>
/// Membership in a named object set (<c>{"inSet":"BodyShopMachines"}</c>): the row is one of the objects the set yields for the caller.
/// The set (code-declared in a module, or stored per tenant / user) is resolved on the server for every request and its criteria and
/// traversal are re-validated and compiled with the CALLER's permissions, never its creator's: a shared set yields fewer rows to a weaker
/// caller, a set the caller cannot see (unknown, another user's, over an unreadable entity) fails like an unknown one.
/// <para>Allowed only in the top-level AND / OR / NOT structure of a filter (not inside collection, tree or relation criteria); sets may
/// reference other sets up to <see cref="MaxNesting"/> levels, never themselves. SQL only (not evaluated in memory).</para>
/// </summary>
public sealed record InSetNode(string Set) : CriteriaNode
{
    /// <summary>Sets referencing sets (a filter's own <c>inSet</c> is level 1).</summary>
    public const int MaxNesting = 3;
    /// <summary>Distinct sets one filter may reach (directly and through nested sets).</summary>
    public const int MaxSets = 16;
    /// <summary>Longest set name.</summary>
    public const int MaxNameLength = 80;
}
