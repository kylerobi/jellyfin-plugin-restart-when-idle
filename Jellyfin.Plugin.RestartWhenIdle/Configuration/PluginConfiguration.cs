using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.RestartWhenIdle.Configuration;

public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Gets or sets a value indicating whether Jellyfin's own Restart button waits for streams to end.</summary>
    public bool HoldRestarts { get; set; } = true;
}
