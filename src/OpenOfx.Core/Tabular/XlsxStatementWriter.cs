using ClosedXML.Excel;
using OpenOfx.Core.Models;
using OpenOfx.Core.Validation;

namespace OpenOfx.Core.Tabular;

public sealed class XlsxStatementWriter
{
    public byte[] Write(BankStatement statement, XlsxExportOptions? options = null)
    {
        options ??= new XlsxExportOptions();
        FitIdGenerator.EnsureFitIds(statement);

        using var wb = new XLWorkbook();
        var sheetName = string.IsNullOrWhiteSpace(options.SheetName) ? "Extrato" : options.SheetName[..Math.Min(options.SheetName.Length, 31)];
        var ws = wb.Worksheets.Add(sheetName);

        var row = 1;
        // Header row
        ws.Cell(row, 1).Value = "Data";
        ws.Cell(row, 2).Value = "Tipo";
        ws.Cell(row, 3).Value = "Descrição";
        ws.Cell(row, 4).Value = "Documento";
        ws.Cell(row, 5).Value = "Valor";
        ws.Cell(row, 6).Value = "FITID";

        var headerRange = ws.Range(row, 1, row, 6);
        headerRange.Style.Font.Bold = true;
        headerRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#1E293B");
        headerRange.Style.Font.FontColor = XLColor.White;

        foreach (var tx in statement.Transactions)
        {
            row++;
            ws.Cell(row, 1).Value = tx.DatePosted.ToDateTime(TimeOnly.MinValue);
            ws.Cell(row, 1).Style.DateFormat.Format = "dd/MM/yyyy";
            ws.Cell(row, 2).Value = tx.Amount >= 0 ? "Entrada" : "Saída";
            ws.Cell(row, 3).Value = tx.Memo;
            ws.Cell(row, 4).Value = tx.CheckNum ?? tx.RefNum ?? string.Empty;
            ws.Cell(row, 5).Value = (double)tx.Amount;
            ws.Cell(row, 5).Style.NumberFormat.Format = "#,##0.00;[Red]-#,##0.00";
            ws.Cell(row, 6).Value = tx.FitId;
        }

        if (options.IncludeSummary)
        {
            row += 2;
            ws.Cell(row, 1).Value = "Resumo";
            ws.Cell(row, 1).Style.Font.Bold = true;

            row++;
            ws.Cell(row, 1).Value = "Total Entradas";
            ws.Cell(row, 2).Value = (double)statement.TotalCredits;
            ws.Cell(row, 2).Style.NumberFormat.Format = "#,##0.00";

            row++;
            ws.Cell(row, 1).Value = "Total Saídas";
            ws.Cell(row, 2).Value = (double)statement.TotalDebits;
            ws.Cell(row, 2).Style.NumberFormat.Format = "#,##0.00;[Red]-#,##0.00";

            row++;
            ws.Cell(row, 1).Value = "Movimentação Líquida";
            ws.Cell(row, 2).Value = (double)statement.NetMovement;
            ws.Cell(row, 2).Style.NumberFormat.Format = "#,##0.00;[Red]-#,##0.00";
            ws.Cell(row, 2).Style.Font.Bold = true;
        }

        ws.Columns().AdjustToContents();

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }
}
