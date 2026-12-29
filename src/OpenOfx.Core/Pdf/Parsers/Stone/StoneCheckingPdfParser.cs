using System.Text.RegularExpressions;
using OpenOfx.Core.Models;
using OpenOfx.Core.Validation;

namespace OpenOfx.Core.Pdf.Parsers.Stone;

public sealed partial class StoneCheckingPdfParser : IBankPdfParser
{
    public BankParserInfo Info => new(
        "stone-checking",
        "197",
        "Stone",
        StatementKind.BankAccount,
        "Stone — Conta Corrente");

    public int ScoreMatch(PdfLayoutDocument document)
    {
        var text = document.FullText;
        var score = 0;
        if (text.Contains("Stone Instituição de Pagamento", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("ouvidoria@stone.com.br", StringComparison.OrdinalIgnoreCase)) score += 70;
        if (text.Contains("DATA TIPO DESCRIÇÃO VALOR SALDO", StringComparison.OrdinalIgnoreCase)) score += 30;
        return Math.Min(score, 100);
    }

    public ParseResult Parse(PdfLayoutDocument document)
    {
        var statement = new BankStatement
        {
            Kind = StatementKind.BankAccount,
            BankCode = "197",
            BankName = "Stone",
            AccountType = AccountType.Checking
        };

        var accMatch = StoneAccountRegex().Match(document.FullText);
        if (accMatch.Success)
        {
            statement.BranchId = accMatch.Groups[1].Value.Trim();
            statement.AccountId = accMatch.Groups[2].Value.Trim();
        }

        var inTable = false;
        var anchors = new List<(int Page, double Y, DateOnly Date, string Kind, decimal Amount, decimal Balance, string InlineDesc, List<(double Y, string Text)> Extra)>();
        var floating = new List<PdfLayoutLine>();

        foreach (var page in document.Pages)
        {
            foreach (var line in page.Lines)
            {
                var text = line.Text.Trim();
                if (string.IsNullOrWhiteSpace(text)) continue;

                if (text.StartsWith("Informações do Comprovante", StringComparison.OrdinalIgnoreCase) ||
                    text.StartsWith("Ouvidoria", StringComparison.OrdinalIgnoreCase))
                {
                    inTable = false;
                    continue;
                }

                if (text.Contains("DATA TIPO DESCRIÇÃO VALOR", StringComparison.OrdinalIgnoreCase))
                {
                    inTable = true;
                    continue;
                }

                if (!inTable) continue;

                var match = StoneRowRegex().Match(text);
                if (match.Success &&
                    BrazilianNumberParser.TryParseDate(match.Groups["date"].Value, out var date) &&
                    BrazilianNumberParser.TryParseAmount(match.Groups["amount"].Value, out var rawAmt) &&
                    BrazilianNumberParser.TryParseAmount(match.Groups["balance"].Value, out var bal))
                {
                    var kind = match.Groups["kind"].Value.Trim();
                    var amount = kind.Equals("Saída", StringComparison.OrdinalIgnoreCase) || kind.Equals("Saida", StringComparison.OrdinalIgnoreCase)
                        ? -Math.Abs(rawAmt)
                        : Math.Abs(rawAmt);
                    anchors.Add((page.PageNumber, line.Y, date, kind, amount, bal, match.Groups["desc"].Value.Trim(), []));
                }
                else
                {
                    floating.Add(line);
                }
            }
        }

        foreach (var fl in floating)
        {
            var nearest = anchors
                .Where(a => a.Page == fl.PageNumber)
                .OrderBy(a => Math.Abs(a.Y - fl.Y))
                .FirstOrDefault();
            if (nearest.Extra is not null && Math.Abs(nearest.Y - fl.Y) <= 18.0)
                nearest.Extra.Add((fl.Y, fl.Text.Trim()));
        }

        foreach (var a in anchors)
        {
            var parts = new List<(double Y, string Text)>(a.Extra);
            if (!string.IsNullOrWhiteSpace(a.InlineDesc)) parts.Add((a.Y, a.InlineDesc));
            var memo = string.Join(" ", parts.OrderByDescending(p => p.Y).Select(p => p.Text)).Trim();
            if (string.IsNullOrWhiteSpace(memo)) memo = a.Kind;

            statement.Transactions.Add(new Transaction
            {
                DatePosted = a.Date,
                Amount = a.Amount,
                Memo = memo,
                Type = memo.Contains("Pix", StringComparison.OrdinalIgnoreCase)
                    ? TransactionType.Pix
                    : (a.Amount >= 0 ? TransactionType.Credit : TransactionType.Debit),
                SourcePage = a.Page
            });
        }

        // Stone lists newest first
        if (anchors.Count > 0)
        {
            statement.ClosingBalance = anchors[0].Balance;
            statement.OpeningBalance = anchors[^1].Balance - anchors[^1].Amount;
            statement.Transactions.Reverse();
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

    [GeneratedRegex(@"^(?<date>\d{2}/\d{2}/\d{2,4})\s+(?<kind>Entrada|Sa[ií]da)\s*(?<desc>.*?)\s+(?<amount>[+-]?\s*R\$\s*[\d\.,]+)\s+(?<balance>[+-]?\s*R\$\s*[\d\.,]+)$", RegexOptions.IgnoreCase)]
    private static partial Regex StoneRowRegex();

    [GeneratedRegex(@"Stone\s+Institui[çc][ãa]o\s+de\s+Pagamento\s+S\.A\.\s+(\d+)\s+([0-9\-]+)", RegexOptions.IgnoreCase)]
    private static partial Regex StoneAccountRegex();
}
