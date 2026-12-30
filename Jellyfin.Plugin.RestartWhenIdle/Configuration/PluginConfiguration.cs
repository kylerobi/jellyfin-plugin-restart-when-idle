using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.RestartWhenIdle.Configuration;

public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Gets or sets a value indicating whether Jellyfin's own Restart button waits for streams to end.</summary>
    public bool HoldRestarts { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether the web client says that Jellyfin is restarting, and refreshes afterwards.</summary>
    public bool ShowRestartNotice { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether available plugin updates are installed right before a restart.</summary>
    public bool UpdateBeforeRestart { get; set; } = true;
}
