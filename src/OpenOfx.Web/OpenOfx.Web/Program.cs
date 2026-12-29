using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.OpenApi;
using OpenOfx.Core;
using OpenOfx.Core.Pdf;
using OpenOfx.Web.Components;
using OpenOfx.Web.Endpoints;
using OpenOfx.Web.Services;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveWebAssemblyComponents();

builder.Services.AddSingleton<StatementConverter>();
builder.Services.AddHttpClient();
builder.Services.AddSingleton<IPdfOcrEngine, CliPdfOcrEngine>();

builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, token) =>
    {
        context.HttpContext.Response.ContentType = "application/json; charset=utf-8";
        await context.HttpContext.Response.WriteAsJsonAsync(new
        {
            error = "Muitas requisições em pouco tempo. Aguarde alguns segundos e tente novamente."
        }, token);
    };

    options.AddPolicy("api-convert", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 30,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    options.AddPolicy("api-feedback", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
});

builder.Services.AddOpenApi(options =>
{
    options.AddDocumentTransformer((document, context, ct) =>
    {
        document.Info = new OpenApiInfo
        {
            Title = "OpenOFX API",
            Version = "v1",
            Description = """
                API REST **stateless e open source (MIT)** para conversão bidirecional, leitura e validação de extratos bancários e faturas de cartão de crédito entre **PDF, OFX, CSV e XLSX**.

                ## Arquitetura & Fluxograma de Processamento

                ```text
                ┌──────────────────────────────┐
                │   Entrada (multipart/form)   │
                │  PDF · OFX · CSV · XLSX      │
                └──────────────┬───────────────┘
                               │ (processado em memória, máx. 15 MB)
                               ▼
                ┌──────────────────────────────┐
                │  Extrator + Fallback OCR     │
                │  • PdfPig (coordenadas X,Y)  │
                │  • Tesseract OCR 300 DPI     │
                │  • Detecção automática banco │
                └──────────────┬───────────────┘
                               │
                               ▼
                ┌──────────────────────────────┐
                │  Modelo Canônico + Validação │
                │  • BankStatement (decimal)   │
                │  • Conferência de saldo      │
                │  • FITID determinístico      │
                └──────────────┬───────────────┘
                               │
                               ▼
                ┌──────────────────────────────┐
                │     Saída Configurável       │
                │  OFX 1.02 / 1.03 / 2.2 XML   │
                │  PDF · XLSX · CSV · JSON     │
                └──────────────────────────────┘
                ```

                ## Fluxos de Integração
                1. **Conversão direta (1 passo):** `POST /api/v1/convert` — envia o arquivo + `targetFormat` e recebe o arquivo convertido na resposta.
                2. **Leitura, Edição e Exportação (2 passos):** `POST /api/v1/parse` (retorna JSON estruturado + validação de saldo) → ajustes na sua aplicação → `POST /api/v1/export/{format}`.

                ## Privacidade e Segurança
                - **Zero persistência:** nenhum arquivo, senha, CPF, número de conta ou transação é gravado em banco de dados ou disco permanente.
                - **Rate Limiting por IP:** `30 req/min` nas rotas de conversão (`/banks`, `/parse`, `/export`, `/convert`) e `5 req/min` em `/feedback`.

                ## Bancos Suportados (Conta Corrente e Cartão)
                Banco do Brasil (`001`), Caixa Econômica Federal (`104`), Santander (`033`), Itaú (`341`), Nubank (`260`), Stone (`197`), Mercado Pago (`323`) + fallback heurístico genérico.

                ## Contato & Projeto
                - **GitHub:** [github.com/fksegundo/openofx](https://github.com/fksegundo/openofx)
                - **LinkedIn:** [linkedin.com/in/fksegundo](https://www.linkedin.com/in/fksegundo)
                """,
            Contact = new OpenApiContact
            {
                Name = "fksegundo — GitHub & LinkedIn",
                Url = new Uri("https://github.com/fksegundo/openofx")
            },
            License = new OpenApiLicense
            {
                Name = "MIT License",
                Url = new Uri("https://opensource.org/licenses/MIT")
            }
        };
        return Task.CompletedTask;
    });
});

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseWebAssemblyDebugging();
}
else
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseRateLimiter();
app.UseAntiforgery();

app.MapOpenApi();
app.MapScalarApiReference("/api/docs", options =>
{
    options.Title = "OpenOFX — Documentação da API";
});

app.MapOpenOfxApi();
app.MapFeedbackApi();
app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveWebAssemblyRenderMode()
    .AddAdditionalAssemblies(typeof(OpenOfx.Web.Client._Imports).Assembly);

app.Run();

public partial class Program;
