namespace DemoCenter.Module;

/// <summary>10 issues in Acme (two locked, three without assignee) and 2 in Globex.</summary>
public sealed class IssueSeed : IDemoSeed
{
    public string Feature => "lists.bulk-edit";
    public int Version => 1;

    public static Guid IssueId(int n) => DemoSeeds.Id("7b100000", n);

    private static readonly (string Title, IssueStatus Status, IssuePriority Priority, string? Assignee, bool Locked)[] Issues =
    [
        ("Login page times out", IssueStatus.Open, IssuePriority.High, "Deniz", false),
        ("Export ignores the time zone", IssueStatus.Open, IssuePriority.Normal, null, false),
        ("Typo on the invoice footer", IssueStatus.InProgress, IssuePriority.Low, "Ece", false),
        ("Slow search on large tenants", IssueStatus.Open, IssuePriority.High, "Deniz", false),
        ("Audit export for Q3", IssueStatus.Resolved, IssuePriority.Normal, "Mert", true),
        ("Dark mode contrast", IssueStatus.Open, IssuePriority.Low, null, false),
        ("Password reset mail delayed", IssueStatus.InProgress, IssuePriority.High, "Ece", false),
        ("Legal hold on archive", IssueStatus.Open, IssuePriority.Normal, "Mert", true),
        ("Broken link in help", IssueStatus.Open, IssuePriority.Low, null, false),
        ("Mobile layout of the dashboard", IssueStatus.Open, IssuePriority.Normal, "Deniz", false),
    ];

    public async ValueTask SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        await using (var session = context.System(DemoTenants.Acme, "demo seed issues"))
        {
            for (var i = 0; i < Issues.Length; i++)
            {
                var (title, status, priority, assignee, locked) = Issues[i];
                var issue = context.Create<Issue>(session, IssueId(i + 1));
                (issue.Title, issue.Status, issue.Priority, issue.Assignee, issue.Locked) = (title, status, priority, assignee, locked);
                issue.DueOn = new DateOnly(2027, 1, 10 + i);
            }
            await session.CommitAsync(cancellationToken);
        }
        await using (var session = context.System(DemoTenants.Globex, "demo seed issues"))
        {
            for (var i = 1; i <= 2; i++)
            {
                var issue = context.Create<Issue>(session, DemoSeeds.Id("7b100001", i));
                issue.Title = $"Globex issue {i}";
            }
            await session.CommitAsync(cancellationToken);
        }
    }
}
