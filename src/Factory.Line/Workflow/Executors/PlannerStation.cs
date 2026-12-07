using Factory.Line.Ai;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;

namespace Factory.Line.Workflow.Executors;

/// <summary>
/// Station 1, an agent: turns the work order into an <see cref="ImportPlan"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>An executor wraps the agent.</b> An <see cref="AIAgent"/> can be bound into a workflow directly, but then its
/// input and output are chat messages. Wrapping it in an <see cref="Executor{TInput}"/> gives the station a typed
/// input (<see cref="WorkOrder"/>) and typed outputs (<see cref="ImportPlan"/>, <see cref="LineStopped"/>), which is
/// what lets the graph route on types.
/// </para>
/// <para>
/// <b>Structured output.</b> <c>RunAsync&lt;ImportPlan&gt;</c> asks the model for JSON matching a schema generated
/// from the record (its <c>[Description]</c> attributes become the schema's descriptions) and deserialises the
/// answer. The plan is data the next station and the run record can use, not prose to be re-read.
/// </para>
/// <para>
/// <b>Open questions</b> are the planner's most useful output for people: each one is a defect in the work order.
/// They are recorded with the run and shown to the analyst; the line does not wait for an answer.
/// </para>
/// </remarks>
/// <param name="planner">The planner agent.</param>
/// <param name="run">The run this station belongs to.</param>
internal sealed class PlannerStation(AIAgent planner, LineRun run) : Executor<WorkOrder>(Stations.Planner)
{
    /// <summary>
    /// Declares what this executor sends, so the workflow can check the graph's types when it is built.
    /// </summary>
    protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocol) =>
        base.ConfigureProtocol(protocol)
            .SendsMessage<ImportPlan>()
            .SendsMessage<LineStopped>();

    /// <inheritdoc />
    public override async ValueTask HandleAsync(
        WorkOrder workOrder,
        IWorkflowContext context,
        CancellationToken cancellationToken = default)
    {
        await context.ReportAsync(
            Stations.Planner,
            $"planning from the work order and {workOrder.Samples.Count} samples",
            cancellationToken);

        try
        {
            AgentResponse<ImportPlan> response = await planner.RunAsync<ImportPlan>(
                Prompt(workOrder),
                session: null,
                serializerOptions: LineJson.Default.Options,
                cancellationToken: cancellationToken);
            ImportPlan plan = response.Result;

            run.OpenQuestions.AddRange(plan.OpenQuestions);
            foreach (string question in plan.OpenQuestions)
            {
                await context.ReportAsync(
                    Stations.Planner, $"open question for the analyst: {question}", cancellationToken);
            }

            await context.ReportAsync(
                Stations.Planner,
                $"plan: '{plan.Delimiter}', header on line {plan.HeaderLine}, {plan.DateFormat}, {plan.AmountRule}",
                cancellationToken);
            await context.SendMessageAsync(plan, cancellationToken);
        }
        catch (TokenBudgetExceededException spent)
        {
            await context.SendMessageAsync(new LineStopped(Stations.Planner, spent.Message), cancellationToken);
        }
    }

    // The work order and a preview of each sample. The "bank:" line lets the scripted model know which bank it is.
    private static string Prompt(WorkOrder workOrder) => $"""
        bank: {workOrder.Bank}

        {workOrder.Brief}

        ## Sample previews

        {string.Join("\n\n", workOrder.Samples.Select(sample => WorkOrder.Preview(sample)))}
        """;
}
