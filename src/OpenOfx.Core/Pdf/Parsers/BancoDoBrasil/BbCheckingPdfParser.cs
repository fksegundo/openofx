using System.Text.RegularExpressions;
using OpenOfx.Core.Models;
using OpenOfx.Core.Validation;

namespace OpenOfx.Core.Pdf.Parsers.BancoDoBrasil;

public sealed partial class BbCheckingPdfParser : IBankPdfParser
{
    public BankParserInfo Info => new(
        "bb-checking",
        "001",
        "Banco do Brasil",
        StatementKind.BankAccount,
        "Banco do Brasil — Conta Corrente");

    public int ScoreMatch(PdfLayoutDocument document)
    {
        var text = document.FullText;
        var score = 0;
        if (text.Contains("Extrato de Conta Corrente", StringComparison.OrdinalIgnoreCase)) score += 35;
        if (text.Contains("Dia Lote Documento", StringComparison.OrdinalIgnoreCase)) score += 45;
        if (text.Contains("Banco do Brasil", StringComparison.OrdinalIgnoreCase) || text.Contains("BB ", StringComparison.OrdinalIgnoreCase)) score += 20;
        if (text.Contains("Saldo Anterior", StringComparison.OrdinalIgnoreCase) && (text.Contains("(-)") || text.Contains("(+)"))) score += 15;
        return Math.Min(score, 100);
    }

