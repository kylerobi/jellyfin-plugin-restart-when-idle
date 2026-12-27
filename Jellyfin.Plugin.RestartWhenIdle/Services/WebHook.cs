using System.Text;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.RestartWhenIdle.Services;

/// <summary>
/// Adds client.js to the web client's page as Jellyfin serves it, so pressing Restart can show who is still watching.
/// Runs in front of Jellyfin's own pipeline, so paths still include the base URL. Nothing on disk is changed.
/// </summary>
public sealed class WebHook(IServerConfigurationManager serverConfig, ILogger<WebHook> logger) : IStartupFilter
{
    private const string Marker = "data-restart-when-idle";

    private static readonly string Version = typeof(WebHook).Assembly.GetName().Version?.ToString() ?? "1";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((HttpContext context, Func<Task> nextStep) => InvokeAsync(context, nextStep));
        next(app);
    };

    /// <summary>The page with the script tag, or null to serve it unchanged.</summary>
    private static byte[]? AddScript(byte[] bytes, string baseUrl)
    {
        var html = Encoding.UTF8.GetString(bytes);
        var at = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
        return at < 0 || html.Contains(Marker, StringComparison.Ordinal)
            ? null
            : Encoding.UTF8.GetBytes(html.Insert(at, $"<script defer {Marker} src=\"{baseUrl}/RestartWhenIdle/client.js?v={Version}\"></script>"));
    }

    private string GetBaseUrl()
    {
        var url = (((NetworkConfiguration)serverConfig.GetConfiguration("network")).BaseUrl ?? string.Empty).Trim().Trim('/');
        return url.Length == 0 ? string.Empty : "/" + url;
    }

    private async Task InvokeAsync(HttpContext context, Func<Task> next)
    {
        var path = context.Request.Path.Value ?? string.Empty;
        var isPage = HttpMethods.IsGet(context.Request.Method)
            && (path.EndsWith("/web/", StringComparison.OrdinalIgnoreCase) || path.EndsWith("/web/index.html", StringComparison.OrdinalIgnoreCase));
        if (!isPage)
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
                if (AddScript(bytes, GetBaseUrl()) is { } edited)
                {
                    bytes = edited;
                    context.Response.Headers.ETag = default;
                    context.Response.Headers.LastModified = default;
                    context.Response.Headers.CacheControl = "no-cache";
                    context.Response.ContentLength = bytes.Length;
                }
            }
            catch (Exception ex)
            {
                // Never break the web client because of this plugin: serve the page unchanged.
                logger.LogError(ex, "Couldn't add the restart popup to the web client");
            }
        }

        if (bytes.Length > 0)
        {
            await original.WriteAsync(bytes, context.RequestAborted).ConfigureAwait(false);
        }
    }
}
