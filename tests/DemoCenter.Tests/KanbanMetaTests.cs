using System.Buffers;
using System.Text.Json;
using DemoCenter.Module;
using Keel.AspNetCore.Meta;
using Keel.Generated;
using Keel.Metadata;
using Keel.Runtime.Security;
using Keel.Security;
using static Keel.Security.Operations;

namespace DemoCenter.Tests;

/// <summary>
/// The <c>kanbans</c> of <c>/api/meta</c> (lists.kanban): generated boards of the demo model, trimmed per role set. A board never reaches a
/// caller that cannot read its grouping member, unreadable card members are removed, and moves stay a server decision (transitions in
/// <c>actions</c>, member <c>canWrite</c>), so the clerk's meta has no Approve / Reject to drop on.
/// </summary>
public sealed class KanbanMetaTests
{
    private static readonly ModelRegistry Registry = new(KeelModules.All);

    private const string NoAssignee = "KanbanNoAssignee";
    private const string NoStatus = "KanbanNoStatus";

    private static readonly SecurityEngine Engine = new(Registry, [
        .. KeelModules.All.SelectMany(m => m.Roles),
        RoleDefinition.Create(NoAssignee, PermissionPolicy.AllowAllByDefault).DenyMembers(Issue.EntityId, Read, Issue.Fields.Assignee).Build(),
        RoleDefinition.Create(NoStatus, PermissionPolicy.AllowAllByDefault).DenyMembers(Issue.EntityId, Read, Issue.Fields.Status).Build(),
    ]);

    private static JsonElement Entity(string id, params string[] roles)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer)) MetaWriter.Write(w, Registry, Engine.For(roles));
        using var doc = JsonDocument.Parse(buffer.WrittenMemory);
        return doc.RootElement.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == id).Clone();
    }

    private static List<JsonElement> Boards(JsonElement entity) =>
        entity.TryGetProperty("kanbans", out var k) ? [.. k.EnumerateArray()] : [];

    private static List<string> Strings(JsonElement e) => [.. e.EnumerateArray().Select(x => x.GetString()!)];

    [Fact]
    public void Descriptor_IsGenerated_FromTheAttributes()
    {
        var issue = Registry.Find(Issue.EntityId)!;
        Assert.Equal(["Status", "ByPriority"], issue.Kanbans.Select(k => k.Name));
        var status = issue.Kanbans[0];
        Assert.Equal(issue.FindMember(Issue.Fields.Status)!.Index, status.Member);
        Assert.Equal([new KanbanWipLimit((long)IssueStatus.InProgress, 3)], status.WipLimits);
        Assert.Null(status.Caption);
        Assert.Empty(Registry.Find(Employee.EntityId)!.Kanbans);
    }

    [Fact]
    public void Manager_GetsBoards_WithCardMembers_AndWipLimitsByValueName()
    {
        var boards = Boards(Entity(Issue.EntityId, DemoRoles.Manager));
        Assert.Equal(["Status", "ByPriority"], boards.Select(b => b.GetProperty("name").GetString()));
        var status = boards[0];
        Assert.Equal("Status", status.GetProperty("member").GetString());
        Assert.Equal("Status", status.GetProperty("caption").GetString());
        Assert.Equal(["Priority", "Assignee", "DueOn"], Strings(status.GetProperty("cardMembers")));
        Assert.Equal(3, status.GetProperty("wipLimits").GetProperty("InProgress").GetInt32());
        Assert.False(status.GetProperty("default").GetBoolean());
        Assert.Equal("Priority", boards[1].GetProperty("caption").GetString());
        Assert.Empty(boards[1].GetProperty("wipLimits").EnumerateObject());
    }

    [Fact]
    public void UnreadableCardMembers_AreRemoved_AndBoardsOfUnreadableMembersDisappear()
    {
        var trimmed = Boards(Entity(Issue.EntityId, NoAssignee));
        Assert.All(trimmed, b => Assert.DoesNotContain("Assignee", Strings(b.GetProperty("cardMembers"))));

        var noStatus = Boards(Entity(Issue.EntityId, NoStatus));
        var board = Assert.Single(noStatus);
        Assert.Equal("ByPriority", board.GetProperty("name").GetString());
        Assert.Equal(["Assignee"], Strings(board.GetProperty("cardMembers")));
    }

    [Fact]
    public void StateMemberBoard_MovesOnlyThroughTheCallersTransitions()
    {
        var clerk = Entity(LeaveRequest.EntityId, DemoRoles.Clerk);
        var board = Assert.Single(Boards(clerk));
        Assert.Equal(["EmployeeId", "FromDate", "Days"], Strings(board.GetProperty("cardMembers")));
        var status = clerk.GetProperty("members").EnumerateArray().Single(m => m.GetProperty("name").GetString() == "Status");
        Assert.False(status.GetProperty("canWrite").GetBoolean()); // owned by the state machine
        var transitions = clerk.GetProperty("actions").EnumerateArray().Select(a => a.GetProperty("name").GetString()).ToList();
        Assert.Contains("Submit", transitions);
        Assert.DoesNotContain("Approve", transitions);
        Assert.DoesNotContain("Reject", transitions);
    }

    [Fact]
    public void RolesThatCannotReadTheEntity_GetNoBoard()
    {
        // The sales rep reads documents only: issues and leave requests are not in its meta at all.
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer)) MetaWriter.Write(w, Registry, Engine.For([DemoRoles.SalesRep]));
        using var doc = JsonDocument.Parse(buffer.WrittenMemory);
        var ids = doc.RootElement.GetProperty("entities").EnumerateArray().Select(e => e.GetProperty("id").GetString()).ToList();
        Assert.DoesNotContain(Issue.EntityId, ids);
        Assert.DoesNotContain(LeaveRequest.EntityId, ids);
    }
}
