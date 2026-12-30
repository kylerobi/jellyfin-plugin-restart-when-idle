using System.Text;
using System.Text.Encodings.Web;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.RestartWhenIdle.Services;

/// <summary>
/// Adds client.js to the web client's page as Jellyfin serves it, so pressing Restart can show who is still watching
/// and a restart shows a notice. Also adds to the web client's service worker, for people who open the site mid-restart.
/// Runs in front of Jellyfin's own pipeline, so paths still include the base URL. Nothing on disk is changed.
/// </summary>
public sealed class WebHook(IServerConfigurationManager serverConfig, IServerApplicationHost host, ILogger<WebHook> logger) : IStartupFilter
{
    private const string Marker = "data-restart-when-idle";

    private static readonly string Version = typeof(WebHook).Assembly.GetName().Version?.ToString() ?? "1";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((HttpContext context, Func<Task> nextStep) => InvokeAsync(context, nextStep));
        next(app);
    };

    /// <summary>The page with the script tag, or null to serve it unchanged.</summary>
    private static byte[]? AddScript(byte[] bytes, string baseUrl, string serverName)
    {
        var html = Encoding.UTF8.GetString(bytes);
        var at = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
        return at < 0 || html.Contains(Marker, StringComparison.Ordinal)
            ? null
            : Encoding.UTF8.GetBytes(html.Insert(at, $"<script defer {Marker} data-base=\"{HtmlEncoder.Default.Encode(baseUrl)}\" data-name=\"{HtmlEncoder.Default.Encode(serverName)}\" data-notice=\"{(ShowNotice ? 1 : 0)}\" src=\"{baseUrl}/RestartWhenIdle/client.js?v={Version}\"></script>"));
    }

    private static bool ShowNotice => Plugin.Instance?.Configuration.ShowRestartNotice != false;

    private byte[]? AddWorker(byte[] bytes) => ShowNotice
        ? [.. bytes, .. Encoding.UTF8.GetBytes("\n;" + WebScripts.ServiceWorker(GetBaseUrl(serverConfig), host.FriendlyName))]
        : null;

    internal static string GetBaseUrl(IServerConfigurationManager serverConfig)
    {
        var url = (((NetworkConfiguration)serverConfig.GetConfiguration("network")).BaseUrl ?? string.Empty).Trim().Trim('/');
        return url.Length == 0 ? string.Empty : "/" + url;
    }

    private async Task InvokeAsync(HttpContext context, Func<Task> next)
    {
        var path = context.Request.Path.Value ?? string.Empty;
        var isGet = HttpMethods.IsGet(context.Request.Method);
        var isWorker = isGet && path.EndsWith("/web/serviceworker.js", StringComparison.OrdinalIgnoreCase);
        var isPage = isGet
            && (path.EndsWith("/web/", StringComparison.OrdinalIgnoreCase) || path.EndsWith("/web/index.html", StringComparison.OrdinalIgnoreCase));
        if (!isPage && !isWorker)
        {
            await next().ConfigureAwait(false);
            return;
        }

        // Ask for the plain, whole file so it can be edited.
        var headers = context.Request.Headers;
        headers.Remove("Accept-Encoding");
        headers.Remove("If-None-Match");
        headers.Remove("If-Modified-Since");
        headers.Remove("Range");

        var original = context.Response.Body;
        using var buffer = new MemoryStream();
        context.Response.Body = buffer;
        try
        {
            await next().ConfigureAwait(false);
        }
        finally
        {
            context.Response.Body = original;
        }

        var bytes = buffer.ToArray();
        if (context.Response.StatusCode == StatusCodes.Status200OK && context.Response.Headers.ContentEncoding.Count == 0)
        {
            try
            {
                if ((isWorker ? AddWorker(bytes) : AddScript(bytes, GetBaseUrl(serverConfig), host.FriendlyName)) is { } edited)
                {
                    bytes = edited;
                    context.Response.Headers.ETag = default;
                    context.Response.Headers.LastModified = default;
                    context.Response.Headers.CacheControl = isWorker ? "no-store" : "no-cache";
                    context.Response.ContentLength = bytes.Length;
                }
            }
            catch (Exception ex)
            {
                // Never break the web client because of this plugin: serve the page unchanged.
                logger.LogError(ex, "Couldn't add the restart popup and notice to {Path}", path);
            }
        }

        if (bytes.Length > 0)
        {
            await original.WriteAsync(bytes, context.RequestAborted).ConfigureAwait(false);
        }
    }
}
