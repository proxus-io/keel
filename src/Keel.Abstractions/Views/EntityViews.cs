using Keel.Data;

namespace Keel.Views;

/// <summary>Untyped view of an <see cref="EntityViews{T}"/> (instances are created by the generated module manifest — no reflection).</summary>
public interface IEntityViews
{
    string EntityId { get; }
    void Configure(ViewsBuilder views);
}

/// <summary>
/// Customizes the views of <typeparamref name="T"/> in C# (the module layer). Derive a <c>sealed</c> class with a parameterless
/// constructor in the entity's module; the generator registers it in the module manifest:
/// <code>
/// public sealed class ProductViews : EntityViews&lt;Product&gt;
/// {
///     public override void Configure(ViewsBuilder v)
///     {
///         v.Detail(d =&gt; d.Group("Identity", g =&gt; g.Items(Product.Fields.Name, Product.Fields.Sku))
///             .Tabs("Main", t =&gt; t.Tab("Stock", s =&gt; s.Item(Product.Fields.Stock).Collection("Movements"))));
///         v.Detail("Quick", d =&gt; d.Items(Product.Fields.Name, Product.Fields.Price));
///     }
/// }
/// </code>
/// Default (unnamed) views get an implicit <c>Rest()</c> at the end, so members added later never vanish; named views show only
/// what they list. Unknown members, duplicate ids and invalid nesting fail at startup with one error listing every problem.
/// Views are presentation only: a member placed in a view still reaches a caller only when the caller's permissions allow it.
/// </summary>
public abstract class EntityViews<T> : IEntityViews where T : class, IKeelEntity<T>
{
    public string EntityId => T.Descriptor.Id;
    public abstract void Configure(ViewsBuilder views);
}
