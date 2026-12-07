// The verifier: owned by the verifier team, not by the line.
//
// It holds the instruments (holdout and field sets, reference profiles) and is the only process that can read them.
// The line reaches it over A2A: it discovers the verifier by its agent card, pins its contract hash, and gets back
// counts and tags. The control room reads its scoreboard and asks it for the field run.
//
//   GET  /.well-known/agent-card.json      the A2A agent card (public)
//   GET  /.well-known/agent-contract.json  the contract the card points to (public)
//   POST /a2a/profile-verifier/...         the A2A HTTP+JSON binding (bearer token)
//   GET  /scoreboard                       calibration, submissions per bank, field results (bearer token)
//   POST /field                            run every released profile against its field set, once (bearer token)

using A2A;
using A2A.AspNetCore;
using Factory.Verifier;
using Microsoft.Agents.AI.Hosting;
using Microsoft.Agents.AI.Hosting.A2A;
using Microsoft.AspNetCore.Http.HttpResults;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

// Options from the "Verifier" section, or Verifier__* environment variables in Docker. The configuration binding
// source generator (Directory.Build.props) turns this Get<T>() into compiled code instead of reflection.
VerifierOptions options = builder.Configuration.GetSection("Verifier").Get<VerifierOptions>() ?? new();
builder.Services.AddSingleton(options);
builder.Services.AddSingleton<Instruments>();
builder.Services.AddSingleton<VerifierStore>();
builder.Services.AddSingleton<Calibration>();
builder.Services.AddSingleton<HoldoutVerifier>();
builder.Services.AddSingleton<FieldRun>();

// Auth: the A2A endpoint is protected by the host, because the framework does not do it for us.
builder.Services
    .AddAuthentication(BearerTokenHandler.SchemeName)
    .AddScheme<BearerTokenHandler.Settings, BearerTokenHandler>(
        BearerTokenHandler.SchemeName,
        settings => settings.Token = options.Token);
builder.Services.AddAuthorization();

// Minimal APIs serialise through source-generated contexts too. With reflection-based JSON switched off, ASP.NET has
// type information only for what is registered here: our own types, the A2A protocol's types (requests, tasks,
// messages, cards), and the types Agent Framework's A2A hosting adds.
builder.Services.ConfigureHttpJsonOptions(json =>
{
    json.SerializerOptions.TypeInfoResolverChain.Insert(0, VerifierJson.Default);
    json.SerializerOptions.TypeInfoResolverChain.Add(A2AJsonUtilities.DefaultOptions.TypeInfoResolver!);
    json.SerializerOptions.TypeInfoResolverChain.Add(A2AHostingJsonUtilities.DefaultOptions.TypeInfoResolver!);
});

// OpenTelemetry: traces, metrics and logs to the Aspire dashboard when OTEL_EXPORTER_OTLP_ENDPOINT is set. ASP.NET
// Core instrumentation picks up the traceparent header the line's HttpClient sends, so a verification appears inside
// the line's trace, under the A2A call that asked for it.
if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
{
    builder.Services.AddOpenTelemetry()
        .ConfigureResource(resource => resource.AddService(builder.Configuration["OTEL_SERVICE_NAME"] ?? "verifier"))
        .WithTracing(tracing => tracing
            .AddSource(VerifierTelemetry.Name, "Microsoft.Agents.AI*", "A2A*")

            // Only the requests worth a trace: verifications and field runs, not health checks or scoreboard polls.
            .AddAspNetCoreInstrumentation(aspnet => aspnet.Filter = http =>
                http.Request.Path.StartsWithSegments("/a2a") || http.Request.Path.StartsWithSegments("/field")))
        .WithMetrics(metrics => metrics
            .AddMeter(VerifierTelemetry.Name)
            .AddAspNetCoreInstrumentation())
        .WithLogging(configureBuilder: _ => { }, configureOptions: logging =>
        {
            logging.IncludeFormattedMessage = true;
            logging.IncludeScopes = true;
        })
        .UseOtlpExporter();
}

// UseClaimsBasedAgentIsolation scopes A2A tasks and sessions by the caller's identity. The contextId and taskId on
// the wire are resume handles, not authorisation, so without it two callers could share state by guessing ids. Our
// agent is stateless, but the habit costs two lines: the isolation reads the caller through IHttpContextAccessor.
builder.Services.AddHttpContextAccessor();
builder.Services.UseClaimsBasedAgentIsolation();

// Agent Framework hosting: AddAIAgent registers an AIAgent in the container under a name, built by a factory so it
// can take its dependencies from DI like anything else. AddA2AServer then wraps it in an A2A server (task store,
// message handling), and MapA2AHttpJson below exposes that server over HTTP.
IHostedAgentBuilder verifierAgent = builder
    .AddAIAgent(
        VerifierContract.AgentName,
        (services, _) => new VerifierAgent(services.GetRequiredService<HoldoutVerifier>()))
    .AddA2AServer();

WebApplication app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();

ContractDocument contract = VerifierContract.BuildDocument(options.PublicBaseUrl);

// Discovery: the standard A2A card, and the contract document it links to. Both are public; calling is not.
app.MapGet("/healthz", () => "ok");
app.MapWellKnownAgentCard(VerifierContract.BuildCard(contract, options.PublicBaseUrl));
app.MapGet(
    "/.well-known/agent-contract.json",
    () => TypedResults.Json(contract, VerifierJson.Default.ContractDocument));

// The A2A HTTP+JSON binding (POST {path}/message:send and friends), protected.
app.MapA2AHttpJson(verifierAgent, VerifierContract.A2APath).RequireAuthorization();

// For the control room: the aggregates, and the field run. Every service here is a singleton, so they are resolved
// once, up front.
VerifierStore store = app.Services.GetRequiredService<VerifierStore>();
Instruments instruments = app.Services.GetRequiredService<Instruments>();
Calibration calibration = app.Services.GetRequiredService<Calibration>();
FieldRun fieldRun = app.Services.GetRequiredService<FieldRun>();

app.MapGet("/scoreboard", () => CurrentScoreboard()).RequireAuthorization();
app.MapPost("/field", () =>
    {
        fieldRun.Run();
        return CurrentScoreboard();
    })
    .RequireAuthorization();

// Calibrate before answering anyone. Calibration logs its result where the verifier team will see it, and runs
// again by itself whenever the instruments change.
CalibrationResult first = calibration.Current();
foreach (string problem in first.Problems)
{
    app.Logger.LogError("Calibration problem: {Problem}", problem);
}

app.Logger.LogInformation("Verifier contract {Hash} at {Url}", contract.Hash, contract.Endpoint);
await app.RunAsync();

// The scoreboard for the instruments as they are now: aggregates only, plus field results in full.
JsonHttpResult<Scoreboard> CurrentScoreboard() => TypedResults.Json(
    store.Scoreboard(instruments, calibration.Current(), options.CalibrationThreshold),
    VerifierJson.Default.Scoreboard);
