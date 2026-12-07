using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Agents.AI.Workflows;

namespace Factory.Line.Workflow.Executors;

/// <summary>
/// Station 5: hands the candidate to the verifier team's agent over A2A and routes on its verdict.
/// </summary>
/// <remarks>
/// The verifier is a remote <c>AIAgent</c>; to this station it is just <c>VerifierClient.SubmitAsync</c>. The budget
/// is enforced by the verifier, so this station only reads <c>SubmissionsLeft</c>: it cannot buy itself more
/// attempts.
/// </remarks>
/// <param name="run">The run this station belongs to.</param>
internal sealed class VerifierStation(LineRun run) : Executor<GatePassed>(Stations.Verifier)
{
    /// <inheritdoc />
    protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocol) =>
        base.ConfigureProtocol(protocol)
            .SendsMessage<Accepted>()
            .SendsMessage<HoldoutFeedback>()
            .SendsMessage<LineStopped>();

    /// <inheritdoc />
    public override async ValueTask HandleAsync(
        GatePassed passed,
        IWorkflowContext context,
        CancellationToken cancellationToken = default)
    {
        await context.ReportAsync(
            Stations.Verifier, "submitting to the verifier team's agent over A2A", cancellationToken);

        var submission = new SubmissionRequest(run.RunId, run.WorkOrder.Bank, passed.Candidate.Profile);
        VerdictView verdict = await run.Verifier.SubmitAsync(submission, cancellationToken);
        run.Submissions++;
        run.Store.RecordSubmission(run.RunId, verdict);

        await context.ReportAsync(
            Stations.Verifier,
            $"submission {verdict.SubmissionNumber}: {verdict.Status}. {verdict.Message}",
            cancellationToken);

        if (verdict.Accepted)
        {
            await context.SendMessageAsync(new Accepted(passed.Candidate, verdict), cancellationToken);
        }
        else if (verdict.CandidateRejected && verdict.SubmissionsLeft > 0)
        {
            LineTelemetry.Rework.Add(1, new KeyValuePair<string, object?>("factory.station", Stations.Verifier));
            await context.SendMessageAsync(new HoldoutFeedback(passed.Candidate, verdict), cancellationToken);
        }
        else
        {
            var stopped = new LineStopped(Stations.Verifier, $"{verdict.Status}: {verdict.Message}");
            await context.SendMessageAsync(stopped, cancellationToken);
        }
    }
}

/// <summary>
/// Station 6: publishes an accepted profile and ends the run.
/// </summary>
/// <remarks>
/// In a real factory this would switch the profile on for a few customers first. Here it writes a release folder that
/// the verifier's field run reads:
/// <code>
/// releases/&lt;bank&gt;/latest.json            which release the field run should test
/// releases/&lt;bank&gt;/&lt;run&gt;/profile.json     the product
/// releases/&lt;bank&gt;/&lt;run&gt;/release.json     what accepted it, and when
/// </code>
/// </remarks>
/// <param name="run">The run this station belongs to.</param>
internal sealed class ReleaseStation(LineRun run) : Executor<Accepted>(Stations.Release)
{
    /// <summary>
    /// This executor ends the run, so it declares an output instead of messages.
    /// </summary>
    protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocol) =>
        base.ConfigureProtocol(protocol).YieldsOutput<RunOutcome>();

    /// <inheritdoc />
    public override async ValueTask HandleAsync(
        Accepted accepted,
        IWorkflowContext context,
        CancellationToken cancellationToken = default)
    {
        string bank = run.WorkOrder.Bank;
        string bankFolder = Path.Combine(run.Options.Releases, bank);
        string releaseFolder = Path.Combine(bankFolder, run.RunId);
        Directory.CreateDirectory(releaseFolder);

        DateTimeOffset now = DateTimeOffset.UtcNow;
        string profile = accepted.Candidate.Profile;
        string hash = Product.Hash(profile);

        await File.WriteAllTextAsync(Path.Combine(releaseFolder, "profile.json"), profile, cancellationToken);

        var manifest = new ReleaseManifest(run.RunId, bank, now, hash, run.StationVersion, accepted.Verdict);
        await WriteJsonAsync(Path.Combine(releaseFolder, "release.json"), manifest, LineJson.Default.ReleaseManifest);

        // The pointer the field run follows. Written last, so it never points at a half-written release.
        var pointer = new ReleasePointer(run.RunId, bank, now);
        await WriteJsonAsync(Path.Combine(bankFolder, "latest.json"), pointer, LineJson.Default.ReleasePointer);

        await context.ReportAsync(Stations.Release, $"released profile {hash}", cancellationToken);
        await context.YieldOutputAsync(new RunOutcome(bank, true, "accepted by the verifier", hash), cancellationToken);

        async Task WriteJsonAsync<T>(string path, T value, JsonTypeInfo<T> type)
        {
            await using FileStream file = File.Create(path);
            await JsonSerializer.SerializeAsync(file, value, type, cancellationToken);
        }
    }
}

/// <summary>
/// Ends a run that could not finish: any station's <see cref="LineStopped"/> lands here.
/// </summary>
/// <param name="run">The run this station belongs to.</param>
internal sealed class StopStation(LineRun run) : Executor<LineStopped>(Stations.Stop)
{
    /// <inheritdoc />
    protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocol) =>
        base.ConfigureProtocol(protocol).YieldsOutput<RunOutcome>();

    /// <inheritdoc />
    public override async ValueTask HandleAsync(
        LineStopped stopped,
        IWorkflowContext context,
        CancellationToken cancellationToken = default)
    {
        string reason = $"{stopped.Station}: {stopped.Reason}";
        await context.ReportAsync(Stations.Stop, $"stopped by {reason}", cancellationToken);
        await context.YieldOutputAsync(new RunOutcome(run.WorkOrder.Bank, false, reason, null), cancellationToken);
    }
}
