using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc.Testing;
using OpenOfx.Core.Models;
using OpenOfx.Web.Endpoints;

namespace OpenOfx.Web.Tests;

public sealed class ApiIntegrationTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client;
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public ApiIntegrationTests(WebApplicationFactory<Program> factory)
    {
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task GetBanks_ReturnsSupportedParsers()
    {
        var response = await _client.GetAsync("/api/v1/banks");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("bb-checking", body);
        Assert.Contains("caixa-checking", body);
        Assert.Contains("santander-checking", body);
        Assert.Contains("itau-checking", body);
        Assert.Contains("itau-card", body);
    }

    [Fact]
    public async Task ParseAndExport_CsvToOfxAndPdf_WorksEndToEnd()
    {
        var csv = """
            "Data","Lançamento","Detalhes","N° documento","Valor","Tipo Lançamento"
            "01/12/2026","Saldo Anterior","","","100,00",""
            "05/12/2026","Pix - Recebido","Cliente Teste","123","50,00","Entrada"
            "06/12/2026","Tarifa","","124","-10,00","Saída"
            "06/12/2026","S A L D O","","","140,00",""
            """;

        using var form = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        form.Add(fileContent, "file", "extrato.csv");

        var parseResp = await _client.PostAsync("/api/v1/parse", form);
        Assert.Equal(HttpStatusCode.OK, parseResp.StatusCode);

        var parsed = await parseResp.Content.ReadFromJsonAsync<ParseResult>(JsonOpts);
        Assert.NotNull(parsed);
        Assert.Equal(2, parsed!.Statement.Transactions.Count);
        Assert.True(parsed.Diagnostics.BalanceCheck.IsBalanced);

        // Export to OFX 2.2 XML
        var exportResp = await _client.PostAsJsonAsync("/api/v1/export/ofx", new ExportRequest
        {
            Statement = parsed.Statement,
            OfxOptions = new OfxExportOptions { Version = OfxVersion.Ofx220, Encoding = OfxEncodingOption.Utf8 }
        }, JsonOpts);

        Assert.Equal(HttpStatusCode.OK, exportResp.StatusCode);
        var ofxText = await exportResp.Content.ReadAsStringAsync();
        Assert.Contains("VERSION=\"220\"", ofxText);
        Assert.Contains("50.00", ofxText);

        // Export to PDF
        var pdfResp = await _client.PostAsJsonAsync("/api/v1/export/pdf", new ExportRequest
        {
            Statement = parsed.Statement
        }, JsonOpts);

        Assert.Equal(HttpStatusCode.OK, pdfResp.StatusCode);
        var pdfBytes = await pdfResp.Content.ReadAsByteArrayAsync();
        Assert.Equal("%PDF", Encoding.ASCII.GetString(pdfBytes, 0, 4));
    }

    [Fact]
    public async Task Convert_OneStepCsvToXlsx_ReturnsSpreadsheet()
    {
        var csv = "Data;Descrição;Valor\n01/12/2026;Pagamento;-25,50\n02/12/2026;Recebimento;100,00\n";
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(csv)), "file", "teste.csv");
        form.Add(new StringContent("xlsx"), "targetFormat");

        var resp = await _client.PostAsync("/api/v1/convert", form);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var bytes = await resp.Content.ReadAsByteArrayAsync();
        // XLSX is a ZIP archive starting with PK
        Assert.Equal("PK", Encoding.ASCII.GetString(bytes, 0, 2));
    }

    [Fact]
    public async Task FeedbackEndpoint_AcceptsAnonymousReport()
    {
        var resp = await _client.PostAsJsonAsync("/api/v1/feedback", new FeedbackRequest
        {
            IsBug = false,
            BankName = "Bradesco",
            Message = "Gostaria de suporte para extrato PJ",
            AnonymizedDiagnostic = "DD/MM/YYYY | PIX | 0,00"
        }, JsonOpts);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var body = await resp.Content.ReadAsStringAsync();
        Assert.Contains("recebido", body, StringComparison.OrdinalIgnoreCase);
    }
}
