namespace OpenCorneroids.Simulation.Player;

/// <summary>Details of a <c>--hold</c> step that just finished.</summary>
/// <param name="Actions">Actions that were held during the completed step.</param>
/// <param name="Seconds">Configured duration of the completed step.</param>
/// <param name="PrimaryReleased">
/// True when the completed step held <see cref="HoldScriptPlayer.PrimaryAction"/> and the following step (if any) does
/// not continue holding it.
/// </summary>
public readonly record struct HoldStepRelease(IReadOnlyCollection<string> Actions, float Seconds, bool PrimaryReleased);

/// <summary>
/// Plays back CLI <c>--hold</c> action groups sequentially: each group stays active for its configured duration,
/// carrying leftover frame time into the next step and reporting when a held primary press is released.
/// </summary>
public sealed class HoldScriptPlayer
{
    /// <summary>The <c>--hold</c> name for the primary mouse button, which has no input action of its own.</summary>
    public const string PrimaryAction = "primary";

    readonly List<(HashSet<string> Actions, float Seconds)> _holds = [];
    float _elapsed;

    /// <summary>True while at least one scripted hold step remains.</summary>
    public bool HasPending => _holds.Count > 0;

    /// <summary>
    /// Appends scripted hold groups, validating non-primary actions with <paramref name="isKnownAction"/> and reporting
    /// dropped unknown action names via <paramref name="onUnknownAction"/>.
    /// </summary>
    public void Enqueue(
        IEnumerable<(string[] Actions, float Seconds)> holds,
        Func<string, bool> isKnownAction,
        Action<string>? onUnknownAction = null)
    {
        foreach (var (actions, seconds) in holds)
        {
            var known = new HashSet<string>();
            foreach (var action in actions)
            {
                if (action == PrimaryAction) known.Add(action);
                else if (!isKnownAction(action)) onUnknownAction?.Invoke(action);
                else known.Add(action);
            }
            _holds.Add((known, seconds));
        }
        _elapsed = 0;
    }

    /// <summary>True when the active hold group currently holds <paramref name="action"/>.</summary>
    public bool IsHeld(string action) => _holds.Count > 0 && _holds[0].Actions.Contains(action);

    /// <summary>
    /// Advances the active hold step by <paramref name="delta"/> seconds. Returns true and populates
    /// <paramref name="released"/> when the current step reaches its duration.
    /// </summary>
    public bool TryAdvance(float delta, out HoldStepRelease released)
    {
        if (_holds.Count == 0)
        {
            released = default;
            return false;
        }
        _elapsed += delta;
        if (_elapsed < _holds[0].Seconds)
        {
            released = default;
            return false;
        }
        var current = _holds[0];
        _elapsed -= current.Seconds;
        bool primaryUp = current.Actions.Contains(PrimaryAction) &&
                         (_holds.Count < 2 || !_holds[1].Actions.Contains(PrimaryAction));
        _holds.RemoveAt(0);
        released = new HoldStepRelease(current.Actions, current.Seconds, primaryUp);
        return true;
    }
}
