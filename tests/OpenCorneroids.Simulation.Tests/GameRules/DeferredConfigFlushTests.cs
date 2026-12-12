using OpenCorneroids.Simulation.GameRules;
using OpenCorneroids.Simulation.Settings;
using Xunit;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class DeferredConfigFlushTests
{
    [Fact]
    public void RapidSliderUpdates_UpdateCvarLiveAndFlushConfigOnceOnCommit()
    {
        var cvars = new CvarStore();
        var batcher = new SettingsApplyBatcher();
        var deferred = new DeferredConfigFlush();
        int writes = 0;
        bool suppress = false;

        cvars.Changed += (cvar, _) =>
            batcher.OnCvarChanged(cvar, () => writes++, () => { }, () => { }, allowConfigWrite: !suppress);

        for (int step = 1; step <= 100; step++)
        {
            double value = Math.Truncate(step * 0.02 * 100) / 100;
            bool changed = Math.Abs(cvars.Get(Cvars.Sensitivity) - value) > 1e-9;
            if (changed)
            {
                suppress = true;
                try { cvars.Set(Cvars.Sensitivity, value); }
                finally { suppress = false; }
                deferred.RecordLiveUpdate(valueChanged: true);
            }
            Assert.Equal(value, cvars.Get(Cvars.Sensitivity), 6);
            Assert.Equal(0, writes);
        }

        Assert.True(deferred.IsDirty);
        Assert.True(deferred.Flush(() => writes++));
        Assert.Equal(1, writes);
        Assert.False(deferred.IsDirty);

        // Subsequent close flush after drag-ended commit is a no-op.
        Assert.False(deferred.Flush(() => writes++));
        Assert.Equal(1, writes);
    }

    [Fact]
    public void FlushWithoutChanges_DoesNotWriteConfig()
    {
        var deferred = new DeferredConfigFlush();
        int writes = 0;

        deferred.RecordLiveUpdate(valueChanged: false);
        Assert.False(deferred.Flush(() => writes++));
        Assert.Equal(0, writes);
    }
}
