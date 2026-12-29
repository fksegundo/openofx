using OpenOfx.Core.Models;

namespace OpenOfx.Core.Pdf.Parsers;

public sealed record BankParserInfo(
    string Id,
    string BankCode,
    string BankName,
    StatementKind Kind,
    string DisplayName);

public interface IBankPdfParser
{
    BankParserInfo Info { get; }
    int ScoreMatch(PdfLayoutDocument document);
    ParseResult Parse(PdfLayoutDocument document);
}
