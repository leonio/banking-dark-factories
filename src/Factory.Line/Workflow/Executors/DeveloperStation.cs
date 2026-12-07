using System.Text.Json;
using Factory.Line.Agents;
using Factory.Line.Ai;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;

namespace Factory.Line.Workflow.Executors;

/// <summary>
/// Station 2, an agent with tools: writes the profile, and rewrites it whenever a later station sends it back.
/// </summary>
/// <remarks>
/// <para>
/// <b>One executor, four inputs.</b> The developer is the target of every loop in the line: from the planner (first
/// build), the dev tests, the gatekeeper and the verifier. <see cref="Executor"/> with
/// <see cref="ProtocolBuilder.ConfigureRoutes"/> registers one handler per message type, and the workflow delivers
/// each message to the handler for its type. Each handler turns its message into an instruction; all of them share
/// one build method.
/// </para>
/// <para>
/// <b>One session for the whole run.</b> The <see cref="AgentSession"/> holds the conversation, so on rework the
/// developer remembers what it wrote and why, and fixes rather than starts again. The cost is a growing context; the
/// token budget bounds it.
/// </para>
/// <para>
/// <b>The candidate comes from the workbench.</b> What the developer <i>says</i> is recorded as its summary; what is
/// tested next is what its <c>write_profile</c> tool actually saved.
/// </para>
/// </remarks>
/// <param name="developer">The developer agent.</param>
/// <param name="workbench">The developer's tools and its current profile.</param>
/// <param name="run">The run this station belongs to.</param>
internal sealed class DeveloperStation(AIAgent developer, Workbench workbench, LineRun run)
    : Executor(Stations.Developer)
{
    private AgentSession? _session;

    /// <summary>
    /// One route per kind of instruction; every route ends in <see cref="BuildAsync"/>.
    /// </summary>
    protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocol) =>
        protocol
            .ConfigureRoutes(routes => routes
                .AddHandler<ImportPlan>(OnPlanAsync)
                .AddHandler<DevTestsFailed>(OnSamplesFailedAsync)
                .AddHandler<GateRejected>(OnGateRefusedAsync)
                .AddHandler<HoldoutFeedback>(OnVerifierRejectedAsync))
            .SendsMessage<Candidate>()
            .SendsMessage<LineStopped>();

    private ValueTask OnPlanAsync(ImportPlan plan, IWorkflowContext context, CancellationToken cancellationToken) =>
        BuildAsync(1, "building from the plan", FirstBuild(plan), context, cancellationToken);

    private ValueTask OnSamplesFailedAsync(
        DevTestsFailed failed, IWorkflowContext context, CancellationToken cancellationToken) =>
        BuildAsync(
            failed.Candidate.Round + 1,
            "rework: the samples fail",
            SamplesFailed(failed),
            context,
            cancellationToken);

    private ValueTask OnGateRefusedAsync(
        GateRejected rejected, IWorkflowContext context, CancellationToken cancellationToken) =>
        BuildAsync(
            rejected.Candidate.Round + 1,
            "rework: the gatekeeper refused it",
            GateRefused(rejected),
            context,
            cancellationToken);

    // Holdout feedback starts a new build cycle, so the rounds count from 1 again; the verifier's budget bounds it.
    private ValueTask OnVerifierRejectedAsync(
        HoldoutFeedback feedback, IWorkflowContext context, CancellationToken cancellationToken) =>
        BuildAsync(
            1,
            $"rework: the verifier rejected it ({string.Join(", ", feedback.Verdict.FailedTags)})",
            VerifierRejected(feedback),
            context,
            cancellationToken);

    private async ValueTask BuildAsync(
        int round,
        string why,
        string instruction,
        IWorkflowContext context,
        CancellationToken cancellationToken)
    {
        await context.ReportAsync(Stations.Developer, $"round {round}, {why}", cancellationToken);

        try
        {
            _session ??= await developer.CreateSessionAsync(cancellationToken);
            AgentResponse response =
                await developer.RunAsync(instruction, _session, cancellationToken: cancellationToken);

            await context.ReportAsync(Stations.Developer, $"says: {response.Text}", cancellationToken);
            await context.SendMessageAsync(new Candidate(workbench.Profile, round, response.Text), cancellationToken);
        }
        catch (TokenBudgetExceededException spent)
        {
            await context.SendMessageAsync(new LineStopped(Stations.Developer, spent.Message), cancellationToken);
        }
    }

    // ---- the instructions ------------------------------------------------------------------------------------------

    private string FirstBuild(ImportPlan plan) => $"""
        bank: {run.WorkOrder.Bank}

        Write the import profile for this bank.

        ## Work order

        {run.WorkOrder.Brief}

        ## Plan from the planner

        ```json
        {JsonSerializer.Serialize(plan, LineJson.Default.ImportPlan)}
        ```
        """;

    private static string SamplesFailed(DevTestsFailed failed) => $"""
        The line ran your profile on the samples and it is not right yet:

        {failed.Report}

        Fix the profile, run the dev tests again, and answer when every sample passes.
        """;

    private static string GateRefused(GateRejected rejected) => $"""
        The gatekeeper refused the profile:

        {string.Join("\n", rejected.Violations.Select(violation => "- " + violation))}

        Fix it in general (never by special-casing a sample), run the dev tests again, and answer.
        """;

    private static string VerifierRejected(HoldoutFeedback feedback) => $"""
        The verifier rejected submission {feedback.Verdict.SubmissionNumber}: {feedback.Verdict.Message}
        {string.Join("\n", feedback.Verdict.Problems)}

        You cannot see the holdout files. Each tag names a kind of input your profile gets wrong. Find the general
        rule in the work order that covers that kind of input, fix the profile, run the dev tests again, and answer.
        """;
}
