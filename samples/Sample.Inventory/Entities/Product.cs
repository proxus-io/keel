using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Keel;

namespace Sample.Inventory;

public enum ProductStatus
{
    [Caption("Draft")] Draft = 0,
    [Caption("Active")] Active = 1,
    [Caption("Discontinued")] Discontinued = 2,
}

[Entity(DisplayMember = nameof(Name))]
[Audited]
// Attachments: up to 3 files of 1 MiB per product (PNG, PDF, plain text); readers list them, writers add / remove them.
[Attachments(MaxCount = 3, MaxBytes = 1024 * 1024, Accept = "image/png;application/pdf;text/plain;.txt")]
// Import (CSV / XLSX) matches existing products by SKU: a file row with a known SKU updates that product.
[ImportKey(nameof(Sku))]
[Collection<StockMovement>(nameof(StockMovement.ProductId), Name = "Movements", Order = 1)]
[ManyToMany<Tag>(Name = "Tags", Order = 2)]
// Conditional Appearance: UI only (the server still accepts a PATCH of Price on a discontinued product when permissions allow it).
[Appearance("Discontinued", Criteria = """{"field":"Status","op":"eq","value":"Discontinued"}""", Strikethrough = true)]
[Appearance("DiscontinuedLocked", Criteria = """{"field":"Status","op":"eq","value":"Discontinued"}""", TargetItems = "Price;Stock",
    Enabled = false, Context = AppearanceContext.DetailView)]
[Appearance("LowStock", Criteria = """{"field":"Stock","op":"lt","value":10}""", TargetItems = "Stock", BackColor = "red.light", Bold = true)]
// Business-rule alarm: active while an active or draft product has fewer than 5 units (the message names Cost, masked for Sales / Viewer).
[Alarm("LowStock", AlarmCondition.Criteria, Caption = "Low stock", Severity = AlarmSeverity.Critical, Roles = ["Manager"],
    Criteria = """{"and":[{"field":"Stock","op":"lt","value":5},{"field":"Status","op":"ne","value":"Discontinued"}]}""",
    Message = "{scope}: {Stock} left (cost {Cost})")]
public sealed partial class Product
{
    public Guid Id { get; set; }

    [StringLength(200)]
    public string Name { get; set; } = "";

    /// <summary>Stock keeping unit. <c>EditorAlias = "sku"</c> lets UIs plug in a dedicated editor (sample web app: SkuEditor).</summary>
    [StringLength(40)]
    [Member(EditorAlias = "sku")]
    [Unique(Message = "Another product already uses this SKU.")]
    public string Sku { get; set; } = "";

    [Range(0, 1_000_000)]
    public decimal Price { get; set; }

    /// <summary>Sensitive: hidden from the Sales and Viewer roles by member permissions.</summary>
    public decimal Cost { get; set; }

    public int Stock { get; set; }

    public ProductStatus Status { get; set; }

    /// <summary>Deleting a category keeps its products: the reference is cleared (through the session, permission-checked).</summary>
    [Reference<Category>(OnDelete = DeleteBehavior.SetNull)]
    public Guid? CategoryId { get; set; }

    /// <summary>Owning user; used by object permissions (<c>OwnerId = currentUserId</c>).</summary>
    [Member(Caption = "Owner")]
    public Guid OwnerId { get; set; }

    public DateOnly? ReleasedOn { get; set; }

    /// <summary>Free-form custom fields (jsonb).</summary>
    [Member(Filterable = false, Sortable = false, Groupable = false)]
    public JsonElement? Attributes { get; set; }

    /// <summary>Not audited: it changes with every update and would only add noise to the history.</summary>
    [Member(ReadOnly = true, Audit = false)]
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Internal supplier notes: <c>[Sensitive]</c> — the audit trail keeps "changed" without the values, history shows them
    /// as hidden, and exports leave the column out.</summary>
    [StringLength(1000)]
    [Sensitive]
    public string? SupplierNotes { get; set; }

    /// <summary>Product photo: a raster image (PNG / JPEG / GIF / WebP, verified from the bytes) of at most 2 MB, previewed in the UI.</summary>
    [File(Image = true, MaxBytes = 2_000_000)]
    [Member(Caption = "Photo")]
    public Guid? PhotoId { get; set; }

    /// <summary>Not stored: computed in C#; readable only by roles that can read both Price and Cost.</summary>
    [Calculated(nameof(Price), nameof(Cost))]
    public decimal Margin => Price - Cost;
}
