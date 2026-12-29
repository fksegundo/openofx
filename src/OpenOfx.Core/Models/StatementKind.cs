namespace OpenOfx.Core.Models;

public enum StatementKind
{
    BankAccount = 0,
    CreditCard = 1
}

public enum AccountType
{
    Checking = 0,
    Savings = 1,
    CreditLine = 2
}

public enum TransactionType
{
    Credit = 0,
    Debit = 1,
    Transfer = 2,
    Fee = 3,
    Interest = 4,
    Payment = 5,
    Pix = 6,
    Other = 7
}
