using MediaBrowser.Controller;
using MediaBrowser.Model.System;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.RestartWhenIdle.Services;

/// <summary>
/// Stands in for Jellyfin's system manager, so every restart asked for inside Jellyfin (the Dashboard button, the API,
/// other plugins) goes through <see cref="RestartQueue"/>. Everything else is passed on unchanged.
/// </summary>
public sealed class HeldSystemManager(ISystemManager jellyfin, RestartQueue queue) : ISystemManager
{
    /// <summary>The key Jellyfin's own system manager is kept under.</summary>
    public const string OriginalKey = "RestartWhenIdle.Original";

    public static void Wrap(IServiceCollection services)
    {
        // Jellyfin registers its services before asking plugins for theirs. If that ever changes, leave restarts alone.
        var original = services.LastOrDefault(d => d.ServiceType == typeof(ISystemManager) && !d.IsKeyedService);
        if (original is null)
        {
            return;
        }

        services.Remove(original);
        services.Add(new ServiceDescriptor(
            typeof(ISystemManager),
            OriginalKey,
            (provider, _) => original.ImplementationInstance
                ?? original.ImplementationFactory?.Invoke(provider)
                ?? ActivatorUtilities.CreateInstance(provider, original.ImplementationType!),
            original.Lifetime));
        services.Add(new ServiceDescriptor(
            typeof(ISystemManager),
            provider => new HeldSystemManager(
                provider.GetRequiredKeyedService<ISystemManager>(OriginalKey),
                provider.GetRequiredService<RestartQueue>()),
            original.Lifetime));
    }

    public void Restart()
    {
        if (Plugin.Instance?.Configuration.HoldRestarts == false)
        {
            jellyfin.Restart();
            return;
        }

        queue.Hold();
    }

    public void Shutdown() => jellyfin.Shutdown();

    public SystemInfo GetSystemInfo(HttpRequest request) => jellyfin.GetSystemInfo(request);

    public PublicSystemInfo GetPublicSystemInfo(HttpRequest request) => jellyfin.GetPublicSystemInfo(request);

    public SystemStorageInfo GetSystemStorageInfo() => jellyfin.GetSystemStorageInfo();
}
