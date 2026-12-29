using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using OpenOfx.Core;
using OpenOfx.Core.Models;
using OpenOfx.Core.Pdf;

namespace OpenOfx.Web.Endpoints;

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
            .WithTags("OpenOFX API")
            .DisableAntiforgery()
            .RequireRateLimiting("api-convert");

        api.MapGet("/banks", (StatementConverter converter) =>
        {
            return Results.Ok(new
            {
                supportedInputFormats = new[] { "pdf", "ofx", "csv", "xlsx" },
                supportedOutputFormats = new[] { "ofx", "pdf", "csv", "xlsx" },
                ofxVersions = Enum.GetNames<OfxVersion>(),
                ofxEncodings = Enum.GetNames<OfxEncodingOption>(),
                pdfParsers = converter.SupportedPdfParsers
            });
        })
        .WithName("GetSupportedBanks")
        .WithSummary("Lista bancos, parsers PDF e formatos suportados.")
        .WithDescription("Retorna todos os parsers PDF disponíveis (Conta Corrente e Cartão de Crédito), formatos de entrada/saída e versões OFX aceitas.");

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
                return Results.BadRequest(new { error = "Nenhum arquivo enviado." });

            if (file.Length > MaxUploadBytes)
                return Results.BadRequest(new { error = "Arquivo excede o limite de 15 MB." });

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
                return Results.BadRequest(new { error = ex.Message });
            }
            catch (Exception ex)
            {
                if (ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase) ||
                    ex.Message.Contains("encrypted", StringComparison.OrdinalIgnoreCase))
                {
                    return Results.BadRequest(new { error = "PDF protegido por senha ou senha incorreta." });
                }
                return Results.Problem("Falha ao processar o arquivo enviado.", statusCode: 422);
            }
        })
        .WithName("ParseStatement")
        .WithSummary("Extrai lançamentos e metadados de um PDF, OFX, CSV ou XLSX em memória.")
        .WithDescription("Aceita multipart/form-data com `file` (até 15 MB) e campos opcionais `parserId`, `password` e `csvDelimiter`. Aplica OCR automaticamente se o PDF não tiver camada de texto. Zero persistência em disco.");

        api.MapPost("/export/{format}", (
            string format,
            [FromBody] ExportRequest request,
            StatementConverter converter) =>
        {
            if (!Enum.TryParse<ExportFormat>(format, ignoreCase: true, out var targetFormat))
                return Results.BadRequest(new { error = $"Formato de saída inválido: '{format}'. Use ofx, pdf, csv ou xlsx." });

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
        .WithName("ExportStatement")
        .WithSummary("Exporta um BankStatement (JSON) para OFX, PDF, CSV ou XLSX.")
        .WithDescription("Fluxo em 2 etapas (parse -> revisão/edição -> export). Suporta OFX 1.02 SGML, OFX 1.03 SGML, OFX 2.2 XML, PDF, CSV e XLSX.");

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
                return Results.BadRequest(new { error = "Nenhum arquivo enviado." });

            if (file.Length > MaxUploadBytes)
                return Results.BadRequest(new { error = "Arquivo excede o limite de 15 MB." });

            if (!Enum.TryParse<ExportFormat>(targetFormat, ignoreCase: true, out var format))
                return Results.BadRequest(new { error = $"Formato de saída inválido: '{targetFormat}'. Use ofx, pdf, csv ou xlsx." });

            try
            {
                await using var ms = new MemoryStream((int)file.Length);
                await file.CopyToAsync(ms);
                ms.Position = 0;

                var parsed = await converter.ParseAsync(ms, file.FileName, new ParseOptions
                {
                    ParserId = parserId,
                    PdfPassword = password
                }, ocrEngine, ct);

                if (parsed.Diagnostics.IsScannedImagePdf)
                    return Results.UnprocessableEntity(new { error = parsed.Diagnostics.Warnings.FirstOrDefault() ?? "PDF sem camada de texto." });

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
                return Results.BadRequest(new { error = ex.Message });
            }
        })
        .WithName("ConvertStatement")
        .WithSummary("Converte um arquivo diretamente (1-step) para OFX, PDF, CSV ou XLSX.")
        .WithDescription("Atalho direto para integrações: envia `file` + `targetFormat` (`ofx`, `pdf`, `csv` ou `xlsx`) e recebe o arquivo convertido.");

        return api;
    }

    private static string SanitizeFileName(string name)
    {
        var safe = new string(name.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').ToArray());
        return string.IsNullOrWhiteSpace(safe) ? "extrato-openofx" : safe;
    }
}
