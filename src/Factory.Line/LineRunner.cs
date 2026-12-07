using System.Diagnostics;
using Factory.Line.Agents;
using Factory.Line.Ai;
using Factory.Line.Records;
using Factory.Line.Verifier;
using Factory.Line.Workflow;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.Logging;

namespace Factory.Line;

/// <summary>
/// Something that happened during a run, for whoever is watching (the control room).
/// </summary>
/// <param name="RunId">The run.</param>
public abstract record LineEvent(string RunId);

/// <summary>
/// A run started.
/// </summary>
public sealed record RunStarted(string RunId, string Bank, string? TraceId, string StationVersion) : LineEvent(RunId);

/// <summary>
/// The workflow invoked a station: the framework's <see cref="ExecutorInvokedEvent"/>.
/// </summary>
public sealed record StationEntered(string RunId, string Station) : LineEvent(RunId);

/// <summary>
/// A station said something: one of our <see cref="StationEvent"/>s.
/// </summary>
public sealed record StationReported(string RunId, string Station, string Message, DateTimeOffset At) : LineEvent(RunId);

/// <summary>
/// A run ended.
/// </summary>
public sealed record RunFinished(string RunId, RunOutcome Outcome) : LineEvent(RunId);

/// <summary>
/// Runs one work order through the line: builds the workflow, streams its events, records the run.
/// </summary>
/// <remarks>
/// <para>
/// <b>Streaming execution.</b> <c>InProcessExecution.RunStreamingAsync</c> starts the workflow in this process and
/// <c>WatchStreamAsync</c> yields every event as it happens: the framework's own (an executor was invoked, completed
/// or failed; the workflow yielded output) and ours (<see cref="StationEvent"/>). The stream ends when no messages are
/// left in flight.
/// </para>
/// <para>
/// There is no human request port anywhere in this graph, which is the point of a dark line: nothing in the stream
/// asks a person for anything. People act only before a run (the work order, the prompts) and after it (the field
/// run, the verdict).
/// </para>
/// </remarks>
/// <param name="options">The line's settings.</param>
/// <param name="agents">Builds the agent stations.</param>
/// <param name="store">The line's run records.</param>
/// <param name="verifier">The verifier team's agent.</param>
/// <param name="logger">Structured logs, which the dashboard links to each run's trace.</param>
public sealed class LineRunner(FactoryOptions options, StationAgents agents, RunStore store, VerifierClient verifier, ILogger<LineRunner> logger)
{
    /// <summary>
    /// The last workflow's graph as Mermaid, drawn by the framework (<c>WorkflowVisualizer.ToMermaidString</c>).
    /// </summary>
    public string? WorkflowMermaid { get; private set; }

