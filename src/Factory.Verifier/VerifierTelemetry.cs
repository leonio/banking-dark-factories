using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Factory.Verifier;

/// <summary>
/// The verifier's own spans and metrics.
/// </summary>
/// <remarks>
/// .NET's <see cref="ActivitySource"/> and <see cref="Meter"/> are the OpenTelemetry API: code emits through them,
/// and the host decides (in <c>Program.cs</c>) which sources to collect and where to send them.
/// </remarks>
public static class VerifierTelemetry
{
    /// <summary>
    /// The name of the source and the meter: <c>Factory.Verifier</c>.
    /// </summary>
    public const string Name = "Factory.Verifier";

    /// <summary>
    /// Spans: one per verification, per holdout case, per calibration and per field run.
    /// </summary>
    public static readonly ActivitySource Source = new(Name);

    /// <summary>
    /// The verifier's metrics.
    /// </summary>
    public static readonly Meter Meter = new(Name);

    /// <summary>
    /// Submissions judged, by bank and status.
    /// </summary>
    public static readonly Counter<long> Submissions = Meter.CreateCounter<long>(
        "verifier.submissions", description: "Submissions judged, by bank and status.");

    /// <summary>
    /// Field escapes, by bank and severity.
    /// </summary>
    public static readonly Counter<long> Escapes = Meter.CreateCounter<long>(
        "verifier.field.escapes", description: "Accepted profiles that got a field file wrong.");
}
