using Microsoft.AspNetCore.Mvc;
using OpenOfx.Core;
using OpenOfx.Core.Models;
using OpenOfx.Core.Pdf;
using OpenOfx.Core.Pdf.Parsers;

namespace OpenOfx.Web.Endpoints;

public sealed record ApiErrorResponse(string Error);

public sealed record SupportedBanksResponse(
    string[] SupportedInputFormats,
    string[] SupportedOutputFormats,
    string[] OfxVersions,
    string[] OfxEncodings,
    IReadOnlyList<BankParserInfo> PdfParsers);

public sealed class ExportRequest
{
    public BankStatement Statement { get; set; } = new();
    public OfxExportOptions? OfxOptions { get; set; }
    public CsvExportOptions? CsvOptions { get; set; }
    public XlsxExportOptions? XlsxOptions { get; set; }
    public PdfExportOptions? PdfOptions { get; set; }
    public string? FileNameBase { get; set; }
}

public static class StatementEndpoints
{
    private const long MaxUploadBytes = 15 * 1024 * 1024; // 15 MB

    public static RouteGroupBuilder MapOpenOfxApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1")
            .WithTags("Conversão")
            .DisableAntiforgery()
            .RequireRateLimiting("api-convert");

        api.MapGet("/banks", (StatementConverter converter) =>
        {
            return Results.Ok(new SupportedBanksResponse(
                ["pdf", "ofx", "csv", "xlsx"],
                ["ofx", "pdf", "csv", "xlsx"],
                Enum.GetNames<OfxVersion>(),
                Enum.GetNames<OfxEncodingOption>(),
                converter.SupportedPdfParsers));
        })
        .WithName("GetSupportedBanks")
        .WithSummary("Lista bancos, parsers PDF e formatos suportados")
        .WithDescription("""
            Retorna todos os formatos de entrada/saída, versões OFX, encodings e parsers PDF disponíveis.

            **Exemplo de resposta (`200 OK`):**
            ```json
            {
              "supportedInputFormats": ["pdf", "ofx", "csv", "xlsx"],
              "supportedOutputFormats": ["ofx", "pdf", "csv", "xlsx"],
              "ofxVersions": ["Ofx102", "Ofx103", "Ofx220"],
              "ofxEncodings": ["Windows1252", "Utf8", "AsciiSanitized"],
              "pdfParsers": [
                {
                  "id": "bb-checking",
                  "bankCode": "001",
                  "bankName": "Banco do Brasil",
                  "kind": "BankAccount",
                  "displayName": "Banco do Brasil — Conta Corrente"
                }
              ]
            }
            ```
            """)
        .Produces<SupportedBanksResponse>(StatusCodes.Status200OK)
        .Produces<ApiErrorResponse>(StatusCodes.Status429TooManyRequests);

