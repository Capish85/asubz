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

    /// <summary>Asubz doesn't regenerate a subtitle the user deleted. This lets those (all, or one video's) be made again.</summary>
    [HttpDelete("Deleted")]
    public ActionResult<int> ForgetDeleted([FromQuery] string? path) => Ok(_generator.Generated.ForgetDeleted(path));

    [HttpGet("Engine/Health")]
    public async Task<ActionResult<object>> EngineHealth(CancellationToken ct)
    {
        var cfg = Plugin.Instance?.Configuration;
        if (cfg is null) return Problem("plugin not initialised");
        if (cfg.UseRemoteEngine && EngineClient.UrlProblem(cfg.EngineUrl) is { } bad)
            return Ok(new { ok = false, builtIn = false, url = cfg.EngineUrl, problem = bad });
        var engine = _generator.CreateEngine(cfg);
        if (engine is null)
        {
            var platformOk = Local.NativeLoader.NativePath() is not null;
            // the speech model plus a translation model for each wanted translation
            var sets = SubtitleGenerator.WantedLanguages(cfg).Where(l => l != "en").Select(Local.ModelStore.Translation)
                .Prepend(Local.ModelStore.Parakeet).ToList();
            return Ok(new
            {
                ok = platformOk, builtIn = true, platform = Local.NativeLoader.Rid(), platformOk,
                modelReady = sets.All(_generator.Models.IsReady),
                modelMB = sets.Sum(x => x.TotalBytes) / 1048576,
                missingMB = sets.Where(x => !_generator.Models.IsReady(x)).Sum(x => x.TotalBytes) / 1048576,
                threads = SubtitleGenerator.Threads(cfg),
            });
        }
        var (ok, problem) = await engine.CheckAsync(ct).ConfigureAwait(false);
        return Ok(new { ok, builtIn = false, url = cfg.EngineUrl, problem });
    }
}
