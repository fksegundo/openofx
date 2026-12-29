using System.Text.RegularExpressions;
using OpenOfx.Core.Models;
using OpenOfx.Core.Validation;

namespace OpenOfx.Core.Pdf.Parsers.MercadoPago;

/// <summary>
/// Parser for Mercado Pago account PDF statements.
/// Line-joining and regex patterns adapted with attribution from gesleyelois/convert_pdf_to_ofx (MIT License).
/// </summary>
public sealed partial class MercadoPagoPdfParser : IBankPdfParser
{
    public BankParserInfo Info => new(
        "mercadopago-checking",
        "323",
        "Mercado Pago",
        StatementKind.BankAccount,
        "Mercado Pago — Conta Digital");

    public int ScoreMatch(PdfLayoutDocument document)
    {
        var text = document.FullText;
        var score = 0;
        if (text.Contains("Mercado Pago", StringComparison.OrdinalIgnoreCase)) score += 55;
        if (text.Contains("DETALHE DOS MOVIMENTOS", StringComparison.OrdinalIgnoreCase)) score += 35;
        if (text.Contains("EXTRATO DE CONTA", StringComparison.OrdinalIgnoreCase) && DashDateMoneyRegex().IsMatch(text)) score += 25;
        return Math.Min(score, 100);
    }

    public ParseResult Parse(PdfLayoutDocument document)
    {
        var statement = new BankStatement
        {
            Kind = StatementKind.BankAccount,
            BankCode = "323",
            BankName = "Mercado Pago",
            AccountType = AccountType.Checking
        };

        var lines = document.AllLines
            .Select(l => (l.PageNumber, Text: l.Text.Trim()))
            .Where(l => !string.IsNullOrWhiteSpace(l.Text))
            .ToList();

        foreach (var (_, text) in lines)
        {
            var openMatch = OpeningBalRegex().Match(text);
            if (openMatch.Success && BrazilianNumberParser.TryParseAmount(openMatch.Groups[1].Value, out var openBal))
                statement.OpeningBalance = openBal;

            var closeMatch = ClosingBalRegex().Match(text);
            if (closeMatch.Success && BrazilianNumberParser.TryParseAmount(closeMatch.Groups[1].Value, out var closeBal))
                statement.ClosingBalance = closeBal;
        }

        var logicalLines = new List<(int Page, string Text)>();
        for (var i = 0; i < lines.Count; i++)
        {
            var (page, line) = lines[i];
            if (IsHeaderLine(line)) continue;

            if (DashDateMoneyRegex().IsMatch(line))
            {
                logicalLines.Add((page, line));
            }
            else if (MoneyOnlyRegex().IsMatch(line) && !StartsWithDashDateRegex().IsMatch(line))
            {
                if (logicalLines.Count > 0)
                {
                    var prev = logicalLines[^1];
                    logicalLines[^1] = (prev.Page, prev.Text + " " + line);
                }
            }
            else if (!StartsWithDashDateRegex().IsMatch(line) &&
                     !MoneyOnlyRegex().IsMatch(line) &&
                     !line.StartsWith("1/", StringComparison.Ordinal) &&
                     !line.StartsWith("Data Descrição", StringComparison.OrdinalIgnoreCase) &&
                     i + 1 < lines.Count &&
                     DashDateMoneyRegex().IsMatch(lines[i + 1].Text))
            {
                logicalLines.Add((lines[i + 1].PageNumber, line + " " + lines[i + 1].Text));
                i++;
            }
        }

        foreach (var (page, line) in logicalLines)
        {
            var match = MpTxRegex().Match(line);
            if (!match.Success) continue;

            if (!BrazilianNumberParser.TryParseDate(match.Groups["date"].Value, out var date))
                continue;
            if (!BrazilianNumberParser.TryParseAmount(match.Groups["amount"].Value, out var amount))
                continue;

            var desc = match.Groups["desc"].Value.Trim();
            var refId = match.Groups["id"].Value.Trim();

            statement.Transactions.Add(new Transaction
            {
                DatePosted = date,
                Amount = amount,
                Memo = desc,
                RefNum = string.IsNullOrWhiteSpace(refId) ? null : refId,
                Type = desc.Contains("PIX", StringComparison.OrdinalIgnoreCase)
                    ? TransactionType.Pix
                    : (amount >= 0 ? TransactionType.Credit : TransactionType.Debit),
                SourcePage = page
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

    private static bool IsHeaderLine(string line) =>
        line.StartsWith("Data Descrição", StringComparison.OrdinalIgnoreCase) ||
        line.StartsWith("EXTRATO DE CONTA", StringComparison.OrdinalIgnoreCase) ||
        line.StartsWith("CPF/CNPJ:", StringComparison.OrdinalIgnoreCase) ||
        line.StartsWith("Período:", StringComparison.OrdinalIgnoreCase) ||
        line.StartsWith("Periodo:", StringComparison.OrdinalIgnoreCase) ||
        line.StartsWith("Entradas:", StringComparison.OrdinalIgnoreCase) ||
        line.StartsWith("Saídas:", StringComparison.OrdinalIgnoreCase) ||
        line.StartsWith("Saidas:", StringComparison.OrdinalIgnoreCase) ||
        line.StartsWith("Saldo inicial:", StringComparison.OrdinalIgnoreCase) ||
        line.StartsWith("Saldo final:", StringComparison.OrdinalIgnoreCase) ||
        line.StartsWith("DETALHE DOS MOVIMENTOS", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"\d{2}-\d{2}-\d{4}.*R\$\s*-?[\d.,]+")]
    private static partial Regex DashDateMoneyRegex();

    [GeneratedRegex(@"^\d{2}-\d{2}-\d{4}")]
    private static partial Regex StartsWithDashDateRegex();

    [GeneratedRegex(@"R\$\s*-?[\d.,]+")]
    private static partial Regex MoneyOnlyRegex();

    [GeneratedRegex(@"(?<date>\d{2}-\d{2}-\d{4})\s+(?<desc>.+?)\s+(?<id>\d{5,})\s+R\$\s*(?<amount>-?[\d.,]+)")]
    private static partial Regex MpTxRegex();

    [GeneratedRegex(@"Saldo\s+inicial:\s*R\$\s*(-?[\d.,]+)", RegexOptions.IgnoreCase)]
    private static partial Regex OpeningBalRegex();

    [GeneratedRegex(@"Saldo\s+final:\s*R\$\s*(-?[\d.,]+)", RegexOptions.IgnoreCase)]
    private static partial Regex ClosingBalRegex();
}
