namespace DemoCenter.Module;

/// <summary>Ten documents in Acme: 1–4 owned by rep, the rest by admin; 9 and 10 are confidential.</summary>
public sealed class DocumentSeed : IDemoSeed
{
    public string Feature => "security.object";
    public int Version => 1;

    public static Guid DocumentId(int n) => DemoSeeds.Id("d0c00000", n);

    public async ValueTask SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        await using var session = context.System(DemoTenants.Acme, "demo seed documents");
        for (var i = 1; i <= 10; i++)
        {
            var d = context.Create<Document>(session, DocumentId(i));
            d.Title = i <= 4 ? $"Rita's offer {i}" : $"Board report {i}";
            d.Kind = i <= 4 ? DocumentKind.Offer : (DocumentKind)(i % 3);
            d.OwnerId = i <= 4 ? DemoPersonas.Rep.UserId : DemoPersonas.Admin.UserId;
            d.Confidential = i >= 9;
            d.Body = "Lorem ipsum dolor sit amet.";
        }
        await session.CommitAsync(cancellationToken);
    }
}
