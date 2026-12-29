using System.Text.RegularExpressions;
using OpenOfx.Core.Models;
using OpenOfx.Core.Validation;

namespace OpenOfx.Core.Pdf.Parsers.Nubank;

public sealed partial class NubankCreditCardPdfParser : IBankPdfParser
{
    public BankParserInfo Info => new(
        "nubank-card",
        "260",
        "Nubank",
        StatementKind.CreditCard,
        "Nubank — Fatura Cartão de Crédito");

    public int ScoreMatch(PdfLayoutDocument document)
    {
        var text = document.FullText;
        var score = 0;
        if (text.Contains("Esta é a sua fatura", StringComparison.OrdinalIgnoreCase)) score += 60;
        if (text.Contains("TRANSAÇÕES DE", StringComparison.OrdinalIgnoreCase) || text.Contains("NuPay", StringComparison.OrdinalIgnoreCase)) score += 35;
        if (text.Contains("nubank.com.br", StringComparison.OrdinalIgnoreCase) || text.Contains("Nu Pagamentos", StringComparison.OrdinalIgnoreCase)) score += 20;
        return Math.Min(score, 100);
    }

    public ParseResult Parse(PdfLayoutDocument document)
    {
        var statement = new BankStatement
        {
            Kind = StatementKind.CreditCard,
            BankCode = "260",
            BankName = "Nubank",
            AccountType = AccountType.CreditLine
        };

        var full = document.FullText;
        var year = GenericTablePdfParser.DetectYear(full) ?? DateTime.Now.Year;

        var totalMatch = TotalRegex().Match(full);
        if (totalMatch.Success && BrazilianNumberParser.TryParseAmount(totalMatch.Groups[1].Value, out var tot))
            statement.InvoiceTotal = Math.Abs(tot);

        var dueMatch = DueDateRegex().Match(full);
        if (dueMatch.Success && BrazilianNumberParser.TryParseDate(dueMatch.Groups[1].Value, out var dueDate, year))
            statement.InvoiceDueDate = dueDate;

        var inTx = false;
        foreach (var line in document.AllLines)
        {
            var text = line.Text.Trim();
            if (string.IsNullOrWhiteSpace(text)) continue;

            if (text.StartsWith("TRANSAÇÕES DE", StringComparison.OrdinalIgnoreCase))
            {
                inTx = true;
                continue;
            }
            if (!inTx) continue;

            if (text.StartsWith("FATURA ", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Conversão:", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("BRL ", StringComparison.OrdinalIgnoreCase))
                continue;

            var match = NuCardTxRegex().Match(text);
            if (!match.Success) continue;

            if (!BrazilianNumberParser.TryParseDate(match.Groups["date"].Value, out var date, year))
                continue;
            if (!BrazilianNumberParser.TryParseAmount(match.Groups["amount"].Value, out var rawAmount))
                continue;

            var desc = match.Groups["desc"].Value.Trim();
            // Skip prior-invoice payment settlement line (not part of current invoice spending)
            if (desc.StartsWith("Pagamento em ", StringComparison.OrdinalIgnoreCase))
                continue;

            var isCredit = desc.Contains("Estorno", StringComparison.OrdinalIgnoreCase) ||
                           desc.Contains("Crédito", StringComparison.OrdinalIgnoreCase) ||
                           rawAmount < 0;
            var amount = isCredit ? Math.Abs(rawAmount) : -Math.Abs(rawAmount);

            statement.Transactions.Add(new Transaction
            {
                DatePosted = date,
                Amount = amount,
                Memo = desc,
                Type = isCredit ? TransactionType.Credit : TransactionType.Debit,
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

    // Matches ASCII '-', Unicode minus '−' (\u2212), or en-dash '–' (\u2013)
    [GeneratedRegex(@"^(?<date>\d{1,2}\s+[A-ZÇ]{3})\s+(?:[•\*\.]{2,6}\s*\d{4}\s+)?(?<desc>.+?)\s+(?<amount>[-\u2212\u2013]?\s*R\$\s*\d{1,3}(?:\.\d{3})*,\d{2})$", RegexOptions.IgnoreCase)]
    private static partial Regex NuCardTxRegex();

    [GeneratedRegex(@"fatura\s+no\s+valor\s+de\s+R\$\s*(\d{1,3}(?:\.\d{3})*,\d{2})", RegexOptions.IgnoreCase)]
    private static partial Regex TotalRegex();

    [GeneratedRegex(@"Data\s+de\s+vencimento:\s*(\d{1,2}\s+[A-ZÇ]{3}\s+\d{4})", RegexOptions.IgnoreCase)]
    private static partial Regex DueDateRegex();
}
