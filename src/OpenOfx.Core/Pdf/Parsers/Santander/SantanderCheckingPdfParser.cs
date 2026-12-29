using System.Text.RegularExpressions;
using OpenOfx.Core.Models;
using OpenOfx.Core.Validation;

namespace OpenOfx.Core.Pdf.Parsers.Santander;

public sealed partial class SantanderCheckingPdfParser : IBankPdfParser
{
    public BankParserInfo Info => new(
        "santander-checking",
        "033",
        "Santander",
        StatementKind.BankAccount,
        "Santander — Conta Corrente");

    public int ScoreMatch(PdfLayoutDocument document)
    {
        var text = document.FullText;
        var score = 0;
        if (text.Contains("Nu Pagamentos", StringComparison.OrdinalIgnoreCase) || text.Contains("Stone Instituição", StringComparison.OrdinalIgnoreCase)) return 0;
        if (text.Contains("Santander", StringComparison.OrdinalIgnoreCase)) score += 50;
        if (text.Contains("Extrato", StringComparison.OrdinalIgnoreCase) || text.Contains("Movimentação", StringComparison.OrdinalIgnoreCase)) score += 30;
        if (text.Contains("Conta Corrente", StringComparison.OrdinalIgnoreCase) || text.Contains("Agência", StringComparison.OrdinalIgnoreCase)) score += 20;
        if (text.Contains("Fatura", StringComparison.OrdinalIgnoreCase) && text.Contains("Cartão", StringComparison.OrdinalIgnoreCase)) score -= 45;
        return Math.Clamp(score, 0, 100);
    }

    public ParseResult Parse(PdfLayoutDocument document)
    {
        var statement = new BankStatement
        {
            Kind = StatementKind.BankAccount,
            BankCode = "033",
            BankName = "Santander",
            AccountType = AccountType.Checking
        };

        var year = GenericTablePdfParser.DetectYear(document.FullText) ?? DateTime.Now.Year;
        var agMatch = AgencyRegex().Match(document.FullText);
        if (agMatch.Success) statement.BranchId = agMatch.Groups[1].Value.Trim();
        var accMatch = AccountRegex().Match(document.FullText);
        if (accMatch.Success) statement.AccountId = accMatch.Groups[1].Value.Trim();

        foreach (var line in document.AllLines)
        {
            var text = line.Text.Trim();
            var match = SantanderLineRegex().Match(text);
            if (!match.Success) continue;

            if (!BrazilianNumberParser.TryParseDate(match.Groups["date"].Value, out var date, year))
                continue;
            if (!BrazilianNumberParser.TryParseAmount(match.Groups["amount"].Value, out var amount))
                continue;

            var desc = match.Groups["desc"].Value.Trim();
            var norm = BrazilianNumberParser.RemoveDiacritics(desc).ToUpperInvariant();

            if (norm.Contains("SALDO ANTERIOR"))
            {
                statement.OpeningBalance = amount;
                continue;
            }
            if (norm.StartsWith("SALDO EM") || norm is "SALDO DO DIA" or "SALDO FINAL" or "SALDO ATUAL" or "SALDO")
            {
                statement.ClosingBalance = amount;
                continue;
            }

            statement.Transactions.Add(new Transaction
            {
                DatePosted = date,
                Amount = amount,
                Memo = desc,
                Type = desc.Contains("PIX", StringComparison.OrdinalIgnoreCase)
                    ? TransactionType.Pix
                    : (amount >= 0 ? TransactionType.Credit : TransactionType.Debit),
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

    [GeneratedRegex(@"^(?<date>\d{2}/\d{2}(?:/\d{2,4})?)\s+(?<desc>.+?)\s+(?:R\$\s*)?(?<amount>-?\d{1,3}(?:\.\d{3})*,\d{2}\s*[DCdc-]?)(?:\s+-?\d{1,3}(?:\.\d{3})*,\d{2})?$")]
    private static partial Regex SantanderLineRegex();

    [GeneratedRegex(@"Ag[êe]ncia\s*:?\s*([0-9\-]+)", RegexOptions.IgnoreCase)]
    private static partial Regex AgencyRegex();

    [GeneratedRegex(@"Conta\s*(?:Corrente)?\s*:?\s*([0-9\-\.]+)", RegexOptions.IgnoreCase)]
    private static partial Regex AccountRegex();
}
