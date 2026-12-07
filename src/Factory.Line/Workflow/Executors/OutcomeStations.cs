using System.Security.Cryptography;
using System.Text;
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
        base.ConfigureProtocol(protocol).SendsMessage<Accepted>().SendsMessage<HoldoutFeedback>().SendsMessage<LineStopped>();

    /// <inheritdoc />
    public override async ValueTask HandleAsync(GatePassed passed, IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        await context.AddEventAsync(new StationEvent(Stations.Verifier, $"submitting to the verifier team's agent over A2A"), cancellationToken);

        VerdictView verdict = await run.Verifier.SubmitAsync(
            new SubmissionRequest(run.RunId, run.WorkOrder.Bank, passed.Candidate.Profile), cancellationToken);
        run.Submissions++;
        run.Store.RecordSubmission(run.RunId, verdict);
        await context.AddEventAsync(
            new StationEvent(Stations.Verifier, $"submission {verdict.SubmissionNumber}: {verdict.Status}. {verdict.Message}"), cancellationToken);

        object next = verdict switch
        {
            { Accepted: true } => new Accepted(passed.Candidate, verdict),
            { Status: "rejected" or "invalid-profile", SubmissionsLeft: > 0 } => new HoldoutFeedback(passed.Candidate, verdict),
            _ => new LineStopped(Stations.Verifier, $"{verdict.Status}: {verdict.Message}"),
        };

        if (next is HoldoutFeedback)
        {
            LineTelemetry.Rework.Add(1, new KeyValuePair<string, object?>("factory.station", Stations.Verifier));
        }

        await context.SendMessageAsync(next, cancellationToken);
    }
}

/// <summary>
/// Station 6: publishes an accepted profile and ends the run.
/// </summary>
/// <remarks>
/// In a real factory this would switch the profile on for a few customers first. Here it writes a release folder that
/// the verifier's field run reads.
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
    public override async ValueTask HandleAsync(Accepted accepted, IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        string bank = run.WorkOrder.Bank;
        string bankDir = Path.Combine(run.Options.Releases, bank);
        string releaseDir = Path.Combine(bankDir, run.RunId);
        Directory.CreateDirectory(releaseDir);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string hash = Hash(accepted.Candidate.Profile);

        await File.WriteAllTextAsync(Path.Combine(releaseDir, "profile.json"), accepted.Candidate.Profile, cancellationToken);
        await WriteJsonAsync(
            Path.Combine(releaseDir, "release.json"),
            new ReleaseManifest(run.RunId, bank, now, hash, run.StationVersion, accepted.Verdict),
            LineJson.Default.ReleaseManifest);

        // The pointer the field run follows: the latest accepted profile for this bank.
        await WriteJsonAsync(Path.Combine(bankDir, "latest.json"), new ReleasePointer(run.RunId, bank, now), LineJson.Default.ReleasePointer);

        await context.AddEventAsync(new StationEvent(Stations.Release, $"released profile {hash}"), cancellationToken);
        await context.YieldOutputAsync(new RunOutcome(bank, true, "accepted by the verifier", hash), cancellationToken);

        async Task WriteJsonAsync<T>(string path, T value, JsonTypeInfo<T> type)
        {
            await using FileStream file = File.Create(path);
            await JsonSerializer.SerializeAsync(file, value, type, cancellationToken);
        }
    }

    /// <summary>
    /// What the control room shows instead of the profile: nobody reads the product.
    /// </summary>
    public static string Hash(string profile) =>
        "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(profile)))[..12];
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
    public override async ValueTask HandleAsync(LineStopped stopped, IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        await context.AddEventAsync(new StationEvent(Stations.Stop, $"stopped by {stopped.Station}: {stopped.Reason}"), cancellationToken);
        await context.YieldOutputAsync(new RunOutcome(run.WorkOrder.Bank, false, $"{stopped.Station}: {stopped.Reason}", null), cancellationToken);
    }
}
