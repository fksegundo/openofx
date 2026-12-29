using System.Globalization;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using OpenOfx.Core.Models;

namespace OpenOfx.Core.Pdf;

public sealed class PdfStatementWriter
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public byte[] Write(BankStatement statement, PdfExportOptions? options = null)
    {
        EmbeddedFontResolver.EnsureRegistered();
        options ??= new PdfExportOptions();

        var doc = new Document();
        doc.Info.Title = options.CustomTitle ?? "Extrato Bancário — OpenOFX";
        doc.Info.Author = "OpenOFX";

        var normal = doc.Styles[StyleNames.Normal]!;
        normal.Font.Name = "OpenOfxSans";
        normal.Font.Size = 9;
        normal.Font.Color = Colors.Black;

        var section = doc.AddSection();
        section.PageSetup.PageFormat = PageFormat.A4;
        section.PageSetup.TopMargin = Unit.FromCentimeter(1.5);
        section.PageSetup.BottomMargin = Unit.FromCentimeter(1.5);
        section.PageSetup.LeftMargin = Unit.FromCentimeter(1.5);
        section.PageSetup.RightMargin = Unit.FromCentimeter(1.5);

        // Header
        var title = section.AddParagraph(options.CustomTitle ??
            (statement.Kind == StatementKind.CreditCard ? "Fatura de Cartão de Crédito" : "Extrato de Conta Bancária"));
        title.Format.Font.Size = 15;
        title.Format.Font.Bold = true;
        title.Format.Font.Color = Color.FromRgb(15, 23, 42);
        title.Format.SpaceAfter = 4;

        var bankLabel = string.IsNullOrWhiteSpace(statement.BankName) ? "Instituição não informada" : statement.BankName;
        if (!string.IsNullOrWhiteSpace(statement.BankCode))
            bankLabel += $" ({statement.BankCode})";

        var metaParts = new List<string> { $"Banco: {bankLabel}" };
        if (!string.IsNullOrWhiteSpace(statement.BranchId))
            metaParts.Add($"Agência: {statement.BranchId}");
        if (!string.IsNullOrWhiteSpace(statement.AccountId))
            metaParts.Add(statement.Kind == StatementKind.CreditCard ? $"Cartão: {statement.AccountId}" : $"Conta: {statement.AccountId}");
        if (statement.PeriodStart.HasValue && statement.PeriodEnd.HasValue)
            metaParts.Add($"Período: {statement.PeriodStart:dd/MM/yyyy} a {statement.PeriodEnd:dd/MM/yyyy}");

        var meta = section.AddParagraph(string.Join("  |  ", metaParts));
        meta.Format.Font.Size = 8.5;
        meta.Format.Font.Color = Color.FromRgb(71, 85, 105);
        meta.Format.SpaceAfter = 10;

        // Summary box
        if (options.IncludeSummary)
        {
            var summaryTable = section.AddTable();
            summaryTable.Borders.Width = 0.5;
            summaryTable.Borders.Color = Color.FromRgb(203, 213, 225);
            summaryTable.AddColumn(Unit.FromCentimeter(4.5));
            summaryTable.AddColumn(Unit.FromCentimeter(4.5));
            summaryTable.AddColumn(Unit.FromCentimeter(4.5));
            summaryTable.AddColumn(Unit.FromCentimeter(4.5));

            var sHeader = summaryTable.AddRow();
            sHeader.Shading.Color = Color.FromRgb(241, 245, 249);
            sHeader.Format.Font.Bold = true;
            sHeader.Format.Font.Size = 8;
            sHeader.Cells[0].AddParagraph("Lançamentos");
            sHeader.Cells[1].AddParagraph("Total Entradas");
            sHeader.Cells[2].AddParagraph("Total Saídas");
            sHeader.Cells[3].AddParagraph(statement.ClosingBalance.HasValue ? "Saldo Final" : "Movimentação Líquida");

            var sVal = summaryTable.AddRow();
            sVal.Format.Font.Size = 9.5;
            sVal.Format.Font.Bold = true;
            sVal.Cells[0].AddParagraph(statement.Transactions.Count.ToString(CultureInfo.InvariantCulture));
            var cCred = sVal.Cells[1].AddParagraph(FormatMoney(statement.TotalCredits));
            cCred.Format.Font.Color = Color.FromRgb(22, 101, 52);
            var cDeb = sVal.Cells[2].AddParagraph(FormatMoney(statement.TotalDebits));
            cDeb.Format.Font.Color = Color.FromRgb(185, 28, 28);
            var finalVal = statement.ClosingBalance ?? statement.NetMovement;
            sVal.Cells[3].AddParagraph(FormatMoney(finalVal));

            var spacer = section.AddParagraph();
            spacer.Format.SpaceAfter = 8;
        }

        // Transactions table
        var table = section.AddTable();
        table.Borders.Width = 0.25;
        table.Borders.Color = Color.FromRgb(226, 232, 240);
        table.AddColumn(Unit.FromCentimeter(2.3));  // Data
        table.AddColumn(Unit.FromCentimeter(9.7));  // Descrição
        table.AddColumn(Unit.FromCentimeter(2.7));  // Documento
        table.AddColumn(Unit.FromCentimeter(3.3));  // Valor

        var headerRow = table.AddRow();
        headerRow.HeadingFormat = true;
        headerRow.Shading.Color = Color.FromRgb(30, 41, 59);
        headerRow.Format.Font.Color = Colors.White;
        headerRow.Format.Font.Bold = true;
        headerRow.Format.Font.Size = 8.5;
        headerRow.Cells[0].AddParagraph("Data");
        headerRow.Cells[1].AddParagraph("Descrição");
        headerRow.Cells[2].AddParagraph("Documento");
        var hVal = headerRow.Cells[3].AddParagraph("Valor (R$)");
        hVal.Format.Alignment = ParagraphAlignment.Right;

        for (var i = 0; i < statement.Transactions.Count; i++)
        {
            var tx = statement.Transactions[i];
            var row = table.AddRow();
            if (i % 2 == 1)
                row.Shading.Color = Color.FromRgb(248, 250, 252);

            row.Format.Font.Size = 8.5;
            row.Cells[0].AddParagraph(tx.DatePosted.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture));
            row.Cells[1].AddParagraph(tx.Memo);
            row.Cells[2].AddParagraph(tx.CheckNum ?? tx.RefNum ?? string.Empty);
            var pAmt = row.Cells[3].AddParagraph(FormatMoney(tx.Amount));
            pAmt.Format.Alignment = ParagraphAlignment.Right;
            pAmt.Format.Font.Color = tx.Amount >= 0
                ? Color.FromRgb(22, 101, 52)
                : Color.FromRgb(185, 28, 28);
        }

        // Footer
        var footer = section.Footers.Primary.AddParagraph("Gerado pelo OpenOFX — Conversor Open Source (MIT) — Processamento sem armazenamento de dados");
        footer.Format.Font.Size = 7.5;
        footer.Format.Font.Color = Color.FromRgb(100, 116, 139);
        footer.Format.Alignment = ParagraphAlignment.Center;

        var renderer = new PdfDocumentRenderer
        {
            Document = doc
        };
        renderer.RenderDocument();

        using var ms = new MemoryStream();
        renderer.PdfDocument.Save(ms, false);
        return ms.ToArray();
    }

    private static string FormatMoney(decimal value) => value.ToString("N2", PtBr);
}
