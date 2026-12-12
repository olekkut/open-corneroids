namespace OpenCorneroids.Simulation.GameRules;

/// <summary>When startup CLI arguments (<c>--new-world</c>, <c>--quit-after-save</c>, duration flags) should save.</summary>
public readonly record struct StartupSavePlan(
    bool ImmediateSaveAndQuit,
    bool SaveWhenAsyncNewWorldReady,
    bool DeferredSaveAndQuit);

/// <summary>
/// Pure validation and startup-save rules for command-line arguments so empty path flags warn instead of crashing
/// later in <c>Directory.CreateDirectory</c> / file lookups, and <c>--new-world</c> saves immediately even without
/// <c>--quit-after-save</c>.
/// </summary>
public static class CliArgRules
{
    /// <summary>
    /// Validates a CLI option that requires a non-empty value (such as <c>--record</c>, <c>--screenshot</c>,
    /// <c>--byoa-dir</c>, or <c>--load</c>). Rejects empty or whitespace-only values with a warning message.
    /// </summary>
    public static bool TryRequireValue(string flag, string? rawValue, out string value, out string? warning)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            value = "";
            warning = $"{flag}: missing value";
            return false;
        }
        value = rawValue;
        warning = null;
        return true;
    }

    /// <summary>
    /// Decides when a CLI-launched world is saved:
    /// <list type="bullet">
    /// <item><c>--quit-after-save</c> without <c>--frames</c>/<c>--seconds</c>: synchronous save and quit on startup;</item>
    /// <item><c>--quit-after-save</c> with <c>--frames</c>/<c>--seconds</c>: deferred save and quit once due;</item>
    /// <item><c>--new-world</c> without <c>--quit-after-save</c> (whether interactive, screenshotted, or timed): save
    /// immediately once the async world load finishes.</item>
    /// </list>
    /// </summary>
    public static StartupSavePlan PlanStartupSave(bool hasNewWorld, TimedRunPolicy timedPolicy)
    {
        bool immediate = timedPolicy.ImmediateSaveAndQuit;
        bool deferred = timedPolicy.ShouldSave;
        bool saveOnAsyncNewWorld = hasNewWorld && !immediate && !deferred;
        return new StartupSavePlan(immediate, saveOnAsyncNewWorld, deferred);
    }
}
