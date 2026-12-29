using System.Text.RegularExpressions;
using OpenOfx.Core.Models;
using OpenOfx.Core.Validation;

namespace OpenOfx.Core.Pdf.Parsers.Santander;

public sealed partial class SantanderCreditCardPdfParser : IBankPdfParser
{
    public BankParserInfo Info => new(
        "santander-card",
        "033",
        "Santander",
        StatementKind.CreditCard,
        "Santander — Fatura Cartão de Crédito");

    public int ScoreMatch(PdfLayoutDocument document)
    {
        var text = document.FullText;
        var score = 0;
        if (text.Contains("Santander", StringComparison.OrdinalIgnoreCase) || text.Contains("esfera.com.vc", StringComparison.OrdinalIgnoreCase)) score += 50;
        if (text.Contains("Detalhamento da Fatura", StringComparison.OrdinalIgnoreCase)) score += 35;
        if (text.Contains("Fatura", StringComparison.OrdinalIgnoreCase) && text.Contains("Vencimento", StringComparison.OrdinalIgnoreCase)) score += 20;
        return Math.Min(score, 100);
    }

    public ParseResult Parse(PdfLayoutDocument document)
    {
        var statement = new BankStatement
        {
            Kind = StatementKind.CreditCard,
            BankCode = "033",
            BankName = "Santander",
            AccountType = AccountType.CreditLine
        };

        var full = document.FullText;
        var year = GenericTablePdfParser.DetectYear(full) ?? DateTime.Now.Year;
        var cardMatch = CardDigitsRegex().Match(full);
        if (cardMatch.Success) statement.AccountId = cardMatch.Groups[1].Value;

        var totalMatch = PagamentoTotalRegex().Match(full);
        if (totalMatch.Success && BrazilianNumberParser.TryParseAmount(totalMatch.Groups[1].Value, out var tot))
            statement.InvoiceTotal = Math.Abs(tot);

        var dueMatch = DueDateRegex().Match(full);
        if (dueMatch.Success && BrazilianNumberParser.TryParseDate(dueMatch.Groups[1].Value, out var dueDate))
            statement.InvoiceDueDate = dueDate;

        foreach (var page in document.Pages)
        {
            var midX = page.Width * 0.48;
            var leftWords = page.Lines.SelectMany(l => l.Words).Where(w => w.Left < midX).ToList();
            var rightWords = page.Lines.SelectMany(l => l.Words).Where(w => w.Left >= midX).ToList();

            foreach (var colLines in new[] { RebuildLines(leftWords), RebuildLines(rightWords) })
            {
                foreach (var text in colLines)
                {
                    var match = SantanderCardTxRegex().Match(text);
                    if (!match.Success) continue;

                    if (!BrazilianNumberParser.TryParseDate(match.Groups["date"].Value, out var date, year))
                        continue;
                    if (!BrazilianNumberParser.TryParseAmount(match.Groups["amount"].Value, out var rawAmount))
                        continue;

                    var desc = match.Groups["desc"].Value.Trim();
                    if (ShouldIgnore(desc)) continue;

                    var isCredit = desc.Contains("ESTORNO", StringComparison.OrdinalIgnoreCase) ||
                                   desc.Contains("CREDITO", StringComparison.OrdinalIgnoreCase) ||
                                   rawAmount < 0;
                    var amount = isCredit ? Math.Abs(rawAmount) : -Math.Abs(rawAmount);

                    statement.Transactions.Add(new Transaction
                    {
                        DatePosted = date,
                        Amount = amount,
                        Memo = desc,
                        Type = isCredit ? TransactionType.Credit : TransactionType.Debit,
                        SourcePage = page.PageNumber
                    });
                }
            }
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

    private static List<string> RebuildLines(List<PdfLayoutWord> words)
    {
        var grouped = new List<(double Y, List<PdfLayoutWord> Words)>();
        foreach (var w in words.OrderByDescending(x => x.Bottom).ThenBy(x => x.Left))
        {
            var existing = grouped.FirstOrDefault(g => Math.Abs(g.Y - w.Bottom) <= 3.5);
            if (existing.Words is not null) existing.Words.Add(w);
            else grouped.Add((w.Bottom, [w]));
        }

        var result = new List<string>(grouped.Count);
        foreach (var g in grouped.OrderByDescending(x => x.Y))
        {
            g.Words.Sort((a, b) => a.Left.CompareTo(b.Left));
            result.Add(string.Join(" ", g.Words.Select(w => w.Text)).Trim());
        }
        return result;
    }

    private static bool ShouldIgnore(string desc)
    {
        var u = desc.ToUpperInvariant();
        return u.Contains("VALOR TOTAL") || u.Contains("SALDO ANTERIOR") || u.Contains("SUBTOTAL") ||
               u.Contains("PAGAMENTO DE FATURA");
    }

    [GeneratedRegex(@"^(?:\d\s+)?(?<date>\d{2}/\d{2})\s+(?<desc>.+?)\s+(?<amount>-?\d{1,3}(?:\.\d{3})*,\d{2})$")]
    private static partial Regex SantanderCardTxRegex();

    [GeneratedRegex(@"XXXX\s+XXXX\s+(\d{4})")]
    private static partial Regex CardDigitsRegex();

    [GeneratedRegex(@"Pagamento\s+Total\s+R\$\s*(\d{1,3}(?:\.\d{3})*,\d{2})", RegexOptions.IgnoreCase)]
    private static partial Regex PagamentoTotalRegex();

    [GeneratedRegex(@"R\$\s*\d{1,3}(?:\.\d{3})*,\d{2}\s+(\d{2}/\d{2}/\d{4})\s+R\$")]
    private static partial Regex DueDateRegex();
}