    public ParseResult Parse(PdfLayoutDocument document)
    {
        var statement = new BankStatement
        {
            Kind = StatementKind.BankAccount,
            BankCode = "001",
            BankName = "Banco do Brasil",
            AccountType = AccountType.Checking
        };

        var warnings = new List<string>();
        ExtractMetadata(document.FullText, statement);

        var inTransactionsSection = false;
        var currentPageAnchors = new List<AnchorRow>();
        var currentPageFloating = new List<PdfLayoutLine>();

        void FlushPage()
        {
            if (currentPageAnchors.Count == 0)
            {
                currentPageFloating.Clear();
                return;
            }

            // Attach floating description lines (which BB renders vertically centered above/below the anchor line)
            foreach (var fl in currentPageFloating)
            {
                var nearest = currentPageAnchors
                    .Where(a => !a.IsBalanceRow)
                    .OrderBy(a => Math.Abs(a.Y - fl.Y))
                    .FirstOrDefault();

                if (nearest is not null && Math.Abs(nearest.Y - fl.Y) <= 16.0)
                {
                    nearest.ExtraFragments.Add((fl.Y, fl.Text.Trim()));
                }
            }

            foreach (var anchor in currentPageAnchors)
            {
                if (anchor.IsOpeningBalance)
                {
                    statement.OpeningBalance = anchor.Amount;
                    continue;
                }
                if (anchor.IsClosingBalance)
                {
                    statement.ClosingBalance = anchor.Amount;
                    continue;
                }
                if (anchor.IsBalanceRow)
                {
                    continue;
                }

                // Combine fragments from top to bottom (descending Y)
                var parts = new List<(double Y, string Text)>();
                parts.AddRange(anchor.ExtraFragments);
                if (!string.IsNullOrWhiteSpace(anchor.InlineDescription))
                    parts.Add((anchor.Y, anchor.InlineDescription));

                var orderedParts = parts
                    .OrderByDescending(p => p.Y)
                    .Select(p => p.Text.Trim())
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .ToList();

                var memo = orderedParts.Count > 1
                    ? $"{orderedParts[0]} - {string.Join(" ", orderedParts.Skip(1))}"
                    : (orderedParts.FirstOrDefault() ?? "Lançamento BB");

                statement.Transactions.Add(new Transaction
                {
                    DatePosted = anchor.Date,
                    Amount = anchor.Amount,
                    Memo = memo,
                    CheckNum = string.IsNullOrWhiteSpace(anchor.Document) ? null : anchor.Document,
                    Type = InferType(memo, anchor.Amount),
                    SourcePage = anchor.PageNumber
                });
            }

            currentPageAnchors.Clear();
            currentPageFloating.Clear();
        }

        foreach (var page in document.Pages)
        {
            foreach (var line in page.Lines)
            {
                var text = line.Text.Trim();
                if (string.IsNullOrWhiteSpace(text)) continue;

                if (text.StartsWith("Informações Adicionais", StringComparison.OrdinalIgnoreCase) ||
                    text.StartsWith("Informacoes Adicionais", StringComparison.OrdinalIgnoreCase))
                {
                    inTransactionsSection = false;
                    break;
                }

                if (text.Contains("Dia Lote Documento", StringComparison.OrdinalIgnoreCase))
                {
                    inTransactionsSection = true;
                    continue;
                }

                if (!inTransactionsSection) continue;

                // Skip repeated page headers
                if (text.StartsWith("Extrato de Conta", StringComparison.OrdinalIgnoreCase) ||
                    text.StartsWith("Cliente:", StringComparison.OrdinalIgnoreCase) ||
                    text.StartsWith("Período:", StringComparison.OrdinalIgnoreCase) ||
                    text.StartsWith("Lançamentos", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var anchorMatch = BbAnchorLineRegex().Match(text);
                if (anchorMatch.Success &&
                    BrazilianNumberParser.TryParseDate(anchorMatch.Groups["date"].Value, out var date) &&
                    BrazilianNumberParser.TryParseAmount(anchorMatch.Groups["amount"].Value, out var amount))
                {
                    var middle = anchorMatch.Groups["middle"].Value.Trim();
                    var normMiddle = BrazilianNumberParser.RemoveDiacritics(middle).ToUpperInvariant();

                    var isOpening = normMiddle.Contains("SALDO ANTERIOR");
                    var isClosing = normMiddle.Contains("S A L D O") || normMiddle == "SALDO";
                    var isDaily = normMiddle.Contains("SALDO DO DIA");

                    var doc = string.Empty;
                    var inlineDesc = middle;

                    if (!isOpening && !isClosing && !isDaily)
                    {
                        var loteDocMatch = LoteDocRegex().Match(middle);
                        if (loteDocMatch.Success)
                        {
                            doc = loteDocMatch.Groups["doc"].Value.Trim();
                            inlineDesc = loteDocMatch.Groups["rest"].Value.Trim();
                        }
                    }

                    currentPageAnchors.Add(new AnchorRow
                    {
                        PageNumber = page.PageNumber,
                        Y = line.Y,
                        Date = date,
                        Amount = amount,
                        Document = doc,
                        InlineDescription = inlineDesc,
                        IsOpeningBalance = isOpening,
                        IsClosingBalance = isClosing,
                        IsBalanceRow = isOpening || isClosing || isDaily
                    });
                }
                else
                {
                    currentPageFloating.Add(line);
                }
            }

            FlushPage();
        }

        FitIdGenerator.EnsureFitIds(statement);
        if (statement.Transactions.Count > 0)
        {
            statement.PeriodStart ??= statement.Transactions.Min(t => t.DatePosted);
            statement.PeriodEnd ??= statement.Transactions.Max(t => t.DatePosted);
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
                Warnings = warnings,
                PotentialDuplicates = DuplicateDetector.Detect(statement),
                AnonymizedSkeleton = DiagnosticSanitizer.BuildSkeleton(document.AllLines.Select(l => l.Text))
            }
        };
    }

    private static void ExtractMetadata(string text, BankStatement statement)
    {
        var agMatch = AgencyRegex().Match(text);
        if (agMatch.Success) statement.BranchId = agMatch.Groups[1].Value.Trim();

        var accMatch = AccountRegex().Match(text);
        if (accMatch.Success) statement.AccountId = accMatch.Groups[1].Value.Trim();
    }

    private static TransactionType InferType(string memo, decimal amount)
    {
        if (memo.Contains("PIX", StringComparison.OrdinalIgnoreCase)) return TransactionType.Pix;
        if (memo.Contains("JUROS", StringComparison.OrdinalIgnoreCase)) return TransactionType.Interest;
        if (memo.Contains("I.O.F", StringComparison.OrdinalIgnoreCase) || memo.Contains("IOF", StringComparison.OrdinalIgnoreCase) || memo.Contains("TARIFA", StringComparison.OrdinalIgnoreCase)) return TransactionType.Fee;
        if (memo.Contains("PAGAMENTO", StringComparison.OrdinalIgnoreCase)) return TransactionType.Payment;
        return amount >= 0 ? TransactionType.Credit : TransactionType.Debit;
    }

    private sealed class AnchorRow
    {
        public int PageNumber { get; init; }
        public double Y { get; init; }
        public DateOnly Date { get; init; }
        public decimal Amount { get; init; }
        public string Document { get; init; } = string.Empty;
        public string InlineDescription { get; init; } = string.Empty;
        public bool IsOpeningBalance { get; init; }
        public bool IsClosingBalance { get; init; }
        public bool IsBalanceRow { get; init; }
        public List<(double Y, string Text)> ExtraFragments { get; } = [];
    }

    [GeneratedRegex(@"^(?<date>\d{2}/\d{2}/\d{4})\s+(?<middle>.+?)\s+(?<amount>\d{1,3}(?:\.\d{3})*,\d{2}\s*\([+-]\))$")]
    private static partial Regex BbAnchorLineRegex();

    [GeneratedRegex(@"^(?<lote>\d{4,6})\s+(?<doc>\d[\d\.\-]*)\s*(?<rest>.*)$")]
    private static partial Regex LoteDocRegex();

    [GeneratedRegex(@"Ag[êe]ncia:\s*([0-9\-Xx]+)", RegexOptions.IgnoreCase)]
    private static partial Regex AgencyRegex();

    [GeneratedRegex(@"Conta:\s*([0-9\-Xx]+)", RegexOptions.IgnoreCase)]
    private static partial Regex AccountRegex();
}