    /// <summary>
    /// Runs the work order for <paramref name="bank"/> end to end.
    /// </summary>
    /// <param name="bank">The bank.</param>
    /// <param name="observe">Called with every <see cref="LineEvent"/>, on the workflow's thread.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    public async Task<RunOutcome> RunAsync(string bank, Action<LineEvent> observe, CancellationToken cancellationToken)
    {
        WorkOrder workOrder = WorkOrder.Load(options.WorkOrders, bank);
        string runId = $"{bank}-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}";
        string version = agents.StationVersion;
        var meter = new TokenMeter(options.TokenBudgetPerWorkOrder);
        var run = new LineRun(runId, workOrder, options, meter, store, verifier, version);
        var workbench = new Workbench(workOrder);
        var transcript = new Transcript(store, runId, options.Telemetry.RecordTranscripts);
        long started = Stopwatch.GetTimestamp();

        // The root span: everything below (workflow, agents, model calls, the A2A call into the verifier and the
        // verifier's own spans) becomes one trace per work order. Detached from whatever called us, so each run is a
        // trace of its own.
        Activity.Current = null;
        using Activity? span = LineTelemetry.Source.StartActivity($"line run {bank}", ActivityKind.Internal);
        span?.SetTag("factory.run_id", runId);
        span?.SetTag("factory.bank", bank);
        span?.SetTag("factory.station_version", version);
        using IDisposable? scope = logger.BeginScope(new Dictionary<string, object> { ["RunId"] = runId, ["Bank"] = bank });

        string model = options.Provider == ModelProvider.Scripted ? "scripted" : options.Model;
        store.StartRun(runId, bank, options.Provider.ToString(), model, version, span?.TraceId.ToString());
        observe(new RunStarted(runId, bank, span?.TraceId.ToString(), version));

        RunOutcome? outcome = null;
        try
        {
            // No gauge, no line: a run does not start until the verifier is found and its contract checks out.
            await verifier.ConnectAsync(cancellationToken);
            outcome = await StreamAsync(run, workbench, transcript, observe, cancellationToken);
        }
        catch (Exception failure) when (failure is HttpRequestException or InvalidOperationException or TaskCanceledException)
        {
            outcome = new RunOutcome(bank, false, $"the verifier could not be used: {failure.Message}", null);
            Report(run, Stations.Stop, outcome.Reason, observe);
        }

        decimal cost = meter.Cost(options.InputPricePerMillion, options.OutputPricePerMillion);
        store.FinishRun(run, outcome, cost);

        string result = outcome.Accepted ? "accepted" : "stopped";
        LineTelemetry.Runs.Add(1, new("factory.bank", bank), new("factory.outcome", result));
        LineTelemetry.RunDuration.Record(Stopwatch.GetElapsedTime(started).TotalSeconds, new KeyValuePair<string, object?>("factory.outcome", result));
        span?.SetTag("factory.outcome", result);
        span?.SetTag("factory.submissions", run.Submissions);
        span?.SetTag("gen_ai.usage.input_tokens", meter.InputTokens);
        span?.SetTag("gen_ai.usage.output_tokens", meter.OutputTokens);
        span?.SetStatus(outcome.Accepted ? ActivityStatusCode.Ok : ActivityStatusCode.Error, outcome.Reason);
        logger.LogInformation("Run {RunId} {Outcome}: {Reason} ({Submissions} submissions, {Tokens} tokens, {Cost:0.0000} USD)",
            runId, result, outcome.Reason, run.Submissions, meter.InputTokens + meter.OutputTokens, cost);

        observe(new RunFinished(runId, outcome));
        return outcome;
    }

    private async Task<RunOutcome> StreamAsync(
        LineRun run, Workbench workbench, Transcript transcript, Action<LineEvent> observe, CancellationToken cancellationToken)
    {
        string bank = run.WorkOrder.Bank;
        Microsoft.Agents.AI.Workflows.Workflow workflow = FactoryWorkflow.Build(
            run,
            agents.CreatePlanner(run.Meter, transcript),
            agents.CreateDeveloper(run.Meter, transcript, workbench),
            workbench);
        WorkflowMermaid = workflow.ToMermaidString();

        RunOutcome? outcome = null;
        await using StreamingRun stream = await InProcessExecution.RunStreamingAsync(workflow, run.WorkOrder, cancellationToken: cancellationToken);
        await foreach (WorkflowEvent evt in stream.WatchStreamAsync(cancellationToken))
        {
            switch (evt)
            {
                // The framework's own event: an executor's handler is about to run. This is what lights a station
                // up in the control room.
                case ExecutorInvokedEvent invoked:
                    observe(new StationEntered(run.RunId, invoked.ExecutorId));
                    break;

                case StationEvent station:
                    Report(run, station.Station, station.Message, observe);
                    break;

                case WorkflowOutputEvent output when output.Is(out RunOutcome? result):
                    outcome = result;
                    break;

                case ExecutorFailedEvent failed:
                    outcome = new RunOutcome(bank, false, $"{failed.ExecutorId} failed: {failed.Data?.GetType().Name}: {failed.Data?.Message}", null);
                    Report(run, failed.ExecutorId ?? Stations.Stop, outcome.Reason, observe);
                    break;

                case WorkflowErrorEvent error:
                    outcome = new RunOutcome(bank, false, $"workflow error: {error.Exception?.Message}", null);
                    break;
            }
        }

        return outcome ?? new RunOutcome(bank, false, "the workflow ended without an outcome", null);
    }

    private void Report(LineRun run, string station, string message, Action<LineEvent> observe)
    {
        store.RecordEvent(run.RunId, station, message);
        logger.LogInformation("{Station}: {Message}", station, message);
        observe(new StationReported(run.RunId, station, message, DateTimeOffset.UtcNow));
    }
}
