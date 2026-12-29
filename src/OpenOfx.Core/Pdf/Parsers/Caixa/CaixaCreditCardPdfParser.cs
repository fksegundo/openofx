using System.Text.RegularExpressions;
using OpenOfx.Core.Models;
using OpenOfx.Core.Validation;

namespace OpenOfx.Core.Pdf.Parsers.Caixa;

public sealed partial class CaixaCreditCardPdfParser : IBankPdfParser
{
    public BankParserInfo Info => new(
        "caixa-card",
        "104",
        "Caixa Econômica Federal",
        StatementKind.CreditCard,
        "Caixa — Fatura Cartão de Crédito");

    public int ScoreMatch(PdfLayoutDocument document)
    {
        var text = document.FullText;
        var score = 0;
        if (text.Contains("CARTÕES CAIXA", StringComparison.OrdinalIgnoreCase) || text.Contains("CARTOES CAIXA", StringComparison.OrdinalIgnoreCase)) score += 65;
        else if (text.Contains("caixa.gov.br/voce/cartoes", StringComparison.OrdinalIgnoreCase)) score += 65;
        else if (text.Contains("CAIXA", StringComparison.OrdinalIgnoreCase) && text.Contains("Demonstrativo", StringComparison.OrdinalIgnoreCase)) score += 50;
        if (text.Contains("VALOR TOTAL DESTA FATURA", StringComparison.OrdinalIgnoreCase)) score += 30;
        return Math.Min(score, 100);
    }

    public ParseResult Parse(PdfLayoutDocument document)
    {
        var statement = new BankStatement
        {
            Kind = StatementKind.CreditCard,
            BankCode = "104",
            BankName = "Caixa Econômica Federal",
            AccountType = AccountType.CreditLine
        };

        var full = document.FullText;
        var year = GenericTablePdfParser.DetectYear(full) ?? DateTime.Now.Year;

        var totalMatch = TotalInvoiceRegex().Match(full);
        if (totalMatch.Success && BrazilianNumberParser.TryParseAmount(totalMatch.Groups[1].Value, out var tot))
            statement.InvoiceTotal = Math.Abs(tot);

        var cardMatch = CardDigitsRegex().Match(full);
        if (cardMatch.Success) statement.AccountId = cardMatch.Groups[1].Value;

        var inDemo = false;
        foreach (var page in document.Pages)
        {
            var rightWords = page.Lines.SelectMany(l => l.Words).Where(w => w.Left >= page.Width * 0.30).ToList();
            var grouped = new List<(double Y, List<PdfLayoutWord> Words)>();
            foreach (var w in rightWords.OrderByDescending(x => x.Bottom).ThenBy(x => x.Left))
            {
                var existing = grouped.FirstOrDefault(g => Math.Abs(g.Y - w.Bottom) <= 2.5);
                if (existing.Words is not null) existing.Words.Add(w);
                else grouped.Add((w.Bottom, [w]));
            }

            foreach (var g in grouped.OrderByDescending(x => x.Y))
            {
                g.Words.Sort((a, b) => a.Left.CompareTo(b.Left));
                var text = string.Join(" ", g.Words.Select(w => w.Text)).Trim();

                if (text.Contains("Demonstrativo", StringComparison.OrdinalIgnoreCase))
                {
                    inDemo = true;
                    continue;
                }
                if (text.StartsWith("Legenda", StringComparison.OrdinalIgnoreCase) ||
                    text.StartsWith("Valor total desta fatura", StringComparison.OrdinalIgnoreCase))
                {
                    inDemo = false;
                    continue;
                }

                if (!inDemo) continue;

                var match = CaixaCardLineRegex().Match(text);
                if (!match.Success) continue;

                if (!BrazilianNumberParser.TryParseDate(match.Groups["date"].Value, out var date, year))
                    continue;
                if (!BrazilianNumberParser.TryParseAmount(match.Groups["amount"].Value, out var rawAmount))
                    continue;

                var desc = match.Groups["desc"].Value.Trim();
                if (desc.Contains("TOTAL DA FATURA ANTERIOR", StringComparison.OrdinalIgnoreCase))
                {
                    statement.OpeningBalance = -Math.Abs(rawAmount);
                    continue;
                }
                if (desc.StartsWith("Total", StringComparison.OrdinalIgnoreCase))
                    continue;

                var isCredit = match.Groups["amount"].Value.Trim().EndsWith("C", StringComparison.OrdinalIgnoreCase);
                var amount = isCredit ? Math.Abs(rawAmount) : -Math.Abs(rawAmount);

                statement.Transactions.Add(new Transaction
                {
                    DatePosted = date,
                    Amount = amount,
                    Memo = desc,
                    Type = isCredit ? TransactionType.Payment : TransactionType.Debit,
                    SourcePage = page.PageNumber
                });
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

    [GeneratedRegex(@"^(?<date>\d{2}/\d{2})\s+(?<desc>.+?)\s+(?<amount>\d{1,3}(?:\.\d{3})*,\d{2}\s*[CDcd])$")]
    private static partial Regex CaixaCardLineRegex();

    [GeneratedRegex(@"Valor\s+total\s+desta\s+fatura\s+(?:R\$\s*)?(\d{1,3}(?:\.\d{3})*,\d{2})", RegexOptions.IgnoreCase)]
    private static partial Regex TotalInvoiceRegex();

    [GeneratedRegex(@"Cart[ãa]o\s+(\d{4})", RegexOptions.IgnoreCase)]
    private static partial Regex CardDigitsRegex();
}
