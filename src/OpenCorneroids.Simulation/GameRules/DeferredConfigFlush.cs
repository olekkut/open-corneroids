namespace OpenCorneroids.Simulation.GameRules;

/// <summary>
/// Tracks live in-memory preference updates from continuous UI controls (such as sliders) so <c>config.cfg</c> is
/// flushed to disk once on commit or dialog close rather than on every intermediate drag tick.
/// </summary>
public sealed class DeferredConfigFlush
{
    bool _dirty;

    public bool IsDirty => _dirty;

    /// <summary>Records a live update; marks the pending flush dirty when the value changed.</summary>
    public void RecordLiveUpdate(bool valueChanged)
    {
        if (valueChanged) _dirty = true;
    }

    /// <summary>Flushes at most once if dirty, clearing the dirty flag before writing.</summary>
    public bool Flush(Action writeConfig)
    {
        ArgumentNullException.ThrowIfNull(writeConfig);
        if (!_dirty) return false;
        _dirty = false;
        writeConfig();
        return true;
    }
}
