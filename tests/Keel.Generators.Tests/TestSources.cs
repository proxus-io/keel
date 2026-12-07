namespace Keel.Generators.Tests;

/// <summary>Representative model sources used by snapshot and cacheability tests.</summary>
internal static class TestSources
{
    public const string InventoryModule = """
        [assembly: Keel.KeelModule("Inventory")]
        """;

    /// <summary>One-to-many (set null), aggregated (cascade) and many-to-many collections.</summary>
    public const string Collections = """
        using Keel;

        namespace Demo.Inventory;

        [Entity]
        [Collection<Item>(nameof(Item.BasketId), Name = "Items", Aggregated = true, Order = 1)]
        [Collection<Note>(nameof(Note.BasketId))]
        [ManyToMany<Category>(Name = "Categories", Caption = "Tagged categories")]
        public partial class Basket
        {
            public Guid Id { get; set; }
            public string Name { get; set; } = "";
        }

        [Entity]
        public partial class Item
        {
            public Guid Id { get; set; }
            [Reference<Basket>(OnDelete = DeleteBehavior.Cascade)] public Guid BasketId { get; set; }
            public int Qty { get; set; }
        }

        [Entity]
        public partial class Note
        {
            public Guid Id { get; set; }
            [Reference<Basket>(OnDelete = DeleteBehavior.SetNull)] public Guid? BasketId { get; set; }
            public string Text { get; set; } = "";
        }
        """;

    public const string Category = """
        using Keel;

        namespace Demo.Inventory;

        [Entity]
        public partial class Category
        {
            public Guid Id { get; set; }
            public string Name { get; set; } = "";
        }
        """;

    public const string Order = """
        using System.ComponentModel.DataAnnotations;
        using System.Text.Json;
        using Keel;

        namespace Demo.Inventory;

        public enum OrderState
        {
            [Caption("Newly created")] New = 0,
            Shipped = 5,
            OnHold = 9,
        }

        [Entity(Caption = "Sales order", DisplayMember = nameof(Number), NavigationGroup = "Sales")]
        [RenamedFrom("PurchaseOrder")]
        public partial class Order
        {
            public Guid Id { get; set; }

            [StringLength(32)]
            public string Number { get; set; } = "";

            [MaxLength(500), Member(Caption = "Customer note", Order = 99, Hidden = true)]
            public string? Note { get; set; }

            [Range(0, 1000)]
            public int Lines { get; set; }

            public long? Sequence { get; set; }

            public decimal Total { get; set; }

            public double? Weight { get; set; }

            public bool Paid { get; set; }

            public OrderState State { get; set; }

            public OrderState? PreviousState { get; set; }

            [Reference<Category>]
            public Guid CategoryId { get; set; }

            public DateTimeOffset CreatedAt { get; set; }

            [Member(Column = "legacy_ts", ReadOnly = true, EditorAlias = "utc-clock")]
            [RenamedFrom("LegacyTimestamp")]
            public DateTime ImportedAt { get; set; }

            public DateOnly? DueOn { get; set; }

            [Member(Filterable = false, Sortable = false, Groupable = false)]
            public JsonElement? Extra { get; set; }

            public JsonElement Payload { get; set; }

            [Required]
            public string? Reference { get; set; }
        }
        """;

    /// <summary>[EntityBase] chain (two levels, an override, a reference, a unique key, a calculated member) and a telemetry subclass.</summary>
    public const string Inherited = """"
        using System.ComponentModel.DataAnnotations;
        using Keel;

        namespace Demo.Inventory;

        [EntityBase]
        public abstract class Audited
        {
            public Guid Id { get; set; }

            [Member(ReadOnly = true)]
            public DateTimeOffset CreatedAt { get; set; }

            [StringLength(40)]
            public virtual string? Note { get; set; }

            public int Revision { get; protected set; }
        }

        [EntityBase]
        public abstract class Coded : Audited
        {
            [StringLength(20), Unique]
            public string Code { get; set; } = "";

            [Reference<Category>(OnDelete = DeleteBehavior.SetNull)]
            public Guid? CategoryId { get; set; }

            [Calculated(nameof(Code))]
            public int CodeLength => Code.Length;
        }

        [Entity]
        [RuleCriteria("""{"field":"Revision","op":"ge","value":0}""", Message = "Revision must not be negative.")]
        public partial class Machine : Coded
        {
            [StringLength(80)]
            public string Name { get; set; } = "";

            [StringLength(80)]
            public override string? Note { get; set; }
        }

        [EntityBase]
        public abstract class Sample
        {
            public DateTimeOffset At { get; set; }
        }

        [Telemetry("At")]
        public partial class Vibration : Sample
        {
            public double Rms { get; set; }
        }
        """";

