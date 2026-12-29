using System.Globalization;
using System.Text.RegularExpressions;
using OpenOfx.Core.Models;
using OpenOfx.Core.Validation;

namespace OpenOfx.Core.Pdf.Parsers.Caixa;

public sealed partial class CaixaCheckingPdfParser : IBankPdfParser
{
    public BankParserInfo Info => new(
        "caixa-checking",
        "104",
        "Caixa Econômica Federal",
        StatementKind.BankAccount,
        "Caixa — Conta Corrente / Poupança");

    public int ScoreMatch(PdfLayoutDocument document)
    {
        var text = document.FullText;
        var score = 0;
        if (text.Contains("CAIXA ECONÔMICA FEDERAL", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("CAIXA ECONOMICA FEDERAL", StringComparison.OrdinalIgnoreCase)) score += 55;
        else if (text.Contains("CAIXA", StringComparison.OrdinalIgnoreCase)) score += 30;
        if (text.Contains("Extrato por Período", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Extrato por periodo", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Extrato de Conta", StringComparison.OrdinalIgnoreCase)) score += 35;
        if (text.Contains("Data Mov.", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Nr. Doc", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("SALDO DIA", StringComparison.OrdinalIgnoreCase)) score += 20;
        if (text.Contains("Fatura", StringComparison.OrdinalIgnoreCase) && text.Contains("Cartões", StringComparison.OrdinalIgnoreCase)) score -= 45;
        return Math.Clamp(score, 0, 100);
    }

    public ParseResult Parse(PdfLayoutDocument document)
    {
        var statement = new BankStatement
        {
            Kind = StatementKind.BankAccount,
            BankCode = "104",
            BankName = "Caixa Econômica Federal",
            AccountType = AccountType.Checking
        };

        var year = GenericTablePdfParser.DetectYear(document.FullText) ?? DateTime.Now.Year;
        var accMatch = AccountRegex().Match(document.FullText);
        if (accMatch.Success) statement.AccountId = accMatch.Groups[1].Value.Trim();

        // Check standalone "SALDO ANTERIOR R$ 4.740,42 D" header line (Caixa App PDF)
        var openHeaderMatch = OpeningHeaderRegex().Match(document.FullText);
        if (openHeaderMatch.Success && TryParseCaixaAmount(openHeaderMatch.Groups[1].Value, out var headerOpen))
            statement.OpeningBalance = headerOpen;

        var dailyBalances = new List<(DateOnly Date, decimal Balance)>();

        foreach (var line in document.AllLines)
        {
            var text = line.Text.Trim();
            if (string.IsNullOrWhiteSpace(text)) continue;

            // Try Caixa App format first: "dd/MM/yyyy - HH:mm:ss <doc> <desc> <valor C|D> <saldo C|D>"
            var appMatch = CaixaAppLineRegex().Match(text);
            if (appMatch.Success &&
                BrazilianNumberParser.TryParseDate(appMatch.Groups["date"].Value, out var appDate, year))
            {
                var doc = appMatch.Groups["doc"].Value.Trim();
                var desc = appMatch.Groups["desc"].Value.Trim();
                var norm = BrazilianNumberParser.RemoveDiacritics(desc).ToUpperInvariant();
                var rawAmt = appMatch.Groups["amount"].Value.Trim();
                var rawBal = appMatch.Groups["balance"].Value.Trim();

                if (norm.Contains("SALDO DIA") || norm.Contains("SALDO DO DIA"))
                {
                    if (TryParseCaixaAmount(rawBal, out var dayBal))
                        dailyBalances.Add((appDate, dayBal));
                    continue;
                }

                if (!TryParseCaixaAmount(rawAmt, out var appAmount))
                    continue;

                statement.Transactions.Add(new Transaction
                {
                    DatePosted = appDate,
                    Amount = appAmount,
                    Memo = desc,
                    CheckNum = string.IsNullOrWhiteSpace(doc) ? null : doc,
                    Type = InferType(desc, appAmount),
                    SourcePage = line.PageNumber
                });
                continue;
            }

            // Classic Caixa Web format: "dd/MM/yyyy [doc?] <desc> <valor C|D> [saldo C|D]?"
            var match = CaixaWebLineRegex().Match(text);
            if (!match.Success) continue;

            if (!BrazilianNumberParser.TryParseDate(match.Groups["date"].Value, out var date, year))
                continue;
            if (!TryParseCaixaAmount(match.Groups["amount"].Value, out var amount))
                continue;

            var webDoc = match.Groups["doc"].Value.Trim();
            var webDesc = match.Groups["desc"].Value.Trim();
            var webNorm = BrazilianNumberParser.RemoveDiacritics(webDesc).ToUpperInvariant();

            if (webNorm.Contains("SALDO ANTERIOR") || webNorm.Contains("SALDO ANT"))
            {
                statement.OpeningBalance = amount;
                continue;
            }
            if (webNorm is "SALDO DIA" or "SALDO DO DIA" or "SALDO ATUAL" or "SALDO FINAL" or "SALDO")
            {
                statement.ClosingBalance = amount;
                continue;
            }

            statement.Transactions.Add(new Transaction
            {
                DatePosted = date,
                Amount = amount,
                Memo = webDesc,
                CheckNum = string.IsNullOrWhiteSpace(webDoc) ? null : webDoc,
                Type = InferType(webDesc, amount),
                SourcePage = line.PageNumber
            });
        }

        // Caixa App lists transactions in reverse chronological order; normalize to chronological order
        if (statement.Transactions.Count > 1 &&
            statement.Transactions[0].DatePosted > statement.Transactions[^1].DatePosted)
        {
            statement.Transactions.Reverse();
        }

        if (!statement.ClosingBalance.HasValue && dailyBalances.Count > 0)
        {
            statement.ClosingBalance = dailyBalances.OrderByDescending(b => b.Date).First().Balance;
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

    /// <summary>
    /// Parses Caixa amounts including OCR-tolerant fallback when comma is dropped (e.g. "2341D" -> -23.41, "4.38091D" -> -4380.91).
    /// </summary>
    private static bool TryParseCaixaAmount(string raw, out decimal value)
    {
        value = 0m;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var s = raw.Trim();
        // If it already contains a comma, standard BR parser handles it directly
        if (s.Contains(','))
            return BrazilianNumberParser.TryParseAmount(s, out value);

        // OCR dropped decimal comma before C/D suffix: extract digits and treat last 2 digits as cents
        var negative = s.EndsWith('D') || s.EndsWith('d') || s.StartsWith('-');
        var positive = s.EndsWith('C') || s.EndsWith('c');
        var digits = new string(s.Where(char.IsDigit).ToArray());
        if (digits.Length < 3)
            return BrazilianNumberParser.TryParseAmount(s, out value);

        if (!decimal.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var cents))
            return false;

        value = cents / 100m;
        if (negative) value = -Math.Abs(value);
        else if (positive) value = Math.Abs(value);
        return true;
    }

    private static TransactionType InferType(string desc, decimal amount)
    {
        if (desc.Contains("PIX", StringComparison.OrdinalIgnoreCase)) return TransactionType.Pix;
        if (desc.Contains("JUROS", StringComparison.OrdinalIgnoreCase)) return TransactionType.Interest;
        if (desc.Contains("IOF", StringComparison.OrdinalIgnoreCase) || desc.Contains("CESTA", StringComparison.OrdinalIgnoreCase) || desc.Contains("TARIFA", StringComparison.OrdinalIgnoreCase)) return TransactionType.Fee;
        if (desc.Contains("PAGAMENTO", StringComparison.OrdinalIgnoreCase)) return TransactionType.Payment;
        return amount >= 0 ? TransactionType.Credit : TransactionType.Debit;
    }

    [GeneratedRegex(@"SALDO\s+ANTERIOR\s+(?:R\$\s*)?([\d\.,]+\s*[CDcd])", RegexOptions.IgnoreCase)]
    private static partial Regex OpeningHeaderRegex();

    [GeneratedRegex(@"^(?<date>\d{2}/\d{2}/\d{4})\s*-\s*\d{2}:\d{2}:\d{2}\s+(?:(?<doc>\d{4,12})\s+)?(?<desc>.+?)\s+(?<amount>[0-9oO\.,]+\s*[CDcd])\s+(?<balance>[0-9oO\.,]+\s*[CDcd])$")]
    private static partial Regex CaixaAppLineRegex();

    [GeneratedRegex(@"^(?<date>\d{2}/\d{2}(?:/\d{2,4})?)\s+(?:(?<doc>\d{4,12})\s+)?(?<desc>.+?)\s+(?<amount>-?\d{1,3}(?:\.\d{3})*,\d{2}\s*[CDcd]?)(?:\s+\d{1,3}(?:\.\d{3})*,\d{2}\s*[CDcd])?$")]
    private static partial Regex CaixaWebLineRegex();

    [GeneratedRegex(@"Conta\s*:?\s*([0-9\.\-/]+)", RegexOptions.IgnoreCase)]
    private static partial Regex AccountRegex();
}
