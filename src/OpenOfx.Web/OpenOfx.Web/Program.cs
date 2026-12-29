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
                API REST **stateless e open source (MIT)** para conversão bidirecional de extratos bancários e faturas de cartão de crédito entre **PDF, OFX, CSV e XLSX**.

                ## Privacidade e Limites
                - **Zero persistência:** nenhum arquivo, senha, CPF, número de conta ou lançamento é armazenado em banco de dados ou disco.
                - **Tamanho máximo:** `15 MB` por arquivo.
                - **Rate Limiting:** `30 requisições/minuto` por IP.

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
    options.Favicon = "/favicon.svg";
    options.DefaultHttpClient = new(ScalarTarget.Shell, ScalarClient.Curl);
    options.EnabledTargets = [ScalarTarget.Shell, ScalarTarget.CSharp, ScalarTarget.JavaScript, ScalarTarget.Node, ScalarTarget.Python];
    options.ExpandAllResponses = true;
});

app.MapOpenOfxApi();
app.MapFeedbackApi();
app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveWebAssemblyRenderMode()
    .AddAdditionalAssemblies(typeof(OpenOfx.Web.Client._Imports).Assembly);

app.Run();

public partial class Program;
