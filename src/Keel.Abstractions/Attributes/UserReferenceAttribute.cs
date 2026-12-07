namespace Keel;

/// <summary>
/// The member (a <see cref="Guid"/> or <c>Guid?</c>) holds the id of a user of the tenant, e.g. a responsible person or an assignee. The UI
/// shows the user's display name instead of the GUID (grids, forms, history) and edits it with a lookup of the tenant's users
/// (<c>/api/users/lookup</c>, editor alias <c>user</c>). It is not a foreign key: users live in the identity provider and the user directory.
/// Other member types are KEEL039.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class UserReferenceAttribute : Attribute;
