using System.Text.RegularExpressions;
using OpenOfx.Core.Models;
using OpenOfx.Core.Validation;

namespace OpenOfx.Core.Pdf.Parsers.MercadoPago;

public sealed partial class MercadoPagoCreditCardPdfParser : IBankPdfParser
{
    public BankParserInfo Info => new(
        "mercadopago-card",
        "323",
        "Mercado Pago",
        StatementKind.CreditCard,
        "Mercado Pago — Fatura Cartão de Crédito");

    public int ScoreMatch(PdfLayoutDocument document)
    {
        var text = document.FullText;
        var score = 0;
        if (text.Contains("Mercado Pago", StringComparison.OrdinalIgnoreCase)) score += 50;
        if (text.Contains("Detalhes de consumo", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Movimentações na fatura", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Movimentacoes na fatura", StringComparison.OrdinalIgnoreCase)) score += 45;
        return Math.Min(score, 100);
    }

    public ParseResult Parse(PdfLayoutDocument document)
    {
        var statement = new BankStatement
        {
            Kind = StatementKind.CreditCard,
            BankCode = "323",
            BankName = "Mercado Pago",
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

        var inDetails = false;
        foreach (var line in document.AllLines)
        {
            var text = line.Text.Trim();
            if (string.IsNullOrWhiteSpace(text)) continue;

            if (text.Contains("Detalhes de consumo", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("Movimentações na fatura", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("Movimentacoes na fatura", StringComparison.OrdinalIgnoreCase))
            {
                inDetails = true;
                continue;
            }
            if (text.StartsWith("Parcele a fatura", StringComparison.OrdinalIgnoreCase))
            {
                inDetails = false;
                continue;
            }
            if (!inDetails) continue;

            var match = MpCardTxRegex().Match(text);
            if (!match.Success) continue;

            if (!BrazilianNumberParser.TryParseDate(match.Groups["date"].Value, out var date, year))
                continue;
            if (!BrazilianNumberParser.TryParseAmount(match.Groups["amount"].Value, out var rawAmount))
                continue;

            var desc = match.Groups["desc"].Value.Trim();
            if (desc.StartsWith("Pagamento da fatura", StringComparison.OrdinalIgnoreCase))
                continue;

            var isCredit = desc.Contains("Estorno", StringComparison.OrdinalIgnoreCase) || rawAmount < 0;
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

    [GeneratedRegex(@"^(?<date>\d{1,2}/\d{1,2})\s+(?<desc>.+?)\s+(?:[-\u2212]?\s*(?:R\$|RS)\s*)?(?<amount>-?\d{1,3}(?:\.\d{3})*,\d{2})$", RegexOptions.IgnoreCase)]
    private static partial Regex MpCardTxRegex();

    [GeneratedRegex(@"(?:^|\n)\s*Total\s+(?:R\$|RS)\s*(\d{1,3}(?:\.\d{3})*,\d{2})", RegexOptions.IgnoreCase)]
    private static partial Regex TotalRegex();

    [GeneratedRegex(@"Vencimento:\s*(\d{2}/\d{2}/\d{4})", RegexOptions.IgnoreCase)]
    private static partial Regex DueDateRegex();

    [GeneratedRegex(@"\*{4,}(\d{4})")]
    private static partial Regex CardDigitsRegex();
}
