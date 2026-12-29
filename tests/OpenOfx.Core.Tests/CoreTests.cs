using System.Text;
using OpenOfx.Core;
using OpenOfx.Core.Models;
using OpenOfx.Core.Ofx;
using OpenOfx.Core.Pdf;
using OpenOfx.Core.Pdf.Parsers;
using OpenOfx.Core.Tabular;
using OpenOfx.Core.Validation;

namespace OpenOfx.Core.Tests;

public sealed class CoreTests
{
    private static BankStatement CreateSampleCheckingStatement() => new()
    {
        Kind = StatementKind.BankAccount,
        BankCode = "001",
        BankName = "Banco do Brasil",
        BranchId = "1234-5",
        AccountId = "98765-0",
        AccountType = AccountType.Checking,
        Currency = "BRL",
        PeriodStart = new DateOnly(2026, 12, 1),
        PeriodEnd = new DateOnly(2026, 12, 28),
        OpeningBalance = 1000.00m,
        ClosingBalance = 1244.55m,
        Transactions =
        [
            new Transaction { DatePosted = new DateOnly(2026, 12, 2), Amount = -55.45m, Memo = "Cobrança de Juros — Conta", CheckNum = "1001", Type = TransactionType.Interest },
            new Transaction { DatePosted = new DateOnly(2026, 12, 15), Amount = 300.00m, Memo = "Pix - Recebido João da Silva", CheckNum = "1002", Type = TransactionType.Pix }
        ]
    };

    [Theory]
    [InlineData(OfxVersion.Ofx102, OfxEncodingOption.Windows1252)]
    [InlineData(OfxVersion.Ofx103, OfxEncodingOption.Utf8)]
    [InlineData(OfxVersion.Ofx220, OfxEncodingOption.Utf8)]
    [InlineData(OfxVersion.Ofx102, OfxEncodingOption.AsciiSanitized)]
    public void Ofx_RoundTrip_PreservesTransactionsAndBalances(OfxVersion version, OfxEncodingOption encoding)
    {
        var statement = CreateSampleCheckingStatement();
        var writer = new OfxWriter();
        var reader = new OfxReader();

        var bytes = writer.Write(statement, new OfxExportOptions { Version = version, Encoding = encoding });
        var parsed = reader.Read(bytes);

        Assert.Equal(StatementKind.BankAccount, parsed.Statement.Kind);
        Assert.Equal("001", parsed.Statement.BankCode);
        Assert.Equal("1234-5", parsed.Statement.BranchId);
        Assert.Equal("98765-0", parsed.Statement.AccountId);
        Assert.Equal(2, parsed.Statement.Transactions.Count);
        Assert.Equal(-55.45m, parsed.Statement.Transactions[0].Amount);
        Assert.Equal(300.00m, parsed.Statement.Transactions[1].Amount);
        Assert.Equal(1244.55m, parsed.Statement.ClosingBalance);
        Assert.All(parsed.Statement.Transactions, t => Assert.False(string.IsNullOrWhiteSpace(t.FitId)));
    }

    [Fact]
    public void Ofx_CreditCard_SupportsBothNativeAndForcedBankStructure()
    {
        var card = new BankStatement
        {
            Kind = StatementKind.CreditCard,
            BankCode = "341",
            BankName = "Itaú",
            AccountId = "4567",
            InvoiceTotal = 250.00m,
            Transactions =
            [
                new Transaction { DatePosted = new DateOnly(2026, 12, 5), Amount = -150.00m, Memo = "SUPERMERCADO EXEMPLO", Type = TransactionType.Debit },
                new Transaction { DatePosted = new DateOnly(2026, 12, 10), Amount = -100.00m, Memo = "FARMACIA EXEMPLO", Type = TransactionType.Debit }
            ]
        };

        var writer = new OfxWriter();
        var reader = new OfxReader();

        var nativeBytes = writer.Write(card, new OfxExportOptions { ForceBankAccountStructure = false });
        var nativeParsed = reader.Read(nativeBytes);
        Assert.Equal(StatementKind.CreditCard, nativeParsed.Statement.Kind);
        Assert.Equal(2, nativeParsed.Statement.Transactions.Count);

        var forcedBytes = writer.Write(card, new OfxExportOptions { ForceBankAccountStructure = true });
        var forcedParsed = reader.Read(forcedBytes);
        Assert.Equal(StatementKind.BankAccount, forcedParsed.Statement.Kind);
        Assert.Equal(2, forcedParsed.Statement.Transactions.Count);
    }

