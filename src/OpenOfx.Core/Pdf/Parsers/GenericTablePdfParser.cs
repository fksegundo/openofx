using System.Text.RegularExpressions;
using OpenOfx.Core.Models;
using OpenOfx.Core.Validation;

namespace OpenOfx.Core.Pdf.Parsers;

public sealed partial class GenericTablePdfParser : IBankPdfParser
{
    public BankParserInfo Info => new(
        "generic",
        "000",
        "Genérico (Auto)",
        StatementKind.BankAccount,
        "Genérico — Detecção Heurística");

    public int ScoreMatch(PdfLayoutDocument document) => document.TotalWords > 0 ? 10 : 0;

    public ParseResult Parse(PdfLayoutDocument document)
    {
        var statement = new BankStatement
        {
            Kind = StatementKind.BankAccount,
            BankCode = "000",
            BankName = "Extrato Genérico"
        };

        var warnings = new List<string>
        {
            "Layout não reconhecido especificamente; utilizado parser heurístico genérico. Revise os lançamentos antes de exportar."
        };

        var fallbackYear = DetectYear(document.FullText) ?? DateTime.Now.Year;
        var lineIdx = 0;

        foreach (var line in document.AllLines)
        {
            lineIdx++;
            var text = line.Text.Trim();
            if (string.IsNullOrWhiteSpace(text)) continue;

            var match = GenericLineRegex().Match(text);
            if (!match.Success) continue;

            var dateRaw = match.Groups["date"].Value;
            var desc = match.Groups["desc"].Value.Trim();
            var amountRaw = match.Groups["amount"].Value.Trim();

            if (!BrazilianNumberParser.TryParseDate(dateRaw, out var date, fallbackYear))
                continue;

            if (!BrazilianNumberParser.TryParseAmount(amountRaw, out var amount))
                continue;

            var descNorm = BrazilianNumberParser.RemoveDiacritics(desc).ToUpperInvariant();
            if (descNorm.Contains("SALDO ANTERIOR"))
            {
                statement.OpeningBalance = amount;
                continue;
            }
            if (descNorm is "SALDO DO DIA" or "S A L D O" or "SALDO" or "SALDO FINAL" or "SALDO ATUAL")
            {
                statement.ClosingBalance = amount;
                continue;
            }

            statement.Transactions.Add(new Transaction
            {
                DatePosted = date,
                Amount = amount,
                Memo = desc,
                Type = amount >= 0 ? TransactionType.Credit : TransactionType.Debit,
                SourcePage = line.PageNumber,
                SourceLine = lineIdx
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
                DetectionConfidence = 30,
                PageCount = document.PageCount,
                IsScannedImagePdf = document.IsScannedImagePdf,
                BalanceCheck = BalanceValidator.Validate(statement),
                Warnings = warnings,
                PotentialDuplicates = DuplicateDetector.Detect(statement),
                AnonymizedSkeleton = DiagnosticSanitizer.BuildSkeleton(document.AllLines.Select(l => l.Text))
            }
        };
    }

    internal static int? DetectYear(string fullText)
    {
        var match = YearRegex().Match(fullText);
        if (match.Success && int.TryParse(match.Groups[1].Value, out var year))
            return year;
        return null;
    }

    [GeneratedRegex(@"^(?<date>\d{2}/\d{2}(?:/\d{2,4})?)\s+(?<desc>.+?)\s+(?<amount>[+-]?\s*(?:R\$\s*)?\d{1,3}(?:\.\d{3})*,\d{2}\s*(?:\([+-]\)|[DCdc]|-)?)$")]
    private static partial Regex GenericLineRegex();

    [GeneratedRegex(@"\b(20[1-3]\d)\b")]
    private static partial Regex YearRegex();
}
