using Jellyfin.Plugin.RestartWhenIdle.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.RestartWhenIdle;

/// <summary>Makes restarts asked for inside Jellyfin wait until nobody is streaming.</summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    public static Plugin? Instance { get; private set; }

    public override string Name => "Restart When Idle";

    public override string Description => "Makes Jellyfin's Restart button wait until nobody is streaming.";

    public override Guid Id => Guid.Parse("acec5daf-9f9c-442d-a8b0-b2ed75a30a9d");

    public IEnumerable<PluginPageInfo> GetPages() =>
    [
        new PluginPageInfo
        {
            Name = Name,
            DisplayName = Name,
            EmbeddedResourcePath = $"{GetType().Namespace}.Web.configPage.html",
            EnableInMainMenu = true,
            MenuIcon = "restart_alt"
        }
    ];
}