    [Fact]
    public void Csv_RoundTrip_And_BbPreset_WorkCorrectly()
    {
        var bbCsv = """
            "Data","Lançamento","Detalhes","N° documento","Valor","Tipo Lançamento"
            "17/11/2026","Saldo Anterior","","","-100,00",""
            "01/12/2026","Cobrança de Juros","Juros Saldo Devedor","12345","-5,50","Saída"
            "05/12/2026","Pix - Recebido","Cliente Teste","54321","205,50","Entrada"
            "05/12/2026","Saldo do dia","","","100,00",""
            "28/12/2026","S A L D O","","","100,00",""
            """;

        var reader = new CsvStatementReader();
        var result = reader.ReadString(bbCsv);

        Assert.Equal("001", result.Statement.BankCode);
        Assert.Equal(-100.00m, result.Statement.OpeningBalance);
        Assert.Equal(100.00m, result.Statement.ClosingBalance);
        Assert.Equal(2, result.Statement.Transactions.Count);
        Assert.True(result.Diagnostics.BalanceCheck.CanValidate);
        Assert.True(result.Diagnostics.BalanceCheck.IsBalanced);

        // Export and re-read
        var writer = new CsvStatementWriter();
        var exported = writer.Write(result.Statement);
        var roundTrip = reader.Read(exported);
        Assert.Equal(2, roundTrip.Statement.Transactions.Count);
        Assert.Equal(-5.50m, roundTrip.Statement.Transactions[0].Amount);
        Assert.Equal(205.50m, roundTrip.Statement.Transactions[1].Amount);
    }

    [Fact]
    public void Xlsx_RoundTrip_PreservesDatesAndDecimals()
    {
        var statement = CreateSampleCheckingStatement();
        var writer = new XlsxStatementWriter();
        var reader = new XlsxStatementReader();

        var bytes = writer.Write(statement);
        using var ms = new MemoryStream(bytes);
        var parsed = reader.Read(ms);

        Assert.Equal(2, parsed.Statement.Transactions.Count);
        Assert.Equal(new DateOnly(2026, 12, 2), parsed.Statement.Transactions[0].DatePosted);
        Assert.Equal(-55.45m, parsed.Statement.Transactions[0].Amount);
        Assert.Equal(300.00m, parsed.Statement.Transactions[1].Amount);
    }

    [Fact]
    public void PdfWriter_GeneratesValidReadablePdf()
    {
        var statement = CreateSampleCheckingStatement();
        var writer = new PdfStatementWriter();
        var pdfBytes = writer.Write(statement);

        Assert.True(pdfBytes.Length > 1000);
        Assert.Equal("%PDF", Encoding.ASCII.GetString(pdfBytes, 0, 4));

        using var ms = new MemoryStream(pdfBytes);
        var extractor = new PdfLayoutExtractor();
        var layout = extractor.Extract(ms);

        Assert.Equal(1, layout.PageCount);
        Assert.False(layout.IsScannedImagePdf);
        Assert.Contains("Banco do Brasil", layout.FullText);
        Assert.Contains("300,00", layout.FullText);
    }

    [Fact]
    public void PdfParsers_DetectAndParse_SyntheticBankLayouts()
    {
        var registry = new BankPdfParserRegistry();

        // 1. BB Checking with vertically centered multiline description
        var bbDoc = BuildSyntheticDoc([
            (800, "Extrato de Conta Corrente"),
            (765, "Período: 01 a 28/12/2026 Agência: 1234-5 Conta: 99999-0"),
            (725, "Dia Lote Documento Histórico Valor"),
            (710, "17/11/2026 Saldo Anterior 100,00 (-)"),
            (696, "Cobrança de Juros"),
            (690, "01/12/2026 13601 111222 5,50 (-)"),
            (684, "Juros Saldo Devedor Conta"),
            (660, "05/12/2026 13128 333444 Pix Recebido 205,50 (+)"),
            (640, "05/12/2026 13128 Saldo do dia 100,00 (+)"),
            (620, "28/12/2026 S A L D O 100,00 (+)")
        ]);
        var bbParser = registry.Resolve(bbDoc);
        Assert.Equal("bb-checking", bbParser.Info.Id);
        var bbRes = bbParser.Parse(bbDoc);
        Assert.Equal(2, bbRes.Statement.Transactions.Count);
        Assert.Contains("Cobrança de Juros", bbRes.Statement.Transactions[0].Memo);
        Assert.Contains("Juros Saldo Devedor Conta", bbRes.Statement.Transactions[0].Memo);
        Assert.True(bbRes.Diagnostics.BalanceCheck.IsBalanced);

        // 2. Itaú Checking
        var itauDoc = BuildSyntheticDoc([
            (800, "Itaú Uniclass — Extrato de Conta Corrente"),
            (780, "Agência: 0123 Conta: 45678-9"),
            (750, "01/12/2026 SALDO ANTERIOR 500,00"),
            (730, "02/12/2026 PIX ENVIADO PADARIA -45,90"),
            (710, "03/12/2026 TED RECEBIDA CLIENTE 1.200,00"),
            (690, "03/12/2026 SALDO DO DIA 1.654,10")
        ]);
        var itauParser = registry.Resolve(itauDoc);
        Assert.Equal("itau-checking", itauParser.Info.Id);
        var itauRes = itauParser.Parse(itauDoc);
        Assert.Equal(2, itauRes.Statement.Transactions.Count);
        Assert.True(itauRes.Diagnostics.BalanceCheck.IsBalanced);

        // 3. Santander Checking
        var santDoc = BuildSyntheticDoc([
            (800, "Santander — Extrato de Conta Corrente"),
            (780, "Agência: 3210 Conta: 13000123-4"),
            (750, "01/12/2026 SALDO ANTERIOR 200,00"),
            (730, "04/12/2026 COMPRA CARTAO DEBITO 80,00 D"),
            (710, "05/12/2026 PIX RECEBIDO 150,00 C"),
            (690, "05/12/2026 SALDO FINAL 270,00")
        ]);
        var santParser = registry.Resolve(santDoc);
        Assert.Equal("santander-checking", santParser.Info.Id);
        var santRes = santParser.Parse(santDoc);
        Assert.Equal(2, santRes.Statement.Transactions.Count);
        Assert.True(santRes.Diagnostics.BalanceCheck.IsBalanced);

        // 4. Caixa Checking
        var caixaDoc = BuildSyntheticDoc([
            (800, "CAIXA ECONÔMICA FEDERAL — Extrato por Período"),
            (780, "Data Mov. Nr. Doc. Histórico Valor Saldo"),
            (750, "01/12/2026 000000 SALDO ANTERIOR 300,00 C"),
            (730, "02/12/2026 123456 PAGAMENTO BOLETO 100,00 D 200,00 C"),
            (710, "03/12/2026 654321 CREDITO PIX 50,00 C 250,00 C"),
            (690, "03/12/2026 000000 SALDO ATUAL 250,00 C")
        ]);
        var caixaParser = registry.Resolve(caixaDoc);
        Assert.Equal("caixa-checking", caixaParser.Info.Id);
        var caixaRes = caixaParser.Parse(caixaDoc);
        Assert.Equal(2, caixaRes.Statement.Transactions.Count);
        Assert.True(caixaRes.Diagnostics.BalanceCheck.IsBalanced);
    }


