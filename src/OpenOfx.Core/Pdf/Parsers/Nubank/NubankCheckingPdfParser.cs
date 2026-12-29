using System.Text.RegularExpressions;
using OpenOfx.Core.Models;
using OpenOfx.Core.Validation;

namespace OpenOfx.Core.Pdf.Parsers.Nubank;

public sealed partial class NubankCheckingPdfParser : IBankPdfParser
{
    public BankParserInfo Info => new(
        "nubank-checking",
        "260",
        "Nubank",
        StatementKind.BankAccount,
        "Nubank — Conta Corrente");

    public int ScoreMatch(PdfLayoutDocument document)
    {
        var text = document.FullText;
        var score = 0;
        if (text.Contains("Nu Pagamentos", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Nu Financeira", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("nubank.com.br", StringComparison.OrdinalIgnoreCase)) score += 55;
        if (text.Contains("Movimentações", StringComparison.OrdinalIgnoreCase) &&
            text.Contains("Total de entradas", StringComparison.OrdinalIgnoreCase)) score += 45;
        if (text.Contains("Esta é a sua fatura", StringComparison.OrdinalIgnoreCase)) score -= 60;
        return Math.Clamp(score, 0, 100);
    }

    public ParseResult Parse(PdfLayoutDocument document)
    {
        var statement = new BankStatement
        {
            Kind = StatementKind.BankAccount,
            BankCode = "260",
            BankName = "Nubank",
            AccountType = AccountType.Checking
        };

        var full = document.FullText;
        var agMatch = AgencyRegex().Match(full);
        if (agMatch.Success) statement.BranchId = agMatch.Groups[1].Value.Trim();
        var accMatch = AccountRegex().Match(full);
        if (accMatch.Success) statement.AccountId = accMatch.Groups[1].Value.Trim();

        var openMatch = OpenBalRegex().Match(full);
        if (openMatch.Success && BrazilianNumberParser.TryParseAmount(openMatch.Groups[1].Value, out var openBal))
            statement.OpeningBalance = openBal;
        var closeMatch = CloseBalRegex().Match(full);
        if (closeMatch.Success && BrazilianNumberParser.TryParseAmount(closeMatch.Groups[1].Value, out var closeBal))
            statement.ClosingBalance = closeBal;

        var inMovs = false;
        DateOnly? currentDate = null;
        var currentIsDebit = false;

        foreach (var line in document.AllLines)
        {
            var text = line.Text.Trim();
            if (string.IsNullOrWhiteSpace(text)) continue;

            if (text.StartsWith("O saldo líquido corresponde", StringComparison.OrdinalIgnoreCase))
            {
                inMovs = false;
                continue;
            }

            if (text.Equals("Movimentações", StringComparison.OrdinalIgnoreCase))
            {
                inMovs = true;
                continue;
            }

            if (!inMovs) continue;

            if (text.StartsWith("Tem alguma dúvida?", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Caso a solução", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("metropolitanas)", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("disponíveis em", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Nu Financeira", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Investimento ", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("CNPJ:", StringComparison.OrdinalIgnoreCase))
                continue;

            // Skip page headers repeated on page 2+
            if (text.Contains("VALORES EM R$", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("CPF ", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Extrato gerado", StringComparison.OrdinalIgnoreCase))
                continue;

            var dayInMatch = DayEntradasRegex().Match(text);
            if (dayInMatch.Success && BrazilianNumberParser.TryParseDate(dayInMatch.Groups["date"].Value, out var dIn))
            {
                currentDate = dIn;
                currentIsDebit = false;
                continue;
            }

            var dayOutMatch = DaySaidasRegex().Match(text);
            if (dayOutMatch.Success)
            {
                if (dayOutMatch.Groups["date"].Success && BrazilianNumberParser.TryParseDate(dayOutMatch.Groups["date"].Value, out var dOut))
                    currentDate = dOut;
                currentIsDebit = true;
                continue;
            }

            if (!currentDate.HasValue) continue;

            var txMatch = NubankTxRegex().Match(text);
            if (txMatch.Success && BrazilianNumberParser.TryParseAmount(txMatch.Groups["amount"].Value, out var rawAmt))
            {
                var desc = txMatch.Groups["desc"].Value.Trim();
                var amount = currentIsDebit ? -Math.Abs(rawAmt) : Math.Abs(rawAmt);
                statement.Transactions.Add(new Transaction
                {
                    DatePosted = currentDate.Value,
                    Amount = amount,
                    Memo = desc,
                    Type = desc.Contains("Pix", StringComparison.OrdinalIgnoreCase)
                        ? TransactionType.Pix
                        : (amount >= 0 ? TransactionType.Credit : TransactionType.Debit),
                    SourcePage = line.PageNumber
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

    [GeneratedRegex(@"^(?<date>\d{1,2}\s+[A-ZÇ]{3}\s+\d{4})\s+Total\s+de\s+entradas", RegexOptions.IgnoreCase)]
    private static partial Regex DayEntradasRegex();

    [GeneratedRegex(@"^(?:(?<date>\d{1,2}\s+[A-ZÇ]{3}\s+\d{4})\s+)?Total\s+de\s+sa[ií]das", RegexOptions.IgnoreCase)]
    private static partial Regex DaySaidasRegex();

    [GeneratedRegex(@"^(?<desc>.+?)\s+(?<amount>\d{1,3}(?:\.\d{3})*,\d{2})$")]
    private static partial Regex NubankTxRegex();

    [GeneratedRegex(@"Saldo\s+inicial\s+([+-]?\d{1,3}(?:\.\d{3})*,\d{2})", RegexOptions.IgnoreCase)]
    private static partial Regex OpenBalRegex();

    [GeneratedRegex(@"Saldo\s+final\s+do\s+per[ií]odo\s+([+-]?\d{1,3}(?:\.\d{3})*,\d{2})", RegexOptions.IgnoreCase)]
    private static partial Regex CloseBalRegex();

    [GeneratedRegex(@"Ag[êe]ncia\s+(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex AgencyRegex();

    [GeneratedRegex(@"Conta\s*\n?\s*([0-9\-]+)", RegexOptions.IgnoreCase)]
    private static partial Regex AccountRegex();
}
