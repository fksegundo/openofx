using OpenOfx.Core.Models;
using OpenOfx.Core.Ofx;
using OpenOfx.Core.Pdf;
using OpenOfx.Core.Pdf.Parsers;
using OpenOfx.Core.Tabular;

namespace OpenOfx.Core;

public enum ExportFormat
{
    Ofx = 0,
    Pdf = 1,
    Csv = 2,
    Xlsx = 3
}

public sealed class ParseOptions
{
    public string? ParserId { get; set; }
    public string? PdfPassword { get; set; }
    public CsvImportOptions? CsvOptions { get; set; }
}

public sealed class StatementConverter
{
    private readonly OfxReader _ofxReader = new();
    private readonly OfxWriter _ofxWriter = new();
    private readonly CsvStatementReader _csvReader = new();
    private readonly CsvStatementWriter _csvWriter = new();
    private readonly XlsxStatementReader _xlsxReader = new();
    private readonly XlsxStatementWriter _xlsxWriter = new();
    private readonly PdfLayoutExtractor _pdfExtractor = new();
    private readonly PdfStatementWriter _pdfWriter = new();
    private readonly BankPdfParserRegistry _pdfRegistry = new();

    public IReadOnlyList<BankParserInfo> SupportedPdfParsers => _pdfRegistry.GetSupportedParsers();

    public ParseResult Parse(Stream stream, string fileName, ParseOptions? options = null)
    {
        options ??= new ParseOptions();
        var ext = Path.GetExtension(fileName).ToLowerInvariant();

        return ext switch
        {
            ".ofx" or ".qfx" => _ofxReader.Read(stream),
            ".csv" or ".txt" => _csvReader.Read(stream, options.CsvOptions),
            ".xlsx" => _xlsxReader.Read(stream),
            ".pdf" => ParsePdf(stream, options),
            _ => throw new NotSupportedException($"Formato de arquivo não suportado: '{ext}'. Use .pdf, .ofx, .csv ou .xlsx.")
        };
    }

    public async Task<ParseResult> ParseAsync(
        Stream stream,
        string fileName,
        ParseOptions? options = null,
        IPdfOcrEngine? ocrEngine = null,
        CancellationToken cancellationToken = default)
    {
        options ??= new ParseOptions();
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (ext != ".pdf")
            return Parse(stream, fileName, options);

        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, cancellationToken);
        var bytes = ms.ToArray();

