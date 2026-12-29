using Microsoft.JSInterop;
using OpenOfx.Core.Pdf;

namespace OpenOfx.Web.Client.Services;

public sealed class BrowserPdfOcrEngine(IJSRuntime js) : IPdfOcrEngine
{
    public bool IsAvailable => true;

    public async Task<PdfLayoutDocument> RecognizeAsync(byte[] pdfBytes, string? password = null, CancellationToken cancellationToken = default)
    {
        var dto = await js.InvokeAsync<OcrDocumentDto>("openOfxRunBrowserOcr", cancellationToken, pdfBytes, password);
        var pages = (dto?.Pages ?? []).Select(p =>
            new PdfLayoutPage(
                p.PageNumber,
                p.Width,
                p.Height,
                (p.Lines ?? []).Select(l =>
                    new PdfLayoutLine(
                        p.PageNumber,
                        l.Y,
                        (l.Words ?? []).Select(w => new PdfLayoutWord(w.Text, w.Left, w.Bottom, w.Right, w.Top)).ToList()
                    )).ToList()
            )).ToList();

        return new PdfLayoutDocument { Pages = pages };
    }

    private sealed class OcrDocumentDto
    {
        public List<OcrPageDto>? Pages { get; set; }
    }

    private sealed class OcrPageDto
    {
        public int PageNumber { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public List<OcrLineDto>? Lines { get; set; }
    }

    private sealed class OcrLineDto
    {
        public double Y { get; set; }
        public List<OcrWordDto>? Words { get; set; }
    }

    private sealed class OcrWordDto
    {
        public string Text { get; set; } = string.Empty;
        public double Left { get; set; }
        public double Bottom { get; set; }
        public double Right { get; set; }
        public double Top { get; set; }
    }
}
