using Factory.Profiles;

namespace Factory.Line;

/// <summary>
/// The line's settings, bound from the <c>Factory</c> configuration section, or <c>Factory__*</c> environment
/// variables in Docker.
/// </summary>
public sealed class FactoryOptions
{
    /// <summary>
    /// Which model the agent stations run on.
    /// </summary>
    public ModelProvider Provider { get; set; } = ModelProvider.Scripted;

    /// <summary>
    /// The model name, for the OpenAI provider.
    /// </summary>
    public string Model { get; set; } = "gpt-5-mini";

    /// <summary>
    /// An OpenAI-compatible endpoint; empty for api.openai.com.
    /// </summary>
    public string? Endpoint { get; set; }

    /// <summary>
    /// The API key, for the OpenAI provider.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// How long the scripted model takes to "think", in milliseconds: slow enough for an audience to follow the line.
    /// </summary>
    public int ScriptedDelayMs { get; set; } = 600;

    /// <summary>
    /// Price per million input tokens, for the cost figures.
    /// </summary>
    public decimal InputPricePerMillion { get; set; } = 0.25m;

    /// <summary>
    /// Price per million output tokens, for the cost figures.
    /// </summary>
    public decimal OutputPricePerMillion { get; set; } = 2.00m;

    /// <summary>
    /// Tokens one work order may spend before the line stops it.
    /// </summary>
    public long TokenBudgetPerWorkOrder { get; set; } = 200_000;

    /// <summary>
    /// How many times the developer may rework a candidate before the line stops.
    /// </summary>
    public int MaxDevRounds { get; set; } = 4;

    /// <summary>
    /// The analyst's work orders: one folder per bank.
    /// </summary>
    public string? WorkOrdersDir { get; set; }

    /// <summary>
    /// The station prompts: what the factory engineer tunes.
    /// </summary>
    public string? PromptsDir { get; set; }

    /// <summary>
    /// Where <c>factory.db</c> and the releases go.
    /// </summary>
    public string? DataDir { get; set; }

    /// <summary>
    /// How to reach the verifier.
    /// </summary>
    public VerifierSettings Verifier { get; set; } = new();

    /// <summary>
    /// What to record.
    /// </summary>
    public TelemetrySettings Telemetry { get; set; } = new();

    /// <summary>
    /// The work orders folder, or <c>factory/work-orders/</c> in the repository.
    /// </summary>
    public string WorkOrders => RepoPaths.Resolve(WorkOrdersDir, "factory", "work-orders");

    /// <summary>
    /// The prompts folder, or <c>factory/prompts/</c> in the repository.
    /// </summary>
    public string Prompts => RepoPaths.Resolve(PromptsDir, "factory", "prompts");

    /// <summary>
    /// The data folder, or <c>data/factory/</c> in the repository.
    /// </summary>
    public string Data => RepoPaths.Resolve(DataDir, "data", "factory");

    /// <summary>
    /// Where accepted profiles are published: <c>releases/</c> in the data folder.
    /// </summary>
    public string Releases => Path.Combine(Data, "releases");
}

/// <summary>
/// Which model the agent stations run on.
/// </summary>
public enum ModelProvider
{
    /// <summary>
    /// A scripted stand-in: no key, deterministic, shows the machinery and says nothing about what a model can do.
    /// </summary>
    Scripted,

    /// <summary>
    /// Any OpenAI-compatible endpoint: OpenAI, Azure OpenAI's v1 API, Ollama, most gateways.
    /// </summary>
    OpenAI,
}

/// <summary>
/// How to reach the verifier team's agent.
/// </summary>
public sealed class VerifierSettings
{
    /// <summary>
    /// Where its agent card is served.
    /// </summary>
    public Uri BaseUrl { get; set; } = new("http://localhost:5180");

    /// <summary>
    /// The bearer token.
    /// </summary>
    public string Token { get; set; } = "dev-token";

    /// <summary>
    /// When set, the line refuses a verifier whose contract hash differs: a changed gauge needs a person's approval.
    /// </summary>
    public string? PinnedContractHash { get; set; }
}

/// <summary>
/// What the line records about itself.
/// </summary>
public sealed class TelemetrySettings
{
    /// <summary>
    /// Put prompts, answers and tool arguments in traces. Fine for synthetic data; switch off for customer data.
    /// </summary>
    public bool CaptureContent { get; set; } = true;

    /// <summary>
    /// Keep every station's conversation in <c>factory.db</c>.
    /// </summary>
    public bool RecordTranscripts { get; set; } = true;

    /// <summary>
    /// The Aspire dashboard, as a browser reaches it, for links to traces.
    /// </summary>
    public string DashboardUrl { get; set; } = "http://localhost:18888";
}
