namespace Keel.Runtime.Import;

/// <summary>
/// Hard limits of an import file, enforced while reading (never trusting declared sizes). Values come from <c>Keel:Import:*</c>.
/// </summary>
public sealed record ImportLimits
{
    /// <summary>Upload size (413 <c>import.tooLarge</c>).</summary>
    public long MaxBytes { get; init; } = 10 * 1024 * 1024;
    /// <summary>Data rows (header excluded).</summary>
    public int MaxRows { get; init; } = 10_000;
    /// <summary>Rows of an all-or-nothing commit (one transaction).</summary>
    public int MaxAtomicRows { get; init; } = 5_000;
    public int MaxColumns { get; init; } = 100;
    /// <summary>Characters per cell (Excel's limit).</summary>
    public int MaxCellChars { get; init; } = 32_767;
    /// <summary>XLSX: entries in the ZIP archive.</summary>
    public int MaxZipEntries { get; init; } = 1_000;
    /// <summary>XLSX: inflated bytes of one part (counted while inflating).</summary>
    public long MaxPartBytes { get; init; } = 64L * 1024 * 1024;
    /// <summary>XLSX: inflated bytes of all parts read together.</summary>
    public long MaxUncompressedBytes { get; init; } = 200L * 1024 * 1024;
    /// <summary>XLSX: declared uncompressed / compressed size of a part.</summary>
    public int MaxCompressionRatio { get; init; } = 200;
    public int MaxSharedStrings { get; init; } = 1_000_000;
    /// <summary>XLSX: characters of all shared strings together (the memory bound).</summary>
    public long MaxSharedStringChars { get; init; } = 20_000_000;
    /// <summary>Distinct values per reference column resolved by display or key.</summary>
    public int MaxReferenceValues { get; init; } = 5_000;

    public static ImportLimits Default { get; } = new();
}
