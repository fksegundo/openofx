using OpenOfx.Core.Pdf.Parsers.BancoDoBrasil;
using OpenOfx.Core.Pdf.Parsers.Caixa;
using OpenOfx.Core.Pdf.Parsers.Itau;
using OpenOfx.Core.Pdf.Parsers.MercadoPago;
using OpenOfx.Core.Pdf.Parsers.Nubank;
using OpenOfx.Core.Pdf.Parsers.Santander;
using OpenOfx.Core.Pdf.Parsers.Stone;

namespace OpenOfx.Core.Pdf.Parsers;

public sealed class BankPdfParserRegistry
{
    private readonly List<IBankPdfParser> _parsers;
    private readonly GenericTablePdfParser _fallback = new();

    public BankPdfParserRegistry()
    {
        _parsers =
        [
            new BbCheckingPdfParser(),
            new BbCreditCardPdfParser(),
            new CaixaCheckingPdfParser(),
            new CaixaCreditCardPdfParser(),
            new SantanderCheckingPdfParser(),
            new SantanderCreditCardPdfParser(),
            new ItauCheckingPdfParser(),
            new ItauCreditCardPdfParser(),
            new NubankCheckingPdfParser(),
            new NubankCreditCardPdfParser(),
            new StoneCheckingPdfParser(),
            new MercadoPagoPdfParser(),
            new MercadoPagoCreditCardPdfParser()
        ];
    }

    public IReadOnlyList<BankParserInfo> GetSupportedParsers() =>
        _parsers.Select(p => p.Info).Append(_fallback.Info).ToList();

    public IBankPdfParser Resolve(PdfLayoutDocument document, string? parserId = null)
    {
        if (!string.IsNullOrWhiteSpace(parserId) && !parserId.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            if (parserId.Equals("generic", StringComparison.OrdinalIgnoreCase))
                return _fallback;

            var byId = _parsers.FirstOrDefault(p => p.Info.Id.Equals(parserId, StringComparison.OrdinalIgnoreCase));
            if (byId is not null) return byId;
        }

        var best = _parsers
            .Select(p => (Parser: p, Score: p.ScoreMatch(document)))
            .OrderByDescending(x => x.Score)
            .FirstOrDefault();

        return best.Score >= 40 ? best.Parser : _fallback;
    }
}
