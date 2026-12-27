using Jellyfin.Plugin.RestartWhenIdle.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.RestartWhenIdle.Api;

/// <summary>Endpoints behind the plugin's Dashboard page. Administrators only.</summary>
[ApiController]
[Authorize(Policy = "RequiresElevation")]
[Route("RestartWhenIdle")]
public class RestartWhenIdleController(RestartQueue queue) : ControllerBase
{
    /// <summary>The script behind the popup. The web client loads it before anyone signs in; it holds nothing private.</summary>
    [AllowAnonymous]
    [HttpGet("client.js")]
    public ActionResult Client()
    {
        var stream = typeof(Plugin).Assembly.GetManifestResourceStream(typeof(Plugin).Namespace + ".Web.client.js");
        if (stream is null)
        {
            return NotFound();
        }

        Response.Headers.CacheControl = "public, max-age=86400";
        return File(stream, "application/javascript; charset=utf-8");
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
