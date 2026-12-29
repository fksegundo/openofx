using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using OpenOfx.Core.Models;

namespace OpenOfx.Core.Validation;

public static class FitIdGenerator
{
    public static void EnsureFitIds(BankStatement statement, bool overwriteExisting = false)
    {
        var occurrenceCounter = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var tx in statement.Transactions)
        {
            if (!overwriteExisting && !string.IsNullOrWhiteSpace(tx.FitId))
                continue;

            var normalizedMemo = NormalizeMemo(tx.Memo);
            var baseKey = string.Create(CultureInfo.InvariantCulture,
                $"{statement.BankCode}|{statement.AccountId}|{tx.DatePosted:yyyyMMdd}|{tx.Amount:F2}|{normalizedMemo}");

            occurrenceCounter.TryGetValue(baseKey, out var count);
            count++;
            occurrenceCounter[baseKey] = count;

            var fullKey = $"{baseKey}|{count}";
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(fullKey));
            tx.FitId = $"{tx.DatePosted:yyyyMMdd}{Convert.ToHexString(hash)[..16]}";
        }
    }

    private static string NormalizeMemo(string memo)
    {
        var clean = BrazilianNumberParser.RemoveDiacritics(memo ?? string.Empty).ToUpperInvariant().Trim();
        return string.Join(' ', clean.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}
