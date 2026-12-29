using ClosedXML.Excel;
using OpenOfx.Core.Models;
using OpenOfx.Core.Validation;

namespace OpenOfx.Core.Tabular;

public sealed class XlsxStatementReader
{
    public ParseResult Read(Stream stream)
    {
        using var workbook = new XLWorkbook(stream);
        var ws = workbook.Worksheets.FirstOrDefault()
                 ?? throw new FormatException("A planilha XLSX não possui abas.");

        var range = ws.RangeUsed()
                    ?? throw new FormatException("A planilha XLSX está vazia.");

        var firstRow = range.FirstRow();
        var colCount = range.ColumnCount();
        var headers = new string[colCount];
        for (var c = 1; c <= colCount; c++)
            headers[c - 1] = firstRow.Cell(c).GetString().Trim();

        var dateIdx = FindColumn(headers, ["data", "date", "dia"]);
        var descIdx = FindColumn(headers, ["descrição", "descricao", "lançamento", "lancamento", "histórico", "historico", "memo", "description"]);
        var typeIdx = FindColumn(headers, ["tipo", "movimentação", "movimentacao", "type"]);
        var amountIdx = FindColumn(headers, ["valor", "amount", "quantia"]);
        var docIdx = FindColumn(headers, ["documento", "doc", "checknum", "n° documento", "nosso número", "nosso numero"]);
        var fitIdIdx = FindColumn(headers, ["fitid", "id"]);
        var balBeforeIdx = FindColumn(headers, ["saldo antes"]);
        var balAfterIdx = FindColumn(headers, ["saldo depois"]);
        var originIdx = FindColumn(headers, ["origem instituição", "origem instituicao", "origem"]);
        var destIdx = FindColumn(headers, ["destino instituição", "destino instituicao", "destino"]);

        if (dateIdx < 0 || amountIdx < 0)
            throw new FormatException("Não foi possível identificar as colunas de Data e Valor na planilha XLSX.");

        var statement = new BankStatement();
        var warnings = new List<string>();
        var isStone = headers.Any(h => h.Equals("Saldo antes", StringComparison.OrdinalIgnoreCase)) &&
                      headers.Any(h => h.Equals("Movimentação", StringComparison.OrdinalIgnoreCase));
        if (isStone)
        {
            statement.BankCode = "197";
            statement.BankName = "Stone";
        }

        var rowSnapshots = new List<(DateOnly Date, decimal? Before, decimal? After)>();

        foreach (var row in range.RowsUsed().Skip(1))
        {
            var rowNum = row.RowNumber();
            var dateCell = row.Cell(dateIdx + 1);
            var amountCell = row.Cell(amountIdx + 1);
            var desc = descIdx >= 0 ? row.Cell(descIdx + 1).GetString().Trim() : string.Empty;
            var typeStr = typeIdx >= 0 ? row.Cell(typeIdx + 1).GetString().Trim() : string.Empty;
            var doc = docIdx >= 0 ? row.Cell(docIdx + 1).GetString().Trim() : string.Empty;
            var fitId = fitIdIdx >= 0 ? row.Cell(fitIdIdx + 1).GetString().Trim() : string.Empty;

            if (dateCell.IsEmpty() && string.IsNullOrWhiteSpace(desc) && amountCell.IsEmpty())
                continue;

            var descNorm = BrazilianNumberParser.RemoveDiacritics(desc).ToUpperInvariant();
            if (descNorm.Contains("SALDO ANTERIOR") && TryReadDecimal(amountCell, out var openBal))
            {
                statement.OpeningBalance = openBal;
                continue;
            }
            if (descNorm is "SALDO DO DIA" or "S A L D O" or "SALDO FINAL" or "SALDO" && TryReadDecimal(amountCell, out var closeBal))
            {
                statement.ClosingBalance = closeBal;
                continue;
            }

            if (!TryReadDate(dateCell, out var date))
            {
                warnings.Add($"Linha {rowNum} ignorada: data inválida.");
                continue;
            }

            if (!TryReadDecimal(amountCell, out var amount))
            {
                warnings.Add($"Linha {rowNum} ignorada: valor inválido.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(desc))
            {
                var counterparty = amount < 0
                    ? (destIdx >= 0 ? row.Cell(destIdx + 1).GetString().Trim() : string.Empty)
                    : (originIdx >= 0 ? row.Cell(originIdx + 1).GetString().Trim() : string.Empty);
                desc = string.IsNullOrWhiteSpace(counterparty) || counterparty.Equals("Desconhecido", StringComparison.OrdinalIgnoreCase)
                    ? typeStr
                    : $"{typeStr} - {counterparty}";
            }

            decimal? before = balBeforeIdx >= 0 && TryReadDecimal(row.Cell(balBeforeIdx + 1), out var bVal) ? bVal : null;
            decimal? after = balAfterIdx >= 0 && TryReadDecimal(row.Cell(balAfterIdx + 1), out var aVal) ? aVal : null;
            rowSnapshots.Add((date, before, after));

            statement.Transactions.Add(new Transaction
            {
                FitId = fitId,
                DatePosted = date,
                Amount = amount,
                Memo = desc,
                CheckNum = string.IsNullOrWhiteSpace(doc) ? null : doc,
                Type = desc.Contains("PIX", StringComparison.OrdinalIgnoreCase)
                    ? TransactionType.Pix
                    : (amount >= 0 ? TransactionType.Credit : TransactionType.Debit),
                SourceLine = rowNum
            });
        }

        if (isStone && rowSnapshots.Count > 0)
        {
            // Stone exports newest first
            statement.OpeningBalance ??= rowSnapshots[^1].Before;
            statement.ClosingBalance ??= rowSnapshots[0].After;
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
                SourceFormat = "XLSX",
                DetectedParser = isStone ? "XLSX (Stone)" : "XLSX (Planilha)",
                DetectionConfidence = isStone ? 95 : 90,
                BalanceCheck = BalanceValidator.Validate(statement),
                Warnings = warnings,
                PotentialDuplicates = DuplicateDetector.Detect(statement),
                AnonymizedSkeleton = DiagnosticSanitizer.BuildSkeleton(new[] { string.Join(" | ", headers) }.Concat(statement.Transactions.Take(10).Select(tx => $"{tx.DatePosted:dd/MM/yyyy} | {tx.Memo} | {tx.Amount:F2}")), 15)
            }
        };
    }

    private static bool TryReadDate(IXLCell cell, out DateOnly date)
    {
        if (cell.DataType == XLDataType.DateTime)
        {
            date = DateOnly.FromDateTime(cell.GetDateTime());
            return true;
        }
        return BrazilianNumberParser.TryParseDate(cell.GetString(), out date);
    }

    private static bool TryReadDecimal(IXLCell cell, out decimal value)
    {
        if (cell.DataType == XLDataType.Number)
        {
            value = Math.Round((decimal)cell.GetDouble(), 2);
            return true;
        }
        return BrazilianNumberParser.TryParseAmount(cell.GetString(), out value);
    }

    private static int FindColumn(string[] headers, string[] candidates)
    {
        for (var i = 0; i < headers.Length; i++)
        {
            var normalized = BrazilianNumberParser.RemoveDiacritics(headers[i]).Trim().ToLowerInvariant();
            if (candidates.Any(c => normalized == BrazilianNumberParser.RemoveDiacritics(c).ToLowerInvariant()))
                return i;
        }
        for (var i = 0; i < headers.Length; i++)
        {
            var normalized = BrazilianNumberParser.RemoveDiacritics(headers[i]).Trim().ToLowerInvariant();
            if (candidates.Any(c => normalized.Contains(BrazilianNumberParser.RemoveDiacritics(c).ToLowerInvariant())))
                return i;
        }
        return -1;
    }
}
