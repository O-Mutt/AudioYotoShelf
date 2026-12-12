namespace AudioYotoShelf.Infrastructure.Services;

/// <summary>
/// The transfers and card sends running in this process, each with a token that Cancel and the
/// watchdog can fire. Cancel used to write only a status, which a job reads between steps; a job
/// stuck in a download or in ffmpeg never got there. One instance per process (a singleton): a
/// run in another process is still stopped by the status it reads at its next step.
/// </summary>
public sealed class TransferRuns
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, List<Run>> _runs = [];

    /// <summary>
    /// Registers a run of the transfer or playlist <paramref name="id"/>. Its token is cancelled
    /// when <paramref name="jobToken"/> is (the server is stopping), or by <see cref="Cancel"/> or
    /// <see cref="Fail"/>. Dispose it when the run ends.
    /// </summary>
    public Run Start(Guid id, CancellationToken jobToken)
    {
        var run = new Run(this, id, jobToken);
        lock (_lock)
        {
            // A list, not one entry: Hangfire can re-dispatch a job while its first run still goes.
            if (!_runs.TryGetValue(id, out var list))
                _runs[id] = list = [];
            list.Add(run);
        }
        return run;
    }

    /// <summary>Interrupts every run of <paramref name="id"/> here, as the person asked. Returns whether one was running.</summary>
    public bool Cancel(Guid id) => Stop(id, failureReason: null);

    /// <summary>Interrupts every run of <paramref name="id"/> here, which should then end as Failed with <paramref name="reason"/>.</summary>
    public bool Fail(Guid id, string reason) => Stop(id, reason);

    private bool Stop(Guid id, string? failureReason)
    {
        Run[] runs;
        lock (_lock)
        {
            if (!_runs.TryGetValue(id, out var list)) return false;
            runs = [.. list];
        }

        foreach (var run in runs)
            run.Stop(failureReason);
        return runs.Length > 0;
    }

    private void Remove(Run run)
    {
        lock (_lock)
        {
            if (!_runs.TryGetValue(run.Id, out var list)) return;
            list.Remove(run);
            if (list.Count == 0) _runs.Remove(run.Id);
        }
    }

    /// <summary>One run of a transfer or playlist send.</summary>
    public sealed class Run : IDisposable
    {
        private readonly TransferRuns _owner;
        private readonly CancellationTokenSource _stop;
        private readonly CancellationToken _jobToken;
        private readonly Lock _stateLock = new();
        private string? _failureReason;
        private bool _stopped;

        internal Run(TransferRuns owner, Guid id, CancellationToken jobToken)
        {
            _owner = owner;
            Id = id;
            _jobToken = jobToken;
            _stop = CancellationTokenSource.CreateLinkedTokenSource(jobToken);
        }

        public Guid Id { get; }

        /// <summary>Cancelled when the server stops, the person cancels, or the watchdog fails the run.</summary>
        public CancellationToken Token => _stop.Token;

        /// <summary>The server is stopping. The run should leave its status for Hangfire's re-run to carry on.</summary>
        public bool ServerStopping => _jobToken.IsCancellationRequested;

        /// <summary>The person cancelled the run (and the watchdog did not fail it).</summary>
        public bool Cancelled
        {
            get
            {
                lock (_stateLock) return _stopped && _failureReason is null;
            }
        }

        /// <summary>Set when the watchdog failed the run: the message to store.</summary>
        public string? FailureReason
        {
            get
            {
                lock (_stateLock) return _failureReason;
            }
        }

        internal void Stop(string? failureReason)
        {
            // The first reason wins: a Cancel after the watchdog failed the run must not turn it into Cancelled.
            lock (_stateLock)
            {
                if (!_stopped)
                {
                    _failureReason = failureReason;
                    _stopped = true;
                }
            }

            try
            {
                _stop.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The run ended between the lookup and the cancel.
            }
        }

        public void Dispose()
        {
            _owner.Remove(this);
            _stop.Dispose();
        }
    }
}
