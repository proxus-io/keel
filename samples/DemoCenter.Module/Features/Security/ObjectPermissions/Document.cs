using System.ComponentModel.DataAnnotations;
using Keel;
using Keel.Logic;

namespace DemoCenter.Module;

public enum DocumentKind
{
    Note = 0,
    Offer = 1,
    Report = 2,
}

#region demo:entity
/// <summary>Row-level security: the SalesRep role reads and writes only documents it owns (OwnerId = current user).</summary>
[Entity(DisplayMember = nameof(Title), NavigationGroup = "Security")]
public sealed partial class Document
{
    public Guid Id { get; set; }

    [Required, StringLength(160)]
    public string Title { get; set; } = "";

    public DocumentKind Kind { get; set; }

    /// <summary>The owning user. Object permissions compare it with the caller: <c>Crit.IsCurrentUser(OwnerId)</c>.</summary>
    [Member(Caption = "Owner", ReadOnly = true), UserReference]
    public Guid OwnerId { get; set; }

    /// <summary>Confidential documents are denied to the NoDelete role by an object deny (deny wins).</summary>
    public bool Confidential { get; set; }

    [StringLength(2000)]
    public string? Body { get; set; }
}
#endregion

#region demo:logic
/// <summary>New documents belong to their creator. Logic values are trusted for member writes (OwnerId is read-only for callers),
/// and the insert must still land inside the caller's object scope.</summary>
public sealed class DocumentLogic : EntityLogic<Document>
{
    public override void OnCreated(Document document, LogicContext context) => document.OwnerId = context.User.UserId;
}
#endregion
