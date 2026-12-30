using Jellyfin.Plugin.RestartWhenIdle.Services;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.RestartWhenIdle.Api;

/// <summary>Endpoints behind the plugin's Dashboard page. Administrators only.</summary>
[ApiController]
[Authorize(Policy = "RequiresElevation")]
[Route("RestartWhenIdle")]
public class RestartWhenIdleController(RestartQueue queue, IServerConfigurationManager serverConfig, IServerApplicationHost host) : ControllerBase
{
    /// <summary>The script behind the popup. The web client loads it before anyone signs in; it holds nothing private.</summary>
    [AllowAnonymous]
    [HttpGet("client.js")]
    public ActionResult Client()
    {
        Response.Headers.CacheControl = "public, max-age=86400";
        return Content(WebScripts.Client, "application/javascript; charset=utf-8");
    }

    /// <summary>The service worker for the site's front address, which the web client's own worker doesn't cover.</summary>
    [AllowAnonymous]
    [HttpGet("sw.js")]
    public ActionResult Worker()
    {
        if (Plugin.Instance?.Configuration.ShowRestartNotice == false)
        {
            return NotFound();
        }

        var baseUrl = WebHook.GetBaseUrl(serverConfig);
        Response.Headers["Service-Worker-Allowed"] = baseUrl + "/";

        // Not "no-cache": Cloudflare keeps .js files for hours anyway, which would delay updates.
        Response.Headers.CacheControl = "no-store";
        return Content(WebScripts.ServiceWorker(baseUrl, host.FriendlyName), "application/javascript; charset=utf-8");
    }

    [HttpGet]
    public ActionResult<RestartStatus> GetStatus() => queue.GetStatus();

    /// <summary>Restarts once nobody is streaming, or at restartAt if that comes first.</summary>
    [HttpPost]
    public ActionResult<RestartStatus> Schedule([FromQuery] DateTimeOffset? restartAt)
    {
        var now = DateTimeOffset.UtcNow;
        if (restartAt <= now || restartAt > now.AddDays(2))
        {
            return BadRequest("restartAt must be within the next two days.");
        }

        queue.Schedule(restartAt?.UtcDateTime);
        return queue.GetStatus();
    }

    [HttpPost("Now")]
    public ActionResult<RestartStatus> Now()
    {
        queue.RestartNow();
        return queue.GetStatus();
    }

    [HttpDelete]
    public ActionResult<RestartStatus> Cancel()
    {
        queue.Cancel();
        return queue.GetStatus();
    }
}
