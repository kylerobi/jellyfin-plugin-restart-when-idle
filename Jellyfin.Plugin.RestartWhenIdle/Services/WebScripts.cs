using System.Text.Json;

namespace Jellyfin.Plugin.RestartWhenIdle.Services;

/// <summary>The plugin's scripts for the web client, put together from the files in Web/.</summary>
public static class WebScripts
{
    private static readonly Lazy<string> Probe = new(() => Read("probe.js"));
    private static readonly Lazy<string> ClientScript = new(() => Probe.Value + "\n" + Read("client.js"));
    private static readonly Lazy<string> Worker = new(() => Read("sw.js").Replace("/*PROBE*/", Probe.Value, StringComparison.Ordinal).Replace(
        "/*PAGE*/''",
        JsonSerializer.Serialize(Read("offline.html").Replace("/*PROBE*/", Probe.Value, StringComparison.Ordinal)),
        StringComparison.Ordinal));

    /// <summary>Gets the script behind the restart popup and notice.</summary>
    public static string Client => ClientScript.Value;

    /// <summary>The service worker that answers when the site is opened while Jellyfin is down.</summary>
    /// <param name="baseUrl">Jellyfin's base URL, empty or starting with a slash.</param>
    /// <param name="serverName">The name shown on the page.</param>
    public static string ServiceWorker(string baseUrl, string serverName) => Worker.Value.Replace(
        "var config = /*CONFIG*/null;",
        "var config = " + JsonSerializer.Serialize(new { @base = baseUrl, name = serverName }) + ";",
        StringComparison.Ordinal);

    private static string Read(string name)
    {
        using var stream = typeof(Plugin).Assembly.GetManifestResourceStream(typeof(Plugin).Namespace + ".Web." + name)
            ?? throw new InvalidOperationException("Missing resource " + name);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
