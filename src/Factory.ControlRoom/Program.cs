// The control room: hosts the line and shows it working.
//
//   /            the factory floor: work orders in, the line lighting up station by station, the live feed
//   /runs/{id}   one run: what each station said, the verifier's verdicts, every agent's conversation
//   /verifier    the gauge: calibration, blind spots, the field run and its escapes
//   /releases    the customers' end: download a released profile, or try it on a statement
//   /verdict     the report card: exit criteria and what the evidence says
//
// The Aspire dashboard (http://localhost:18888) is the engineer's view of the same runs: traces, metrics and logs
// from both services. Every run here links to its trace there.

using Factory.ControlRoom;
using Factory.ControlRoom.Components;
using Factory.Line;
using Factory.Line.Records;
using Microsoft.AspNetCore.Http.HttpResults;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

// Options from the "Factory" section, or Factory__* environment variables in Docker. The configuration binding source
// generator (Directory.Build.props) turns this Get<T>() into compiled code instead of reflection.
FactoryOptions options = builder.Configuration.GetSection("Factory").Get<FactoryOptions>() ?? new FactoryOptions();

// The line, and the floor that runs it in the background.
builder.Services.AddFactoryLine(options);
builder.Services.AddSingleton<FactoryFloor>();
builder.Services.AddHostedService(services => services.GetRequiredService<FactoryFloor>());

// Blazor with interactive server rendering: the pages run on the server and update the browser over a SignalR
// connection, so a page can redraw the moment a station reports, with no API in between.
builder.Services.AddRazorComponents().AddInteractiveServerComponents();

// OpenTelemetry: traces, metrics and logs to the Aspire dashboard when OTEL_EXPORTER_OTLP_ENDPOINT is set.
//   Traces   the line's own spans, the workflow's, the agents', every model call, and the outgoing HTTP calls (the A2A
//            call carries the trace into the verifier). The control room's polling of the scoreboard is left out.
//   Metrics  the factory's counters (runs, rework, duration) and the model calls' token usage.
//   Logs     every station event as a structured log, linked to its run's trace.
if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
{
    builder.Services.AddOpenTelemetry()
        .ConfigureResource(resource => resource.AddService(builder.Configuration["OTEL_SERVICE_NAME"] ?? "factory"))
        .WithTracing(tracing => tracing
            .AddSource(LineTelemetry.Sources)
            .AddHttpClientInstrumentation(http => http.FilterHttpRequestMessage = request =>
                request.RequestUri?.AbsolutePath != "/scoreboard"))
        .WithMetrics(metrics => metrics.AddMeter(LineTelemetry.Meters))
        .WithLogging(configureBuilder: _ => { }, configureOptions: logging =>
        {
            logging.IncludeFormattedMessage = true;
            logging.IncludeScopes = true;
        })
        .UseOtlpExporter();
}

WebApplication app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/error", createScopeForErrors: true);
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();
app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

// A released profile, as a file to deploy. Only real releases are served; anything else is a 404.
app.MapGet(
    "/releases/{bank}/{runId}/profile.json",
    Results<PhysicalFileHttpResult, NotFound> (string bank, string runId, ReleaseCatalog releases) =>
        releases.ProfilePath(bank, runId) is { } path
            ? TypedResults.PhysicalFile(path, "application/json", $"{bank}.profile.json")
            : TypedResults.NotFound());

await app.RunAsync();
