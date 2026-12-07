using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Factory.Line;

/// <summary>
/// The names the line emits telemetry under, and its own spans and metrics.
/// </summary>
/// <remarks>
/// <para>
/// Every layer of the stack emits through .NET's <see cref="ActivitySource"/> and <see cref="Meter"/>; the host only
/// decides which names to collect and where to send them (see the control room's <c>Program.cs</c>):
/// </para>
/// <list type="bullet">
///   <item><c>Factory.Line</c>: one root span per run, so a whole work order is one trace; and the factory's own
///         metrics: runs, rework loops, run duration.</item>
///   <item><c>Microsoft.Agents.AI.Workflows</c>: the workflow run, each super-step, each executor, each message
///         (<c>WorkflowBuilder.WithOpenTelemetry</c>).</item>
///   <item><c>Factory.Line.Agents</c>: each agent run (<c>AIAgentBuilder.UseOpenTelemetry</c>).</item>
///   <item><c>Factory.Line.Ai</c>: each model call and tool call, with token counts, following the OpenTelemetry
///         GenAI semantic conventions (<c>ChatClientBuilder.UseOpenTelemetry</c>), plus token and duration
///         metrics.</item>
///   <item>HttpClient: every outgoing call, including the A2A call to the verifier, whose <c>traceparent</c>
///         header continues the trace inside the verifier.</item>
/// </list>
/// </remarks>
public static class LineTelemetry
{
    /// <summary>
    /// The line's own source and meter.
    /// </summary>
    public const string Name = "Factory.Line";

    /// <summary>
    /// The source the agents report their runs under.
    /// </summary>
    public const string AgentSourceName = "Factory.Line.Agents";

    /// <summary>
    /// The source and meter the chat clients report model and tool calls under.
    /// </summary>
    public const string ChatSourceName = "Factory.Line.Ai";

    /// <summary>
    /// Every trace source worth collecting from a host that runs the line.
    /// </summary>
    public static readonly string[] Sources = [Name, AgentSourceName, ChatSourceName, "Microsoft.Agents.AI*", "A2A*"];

    /// <summary>
    /// Every meter worth collecting from a host that runs the line.
    /// </summary>
    public static readonly string[] Meters = [Name, ChatSourceName];

    /// <summary>
    /// The root span of each run.
    /// </summary>
    public static readonly ActivitySource Source = new(Name);

    /// <summary>
    /// The factory's metrics.
    /// </summary>
    public static readonly Meter Meter = new(Name);

    /// <summary>
    /// Finished runs, by bank and outcome.
    /// </summary>
    public static readonly Counter<long> Runs = Meter.CreateCounter<long>(
        "factory.runs", description: "Runs finished, by bank and outcome.");

    /// <summary>
    /// Candidates sent back to the developer, by the station that sent them back.
    /// </summary>
    public static readonly Counter<long> Rework = Meter.CreateCounter<long>(
        "factory.rework", description: "Candidates sent back to the developer, by the station that sent them back.");

    /// <summary>
    /// How long a run takes, work order to release or stop.
    /// </summary>
    public static readonly Histogram<double> RunDuration = Meter.CreateHistogram<double>(
        "factory.run.duration", unit: "s", description: "Work order to release or stop.");
}
