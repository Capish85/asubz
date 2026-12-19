using Asubz.Plugin.Services;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Asubz.Plugin.Api;

/// <summary>Admin-only endpoints used by the plugin's settings page.</summary>
[ApiController]
[Route("Asubz")]
[Authorize(Policy = Policies.RequiresElevation)]
public sealed class AsubzController : ControllerBase
{
    private readonly SubtitleGenerator _generator;

    public AsubzController(SubtitleGenerator generator) => _generator = generator;

    public sealed record FailureDto(string Path, int Attempts, bool Skipped, string LastError, DateTime LastAttemptUtc);

    [HttpGet("Failures")]
    public ActionResult<IEnumerable<FailureDto>> GetFailures() =>
        Ok(_generator.Failures.Snapshot()
            .Select(kv => new FailureDto(kv.Key, kv.Value.Attempts, kv.Value.Attempts >= FailureStore.MaxAttempts, kv.Value.LastError, kv.Value.LastAttemptUtc))
            .OrderByDescending(f => f.LastAttemptUtc));

    /// <summary>Clear one item (?path=...) or all, so they are retried on the next run.</summary>
    [HttpDelete("Failures")]
    public ActionResult<int> ClearFailures([FromQuery] string? path) => Ok(_generator.Failures.Clear(path));

    [HttpGet("Engine/Health")]
    public async Task<ActionResult<object>> EngineHealth(CancellationToken ct)
    {
        var cfg = Plugin.Instance?.Configuration;
        if (cfg is null) return Problem("plugin not initialised");
        var engine = _generator.CreateEngine(cfg);
        if (engine is null)
            return Ok(new { ok = true, builtIn = true, modelReady = _generator.Models.IsReady(), modelMB = Local.ModelStore.TotalBytes / 1048576, threads = SubtitleGenerator.Threads(cfg) });
        var ok = await engine.IsHealthyAsync(ct).ConfigureAwait(false);
        return Ok(new { ok, builtIn = false, url = cfg.EngineUrl });
    }
}
