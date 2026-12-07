using System.Globalization;
using Factory.Line;

namespace Factory.ControlRoom.Components;

/// <summary>
/// How the pages write numbers and links, in one place, so every page writes them the same way.
/// </summary>
/// <remarks>
/// Imported with <c>@using static</c> in <c>_Imports.razor</c>, so a page writes <c>@Tokens(run.Tokens)</c>. The
/// invariant culture keeps the control room looking the same whatever the server's locale is.
/// </remarks>
public static class Formatting
{
    /// <summary>
    /// A token count with thousands separators: <c>12,345</c>.
    /// </summary>
    public static string Tokens(long tokens) => tokens.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>
    /// A cost in US dollars to a hundredth of a cent: <c>$0.0019</c>.
    /// </summary>
    public static string Cost(decimal dollars) => dollars.ToString("$0.0000", CultureInfo.InvariantCulture);

    /// <summary>
    /// A share as a whole percentage, with no space before the sign: <c>94%</c>.
    /// </summary>
    public static string Percent(double share) => share.ToString("0%", CultureInfo.InvariantCulture);

    /// <summary>
    /// A time of day, local to the server.
    /// </summary>
    public static string Clock(DateTimeOffset at) =>
        at.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>
    /// A date and time, local to the server: <c>2027-06-01 09:30</c>.
    /// </summary>
    public static string Timestamp(DateTimeOffset at) =>
        at.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    extension(TelemetrySettings telemetry)
    {
        /// <summary>
        /// The run's trace in the Aspire dashboard.
        /// </summary>
        public string TraceUrl(string traceId) => $"{telemetry.DashboardUrl.TrimEnd('/')}/traces/detail/{traceId}";
    }
}
