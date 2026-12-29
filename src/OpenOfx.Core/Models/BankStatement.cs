namespace OpenOfx.Core.Models;

public sealed class BankStatement
{
    public StatementKind Kind { get; set; } = StatementKind.BankAccount;
    public string BankCode { get; set; } = string.Empty;
    public string BankName { get; set; } = string.Empty;
    public string BranchId { get; set; } = string.Empty;
    public string AccountId { get; set; } = string.Empty;
    public AccountType AccountType { get; set; } = AccountType.Checking;
    public string Currency { get; set; } = "BRL";
    public DateOnly? PeriodStart { get; set; }
    public DateOnly? PeriodEnd { get; set; }
    public decimal? OpeningBalance { get; set; }
    public decimal? ClosingBalance { get; set; }
    public DateOnly? InvoiceDueDate { get; set; }
    public decimal? InvoiceTotal { get; set; }
    public List<Transaction> Transactions { get; set; } = [];

    public decimal TotalCredits => Transactions.Where(t => t.Amount > 0).Sum(t => t.Amount);
    public decimal TotalDebits => Transactions.Where(t => t.Amount < 0).Sum(t => t.Amount);
    public decimal NetMovement => Transactions.Sum(t => t.Amount);
}
