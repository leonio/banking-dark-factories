using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using A2A;
using Factory.Profiles;
using Microsoft.Extensions.AI;

namespace Factory.Verifier;

/// <summary>
/// What the line sends: one candidate profile for one bank, as part of one run.
/// </summary>
/// <param name="RunId">The line's run. The budget is counted per run and bank, here, not by the caller.</param>
/// <param name="Bank">The bank the profile is for, for example <c>aster-bank</c>.</param>
/// <param name="Profile">The candidate import profile, as JSON text.</param>
public sealed record Submission(
    [property: Description("The line's run id. The submission budget is counted per run and bank.")]
    string RunId,
    [property: Description("Bank id, lower case with dashes, for example aster-bank.")]
    string Bank,
    [property: Description("The candidate import profile as JSON text, in the format of profileSchema.")]
    string Profile);

/// <summary>
/// What the verifier answers. Counts and tags only: never a holdout file, an expected value or a case name.
/// </summary>
/// <param name="Status">One of the <see cref="VerdictStatus"/> values.</param>
/// <param name="Accepted">True only when every holdout case passed.</param>
/// <param name="SubmissionNumber">
/// Which submission this was for the run and bank, counting from 1; 0 when it was not counted.
/// </param>
/// <param name="SubmissionsLeft">How many submissions remain in the budget.</param>
/// <param name="Passed">Holdout cases passed.</param>
/// <param name="Failed">Holdout cases failed.</param>
/// <param name="FailedTags">The distinct tags of the failed cases.</param>
/// <param name="Message">One sentence for the builder.</param>
/// <param name="Problems">
/// What is wrong with the profile itself. That is about the candidate, not the holdout, so it may be shared.
/// </param>
public sealed record Verdict(
    string Status,
    bool Accepted,
    int SubmissionNumber,
    int SubmissionsLeft,
    int Passed,
    int Failed,
    IReadOnlyList<string> FailedTags,
    string Message,
    IReadOnlyList<string> Problems);

/// <summary>
/// The values of <see cref="Verdict.Status"/>.
/// </summary>
public static class VerdictStatus
{
    /// <summary>
    /// Every holdout case passed.
    /// </summary>
    public const string Accepted = "accepted";

    /// <summary>
    /// At least one holdout case failed; the verdict carries the counts and the tags of the failed cases.
    /// </summary>
    public const string Rejected = "rejected";

    /// <summary>
    /// The profile could not be used at all, so no holdout case ran. Counts against the budget.
    /// </summary>
    public const string InvalidProfile = "invalid-profile";

    /// <summary>
    /// The run has used every submission it was allowed for this bank.
    /// </summary>
    public const string BudgetExhausted = "budget-exhausted";

    /// <summary>
    /// The verifier's own calibration is below its threshold, so it accepts nothing.
    /// </summary>
    public const string NotCalibrated = "not-calibrated";

    /// <summary>
    /// The verifier has no holdout set for the bank.
    /// </summary>
    public const string UnknownBank = "unknown-bank";

    /// <summary>
    /// The message was not a submission.
    /// </summary>
    public const string InvalidRequest = "invalid-request";
}

/// <summary>
/// The contract document served at <c>/.well-known/agent-contract.json</c>.
/// </summary>
/// <param name="Name">The agent's name.</param>
/// <param name="Owner">The team that owns it.</param>
/// <param name="Version">The contract version.</param>
/// <param name="Hash">What callers pin: a hash over the name, the version and the three schemas.</param>
/// <param name="Endpoint">The A2A HTTP+JSON endpoint.</param>
/// <param name="Input">JSON Schema of a <see cref="Submission"/>.</param>
/// <param name="Output">JSON Schema of a <see cref="Verdict"/>.</param>
/// <param name="ProfileSchema">JSON Schema of the import profile a submission carries.</param>
public sealed record ContractDocument(
    string Name,
    string Owner,
    string Version,
    string Hash,
    string Endpoint,
    JsonElement Input,
    JsonElement Output,
    JsonElement ProfileSchema);

/// <summary>
/// The parameters of the contract extension on the agent card: where the contract is, and its hash.
/// </summary>
/// <param name="ContractUrl">Where the contract document is served.</param>
/// <param name="Hash">The contract's hash, so a caller can check the card and the document agree.</param>
public sealed record ContractPointer(string ContractUrl, string Hash);

