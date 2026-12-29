using System.Text.RegularExpressions;
using OpenOfx.Core.Models;
using OpenOfx.Core.Validation;

namespace OpenOfx.Core.Pdf.Parsers.Itau;

/// <summary>
/// Parser for Itaú checking account PDF statements.
/// Line-pattern heuristics adapted with attribution from gesleyelois/convert_pdf_to_ofx (MIT License),
/// enhanced with daily balance detection and multiline description continuation.
/// </summary>
public sealed partial class ItauCheckingPdfParser : IBankPdfParser
{
    public BankParserInfo Info => new(
        "itau-checking",
        "341",
        "Itaú",
        StatementKind.BankAccount,
        "Itaú — Conta Corrente");

    public int ScoreMatch(PdfLayoutDocument document)
    {
        var text = document.FullText;
        var score = 0;
        if (text.Contains("itau.com.br", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("ITAU SEGURO", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Itaú", StringComparison.OrdinalIgnoreCase)) score += 50;
        if (text.Contains("Extrato conta corrente", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Data Lançamentos Descrição Valor", StringComparison.OrdinalIgnoreCase)) score += 35;
        if (text.Contains("Uniclass", StringComparison.OrdinalIgnoreCase) || text.Contains("Personnalité", StringComparison.OrdinalIgnoreCase)) score += 15;
        if (text.Contains("Itaucard", StringComparison.OrdinalIgnoreCase) ||
            (text.Contains("Resumo da fatura", StringComparison.OrdinalIgnoreCase) && text.Contains("Vencimento", StringComparison.OrdinalIgnoreCase))) score -= 60;
        return Math.Clamp(score, 0, 100);
    }

    public ParseResult Parse(PdfLayoutDocument document)
    {
        var statement = new BankStatement
        {
            Kind = StatementKind.BankAccount,
            BankCode = "341",
            BankName = "Itaú",
            AccountType = AccountType.Checking
        };

        var year = GenericTablePdfParser.DetectYear(document.FullText) ?? DateTime.Now.Year;
        var agMatch = AgencyRegex().Match(document.FullText);
        if (agMatch.Success) statement.BranchId = agMatch.Groups[1].Value.Trim();
        var accMatch = AccountRegex().Match(document.FullText);
        if (accMatch.Success) statement.AccountId = accMatch.Groups[1].Value.Trim();

        var dailyBalances = new List<(DateOnly Date, decimal Balance)>();
        var inTable = false;
        var hasExplicitHeader = document.FullText.Contains("Data Lançamentos Descrição", StringComparison.OrdinalIgnoreCase);

        foreach (var line in document.AllLines)
        {
            var text = line.Text.Trim();
            if (string.IsNullOrWhiteSpace(text)) continue;

            if (text.StartsWith("Posição consolidada", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Limites", StringComparison.OrdinalIgnoreCase))
            {
                inTable = false;
                continue;
            }

            if (text.Contains("Data Lançamentos Descrição", StringComparison.OrdinalIgnoreCase))
            {
                inTable = true;
                continue;
            }

            if (hasExplicitHeader && !inTable) continue;

            // Check balance-only line: "02/12/2026 7,29"
            var balMatch = BalanceOnlyLineRegex().Match(text);
            if (balMatch.Success &&
                BrazilianNumberParser.TryParseDate(balMatch.Groups["date"].Value, out var balDate, year) &&
                BrazilianNumberParser.TryParseAmount(balMatch.Groups["amount"].Value, out var balVal))
            {
                dailyBalances.Add((balDate, balVal));
                continue;
            }

            var match = ItauLineRegex().Match(text);
            if (match.Success &&
                BrazilianNumberParser.TryParseDate(match.Groups["date"].Value, out var date, year) &&
                BrazilianNumberParser.TryParseAmount(match.Groups["amount"].Value, out var amount))
            {
                var desc = match.Groups["desc"].Value.Trim();
                var norm = BrazilianNumberParser.RemoveDiacritics(desc).ToUpperInvariant();

                if (norm.Contains("SALDO ANTERIOR"))
                {
                    statement.OpeningBalance = amount;
                    continue;
                }
                if (norm.Contains("SALDO DO DIA") || norm.Contains("SALDO TOTAL") || norm is "SALDO FINAL" or "SALDO")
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
            else if (inTable && statement.Transactions.Count > 0 && !text.Contains("R$"))
            {
                // Continuation line of previous transaction memo (e.g., "DA SILVA")
                statement.Transactions[^1].Memo = $"{statement.Transactions[^1].Memo} {text}".Trim();
            }
        }

        if (statement.Transactions.Count > 1 &&
            statement.Transactions[0].DatePosted > statement.Transactions[^1].DatePosted)
        {
            statement.Transactions.Reverse();
        }

        if (dailyBalances.Count >= 2)
        {
            statement.OpeningBalance ??= dailyBalances.OrderBy(b => b.Date).First().Balance;
            statement.ClosingBalance ??= dailyBalances.OrderByDescending(b => b.Date).First().Balance;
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

    [GeneratedRegex(@"^(?<date>\d{2}/\d{2}(?:/\d{2,4})?)\s+(?<amount>-?\d{1,3}(?:\.\d{3})*,\d{2})$")]
    private static partial Regex BalanceOnlyLineRegex();

    [GeneratedRegex(@"^(?<date>\d{2}/\d{2}(?:/\d{2,4})?)\s+(?<desc>.+?)\s+(?<amount>-?\d{1,3}(?:\.\d{3})*,\d{2}-?)$")]
    private static partial Regex ItauLineRegex();

    [GeneratedRegex(@"ag[êe]ncia\s*:?\s*([0-9\-]+)", RegexOptions.IgnoreCase)]
    private static partial Regex AgencyRegex();

    [GeneratedRegex(@"conta\s*:?\s*([0-9\-]+)", RegexOptions.IgnoreCase)]
    private static partial Regex AccountRegex();
}