    [Fact]
    public void MercadoPagoParser_DetectsAndParsesTransactions()
    {
        var registry = new BankPdfParserRegistry();
        var mpDoc = BuildSyntheticDoc([
            (800, "Mercado Pago — EXTRATO DE CONTA"),
            (780, "Saldo inicial: R$ 100,00"),
            (760, "Saldo final: R$ 250,50"),
            (740, "DETALHE DOS MOVIMENTOS"),
            (720, "05-12-2026 Transferência Pix recebida 123456789 R$ 200,50"),
            (700, "06-12-2026 Pagamento de boleto 987654321 R$ -50,00")
        ]);

        var parser = registry.Resolve(mpDoc);
        Assert.Equal("mercadopago-checking", parser.Info.Id);
        var res = parser.Parse(mpDoc);
        Assert.Equal(2, res.Statement.Transactions.Count);
        Assert.Equal(200.50m, res.Statement.Transactions[0].Amount);
        Assert.Equal(-50.00m, res.Statement.Transactions[1].Amount);
        Assert.True(res.Diagnostics.BalanceCheck.IsBalanced);
    }


    [Fact]
    public void MergeStatements_CombinesMultipleBanksChronologically()
    {
        var converter = new StatementConverter();
        var s1 = new BankStatement
        {
            BankCode = "001",
            BankName = "Banco do Brasil",
            Transactions = [new Transaction { DatePosted = new DateOnly(2026, 12, 10), Amount = -50m, Memo = "Compra BB" }]
        };
        var s2 = new BankStatement
        {
            BankCode = "260",
            BankName = "Nubank",
            Transactions = [new Transaction { DatePosted = new DateOnly(2026, 12, 5), Amount = 200m, Memo = "Pix Nu" }]
        };

        var merged = converter.MergeStatements([s1, s2], prefixBankNameInMemo: true);
        Assert.Equal(2, merged.Transactions.Count);
        Assert.Equal(new DateOnly(2026, 12, 5), merged.Transactions[0].DatePosted);
        Assert.StartsWith("[Nubank]", merged.Transactions[0].Memo);
        Assert.StartsWith("[Banco do Brasil]", merged.Transactions[1].Memo);
        Assert.Equal(150m, merged.NetMovement);
    }

    [Fact]
    public void DiagnosticSanitizer_MasksSensitiveData()
    {
        var skeleton = DiagnosticSanitizer.BuildSkeleton([
            "Cliente: MARIA DA SILVA",
            "CPF: 123.456.789-00",
            "01/12/2026 PIX ENVIADO 1.234,56 (-)"
        ]);

        Assert.DoesNotContain("MARIA", skeleton);
        Assert.DoesNotContain("123.456.789-00", skeleton);
        Assert.DoesNotContain("1.234,56", skeleton);
        Assert.Contains("DD/MM/YYYY", skeleton);
        Assert.Contains("0,00", skeleton);
    }

    private static PdfLayoutDocument BuildSyntheticDoc((double Y, string Text)[] lines)
    {
        var layoutLines = lines.Select(l =>
            new PdfLayoutLine(1, l.Y, l.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select((w, idx) => new PdfLayoutWord(w, idx * 40, l.Y, (idx + 1) * 40, l.Y + 10))
                .ToList())).ToList();

        return new PdfLayoutDocument
        {
            Pages = [new PdfLayoutPage(1, 595, 842, layoutLines)]
        };
    }
}
