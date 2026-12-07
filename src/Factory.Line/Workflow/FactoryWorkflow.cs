using Factory.Line.Agents;
using Factory.Line.Workflow.Executors;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;

// This namespace is called Workflow too, so the framework's type needs another name here.
using AgentWorkflow = Microsoft.Agents.AI.Workflows.Workflow;

namespace Factory.Line.Workflow;

/// <summary>
/// Wires the stations into one Agent Framework workflow: the production line.
/// </summary>
/// <remarks>
/// <code>
///   WorkOrder ─▶ planner ─ImportPlan─▶ developer ◀──────────────────────────────────┐
///                (agent)               (agent + tools)                              │ DevTestsFailed
///                                         │ Candidate                               │ GateRejected
///                                         ▼                                         │ HoldoutFeedback
///                                      dev-tests ─DevTestsPassed─▶ gatekeeper ─GatePassed─▶ verifier
///                                      (code)                      (code)                   (other team, A2A)
///                                                                                              │ Accepted
///   Any station can send LineStopped to stop.                                                  ▼
///   release and stop yield the run's RunOutcome.                                            release (code)
/// </code>
/// <para>
/// <b>How a workflow runs.</b> The graph executes in <i>super-steps</i>: every message sent in one step is delivered
/// at the start of the next, to the executors its edges lead to. That makes runs deterministic and lets the framework
/// checkpoint between steps. Cycles are allowed; they end because a station stops sending into them.
/// </para>
/// <para>
/// <b>Why a hand-built graph</b> instead of <c>AgentWorkflowBuilder</c>'s ready-made patterns (sequential,
/// concurrent, hand-off, group chat)? Those let agents decide who goes next. In a factory the order of stations is
/// policy: most stations are not agents at all, and the loops' bounds must be code. Explicit, typed edges say exactly
/// that.
/// </para>
/// <para>
/// <b>Typed edges.</b> <c>AddEdge&lt;T&gt;</c> forwards only messages of type <c>T</c>. Because every hand-off has
/// its own message type (see <c>Messages.cs</c>), routing needs no conditions on content: the type is the route.
/// </para>
/// </remarks>
public static class FactoryWorkflow
{
    /// <summary>
    /// Builds the line for one run.
    /// </summary>
    public static AgentWorkflow Build(LineRun run, AIAgent planner, AIAgent developer, Workbench workbench)
    {
        // Executors: the nodes. A new set per run, because the developer keeps its conversation in a field.
        var plan = new PlannerStation(planner, run);
        var build = new DeveloperStation(developer, workbench, run);
        var test = new DevTestStation(run);
        var gate = new GatekeeperStation(run);
        var verify = new VerifierStation(run);
        var release = new ReleaseStation(run);
        var stop = new StopStation(run);

        return new WorkflowBuilder(plan)
            .WithName("dark-factory-line")
            .WithDescription("Work order to released import profile, with no person inside the line.")
            .Route<ImportPlan>(plan, build, "plan")
            .Route<Candidate>(build, test, "candidate")
            .Route<DevTestsFailed>(test, build, "samples fail")
            .Route<DevTestsPassed>(test, gate, "samples pass")
            .Route<GateRejected>(gate, build, "refused")
            .Route<GatePassed>(gate, verify, "submit")
            .Route<HoldoutFeedback>(verify, build, "counts + tags")
            .Route<Accepted>(verify, release, "accepted")
            .Route<LineStopped>(plan, stop, "stop")
            .Route<LineStopped>(build, stop, "stop")
            .Route<LineStopped>(test, stop, "stop")
            .Route<LineStopped>(gate, stop, "stop")
            .Route<LineStopped>(verify, stop, "stop")
            .WithOutputFrom(release, stop)

            // A span for the workflow run, each super-step, each executor and each message sent between them. (The
            // workflow spans carry names and timings; the agent and chat client spans carry the content.)
            .WithOpenTelemetry()
            .Build();
    }
}

/// <summary>
/// A C# 14 extension block: a typed, labelled edge in one call.
/// </summary>
internal static class WorkflowBuilderRoutes
{
    extension(WorkflowBuilder builder)
    {
        /// <summary>
        /// Adds an edge that forwards only messages of type <typeparamref name="T"/>, labelled for the Mermaid diagram
        /// <c>WorkflowVisualizer.ToMermaidString</c> draws.
        /// </summary>
        public WorkflowBuilder Route<T>(ExecutorBinding from, ExecutorBinding to, string label) =>
            builder.AddEdge<T>(from, to, condition: message => message is not null, label: label);
    }
}