        try
        {
            using var readMs = new MemoryStream(bytes);
            var result = ParsePdf(readMs, options);
            if (!result.Diagnostics.IsScannedImagePdf || ocrEngine is null || !ocrEngine.IsAvailable)
                return result;
        }
        catch (Exception ex) when (ocrEngine is not null && ocrEngine.IsAvailable &&
                                   !ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase) &&
                                   !ex.Message.Contains("encrypted", StringComparison.OrdinalIgnoreCase))
        {
            // Fallback to OCR when PDF has malformed CMap/font tables (e.g., some Mercado Pago invoices)
        }

        var ocrDoc = await ocrEngine.RecognizeAsync(bytes, options.PdfPassword, cancellationToken);
        return ParsePdfLayout(ocrDoc, options, usedOcr: true);
    }

    public ParseResult ParsePdfLayout(PdfLayoutDocument doc, ParseOptions? options = null, bool usedOcr = false)
    {
        options ??= new ParseOptions();
        if (doc.IsScannedImagePdf)
        {
            return new ParseResult
            {
                Statement = new BankStatement(),
                Diagnostics = new ParseDiagnostics
                {
                    SourceFormat = "PDF",
                    DetectedParser = "PDF baseado em imagem",
                    DetectionConfidence = 0,
                    PageCount = doc.PageCount,
                    IsScannedImagePdf = true,
                    UsedOcr = usedOcr,
                    Warnings =
                    [
                        usedOcr
                            ? "Mesmo após OCR, não foi possível extrair texto legível deste PDF."
                            : "Este PDF não contém camada de texto selecionável (provavelmente foi gerado como imagem pelo app do banco ou digitalizado)."
                    ]
                }
            };
        }

        var parser = _pdfRegistry.Resolve(doc, options.ParserId);
        var result = parser.Parse(doc);
        result.Diagnostics.UsedOcr = usedOcr;
        if (usedOcr)
        {
            result.Diagnostics.Warnings.Insert(0,
                "Texto extraído via OCR (PDF baseado em imagem). Confira os valores e o saldo antes de exportar.");
        }
        return result;
    }

    private ParseResult ParsePdf(Stream stream, ParseOptions options)
    {
        var doc = _pdfExtractor.Extract(stream, options.PdfPassword);
        return ParsePdfLayout(doc, options, usedOcr: false);
    }


    public BankStatement MergeStatements(IEnumerable<BankStatement> statements, bool prefixBankNameInMemo = false)
    {
        var list = statements.ToList();
        if (list.Count == 0) return new BankStatement();
        if (list.Count == 1 && !prefixBankNameInMemo) return list[0];

        var distinctBanks = list.Select(s => s.BankCode).Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var sameBank = distinctBanks.Count == 1;
        var first = list[0];

        var merged = new BankStatement
        {
            Kind = list.All(s => s.Kind == StatementKind.CreditCard) ? StatementKind.CreditCard : StatementKind.BankAccount,
            BankCode = sameBank ? first.BankCode : "000",
            BankName = sameBank ? first.BankName : "Consolidado OpenOFX",
            BranchId = sameBank ? first.BranchId : string.Empty,
            AccountId = sameBank && list.Select(s => s.AccountId).Distinct().Count() == 1 ? first.AccountId : "CONSOLIDADO",
            AccountType = first.AccountType,
            Currency = first.Currency
        };

        var allTx = new List<Transaction>();
        foreach (var st in list)
        {
            var bankLabel = string.IsNullOrWhiteSpace(st.BankName) ? st.BankCode : st.BankName;
            foreach (var tx in st.Transactions)
            {
                var memo = prefixBankNameInMemo && !string.IsNullOrWhiteSpace(bankLabel)
                    ? $"[{bankLabel}] {tx.Memo}"
                    : tx.Memo;

                allTx.Add(new Transaction
                {
                    FitId = tx.FitId,
                    DatePosted = tx.DatePosted,
                    Amount = tx.Amount,
                    Type = tx.Type,
                    Memo = memo,
                    Payee = tx.Payee,
                    CheckNum = tx.CheckNum,
                    RefNum = tx.RefNum,
                    Category = tx.Category
                });
            }
        }

        merged.Transactions = allTx.OrderBy(t => t.DatePosted).ToList();
        if (merged.Transactions.Count > 0)
        {
            merged.PeriodStart = merged.Transactions.Min(t => t.DatePosted);
            merged.PeriodEnd = merged.Transactions.Max(t => t.DatePosted);
        }

        // Preserve opening/closing balances only when merging statements from the same account
        if (sameBank && list.Select(s => s.AccountId).Distinct().Count() == 1)
        {
            var ordered = list.OrderBy(s => s.PeriodStart ?? DateOnly.MaxValue).ToList();
            merged.OpeningBalance = ordered.First().OpeningBalance;
            merged.ClosingBalance = ordered.Last().ClosingBalance;
        }

        return merged;
    }

    public (byte[] Content, string ContentType, string FileExtension) Export(
        BankStatement statement,
        ExportFormat format,
        OfxExportOptions? ofxOptions = null,
        CsvExportOptions? csvOptions = null,
        XlsxExportOptions? xlsxOptions = null,
        PdfExportOptions? pdfOptions = null)
    {
        return format switch
        {
            ExportFormat.Ofx => (_ofxWriter.Write(statement, ofxOptions), "application/x-ofx", ".ofx"),
            ExportFormat.Pdf => (_pdfWriter.Write(statement, pdfOptions), "application/pdf", ".pdf"),
            ExportFormat.Csv => (_csvWriter.Write(statement, csvOptions), "text/csv; charset=utf-8", ".csv"),
            ExportFormat.Xlsx => (_xlsxWriter.Write(statement, xlsxOptions), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", ".xlsx"),
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };
    }
}
