using System.Globalization;
using OpenOfx.Core;
using OpenOfx.Core.Pdf;
using OpenOfx.Core.Validation;
using OpenOfx.Web.Services;

if (args.Length < 2)
{
    Console.WriteLine("Usage: OpenOfx.Tools verify <dir> [password] | dump <file> [password]");
    return 1;
}

var converter = new StatementConverter();
var ocr = new CliPdfOcrEngine();
var extractor = new PdfLayoutExtractor();

if (args[0] == "dump")
{
    var file = args[1];
    var pwd = args.Length >= 3 ? args[2] : null;
    var ext = Path.GetExtension(file).ToLowerInvariant();
    Console.WriteLine($"=== DUMP {Path.GetFileName(file)} ===");

    if (ext == ".pdf")
    {
        PdfLayoutDocument doc;
        try
        {
            using var fs = File.OpenRead(file);
            doc = extractor.Extract(fs);
        }
        catch
        {
            using var fs = File.OpenRead(file);
            doc = extractor.Extract(fs, pwd);
            Console.WriteLine("(opened with password)");
        }

        if (doc.IsScannedImagePdf)
        {
            Console.WriteLine("(scanned image PDF -> running OCR)");
            doc = await ocr.RecognizeAsync(await File.ReadAllBytesAsync(file), pwd);
        }

        Console.WriteLine($"Pages={doc.PageCount} Words={doc.TotalWords}");
        var count = 0;
        foreach (var page in doc.Pages)
        {
            Console.WriteLine($"--- PAGE {page.PageNumber} (Lines={page.Lines.Count}) ---");
            foreach (var l in page.Lines)
            {
                Console.WriteLine($"Y={l.Y,6:0.0} | {MaskSensitive(l.Text)}");
                if (++count >= 90) break;
            }
            if (count >= 90) break;
        }
    }
    else if (ext == ".csv" || ext == ".ofx")
    {
        var lines = File.ReadAllLines(file).Take(40);
        foreach (var l in lines) Console.WriteLine(MaskSensitive(l));
    }
    else if (ext == ".xlsx")
    {
        using var wb = new ClosedXML.Excel.XLWorkbook(file);
        var ws = wb.Worksheets.First();
        var range = ws.RangeUsed();
        if (range != null)
        {
            foreach (var row in range.RowsUsed().Take(30))
            {
                var vals = row.Cells().Select(c => MaskSensitive(c.GetString()));
                Console.WriteLine($"R{row.RowNumber():00}: {string.Join(" | ", vals)}");
            }
        }
    }
    return 0;
}

if (args[0] == "verify")
{
    var dir = args[1];
    var pwd = args.Length >= 3 ? args[2] : null;
    foreach (var file in Directory.GetFiles(dir).OrderBy(f => f))
    {
        var name = Path.GetFileName(file);
        try
        {
            using var fs = File.OpenRead(file);
            OpenOfx.Core.Models.ParseResult res;
            try
            {
                res = await converter.ParseAsync(fs, name, ocrEngine: ocr);
            }
            catch
            {
                fs.Position = 0;
                res = await converter.ParseAsync(fs, name, new ParseOptions { PdfPassword = pwd }, ocrEngine: ocr);
            }

            Console.WriteLine($"[{name}] Parser={res.Diagnostics.DetectedParser} | OCR={res.Diagnostics.UsedOcr} | Tx={res.Statement.Transactions.Count} | " +
                              $"Open={res.Statement.OpeningBalance?.ToString("F2", CultureInfo.InvariantCulture) ?? "null"} | " +
                              $"Close={res.Statement.ClosingBalance?.ToString("F2", CultureInfo.InvariantCulture) ?? "null"} | " +
                              $"InvTot={res.Statement.InvoiceTotal?.ToString("F2", CultureInfo.InvariantCulture) ?? "null"} | " +
                              $"Net={res.Statement.NetMovement.ToString("F2", CultureInfo.InvariantCulture)} | " +
                              $"Balanced={res.Diagnostics.BalanceCheck.IsBalanced} (Diff={res.Diagnostics.BalanceCheck.Difference?.ToString("F2", CultureInfo.InvariantCulture) ?? "n/a"})");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[{name}] ERROR: {ex.Message}");
        }
    }
    return 0;
}

return 1;

static string MaskSensitive(string s)
{
    s = System.Text.RegularExpressions.Regex.Replace(s, @"\b\d{3}\.\d{3}\.\d{3}-\d{2}\b", "CPF");
    s = System.Text.RegularExpressions.Regex.Replace(s, @"\b\d{2}\.\d{3}\.\d{3}/\d{4}-\d{2}\b", "CNPJ");
    s = System.Text.RegularExpressions.Regex.Replace(s, @"(?<![\d,./-])\d{10,}(?![\d,./-])", "9999999999");
    return s;
}
