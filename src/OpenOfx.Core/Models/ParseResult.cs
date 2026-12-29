namespace OpenOfx.Core.Models;

public sealed class ParseResult
{
    public BankStatement Statement { get; set; } = new();
    public ParseDiagnostics Diagnostics { get; set; } = new();
}

public sealed class ParseDiagnostics
{
    public string SourceFormat { get; set; } = string.Empty;
    public string? DetectedParser { get; set; }
    public int? DetectionConfidence { get; set; }
    public int PageCount { get; set; }
    public bool IsScannedImagePdf { get; set; }
    public bool UsedOcr { get; set; }
    public BalanceCheckResult BalanceCheck { get; set; } = new();
    public List<string> Warnings { get; set; } = [];
    public List<DuplicateGroup> PotentialDuplicates { get; set; } = [];
    public string? AnonymizedSkeleton { get; set; }
}

public sealed class BalanceCheckResult
{
    public bool CanValidate { get; set; }
    public bool IsBalanced { get; set; }
    public decimal? ExpectedClosingBalance { get; set; }
    public decimal? CalculatedClosingBalance { get; set; }
    public decimal? Difference { get; set; }
}

public sealed class DuplicateGroup
{
    public DateOnly DatePosted { get; set; }
    public decimal Amount { get; set; }
    public string Memo { get; set; } = string.Empty;
    public List<string> TransactionIds { get; set; } = [];
}