    public const string Reading = """
        using Keel;

        namespace Demo.Inventory;

        [Telemetry("At", OrderBy = ["Sensor", "Kind"], TtlDays = 90, Caption = "Sensor reading")]
        public partial class Reading
        {
            public Guid Sensor { get; set; }

            [Member(LowCardinality = true)]
            public string Kind { get; set; } = "";

            public double Value { get; set; }

            public DateTimeOffset At { get; set; }
        }
        """;

    public const string Roles = """
        using Keel;
        using Keel.Security;

        namespace Demo.Inventory;

        public static class InventoryRoles
        {
            [KeelRoles]
            public static IEnumerable<RoleDefinition> Roles() =>
            [
                RoleDefinition.Create("Clerk").Allow(Order.EntityId, Operations.Read).Build(),
            ];
        }
        """;
    /// <summary>Entity logic, server actions (simple, popup, enum and string single choice) and a parameters object for Order.</summary>
    public const string Logic = """"
        using System.ComponentModel.DataAnnotations;
        using System.Threading.Tasks;
        using Keel;
        using Keel.Logic;
        using Keel.Security;

        namespace Demo.Inventory;

        [ParametersObject(Caption = "Ship")]
        public partial class ShipParameters
        {
            [Range(1, 10)]
            public int Boxes { get; set; } = 1;

            [StringLength(40)]
            public string? Carrier { get; set; }
        }

        public sealed class OrderLogic : EntityLogic<Order>
        {
            public override void OnCreated(Order obj, LogicContext context) => obj.Number = "NEW";
            public override void Validate(Order obj, ValidateContext context)
            {
                if (obj.Lines < 0) context.Error(nameof(Order.Lines), "Lines must not be negative.");
            }
        }

        public sealed class OrderActions : EntityActions<Order>
        {
            [Action(Selection = Selection.Multiple, TargetCriteria = """{"field":"Paid","op":"eq","value":false}""")]
            public ValueTask MarkPaid(ActionContext<Order> context) => default;

            [Action(Caption = "Ship it", Confirmation = "Ship?", Category = "Logistics", Icon = "truck", Order = 2)]
            public Task Ship(ActionContext<Order> context, ShipParameters parameters) => Task.CompletedTask;

            [Action(Selection = Selection.Multiple)]
            public ValueTask SetState(ActionContext<Order> context, OrderState state) => default;

            [Action(Selection = Selection.None, RequiredOperation = Operations.Read, Choices = ["csv", "json"])]
            public ValueTask Export(ActionContext<Order> context, string format) => default;
        }
        """";

    public const string Views = """
        using Keel;
        using Keel.Views;

        namespace Demo.Inventory;

        public sealed class OrderViews : EntityViews<Order>
        {
            public override void Configure(ViewsBuilder v) =>
                v.Detail(d => d.Group("Head", g => g.Items(Order.Fields.Number, Order.Fields.State)).Rest());
        }
        """;

    public const string StateMachine = """
        using Keel;
        using Keel.Logic;

        namespace Demo.Inventory;

        public sealed class OrderStateMachine : EntityStateMachine<Order, OrderState>
        {
            public override void Configure(StateMachineBuilder<Order, OrderState> sm) => sm
                .Member(Order.Fields.State, o => o.State, (o, s) => o.State = s)
                .Transition("Ship", OrderState.New, OrderState.Shipped)
                .Transition("Hold", [OrderState.New, OrderState.Shipped], OrderState.OnHold, t => t.RequireReason());
        }
        """;

    public const string Appearance = """"
        using Keel;

        namespace Demo.Inventory;

        [Entity]
        [Appearance("Done", Criteria = """{"field":"Done","op":"eq","value":true}""", Strikethrough = true, FontColor = "gray.6")]
        [Appearance("Locked", Criteria = """{"field":"Done","op":"eq","value":true}""", TargetItems = "Qty;Title", Enabled = false,
            Context = AppearanceContext.DetailView, Priority = 2)]
        public partial class Task
        {
            public Guid Id { get; set; }
            public string Title { get; set; } = "";
            public bool Done { get; set; }

            [Appearance("Low", Criteria = """{"field":"Qty","op":"lt","value":10}""", BackColor = "#ffe0e0", Bold = true, Visible = true)]
            public int Qty { get; set; }
        }
        """";
}
