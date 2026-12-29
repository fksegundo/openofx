using System.Diagnostics;
using System.Globalization;
using OpenOfx.Core.Pdf;

namespace OpenOfx.Web.Services;

/// <summary>
/// Stateless server-side OCR fallback using system pdftoppm + tesseract (Apache-2.0).
/// All temporary images are created in an isolated directory and deleted immediately in a finally block.
/// </summary>
public sealed class CliPdfOcrEngine : IPdfOcrEngine
{
    private readonly Lazy<(bool Available, string Lang)> _capabilities;

    public CliPdfOcrEngine()
    {
        _capabilities = new Lazy<(bool, string)>(ProbeTools);
    }

    public bool IsAvailable => _capabilities.Value.Available;

    public async Task<PdfLayoutDocument> RecognizeAsync(byte[] pdfBytes, string? password = null, CancellationToken cancellationToken = default)
    {
        var (available, lang) = _capabilities.Value;
        if (!available)
            throw new InvalidOperationException("OCR no servidor indisponível (tesseract/pdftoppm não instalados).");

        var workDir = Path.Combine(Path.GetTempPath(), $"openofx-ocr-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workDir);

        try
        {
            var pdfPath = Path.Combine(workDir, "input.pdf");
            await File.WriteAllBytesAsync(pdfPath, pdfBytes, cancellationToken);

            var prefix = Path.Combine(workDir, "page");
            var ppmArgs = new List<string> { "-png", "-r", "300" };
            if (!string.IsNullOrEmpty(password))
            {
                ppmArgs.Add("-upw");
                ppmArgs.Add(password);
            }
            ppmArgs.Add(pdfPath);
            ppmArgs.Add(prefix);

            await RunProcessAsync("pdftoppm", ppmArgs, cancellationToken);

            var imageFiles = Directory.GetFiles(workDir, "page-*.png").OrderBy(f => f, StringComparer.Ordinal).ToList();
            var pages = new List<PdfLayoutPage>(imageFiles.Count);

            for (var i = 0; i < imageFiles.Count; i++)
            {
                var pageNum = i + 1;
                var tsv = await RunProcessAsync("tesseract", [imageFiles[i], "stdout", "-l", lang, "--psm", "6", "tsv"], cancellationToken);
                pages.Add(ParseTsvPage(pageNum, tsv));
            }

            return new PdfLayoutDocument { Pages = pages };
        }
        finally
        {
            try { Directory.Delete(workDir, recursive: true); } catch { /* best-effort cleanup */ }
        }
    }

    private static PdfLayoutPage ParseTsvPage(int pageNumber, string tsv)
    {
        double pageWidth = 595, pageHeight = 842;
        var rawWords = new List<(double Left, double Top, double Right, double Bottom, string Text)>();

        foreach (var rawLine in tsv.Split('\n').Skip(1))
        {
            var cols = rawLine.TrimEnd('\r').Split('\t');
            if (cols.Length < 12) continue;

            if (!int.TryParse(cols[0], out var level)) continue;
            if (!double.TryParse(cols[6], CultureInfo.InvariantCulture, out var left)) continue;
            if (!double.TryParse(cols[7], CultureInfo.InvariantCulture, out var top)) continue;
            if (!double.TryParse(cols[8], CultureInfo.InvariantCulture, out var width)) continue;
            if (!double.TryParse(cols[9], CultureInfo.InvariantCulture, out var height)) continue;

            if (level == 1 && width > 0 && height > 0)
            {
                pageWidth = width;
                pageHeight = height;
                continue;
            }

            var text = cols[11].Trim();
            if (level == 5 && !string.IsNullOrWhiteSpace(text))
            {
                rawWords.Add((left, top, left + width, top + height, text));
            }
        }

        // Convert to PDF-like coordinates (origin bottom-left, scaled to ~72pt from 300 DPI)
        const double scale = 72.0 / 300.0;
        var scaledHeight = pageHeight * scale;
        var scaledWidth = pageWidth * scale;

        var grouped = new List<(double Y, List<PdfLayoutWord> Words)>();
        foreach (var w in rawWords.OrderBy(x => x.Top).ThenBy(x => x.Left))
        {
            var yBottom = scaledHeight - (w.Bottom * scale);
            var yTop = scaledHeight - (w.Top * scale);
            var lw = new PdfLayoutWord(w.Text, w.Left * scale, yBottom, w.Right * scale, yTop);

            var existing = grouped.FirstOrDefault(g => Math.Abs(g.Y - yBottom) <= 4.5);
            if (existing.Words is not null)
                existing.Words.Add(lw);
            else
                grouped.Add((yBottom, [lw]));
        }

        var lines = new List<PdfLayoutLine>(grouped.Count);
        foreach (var g in grouped.OrderByDescending(x => x.Y))
        {
            g.Words.Sort((a, b) => a.Left.CompareTo(b.Left));
            lines.Add(new PdfLayoutLine(pageNumber, g.Y, g.Words));
        }

        return new PdfLayoutPage(pageNumber, scaledWidth, scaledHeight, lines);
    }

    private static (bool Available, string Lang) ProbeTools()
    {
        try
        {
            var ppm = RunSync("pdftoppm", ["-v"]);
            var langs = RunSync("tesseract", ["--list-langs"]);
            if (!ppm.Success || !langs.Success)
                return (false, "eng");

            var hasPor = langs.Output.Split('\n').Any(l => l.Trim().Equals("por", StringComparison.OrdinalIgnoreCase));
            return (true, hasPor ? "por" : "eng");
        }
        catch
        {
            return (false, "eng");
        }
    }

    private static (bool Success, string Output) RunSync(string fileName, IEnumerable<string> args)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            }
        };
        foreach (var a in args) proc.StartInfo.ArgumentList.Add(a);
        proc.Start();
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(5000);
        return (proc.ExitCode == 0, stdout + "\n" + stderr);
    }

    private static async Task<string> RunProcessAsync(string fileName, IEnumerable<string> args, CancellationToken ct)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            }
        };
        foreach (var a in args) proc.StartInfo.ArgumentList.Add(a);
        proc.Start();
        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"Falha ao executar {fileName}: {stderr}");
        return stdout;
    }
}
