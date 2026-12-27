using System.Globalization;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Session;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.RestartWhenIdle.Services;

/// <summary>
/// Holds a restart until nobody has been streaming for a minute, or until a set time.
/// A held restart is kept in memory only, so any restart clears it.
/// </summary>
public sealed class RestartQueue(
    ISessionManager sessions,
    IServiceScopeFactory scopes,
    IHttpContextAccessor httpContext,
    ILogger<RestartQueue> logger) : BackgroundService
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(5);

    // Between two episodes a client reports nothing playing for a moment, so one empty check isn't enough.
    private static readonly TimeSpan IdleFor = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan WarnBefore = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan LastWarning = TimeSpan.FromMinutes(1);

    private readonly Lock _lock = new();
    private readonly HashSet<string> _warned = new(StringComparer.Ordinal);

    // After a start, clients that were streaming need a moment to report again, so begin as "just stopped".
    private DateTime _lastStream = DateTime.UtcNow;
    private DateTime? _restartAt;
    private bool _pending;
    private bool _restarting;

    public RestartStatus GetStatus()
    {
        var streams = GetStreams();
        lock (_lock)
        {
            return new RestartStatus(
                _pending,
                _restarting,
                _restartAt,
                streams.Select(s => new ActiveStream(
                    s.UserName ?? string.Empty,
                    s.DeviceName ?? string.Empty,
                    s.NowPlayingItem?.Name ?? string.Empty,
                    s.PlayState?.IsPaused == true)).ToList());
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
            if (streams == 0 && DateTime.UtcNow - _lastStream >= IdleFor)
            {
                logger.LogInformation("Nobody is streaming: restarting Jellyfin");
                Restart();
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
            _restartAt = null;
            _warned.Clear();
        }

        logger.LogInformation("Held restart cancelled");
    }

    public void RestartNow()
    {
        lock (_lock)
        {
            Restart();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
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

            if (!_pending)
            {
                return;
            }

            if (now - _lastStream >= IdleFor || now >= _restartAt)
            {
                logger.LogInformation("Restarting Jellyfin ({Count} active streams)", streams.Count);
                Restart();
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
public sealed record RestartStatus(bool Pending, bool Restarting, DateTime? RestartAt, IReadOnlyList<ActiveStream> Streams);

/// <summary>A stream a restart would cut off.</summary>
public sealed record ActiveStream(string User, string Device, string Item, bool Paused);
