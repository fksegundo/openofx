using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using OpenOfx.Core;
using OpenOfx.Core.Pdf;
using OpenOfx.Web.Client.Services;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.Services.AddSingleton<StatementConverter>();
builder.Services.AddScoped<IPdfOcrEngine, BrowserPdfOcrEngine>();
builder.Services.AddScoped(_ => new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) });

await builder.Build().RunAsync();
