namespace OpenCorneroids.Simulation.GameRules;

/// <summary>
/// Pure decision policy for timed command-line runs (<c>--seconds</c>, <c>--frames</c>, <c>--screenshot</c>,
/// <c>--quit-after-save</c>, <c>--record</c>): whether startup saves and quits immediately, whether per-frame
/// progression ticks, when the run finishes, and which completion actions run.
/// </summary>
public readonly record struct TimedRunPolicy(
    bool ImmediateSaveAndQuit,
    bool ShouldTick,
    bool ShouldSave,
    bool ShouldScreenshot,
    bool ShouldRecord,
    bool ShouldQuit,
    bool ShouldLockInput,
    int TargetFrames,
    double? TargetSeconds,
    int MeasureFromFrame)
{
    /// <summary>Default frame count when <c>--screenshot</c> or <c>--record</c> has no explicit duration.</summary>
    public const int DefaultScreenshotFrame = 240;

    /// <summary>Frame at which FPS/timer measurement starts for long runs (skipping the startup hitch).</summary>
    public const int DefaultMeasureFromFrame = 60;

    public static TimedRunPolicy From(
        int? frames,
        float? seconds,
        string? screenshotPath,
        bool quitAfterSave,
        string? recordDir)
    {
        bool hasFrames = frames is > 0;
        bool hasSeconds = seconds is { } s && float.IsFinite(s) && s > 0f;
        bool hasDuration = hasFrames || hasSeconds;
        bool hasScreenshot = !string.IsNullOrWhiteSpace(screenshotPath);
        bool hasRecord = !string.IsNullOrWhiteSpace(recordDir);

        // --quit-after-save without --frames or --seconds saves synchronously on startup and exits at once.
        bool immediateSaveAndQuit = quitAfterSave && !hasDuration;
        bool deferredSave = quitAfterSave && hasDuration;

        // Standalone --seconds / --frames / --record runs for its target duration and quits cleanly without
        // needing --screenshot or --quit-after-save.
        bool shouldTick = !immediateSaveAndQuit && (hasDuration || hasScreenshot || hasRecord);
        bool shouldSave = deferredSave;
        bool shouldScreenshot = !immediateSaveAndQuit && hasScreenshot;
        bool shouldRecord = shouldTick && hasRecord;
        bool shouldQuit = shouldTick;
        bool shouldLockInput = shouldTick;

        int targetFrames = hasFrames ? frames!.Value : DefaultScreenshotFrame;
        double? targetSeconds = hasSeconds ? seconds!.Value : null;
        int measureFrom = targetSeconds is null
            ? Math.Clamp(targetFrames / 4, 1, DefaultMeasureFromFrame)
            : DefaultMeasureFromFrame;

        return new TimedRunPolicy(
            ImmediateSaveAndQuit: immediateSaveAndQuit,
            ShouldTick: shouldTick,
            ShouldSave: shouldSave,
            ShouldScreenshot: shouldScreenshot,
            ShouldRecord: shouldRecord,
            ShouldQuit: shouldQuit,
            ShouldLockInput: shouldLockInput,
            TargetFrames: targetFrames,
            TargetSeconds: targetSeconds,
            MeasureFromFrame: measureFrom);
    }

    /// <summary>True once the configured duration (seconds when set, otherwise target frames) has been reached.</summary>
    public bool IsDue(int worldFrames, double worldSeconds) =>
        ShouldTick && (TargetSeconds is { } due ? worldSeconds >= due : worldFrames >= TargetFrames);
}
