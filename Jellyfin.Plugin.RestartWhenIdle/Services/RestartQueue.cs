using System.Globalization;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Session;
using MediaBrowser.Model.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.RestartWhenIdle.Services;

/// <summary>
/// Holds a restart until nobody has been streaming for a while (a minute, unless set otherwise), or until a set time.
/// Plugin updates are installed first if that's turned on, so one restart covers them.
/// A held restart is kept in memory only, so any restart clears it.
/// </summary>
public sealed class RestartQueue(
    ISessionManager sessions,
    IServiceScopeFactory scopes,
    ITaskManager tasks,
    IHttpContextAccessor httpContext,
    ILogger<RestartQueue> logger) : BackgroundService
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(5);

    // After a start, clients that were streaming need a moment to report again.
    private static readonly TimeSpan SettleAfterStart = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan WarnBefore = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan LastWarning = TimeSpan.FromMinutes(1);

    private const string UpdateTask = "PluginUpdates";

    // Updates that take longer than this are given up, so a slow download can't block the restart.
    private static readonly TimeSpan UpdateLimit = TimeSpan.FromMinutes(5);

    private readonly Lock _lock = new();
    private readonly HashSet<string> _warned = new(StringComparer.Ordinal);

    private readonly DateTime _started = DateTime.UtcNow;

    private DateTime? _lastStream;   // null until someone streams after a start
    private DateTime? _restartAt;
    private bool _pending;
    private bool _restarting;
    private bool _force;     // restart even if someone is streaming, once the updates are in
    private bool _updating;
    private bool _updated;   // tried for this restart, whether or not it worked
    private CancellationToken _stopping;

    public RestartStatus GetStatus()
    {
        var streams = GetStreams();
        lock (_lock)
        {
            int? restartsIn = _pending && streams.Count == 0
                ? Math.Max(0, (int)Math.Ceiling((IdleAt() - DateTime.UtcNow).TotalSeconds))
                : null;
            return new RestartStatus(
                _pending,
                _restarting,
                _updating,
                _restartAt,
                streams.Select(s => new ActiveStream(
                    s.UserName ?? string.Empty,
                    s.DeviceName ?? string.Empty,
                    s.NowPlayingItem?.Name ?? string.Empty,
                    s.PlayState?.IsPaused == true)).ToList(),
                IdleMinutes,
                restartsIn);
        }
    }

    /// <summary>
    /// Holds a restart asked for elsewhere in Jellyfin, and tells whoever asked for it (unless their page shows the popup).
    /// </summary>
    public void Hold()
    {
        var streams = GetStreams().Count;
        lock (_lock)
        {
            if (streams == 0 && DateTime.UtcNow >= IdleAt())
            {
                logger.LogInformation("Nobody is streaming: restarting Jellyfin");
                UpdateThenRestart();
                return;
            }

            // A second press must not drop a time that was already set.
            _pending = true;
        }

        logger.LogInformation("Restart held until nobody is streaming ({Count} active)", streams);

        var user = httpContext.HttpContext?.User;
        var deviceId = user?.FindFirst("Jellyfin-DeviceId")?.Value;
        if (streams == 0 || string.IsNullOrEmpty(deviceId) || httpContext.HttpContext!.Request.Headers.ContainsKey("X-Restart-When-Idle"))
        {
            return;
        }

        var text = $"Waiting for {streams} {(streams == 1 ? "stream" : "streams")} to end. To restart anyway or cancel, open Dashboard > Restart When Idle.";
        foreach (var session in sessions.Sessions.Where(s => s.DeviceId == deviceId).ToList())
        {
            _ = ShowAsync(session, "Restart is waiting", text, CancellationToken.None);
        }
    }

    /// <summary>Holds a restart from the plugin's page.</summary>
    /// <param name="restartAt">When to restart even if someone is still streaming (UTC); null waits as long as it takes.</param>
    public void Schedule(DateTime? restartAt)
    {
        lock (_lock)
        {
            _pending = true;
            _restartAt = restartAt;
            _warned.Clear();
        }

        logger.LogInformation("Restart held until nobody is streaming; latest restart time: {RestartAt}", restartAt?.ToString("u", CultureInfo.InvariantCulture) ?? "none");
    }

    public void Cancel()
    {
        lock (_lock)
        {
            _pending = false;
            _force = false;
            _updated = false;
            _restartAt = null;
            _warned.Clear();
        }

        logger.LogInformation("Held restart cancelled");
    }

    public void RestartNow()
    {
        lock (_lock)
        {
            _force = true;
            UpdateThenRestart();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _stopping = stoppingToken;
        using var timer = new PeriodicTimer(CheckEvery);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await CheckAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Checking for active streams failed");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The server is stopping.
        }
    }

    // Paused videos count too: a restart would break them for whoever comes back to press play.
    private List<SessionInfo> GetStreams() => sessions.Sessions.Where(s => s.NowPlayingItem is not null).ToList();

    private static int IdleMinutes => Plugin.Instance?.Configuration.IdleMinutes ?? 1;

    /// <summary>
    /// When nobody has been streaming for long enough. Between two episodes a client reports nothing playing for a
    /// moment, so this is never right away. A long wait isn't repeated after every start if nobody has streamed since.
    /// </summary>
    private DateTime IdleAt() => _lastStream + TimeSpan.FromMinutes(IdleMinutes) ?? _started + SettleAfterStart;

    private async Task CheckAsync(CancellationToken cancellationToken)
    {
        var streams = GetStreams();
        var now = DateTime.UtcNow;
        List<SessionInfo> toWarn;
        int minutes;

        // Decided under the lock, so a cancel can't slip in between the decision and the restart.
        lock (_lock)
        {
            if (streams.Count > 0)
            {
                _lastStream = now;
            }

            if (!_pending || _restarting)
            {
                return;
            }

            _force |= now >= _restartAt;
            if (_force || (streams.Count == 0 && now >= IdleAt()))
            {
                // While updates install this does nothing. If someone starts watching meanwhile, the restart waits for them.
                if (!_updating)
                {
                    logger.LogInformation("Time to restart Jellyfin ({Count} active streams)", streams.Count);
                }

                UpdateThenRestart();
                return;
            }

            if (_restartAt - now is not { } left || left > WarnBefore)
            {
                return;
            }

            // Many apps show a message for only a few seconds, so warn again in the last minute. Each warning goes
            // once to each client, including those that start watching after the others were warned.
            var warning = left > LastWarning ? "first" : "last";
            toWarn = streams.Where(s => _warned.Add(warning + s.Id)).ToList();
            minutes = Math.Max(1, (int)Math.Round(left.TotalMinutes));
        }

        var text = $"The server restarts in about {minutes} {(minutes == 1 ? "minute" : "minutes")}. If your video stops, you can carry on where you left off shortly after.";
        await Task.WhenAll(toWarn.Select(s => ShowAsync(s, "Server restart", text, cancellationToken))).ConfigureAwait(false);
    }

    /// <summary>Call with the lock held.</summary>
    private void UpdateThenRestart()
    {
        if (_updating)
        {
            _pending = true;
        }
        else if (_updated || Plugin.Instance?.Configuration.UpdateBeforeRestart == false)
        {
            Restart();
        }
        else
        {
            _pending = true;
            _updating = true;
            _ = Task.Run(UpdatePluginsAsync, CancellationToken.None);
        }
    }

    /// <summary>
    /// Runs Jellyfin's own Update Plugins task, which checks for updates and installs them.
    /// Never throws: the restart goes ahead either way.
    /// </summary>
    private async Task UpdatePluginsAsync()
    {
        try
        {
            var task = tasks.ScheduledTasks.FirstOrDefault(t => t.ScheduledTask.Key == UpdateTask);
            if (task is null)
            {
                logger.LogWarning("Jellyfin has no {Task} task, so it restarts without looking for plugin updates", UpdateTask);
            }
            else
            {
                await RunAsync(task).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Couldn't update plugins before the restart");
        }

        lock (_lock)
        {
            _updating = false;

            // Cancelled meanwhile: look again next time.
            _updated = _pending;
            if (_force && _pending && !_stopping.IsCancellationRequested)
            {
                Restart();
            }
        }

        // Otherwise the next check restarts, if there is still nobody streaming.
    }

    private async Task RunAsync(IScheduledTaskWorker task)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stopping);
        limit.CancelAfter(UpdateLimit);
        try
        {
            // It may be running on its own schedule already.
            if (task.State == TaskState.Idle)
            {
                logger.LogInformation("Checking for plugin updates before the restart");
                await tasks.Execute(task, new TaskOptions()).WaitAsync(limit.Token).ConfigureAwait(false);
            }

            while (task.State != TaskState.Idle)
            {
                await Task.Delay(500, limit.Token).ConfigureAwait(false);
            }

            logger.LogInformation("Plugin updates before the restart: {Result}", task.LastExecutionResult?.Status);
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested)
        {
            logger.LogWarning("Plugin updates took too long, so Jellyfin restarts without the rest");
            if (task.State == TaskState.Running)
            {
                tasks.Cancel(task);
            }
        }
    }

    private void Restart()
    {
        using var scope = scopes.CreateScope();
        scope.ServiceProvider.GetRequiredKeyedService<ISystemManager>(HeldSystemManager.OriginalKey).Restart();
        _pending = false;
        _restarting = true;
    }

    private async Task ShowAsync(SessionInfo session, string header, string text, CancellationToken cancellationToken)
    {
        try
        {
            await sessions.SendMessageCommand(
                session.Id,
                session.Id,
                new MessageCommand { Header = header, Text = text, TimeoutMs = 15000 },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Couldn't show a message on {DeviceName} ({Client})", session.DeviceName, session.Client);
        }
    }
}

/// <summary>What the plugin's page shows.</summary>
public sealed record RestartStatus(bool Pending, bool Restarting, bool Updating, DateTime? RestartAt, IReadOnlyList<ActiveStream> Streams, int IdleMinutes, int? RestartsIn);

/// <summary>A stream a restart would cut off.</summary>
public sealed record ActiveStream(string User, string Device, string Item, bool Paused);
