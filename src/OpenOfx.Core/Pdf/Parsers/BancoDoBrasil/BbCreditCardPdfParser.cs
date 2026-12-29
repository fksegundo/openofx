using System.Text.RegularExpressions;
using OpenOfx.Core.Models;
using OpenOfx.Core.Validation;

namespace OpenOfx.Core.Pdf.Parsers.BancoDoBrasil;

public sealed partial class BbCreditCardPdfParser : IBankPdfParser
{
    public BankParserInfo Info => new(
        "bb-card",
        "001",
        "Banco do Brasil",
        StatementKind.CreditCard,
        "Banco do Brasil — Fatura Cartão (Ourocard)");

    public int ScoreMatch(PdfLayoutDocument document)
    {
        var text = document.FullText;
        var score = 0;
        if (text.Contains("Ourocard", StringComparison.OrdinalIgnoreCase)) score += 60;
        if (text.Contains("Banco do Brasil", StringComparison.OrdinalIgnoreCase)) score += 20;
        if (text.Contains("Fatura", StringComparison.OrdinalIgnoreCase) && text.Contains("Vencimento", StringComparison.OrdinalIgnoreCase)) score += 25;
        return Math.Min(score, 100);
    }

    public ParseResult Parse(PdfLayoutDocument document)
    {
        var statement = new BankStatement
        {
            Kind = StatementKind.CreditCard,
            BankCode = "001",
            BankName = "Banco do Brasil",
            AccountType = AccountType.CreditLine
        };

        var year = GenericTablePdfParser.DetectYear(document.FullText) ?? DateTime.Now.Year;
        var totalMatch = TotalInvoiceRegex().Match(document.FullText);
        if (totalMatch.Success && BrazilianNumberParser.TryParseAmount(totalMatch.Groups[1].Value, out var total))
            statement.InvoiceTotal = Math.Abs(total);

        var dueMatch = DueDateRegex().Match(document.FullText);
        if (dueMatch.Success && BrazilianNumberParser.TryParseDate(dueMatch.Groups[1].Value, out var dueDate))
            statement.InvoiceDueDate = dueDate;

        foreach (var line in document.AllLines)
        {
            var text = line.Text.Trim();
            var match = CardTxRegex().Match(text);
            if (!match.Success) continue;

            if (!BrazilianNumberParser.TryParseDate(match.Groups["date"].Value, out var date, year))
                continue;
            if (!BrazilianNumberParser.TryParseAmount(match.Groups["amount"].Value, out var rawAmount))
                continue;

            var desc = match.Groups["desc"].Value.Trim();
            if (ShouldIgnore(desc)) continue;

            // On credit card invoices, purchases are usually positive numbers -> convert to negative (expense) in OFX
            var isPaymentOrCredit = desc.Contains("PAGAMENTO", StringComparison.OrdinalIgnoreCase) ||
                                    desc.Contains("ESTORNO", StringComparison.OrdinalIgnoreCase) ||
                                    rawAmount < 0;
            var amount = isPaymentOrCredit ? Math.Abs(rawAmount) : -Math.Abs(rawAmount);

            statement.Transactions.Add(new Transaction
            {
                DatePosted = date,
                Amount = amount,
                Memo = desc,
                Type = isPaymentOrCredit ? TransactionType.Payment : TransactionType.Debit,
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

    private static bool ShouldIgnore(string desc)
    {
        var u = desc.ToUpperInvariant();
        return u.Contains("SALDO ANTERIOR") || u.Contains("TOTAL DA FATURA") || u.Contains("SUBTOTAL");
    }

    [GeneratedRegex(@"^(?<date>\d{2}/\d{2}(?:/\d{2,4})?)\s+(?<desc>.+?)\s+(?:R\$\s*)?(?<amount>-?\d{1,3}(?:\.\d{3})*,\d{2})$")]
    private static partial Regex CardTxRegex();

    [GeneratedRegex(@"Total\s+da\s+fatura\s*:?\s*(?:R\$\s*)?(\d{1,3}(?:\.\d{3})*,\d{2})", RegexOptions.IgnoreCase)]
    private static partial Regex TotalInvoiceRegex();

    [GeneratedRegex(@"Vencimento\s*:?\s*(\d{2}/\d{2}/\d{4})", RegexOptions.IgnoreCase)]
    private static partial Regex DueDateRegex();
}
