namespace Keel;

/// <summary>
/// The currency of a money member comes from the row: <c>[Currency(nameof(CurrencyCode))] public decimal Amount { get; set; }</c> names a
/// <c>string</c> member of the same entity holding an ISO 4217 code (<c>EUR</c>, <c>USD</c>, <c>TRY</c>). Lists, detail views and the
/// number editor show each row's amount in its own currency; an empty or unknown code shows a plain number. Implies
/// <c>[Member(Format = "currency")]</c>; not combined with <c>Unit</c>, <c>percent</c> or a fixed <c>currency:XXX</c>. Values are
/// stored unchanged (no conversion). Problems are generator errors KEEL078 (the code member) and KEEL079 (the money member).
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class CurrencyAttribute(string member) : Attribute
{
    /// <summary>Name of the string member holding the ISO 4217 code.</summary>
    public string Member { get; } = member;
}