        api.MapPost("/convert", async (
            IFormFile file,
            [FromForm] string targetFormat,
            [FromForm] string? parserId,
            [FromForm] string? password,
            [FromForm] OfxVersion? ofxVersion,
            [FromForm] OfxEncodingOption? ofxEncoding,
            [FromForm] bool? forceBankAccountStructure,
            StatementConverter converter,
            IPdfOcrEngine ocrEngine,
            CancellationToken ct) =>
        {
            if (file is null || file.Length == 0)
                return Results.BadRequest(new ApiErrorResponse("Nenhum arquivo enviado."));

            if (file.Length > MaxUploadBytes)
                return Results.BadRequest(new ApiErrorResponse("Arquivo excede o limite de 15 MB."));

            if (!Enum.TryParse<ExportFormat>(targetFormat, ignoreCase: true, out var format))
                return Results.BadRequest(new ApiErrorResponse($"Formato de saída inválido: '{targetFormat}'. Use ofx, pdf, csv ou xlsx."));

            try
            {
                await using var ms = new MemoryStream((int)file.Length);
                await file.CopyToAsync(ms, ct);
                ms.Position = 0;

                var parsed = await converter.ParseAsync(ms, file.FileName, new ParseOptions
                {
                    ParserId = parserId,
                    PdfPassword = password
                }, ocrEngine, ct);

                if (parsed.Diagnostics.IsScannedImagePdf)
                    return Results.UnprocessableEntity(new ApiErrorResponse(parsed.Diagnostics.Warnings.FirstOrDefault() ?? "PDF sem camada de texto."));

                var ofxOpts = new OfxExportOptions
                {
                    Version = ofxVersion ?? OfxVersion.Ofx102,
                    Encoding = ofxEncoding ?? OfxEncodingOption.Windows1252,
                    ForceBankAccountStructure = forceBankAccountStructure ?? false
                };

                var (bytes, contentType, ext) = converter.Export(parsed.Statement, format, ofxOpts);
                var baseName = SanitizeFileName(Path.GetFileNameWithoutExtension(file.FileName));
                return Results.File(bytes, contentType, $"{baseName}{ext}");
            }
            catch (Exception ex) when (ex is FormatException or NotSupportedException)
            {
                return Results.BadRequest(new ApiErrorResponse(ex.Message));
            }
            catch (Exception ex)
            {
                if (ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase) ||
                    ex.Message.Contains("encrypted", StringComparison.OrdinalIgnoreCase))
                {
                    return Results.BadRequest(new ApiErrorResponse("PDF protegido por senha ou senha incorreta."));
                }
                return Results.UnprocessableEntity(new ApiErrorResponse("Não foi possível converter o arquivo enviado."));
            }
        })
        .WithName("ConvertStatement")
        .WithSummary("Converte um extrato ou fatura diretamente (PDF, OFX, CSV ou XLSX)")
        .WithDescription("""
            Recebe `multipart/form-data` com o arquivo (`file`, máx. 15 MB) e o formato de saída (`targetFormat`: `ofx`, `pdf`, `csv` ou `xlsx`).
            Campos opcionais: `parserId` (padrão detecção automática), `password` (para PDFs protegidos), `ofxVersion` (`Ofx102`, `Ofx103`, `Ofx220`), `ofxEncoding` (`Windows1252`, `Utf8`, `AsciiSanitized`) e `forceBankAccountStructure` (`true`/`false`).

            **Resposta `200 OK`:** retorna o arquivo binário convertido com header `Content-Disposition: attachment` (`application/x-ofx`, `application/pdf`, `text/csv` ou `application/vnd.openxmlformats-officedocument.spreadsheetml.sheet`).

            **Exemplo de erro (`400` / `422` / `429`):**
            ```json
            {
              "error": "PDF protegido por senha ou senha incorreta."
            }
            ```
            """)
        .Produces(StatusCodes.Status200OK, contentType: "application/x-ofx")
        .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity)
        .Produces<ApiErrorResponse>(StatusCodes.Status429TooManyRequests);

        // Endpoints internos usados pela UI Web (ocultos do OpenAPI público)
        api.MapPost("/parse", async (
            IFormFile file,
            [FromForm] string? parserId,
            [FromForm] string? password,
            [FromForm] string? csvDelimiter,
            StatementConverter converter,
            IPdfOcrEngine ocrEngine,
            CancellationToken ct) =>
        {
            if (file is null || file.Length == 0)
                return Results.BadRequest(new ApiErrorResponse("Nenhum arquivo enviado."));

            if (file.Length > MaxUploadBytes)
                return Results.BadRequest(new ApiErrorResponse("Arquivo excede o limite de 15 MB."));

            try
            {
                await using var ms = new MemoryStream((int)file.Length);
                await file.CopyToAsync(ms, ct);
                ms.Position = 0;

                var result = await converter.ParseAsync(ms, file.FileName, new ParseOptions
                {
                    ParserId = parserId,
                    PdfPassword = password,
                    CsvOptions = string.IsNullOrEmpty(csvDelimiter) ? null : new CsvImportOptions { Delimiter = csvDelimiter }
                }, ocrEngine, ct);

                return Results.Ok(result);
            }
            catch (Exception ex) when (ex is FormatException or NotSupportedException or InvalidOperationException)
            {
                return Results.BadRequest(new ApiErrorResponse(ex.Message));
            }
            catch (Exception ex)
            {
                if (ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase) ||
                    ex.Message.Contains("encrypted", StringComparison.OrdinalIgnoreCase))
                {
                    return Results.BadRequest(new ApiErrorResponse("PDF protegido por senha ou senha incorreta."));
                }
                return Results.Problem("Falha ao processar o arquivo enviado.", statusCode: 422);
            }
        })
        .ExcludeFromDescription();

        api.MapPost("/export/{format}", (
            string format,
            [FromBody] ExportRequest request,
            StatementConverter converter) =>
        {
            if (!Enum.TryParse<ExportFormat>(format, ignoreCase: true, out var targetFormat))
                return Results.BadRequest(new ApiErrorResponse($"Formato de saída inválido: '{format}'. Use ofx, pdf, csv ou xlsx."));

            var (bytes, contentType, ext) = converter.Export(
                request.Statement,
                targetFormat,
                request.OfxOptions,
                request.CsvOptions,
                request.XlsxOptions,
                request.PdfOptions);

            var baseName = string.IsNullOrWhiteSpace(request.FileNameBase) ? "extrato-openofx" : SanitizeFileName(request.FileNameBase);
            return Results.File(bytes, contentType, $"{baseName}{ext}");
        })
        .ExcludeFromDescription();

        return api;
    }

    private static string SanitizeFileName(string name)
    {
        var safe = new string(name.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').ToArray());
        return string.IsNullOrWhiteSpace(safe) ? "extrato-openofx" : safe;
    }
}
