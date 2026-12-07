using System.Threading.Channels;
using Factory.Line;
using Factory.Line.Workflow;

namespace Factory.ControlRoom;

/// <summary>
/// The factory floor as the control room sees it: a queue of work orders, run one at a time in the background, and
/// the live state of the current run.
/// </summary>
/// <remarks>
/// <para>
/// A <see cref="BackgroundService"/>: the line runs in this process, outside any page, so closing the browser does
/// not stop a run. Pages subscribe to <see cref="Changed"/> and redraw; they never hold the run themselves.
/// </para>
/// <para>
/// One run at a time, in the order asked, so a demo always tells the same story. A real factory would run many lines
/// side by side; nothing in the line itself assumes it is alone.
/// </para>
/// <para>
/// The state is mutated only under a lock, and pages only ever see <see cref="FloorView"/>, an immutable copy taken
/// under the same lock. The runner reports from the workflow's thread while Blazor renders on its own.
/// </para>
/// </remarks>
/// <param name="runner">Runs one work order.</param>
/// <param name="logger">Logs a run that fails outright.</param>
public sealed class FactoryFloor(LineRunner runner, ILogger<FactoryFloor> logger) : BackgroundService
{
    private readonly Channel<string> _queue = Channel.CreateUnbounded<string>();
    private readonly Lock _lock = new();
    private readonly List<string> _waiting = [];
    private LiveRun? _current;
    private LiveRun? _last;
    private int _dataVersion;

    /// <summary>
    /// Raised, on whatever thread changed it, whenever the floor changes. Pages call
    /// <c>InvokeAsync(StateHasChanged)</c>.
    /// </summary>
    public event Action? Changed;

    /// <summary>
    /// The workflow graph as the framework draws it, once a run has built one.
    /// </summary>
    public string? WorkflowMermaid => runner.WorkflowMermaid;

    /// <summary>
    /// The floor as it is now: an immutable copy, safe to render.
    /// </summary>
    public FloorView View()
    {
        lock (_lock)
        {
            return new FloorView([.. _waiting], _current?.View(), _last?.View(), _dataVersion);
        }
    }

    /// <summary>
    /// Queues work orders: the analyst's end of the line.
    /// </summary>
    public void Enqueue(params IEnumerable<string> banks)
    {
        lock (_lock)
        {
            foreach (string bank in banks)
            {
                _waiting.Add(bank);
                _queue.Writer.TryWrite(bank);
            }
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Tells pages that the records changed outside a run, for example after the field run.
    /// </summary>
    public void RecordsChanged()
    {
        lock (_lock)
        {
            _dataVersion++;
        }

        Changed?.Invoke();
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (string bank in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            lock (_lock)
            {
                _waiting.Remove(bank);
            }

            try
            {
                await runner.RunAsync(bank, Observe, stoppingToken);
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                logger.LogError(failure, "The run for {Bank} failed", bank);
            }

            lock (_lock)
            {
                _last = _current ?? _last;
                _current = null;
                _dataVersion++;
            }

            Changed?.Invoke();
        }
    }

    // Called by the runner on the workflow's thread for every event.
    private void Observe(LineEvent evt)
    {
        lock (_lock)
        {
            switch (evt)
            {
                case RunStarted started:
                    _current = new LiveRun(started.RunId, started.Bank, started.TraceId, started.StationVersion);
                    _dataVersion++;
                    break;

                case StationEntered entered when _current is not null:
                    _current.Enter(entered.Station);
                    break;

                case StationReported reported when _current is not null:
                    _current.Feed.Add(reported);
                    break;

                case RunFinished finished when _current is not null:
                    _current.Outcome = finished.Outcome;
                    _current.Active = finished.Outcome.Accepted ? Stations.Release : Stations.Stop;
                    break;
            }
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// The mutable state of a run in progress; only touched under the floor's lock.
    /// </summary>
    private sealed class LiveRun(string runId, string bank, string? traceId, string stationVersion)
    {
        public Dictionary<string, int> Visits { get; } = [];

        public List<StationReported> Feed { get; } = [];

        public string? Active { get; set; }

        public RunOutcome? Outcome { get; set; }

        public void Enter(string station)
        {
            Active = station;
            Visits[station] = Visits.GetValueOrDefault(station) + 1;
        }

        public RunView View() =>
            new(runId, bank, traceId, stationVersion, Active, new Dictionary<string, int>(Visits), [.. Feed], Outcome);
    }
}

/// <summary>
/// The floor, frozen for rendering.
/// </summary>
/// <param name="Waiting">Work orders queued behind the current run.</param>
/// <param name="Current">The run in progress, if any.</param>
/// <param name="Last">The run before it.</param>
/// <param name="DataVersion">
/// Goes up when a run starts or finishes, or the field set runs: pages reload their records only when it moves, not on
/// every station event.
/// </param>
public sealed record FloorView(IReadOnlyList<string> Waiting, RunView? Current, RunView? Last, int DataVersion)
{
    /// <summary>
    /// The run to draw: the current one, or the last one when the line is idle.
    /// </summary>
    public RunView? Shown => Current ?? Last;
}

/// <summary>
/// One run, frozen for rendering.
/// </summary>
/// <param name="RunId">The run.</param>
/// <param name="Bank">The bank.</param>
/// <param name="TraceId">Its trace in the Aspire dashboard.</param>
/// <param name="StationVersion">The prompts' fingerprint.</param>
/// <param name="Active">The station the workflow last invoked.</param>
/// <param name="Visits">How often each station was invoked: more than once means rework.</param>
/// <param name="Feed">What the stations said.</param>
/// <param name="Outcome">How it ended, once it has.</param>
public sealed record RunView(
    string RunId,
    string Bank,
    string? TraceId,
    string StationVersion,
    string? Active,
    IReadOnlyDictionary<string, int> Visits,
    IReadOnlyList<StationReported> Feed,
    RunOutcome? Outcome);
