using Factory.Line.Ai;
using Factory.Line.Records;
using Factory.Line.Verifier;

namespace Factory.Line.Workflow;

/// <summary>
/// Everything one run of the line shares: which work order, the budget, where to record, how to reach the verifier.
/// </summary>
/// <remarks>
/// A workflow is built per run, so the stations receive this through their constructors. Agent Framework also offers
/// workflow-scoped shared state (<c>context.QueueStateUpdateAsync</c> / <c>ReadStateAsync</c>), which is the right
/// tool for values that change during a run and must survive a checkpoint. These hardly change, so a constructor is
/// simpler.
/// </remarks>
/// <param name="RunId">A readable id: bank plus UTC time.</param>
/// <param name="WorkOrder">The work order being built.</param>
/// <param name="Options">The line's settings.</param>
/// <param name="Meter">The run's token meter and budget.</param>
/// <param name="Store">The line's run records.</param>
/// <param name="Verifier">The verifier team's agent.</param>
/// <param name="StationVersion">The fingerprint of the prompts this run used.</param>
public sealed record LineRun(
    string RunId,
    WorkOrder WorkOrder,
    FactoryOptions Options,
    TokenMeter Meter,
    RunStore Store,
    VerifierClient Verifier,
    string StationVersion)
{
    /// <summary>
    /// The planner's open questions: defects in the work order, for the analyst.
    /// </summary>
    public List<string> OpenQuestions { get; } = [];

    /// <summary>
    /// Submissions made to the verifier in this run.
    /// </summary>
    public int Submissions { get; set; }
}
