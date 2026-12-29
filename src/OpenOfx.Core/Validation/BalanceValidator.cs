using OpenOfx.Core.Models;

namespace OpenOfx.Core.Validation;

public static class BalanceValidator
{
    public static BalanceCheckResult Validate(BankStatement statement)
    {
        if (statement.Kind == StatementKind.CreditCard && statement.InvoiceTotal.HasValue)
        {
            var carriedOver = statement.OpeningBalance.HasValue ? Math.Abs(statement.OpeningBalance.Value) : 0m;
            var sum = carriedOver + statement.Transactions.Sum(t => -t.Amount);
            var diff = Math.Round(statement.InvoiceTotal.Value - sum, 2);
            return new BalanceCheckResult
            {
                CanValidate = true,
                IsBalanced = Math.Abs(diff) <= 0.01m,
                ExpectedClosingBalance = statement.InvoiceTotal.Value,
                CalculatedClosingBalance = Math.Round(sum, 2),
                Difference = diff
            };
        }

        if (statement.OpeningBalance.HasValue && statement.ClosingBalance.HasValue)
        {
            var calculated = Math.Round(statement.OpeningBalance.Value + statement.NetMovement, 2);
            var diff = Math.Round(statement.ClosingBalance.Value - calculated, 2);
            return new BalanceCheckResult
            {
                CanValidate = true,
                IsBalanced = Math.Abs(diff) <= 0.01m,
                ExpectedClosingBalance = statement.ClosingBalance.Value,
                CalculatedClosingBalance = calculated,
                Difference = diff
            };
        }

        return new BalanceCheckResult { CanValidate = false };
    }
}
