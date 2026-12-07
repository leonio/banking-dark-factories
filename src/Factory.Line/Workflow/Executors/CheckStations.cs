using Factory.Line.Agents;
using Factory.Profiles;
using Microsoft.Agents.AI.Workflows;

namespace Factory.Line.Workflow.Executors;

/// <summary>
/// Station 3, plain code: runs the candidate on the samples and decides the route.
/// </summary>
/// <remarks>
/// <para>
/// <b>The model gives an answer; code decides the route.</b> The developer may say "done" whatever its tests said.
/// This station runs the samples itself, and the loop's bound (<see cref="FactoryOptions.MaxDevRounds"/>) lives here,
/// in one testable place, not in a prompt.
/// </para>
/// <para>
/// A workflow cycle (developer → dev tests → developer) is fine: it ends because this station stops sending
/// <see cref="DevTestsFailed"/> once the rounds are used.
/// </para>
/// </remarks>
/// <param name="run">The run this station belongs to.</param>
internal sealed class DevTestStation(LineRun run) : Executor<Candidate>(Stations.DevTests)
{
    /// <inheritdoc />
    protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocol) =>
        base.ConfigureProtocol(protocol)
            .SendsMessage<DevTestsPassed>()
            .SendsMessage<DevTestsFailed>()
            .SendsMessage<LineStopped>();

    /// <inheritdoc />
    public override async ValueTask HandleAsync(
        Candidate candidate,
        IWorkflowContext context,
        CancellationToken cancellationToken = default)
    {
        DevTestReport report = DevTestReport.Run(candidate.Profile, run.WorkOrder.Samples);
        await context.ReportAsync(Stations.DevTests, $"round {candidate.Round}: {report.Summary}", cancellationToken);

        if (report.Passed)
        {
            var passed = new DevTestsPassed(candidate, run.WorkOrder.Samples.Count);
            await context.SendMessageAsync(passed, cancellationToken);
        }
        else if (candidate.Round < run.Options.MaxDevRounds)
        {
            LineTelemetry.Rework.Add(1, new KeyValuePair<string, object?>("factory.station", Stations.DevTests));
            await context.SendMessageAsync(new DevTestsFailed(candidate, report.Text), cancellationToken);
        }
        else
        {
            string reason = $"the samples still fail after {candidate.Round} rounds: {report.Summary}";
            await context.SendMessageAsync(new LineStopped(Stations.DevTests, reason), cancellationToken);
        }
    }
}

/// <summary>
/// Station 4, plain code: the factory's rules, checked before a candidate leaves the line. Deterministic, no model.
/// </summary>
/// <remarks>
/// <para>
/// Passing the samples is necessary, not sufficient. These rules are owned by the factory engineer and hold for every
/// bank; a profile that breaks one is refused however well it tests.
/// </para>
/// <list type="bullet">
///   <item><b>No silent skipping.</b> <c>onBadRow</c> must be <c>reject</c>. A profile that drops rows it cannot read
///         passes a sample whose odd row happens not to matter, and then loses a real payment without a word.</item>
///   <item><b>No hiding transactions.</b> A skip rule must not match a real transaction in the samples. Skipping the
///         row a profile cannot handle is the plainest form of overfitting.</item>
/// </list>
/// </remarks>
/// <param name="run">The run this station belongs to.</param>
internal sealed class GatekeeperStation(LineRun run) : Executor<DevTestsPassed>(Stations.Gatekeeper)
{
    /// <inheritdoc />
    protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocol) =>
        base.ConfigureProtocol(protocol)
            .SendsMessage<GatePassed>()
            .SendsMessage<GateRejected>()
            .SendsMessage<LineStopped>();

    /// <inheritdoc />
    public override async ValueTask HandleAsync(
        DevTestsPassed passed,
        IWorkflowContext context,
        CancellationToken cancellationToken = default)
    {
        Candidate candidate = passed.Candidate;
        IReadOnlyList<string> violations = Check(candidate.Profile, run.WorkOrder);

        if (violations.Count == 0)
        {
            await context.ReportAsync(
                Stations.Gatekeeper, "passed: no silent skipping, no hidden transactions", cancellationToken);
            await context.SendMessageAsync(new GatePassed(candidate), cancellationToken);
            return;
        }

        await context.ReportAsync(Stations.Gatekeeper, $"refused: {string.Join("; ", violations)}", cancellationToken);
        if (candidate.Round < run.Options.MaxDevRounds)
        {
            LineTelemetry.Rework.Add(1, new KeyValuePair<string, object?>("factory.station", Stations.Gatekeeper));
            await context.SendMessageAsync(new GateRejected(candidate, violations), cancellationToken);
        }
        else
        {
            string reason = $"still refused after {candidate.Round} rounds: {violations[0]}";
            await context.SendMessageAsync(new LineStopped(Stations.Gatekeeper, reason), cancellationToken);
        }
    }

    /// <summary>
    /// The factory's rules.
    /// </summary>
    public static IReadOnlyList<string> Check(string profileJson, WorkOrder workOrder)
    {
        if (!ImportProfile.TryParse(profileJson, out ImportProfile? profile, out IReadOnlyList<string> problems))
        {
            return problems;
        }

        List<string> violations = [];
        if (profile.OnBadRow != BadRow.Reject)
        {
            violations.Add(
                $"onBadRow is \"{profile.OnBadRow}\": a profile may not drop rows it cannot read, because that loses "
                + "money without a word. Use \"reject\", and name the rows that are not transactions in "
                + "skipRowsStartingWith.");
        }

        List<string> descriptions =
        [
            .. workOrder.Samples
                .SelectMany(sample => sample.Expected.Transactions)
                .Select(transaction => transaction.Description),
        ];

        foreach (string prefix in profile.SkipRowsStartingWith)
        {
            string? hidden = descriptions.Find(description =>
                description.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

            if (hidden is not null)
            {
                violations.Add($"skip rule \"{prefix}\" hides a real transaction in the samples (\"{hidden}\").");
            }
        }

        return violations;
    }
}
