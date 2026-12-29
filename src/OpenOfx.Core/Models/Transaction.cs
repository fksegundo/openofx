namespace OpenOfx.Core.Models;

public sealed class Transaction
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string FitId { get; set; } = string.Empty;
    public DateOnly DatePosted { get; set; }
    public decimal Amount { get; set; }
    public TransactionType Type { get; set; } = TransactionType.Other;
    public string Memo { get; set; } = string.Empty;
    public string? Payee { get; set; }
    public string? CheckNum { get; set; }
    public string? RefNum { get; set; }
    public string? Category { get; set; }
    public int? SourcePage { get; set; }
    public int? SourceLine { get; set; }
}
