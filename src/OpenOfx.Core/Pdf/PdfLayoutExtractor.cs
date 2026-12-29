using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace OpenOfx.Core.Pdf;

public sealed record PdfLayoutWord(string Text, double Left, double Bottom, double Right, double Top);

public sealed record PdfLayoutLine(int PageNumber, double Y, List<PdfLayoutWord> Words)
{
    public string Text => string.Join(" ", Words.Select(w => w.Text));
}

public sealed record PdfLayoutPage(int PageNumber, double Width, double Height, List<PdfLayoutLine> Lines);

public sealed class PdfLayoutDocument
{
    public List<PdfLayoutPage> Pages { get; init; } = [];
    public int PageCount => Pages.Count;
    public int TotalWords => Pages.Sum(p => p.Lines.Sum(l => l.Words.Count));
    public bool IsScannedImagePdf => PageCount > 0 && TotalWords == 0;
    public IEnumerable<PdfLayoutLine> AllLines => Pages.SelectMany(p => p.Lines);
    public string FullText => string.Join("\n", AllLines.Select(l => l.Text));
}

public sealed class PdfLayoutExtractor
{
    private const double VerticalTolerance = 3.0;

    public PdfLayoutDocument Extract(Stream stream, string? password = null)
    {
        var parsingOptions = string.IsNullOrEmpty(password)
            ? new ParsingOptions()
            : new ParsingOptions { Password = password };

        using var doc = PdfDocument.Open(stream, parsingOptions);
        var pages = new List<PdfLayoutPage>(doc.NumberOfPages);

        for (var p = 1; p <= doc.NumberOfPages; p++)
        {
            var page = doc.GetPage(p);
            var words = page.GetWords().ToList();
            var lines = GroupWordsIntoLines(p, words);
            pages.Add(new PdfLayoutPage(p, page.Width, page.Height, lines));
        }

        return new PdfLayoutDocument { Pages = pages };
    }

    private static List<PdfLayoutLine> GroupWordsIntoLines(int pageNumber, List<Word> words)
    {
        var grouped = new List<(double Y, List<PdfLayoutWord> Words)>();

        foreach (var w in words.OrderByDescending(x => x.BoundingBox.Bottom).ThenBy(x => x.BoundingBox.Left))
        {
            var lw = new PdfLayoutWord(w.Text, w.BoundingBox.Left, w.BoundingBox.Bottom, w.BoundingBox.Right, w.BoundingBox.Top);
            var existing = grouped.FirstOrDefault(g => Math.Abs(g.Y - lw.Bottom) <= VerticalTolerance);
            if (existing.Words is not null)
            {
                existing.Words.Add(lw);
            }
            else
            {
                grouped.Add((lw.Bottom, new List<PdfLayoutWord> { lw }));
            }
        }

        var lines = new List<PdfLayoutLine>(grouped.Count);
        foreach (var g in grouped.OrderByDescending(x => x.Y))
        {
            g.Words.Sort((a, b) => a.Left.CompareTo(b.Left));
            lines.Add(new PdfLayoutLine(pageNumber, g.Y, g.Words));
        }

        return lines;
    }
}
