using OpenOfx.Core.Models;

namespace OpenOfx.Core.Validation;

public static class DuplicateDetector
{
    public static List<DuplicateGroup> Detect(BankStatement statement)
    {
        return statement.Transactions
            .GroupBy(t => (t.DatePosted, t.Amount, Memo: (t.Memo ?? string.Empty).Trim().ToUpperInvariant()))
            .Where(g => g.Count() > 1)
            .Select(g => new DuplicateGroup
            {
                DatePosted = g.Key.DatePosted,
                Amount = g.Key.Amount,
                Memo = g.First().Memo,
                TransactionIds = g.Select(x => x.Id).ToList()
            })
            .ToList();
    }
}
