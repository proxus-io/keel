using Keel;

namespace Sample.Inventory;

/// <summary>
/// Shared audit columns ([EntityBase]: a mapped superclass with no table of its own). Every entity deriving from it gets
/// <c>id</c>, <c>created_at</c>, <c>created_by</c> and <c>modified_at</c> columns first, with member ids such as
/// <c>Inventory.Inspection.CreatedAt</c>; roles grant or deny them like any declared member. The values are stamped by the
/// entity's logic (read-only in the generic UI/API).
/// </summary>
[EntityBase]
public abstract class AuditedEntity
{
    public Guid Id { get; set; }

    [Member(ReadOnly = true, Order = 100)]
    public DateTimeOffset CreatedAt { get; set; }

    [Member(ReadOnly = true, Order = 101)]
    public Guid? CreatedBy { get; set; }

    [Member(ReadOnly = true, Order = 102)]
    public DateTimeOffset? ModifiedAt { get; set; }
}
