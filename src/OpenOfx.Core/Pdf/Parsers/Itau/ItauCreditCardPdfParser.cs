using System.Text.RegularExpressions;
using OpenOfx.Core.Models;
using OpenOfx.Core.Validation;

namespace OpenOfx.Core.Pdf.Parsers.Itau;

public sealed partial class ItauCreditCardPdfParser : IBankPdfParser
{
    public BankParserInfo Info => new(
        "itau-card",
        "341",
        "Itaú",
        StatementKind.CreditCard,
        "Itaú — Fatura Cartão (Itaucard)");

    public int ScoreMatch(PdfLayoutDocument document)
    {
        var text = document.FullText;
        var score = 0;
        if (text.Contains("Itaucard", StringComparison.OrdinalIgnoreCase)) score += 65;
        else if (text.Contains("Itaú", StringComparison.OrdinalIgnoreCase) || text.Contains("Itau", StringComparison.OrdinalIgnoreCase) || text.Contains("Resumo da fatura em R$", StringComparison.OrdinalIgnoreCase)) score += 40;
        if (text.Contains("Total desta fatura", StringComparison.OrdinalIgnoreCase) && text.Contains("Vencimento", StringComparison.OrdinalIgnoreCase)) score += 40;
        return Math.Min(score, 100);
    }

    public ParseResult Parse(PdfLayoutDocument document)
    {
        var statement = new BankStatement
        {
            Kind = StatementKind.CreditCard,
            BankCode = "341",
            BankName = "Itaú",
            AccountType = AccountType.CreditLine
        };

        var full = document.FullText;
        var year = GenericTablePdfParser.DetectYear(full) ?? DateTime.Now.Year;

        var totalMatch = TotalRegex().Match(full);
        if (totalMatch.Success && BrazilianNumberParser.TryParseAmount(totalMatch.Groups[1].Value, out var tot))
            statement.InvoiceTotal = Math.Abs(tot);

        var dueMatch = DueDateRegex().Match(full);
        if (dueMatch.Success && BrazilianNumberParser.TryParseDate(dueMatch.Groups[1].Value, out var dueDate))
            statement.InvoiceDueDate = dueDate;

        var cardMatch = CardDigitsRegex().Match(full);
        if (cardMatch.Success) statement.AccountId = cardMatch.Groups[1].Value;

        foreach (var line in document.AllLines)
        {
            var match = CardRegex().Match(line.Text.Trim());
            if (!match.Success) continue;

            if (!BrazilianNumberParser.TryParseDate(match.Groups["date"].Value, out var date, year))
                continue;
            if (!BrazilianNumberParser.TryParseAmount(match.Groups["amount"].Value, out var rawAmount))
                continue;

            var desc = match.Groups["desc"].Value.Trim();
            if (desc.Contains("TOTAL", StringComparison.OrdinalIgnoreCase) || desc.Contains("SALDO ANTERIOR", StringComparison.OrdinalIgnoreCase))
                continue;

            var isCredit = desc.Contains("PAGAMENTO", StringComparison.OrdinalIgnoreCase) ||
                           desc.Contains("ESTORNO", StringComparison.OrdinalIgnoreCase) ||
                           rawAmount < 0;
            var amount = isCredit ? Math.Abs(rawAmount) : -Math.Abs(rawAmount);

            statement.Transactions.Add(new Transaction
            {
                DatePosted = date,
                Amount = amount,
                Memo = desc,
                Type = isCredit ? TransactionType.Payment : TransactionType.Debit,
                SourcePage = line.PageNumber
            });
        }

        FitIdGenerator.EnsureFitIds(statement);
        if (statement.Transactions.Count > 0)
        {
            statement.PeriodStart = statement.Transactions.Min(t => t.DatePosted);
            statement.PeriodEnd = statement.Transactions.Max(t => t.DatePosted);
        }

        return new ParseResult
        {
            Statement = statement,
            Diagnostics = new ParseDiagnostics
            {
                SourceFormat = "PDF",
                DetectedParser = Info.DisplayName,
                DetectionConfidence = ScoreMatch(document),
                PageCount = document.PageCount,
                IsScannedImagePdf = document.IsScannedImagePdf,
                BalanceCheck = BalanceValidator.Validate(statement),
                PotentialDuplicates = DuplicateDetector.Detect(statement),
                AnonymizedSkeleton = DiagnosticSanitizer.BuildSkeleton(document.AllLines.Select(l => l.Text))
            }
        };
    }

    [GeneratedRegex(@"^(?<date>\d{2}/\d{2}(?:/\d{2,4})?)\s+(?<desc>.+?)\s+(?:R\$\s*)?(?<amount>-?\d{1,3}(?:\.\d{3})*,\d{2})$")]
    private static partial Regex CardRegex();

    [GeneratedRegex(@"Total\s+desta\s+fatura\s+(?:R\$\s*)?(\d{1,3}(?:\.\d{3})*,\d{2})", RegexOptions.IgnoreCase)]
    private static partial Regex TotalRegex();

    [GeneratedRegex(@"Vencimento:\s*(\d{2}/\d{2}/\d{4})", RegexOptions.IgnoreCase)]
    private static partial Regex DueDateRegex();

    [GeneratedRegex(@"XXXX\.XXXX\.(\d{4})")]
    private static partial Regex CardDigitsRegex();
}
