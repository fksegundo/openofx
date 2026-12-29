namespace OpenOfx.Core.Pdf;

public interface IPdfOcrEngine
{
    bool IsAvailable { get; }
    Task<PdfLayoutDocument> RecognizeAsync(byte[] pdfBytes, string? password = null, CancellationToken cancellationToken = default);
}
