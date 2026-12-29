using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Mvc;

namespace OpenOfx.Web.Endpoints;

public sealed class FeedbackFileDetail
{
    public string FileName { get; set; } = string.Empty;
    public string? DetectedParser { get; set; }
    public string? Detail { get; set; }
    public string? AnonymizedDiagnostic { get; set; }
}

public sealed class FeedbackRequest
{
    public bool IsBug { get; set; } = true;
    public string BankName { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string? ContactEmail { get; set; }
    public string? AnonymizedDiagnostic { get; set; }
    public List<FeedbackFileDetail>? Files { get; set; }
}

public static class FeedbackEndpoints
{
    public static RouteGroupBuilder MapFeedbackApi(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1")
            .WithTags("Feedback")
            .DisableAntiforgery()
            .RequireRateLimiting("api-feedback")
            .ExcludeFromDescription();

        group.MapPost("/feedback", async (
            [FromBody] FeedbackRequest req,
            IHttpClientFactory httpClientFactory,
            ILoggerFactory loggerFactory,
            CancellationToken ct) =>
        {
            var hasFiles = req.Files is { Count: > 0 };
            if (string.IsNullOrWhiteSpace(req.BankName) && string.IsNullOrWhiteSpace(req.Message) && !hasFiles)
                return Results.BadRequest(new { error = "Informe o banco, selecione um arquivo ou descreva o problema." });

            var logger = loggerFactory.CreateLogger("OpenOfx.Feedback");
            var bank = string.IsNullOrWhiteSpace(req.BankName) ? "Não informado" : req.BankName.Trim();
            var title = req.IsBug
                ? $"[Erro de Conversão] {bank}"
                : $"[Novo Banco] {bank}";

            var bodySb = new StringBuilder();
            bodySb.AppendLine($"**Tipo:** {(req.IsBug ? "Erro na leitura/conversão" : "Solicitação de suporte a banco/layout")}");
            bodySb.AppendLine($"**Banco:** {bank}");
            if (!string.IsNullOrWhiteSpace(req.ContactEmail))
                bodySb.AppendLine($"**E-mail para notificação:** {req.ContactEmail.Trim()}");

            if (!string.IsNullOrWhiteSpace(req.Message))
            {
                bodySb.AppendLine();
                bodySb.AppendLine("### Relato geral");
                bodySb.AppendLine(req.Message.Trim());
            }

            if (req.Files is { Count: > 0 })
            {
                bodySb.AppendLine();
                bodySb.AppendLine("### Arquivos reportados");
                foreach (var f in req.Files)
                {
                    bodySb.AppendLine($"#### `{Path.GetExtension(f.FileName).ToLowerInvariant()}` — Parser: {f.DetectedParser ?? "N/A"}");
                    if (!string.IsNullOrWhiteSpace(f.Detail))
                        bodySb.AppendLine($"- **Detalhe:** {f.Detail.Trim()}");
                    if (!string.IsNullOrWhiteSpace(f.AnonymizedDiagnostic))
                    {
                        bodySb.AppendLine("```text");
                        bodySb.AppendLine(f.AnonymizedDiagnostic.Trim());
                        bodySb.AppendLine("```");
                    }
                }
            }
            else if (!string.IsNullOrWhiteSpace(req.AnonymizedDiagnostic))
            {
                bodySb.AppendLine();
                bodySb.AppendLine("### Estrutura técnica anônima");
                bodySb.AppendLine("```text");
                bodySb.AppendLine(req.AnonymizedDiagnostic.Trim());
                bodySb.AppendLine("```");
            }

            // Aponte OPENOFX_GITHUB_REPO para um repositório PRIVADO de triagem (ex: fksegundo/openofx-inbox)
            // para que o e-mail opcional de notificação nunca fique público.
            var token = Environment.GetEnvironmentVariable("OPENOFX_GITHUB_TOKEN");
            var repo = Environment.GetEnvironmentVariable("OPENOFX_GITHUB_REPO");

            if (!string.IsNullOrWhiteSpace(token) && !string.IsNullOrWhiteSpace(repo))
            {
                try
                {
                    var http = httpClientFactory.CreateClient();
                    http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("OpenOFX-Bot", "1.0"));
                    http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

                    var labels = req.IsBug ? new[] { "bug", "parser" } : new[] { "enhancement", "bank-support" };
                    var payload = new { title, body = bodySb.ToString(), labels };

                    using var resp = await http.PostAsJsonAsync($"https://api.github.com/repos/{repo}/issues", payload, ct);
                    if (resp.IsSuccessStatusCode)
                    {
                        var created = await resp.Content.ReadFromJsonAsync<GitHubIssueResponse>(ct);
                        return Results.Ok(new
                        {
                            status = "created",
                            issueNumber = created?.Number,
                            message = $"Obrigado! Seu relato foi registrado com sucesso (#{created?.Number})."
                        });
                    }

                    logger.LogWarning("GitHub API returned {StatusCode} while creating feedback issue.", (int)resp.StatusCode);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Failed to post automated GitHub issue.");
                }
            }

            logger.LogInformation("Feedback received (GitHub triage repo not configured): {Title}", title);
            return Results.Ok(new
            {
                status = "received",
                message = "Obrigado! Seu relato foi recebido com sucesso."
            });
        })
        .WithName("SubmitFeedback")
        .WithSummary("Envia relato de erro ou pedido de novo banco (com e-mail opcional).")
        .WithDescription("Recebe relatos anônimos e, quando OPENOFX_GITHUB_TOKEN e OPENOFX_GITHUB_REPO (repositório privado de triagem) estiverem configurados, cria uma issue privada automaticamente. Limite: 5 requisições/minuto por IP.");

        return group;
    }

    private sealed class GitHubIssueResponse
    {
        public int Number { get; set; }
    }
}
