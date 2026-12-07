using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using A2A;
using Microsoft.Agents.AI;
using Microsoft.Extensions.Logging;

namespace Factory.Line.Verifier;

/// <summary>
/// The line's connection to the verifier team's agent: discovered by its A2A card, held to a pinned contract, called
/// like any other <see cref="AIAgent"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>A remote agent is still an <see cref="AIAgent"/>.</b> <c>card.AsAIAgent(http)</c> (Microsoft.Agents.AI.A2A)
/// returns an <see cref="AIAgent"/> whose <c>RunAsync</c> sends an A2A message and turns the reply back into an
/// <see cref="AgentResponse"/>. The verifier station neither knows nor cares that the agent is in another container,
/// owned by another team, and has no model inside.
/// </para>
/// <para>
/// <b>Pinning.</b> The card links to a contract document with a hash over the agent's name, version and schemas. If
/// <see cref="VerifierSettings.PinnedContractHash"/> is set and the verifier now publishes something else, the line
/// refuses to start: a changed gauge must be approved by a person before it measures anything.
/// </para>
/// <para>
/// All A2A use on the line's side is in this class, so churn in the preview packages stays here. The scoreboard and
/// the field run are plain HTTP: they are for the control room, not for agents.
/// </para>
/// </remarks>
public sealed class VerifierClient : IDisposable
{
    /// <summary>
    /// The contract extension the verifier's card carries: part of what the two teams agreed.
    /// </summary>
    public const string ContractExtensionUri = "https://github.com/leonio/banking-dark-factories#agent-contract-v1";

    private readonly VerifierSettings _settings;
    private readonly ILogger<VerifierClient> _logger;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _connecting = new(1, 1);
    private AIAgent? _agent;

    /// <summary>
    /// Creates a client for the verifier in <paramref name="options"/>. Nothing is called until it is needed.
    /// </summary>
    public VerifierClient(FactoryOptions options, ILogger<VerifierClient> logger)
    {
        _settings = options.Verifier;
        _logger = logger;
        _http = new HttpClient { BaseAddress = _settings.BaseUrl, Timeout = TimeSpan.FromMinutes(2) };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _settings.Token);
    }

    /// <summary>
    /// The contract hash the verifier publishes, once connected.
    /// </summary>
    public string? ContractHash { get; private set; }

    /// <summary>
    /// True when the line checks the hash against a pin; false when it trusts whatever the verifier publishes.
    /// </summary>
    public bool Pinned => _settings.PinnedContractHash is { Length: > 0 };

    /// <summary>
    /// Discovers the verifier and checks its contract, once; afterwards returns at once.
    /// </summary>
    /// <remarks>
    /// Discovery is retried for a while, because under Docker Compose the verifier may still be starting.
    /// </remarks>
    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        if (_agent is not null)
        {
            return;
        }

        await _connecting.WaitAsync(cancellationToken);
        try
        {
            if (_agent is not null)
            {
                return;
            }

            AgentCard card = await DiscoverAsync(cancellationToken);
            ContractView contract = await ReadContractAsync(card, cancellationToken);
            CheckPin(contract);

            // AsAIAgent: an AIAgent over the A2A client, using the binding the card advertises (HTTP+JSON here).
            ContractHash = contract.Hash;
            _agent = card.AsAIAgent(_http);
            _logger.LogInformation(
                "Connected to {Agent} {Version}, contract {Hash} ({Pin})",
                card.Name,
                card.Version,
                contract.Hash,
                Pinned ? "pinned" : "not pinned");
        }
        finally
        {
            _connecting.Release();
        }
    }

    /// <summary>
    /// Submits a candidate and returns the verifier's verdict.
    /// </summary>
    public async Task<VerdictView> SubmitAsync(SubmissionRequest submission, CancellationToken cancellationToken)
    {
        await ConnectAsync(cancellationToken);

        // A new session per submission: each verification stands alone, and the verifier keeps no conversation.
        AgentSession session = await _agent!.CreateSessionAsync(cancellationToken);
        string message = JsonSerializer.Serialize(submission, LineJson.Default.SubmissionRequest);
        AgentResponse response = await _agent.RunAsync(message, session, cancellationToken: cancellationToken);

        return JsonSerializer.Deserialize(response.Text, LineJson.Default.VerdictView)
            ?? throw new InvalidOperationException("The verifier answered with something that is not a verdict.");
    }

    /// <summary>
    /// The verifier's published aggregates (<c>GET /scoreboard</c>), or <see langword="null"/> when it cannot be
    /// reached.
    /// </summary>
    public async Task<ScoreboardView?> ScoreboardAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _http.GetFromJsonAsync("/scoreboard", LineJson.Default.ScoreboardView, cancellationToken);
        }
        catch (HttpRequestException unreachable)
        {
            _logger.LogWarning("The verifier's scoreboard is unreachable: {Message}", unreachable.Message);
            return null;
        }
    }

    /// <summary>
    /// Asks the verifier team's service to run every released profile against its field set (<c>POST /field</c>).
    /// </summary>
    public async Task<ScoreboardView?> RunFieldAsync(CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await _http.PostAsync("/field", content: null, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(LineJson.Default.ScoreboardView, cancellationToken);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _http.Dispose();
        _connecting.Dispose();
    }

    // Standard A2A discovery: GET {base}/.well-known/agent-card.json, retried while the verifier starts up.
    private async Task<AgentCard> DiscoverAsync(CancellationToken cancellationToken)
    {
        var resolver = new A2ACardResolver(_settings.BaseUrl, _http);
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await resolver.GetAgentCardAsync(cancellationToken);
            }
            catch (Exception failure)
                when (attempt < 30 && failure is HttpRequestException or TaskCanceledException or A2AException)
            {
                _logger.LogInformation(
                    "Waiting for the verifier at {Url} ({Reason})", _settings.BaseUrl, failure.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            }
        }
    }

    // The card points at the contract through an extension; fetch the contract and check the two agree.
    private async Task<ContractView> ReadContractAsync(AgentCard card, CancellationToken cancellationToken)
    {
        AgentExtension extension = card.Capabilities?.Extensions?.FirstOrDefault(e => e.Uri == ContractExtensionUri)
            ?? throw new InvalidOperationException("The verifier's card does not advertise a contract.");

        ContractPointer pointer = extension.Params?.Deserialize(LineJson.Default.ContractPointer)
            ?? throw new InvalidOperationException("The contract extension has no parameters.");

        // The contract URL is built from the verifier's public base URL; fetch it through the address the line uses.
        string path = new Uri(pointer.ContractUrl).PathAndQuery;
        ContractView contract = await _http.GetFromJsonAsync(path, LineJson.Default.ContractView, cancellationToken)
            ?? throw new InvalidOperationException("The verifier's contract document is empty.");

        if (contract.Hash != pointer.Hash)
        {
            throw new InvalidOperationException(
                $"The verifier's card says {pointer.Hash} but its contract says {contract.Hash}.");
        }

        return contract;
    }

    // A pinned line refuses a gauge that has changed since a person last approved it.
    private void CheckPin(ContractView contract)
    {
        if (Pinned && _settings.PinnedContractHash != contract.Hash)
        {
            throw new InvalidOperationException(
                $"The verifier now publishes contract {contract.Hash}, but the line is pinned to "
                + $"{_settings.PinnedContractHash}. A changed gauge needs a person to approve it.");
        }
    }
}
