namespace DemoCenter.Module;

/// <summary>Twelve books in Acme (ids b0000000-…-000000000001 ..12).</summary>
public sealed class BookSeed : IDemoSeed
{
    public string Feature => "start.first-entity";
    public int Version => 1;

    private static readonly (string Title, string Isbn, int Year, decimal Price, int Pages, int Author, int Rating)[] Books =
    [
        ("Domain-Driven Design", "978-0321125217", 2003, 54.99m, 560, 1, 5),
        ("Patterns of Enterprise Application Architecture", "978-0321127426", 2002, 49.99m, 533, 2, 4),
        ("Refactoring", "978-0134757599", 2018, 47.99m, 448, 2, 5),
        ("Clean Architecture", "978-0134494166", 2017, 34.99m, 432, 3, 3),
        ("The Pragmatic Programmer", "978-0135957059", 2019, 39.99m, 352, 4, 5),
        ("Designing Data-Intensive Applications", "978-1449373320", 2017, 44.99m, 616, 5, 5),
        ("Release It!", "978-1680502398", 2018, 42.50m, 376, 6, 4),
        ("Working Effectively with Legacy Code", "978-0131177055", 2004, 52.00m, 456, 7, 4),
        ("Implementing Domain-Driven Design", "978-0321834577", 2013, 51.99m, 656, 8, 3),
        ("Building Microservices", "978-1492034025", 2021, 49.99m, 612, 9, 4),
        ("Database Internals", "978-1492040347", 2019, 45.99m, 370, 10, 4),
        ("Code Complete", "978-0735619678", 2004, 39.99m, 960, 0, 2),
    ];

    public async ValueTask SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        await using var session = context.System(DemoTenants.Acme, "demo seed books");
        for (var i = 0; i < Books.Length; i++)
        {
            var b = Books[i];
            var book = context.Create<Book>(session, DemoSeeds.Id("b0000000", i + 1));
            book.Title = b.Title;
            book.Isbn = b.Isbn;
            book.PublishedOn = new DateOnly(b.Year, 1 + i % 12, 1 + i);
            book.Price = b.Price;
            book.Pages = b.Pages;
            book.InStock = i % 3 != 2;
            book.AuthorId = b.Author == 0 ? null : AuthorSeed.AuthorId(b.Author);
            book.Rating = b.Rating;
        }
        await session.CommitAsync(cancellationToken);
    }
}