/// <summary>
/// The verifier's published contract: the A2A agent card, plus a contract document with typed input and output and
/// a hash a caller can pin.
/// </summary>
/// <remarks>
/// <para>
/// A2A's agent card says who an agent is and how to reach it. It does not say what a message must contain. A team
/// that depends on another team's agent needs that too, and needs to know when it changes. So the card carries an
/// extension pointing at a contract document: JSON Schemas generated from the records above, and a hash over them.
/// The line pins the hash; a changed gauge then needs a person to approve it before it measures anything.
/// </para>
/// <para>
/// <see cref="AIJsonUtilities.CreateJsonSchema"/> builds the schemas from the source-generated type information,
/// <c>[Description]</c> attributes included.
/// </para>
/// </remarks>
public static class VerifierContract
{
    /// <summary>
    /// The agent's name; also the key the A2A server is registered under.
    /// </summary>
    public const string AgentName = "profile-verifier";

    /// <summary>
    /// Where the A2A HTTP+JSON binding is mapped.
    /// </summary>
    public const string A2APath = "/a2a/profile-verifier";

    /// <summary>
    /// Identifies the contract extension on the agent card.
    /// </summary>
    public const string ExtensionUri = "https://github.com/leonio/banking-dark-factories#agent-contract-v1";

    /// <summary>
    /// Bump when the meaning of a submission or verdict changes; the hash changes with it.
    /// </summary>
    public const string Version = "1.0.0";

    /// <summary>
    /// Builds the contract document.
    /// </summary>
    public static ContractDocument BuildDocument(string publicBaseUrl)
    {
        JsonElement input = Schema(typeof(Submission), VerifierJson.Default.Options);
        JsonElement output = Schema(typeof(Verdict), VerifierJson.Default.Options);
        JsonElement profile = Schema(typeof(ImportProfile), ProfileJson.Default.Options);

        string hashed = $"{AgentName}\n{Version}\n{input.GetRawText()}\n{output.GetRawText()}\n{profile.GetRawText()}";
        string hash = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(hashed)));

        return new ContractDocument(
            AgentName,
            Owner: "verifier-team",
            Version,
            hash,
            Endpoint(publicBaseUrl),
            input,
            output,
            profile);
    }

    /// <summary>
    /// The standard A2A agent card, pointing at the contract through an extension.
    /// </summary>
    public static AgentCard BuildCard(ContractDocument contract, string publicBaseUrl) => new()
    {
        Name = AgentName,
        Description = "Runs a candidate import profile against hidden holdout files and answers with counts and tags.",
        Version = Version,
        SupportedInterfaces =
        [
            new AgentInterface
            {
                Url = contract.Endpoint,
                ProtocolBinding = ProtocolBindingNames.HttpJson,
                ProtocolVersion = "1.0",
            },
        ],
        Capabilities = new AgentCapabilities
        {
            Streaming = false,
            Extensions =
            [
                new AgentExtension
                {
                    Uri = ExtensionUri,
                    Description = "Typed input and output (JSON Schema) and a hash to pin.",
                    Required = false,
                    Params = JsonSerializer.SerializeToElement(
                        new ContractPointer(ContractUrl(publicBaseUrl), contract.Hash),
                        VerifierJson.Default.ContractPointer),
                },
            ],
        },
        DefaultInputModes = ["application/json"],
        DefaultOutputModes = ["application/json"],
        Skills =
        [
            new AgentSkill
            {
                Id = "verify-profile",
                Name = "Verify an import profile",
                Description = "Run a candidate import profile against the hidden holdout set for one bank.",
                Tags = ["verification", "holdout"],
            },
        ],
    };

    private static string Endpoint(string publicBaseUrl) => publicBaseUrl.TrimEnd('/') + A2APath;

    private static string ContractUrl(string publicBaseUrl) =>
        publicBaseUrl.TrimEnd('/') + "/.well-known/agent-contract.json";

    // The schema a model or a person would follow, generated from the record and its [Description] attributes.
    private static JsonElement Schema(Type type, JsonSerializerOptions options) =>
        AIJsonUtilities.CreateJsonSchema(type, serializerOptions: options);
}

/// <summary>
/// Source-generated JSON for everything the verifier reads and writes. No runtime reflection.
/// </summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, WriteIndented = true, NewLine = "\n")]
[JsonSerializable(typeof(Submission))]
[JsonSerializable(typeof(Verdict))]
[JsonSerializable(typeof(ContractDocument))]
[JsonSerializable(typeof(ContractPointer))]
[JsonSerializable(typeof(Scoreboard))]
[JsonSerializable(typeof(ReleasePointer))]
[JsonSerializable(typeof(IReadOnlyList<string>))]
[JsonSerializable(typeof(List<string>))]
public sealed partial class VerifierJson : JsonSerializerContext;
