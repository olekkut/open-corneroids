using System.Runtime.CompilerServices;
using OpenCorneroids.Simulation.GameRules;

namespace OpenCorneroids.Simulation.Tests.GameRules;

public sealed class ScopedPartCacheTests
{
    sealed class FakeResourceContext { }

    [Fact]
    public void GetOrAdd_SameContextAndKey_BuildsOnceAndReuses()
    {
        var cache = new ScopedPartCache<FakeResourceContext, (ushort, int, bool), object>();
        var ctx = new FakeResourceContext();
        int builds = 0;

        var first = cache.GetOrAdd(ctx, (1, 0, true), () => { builds++; return new object(); });
        var second = cache.GetOrAdd(ctx, (1, 0, true), () => { builds++; return new object(); });

        Assert.Same(first, second);
        Assert.Equal(1, builds);
        Assert.Equal(1, cache.Count);
        Assert.True(cache.HasContext);
    }

    [Fact]
    public void GetOrAdd_DifferentContext_ClearsPreviousEntriesAndRebuilds()
    {
        var cache = new ScopedPartCache<FakeResourceContext, int, object>();
        var ctx1 = new FakeResourceContext();
        var ctx2 = new FakeResourceContext();

        var first = cache.GetOrAdd(ctx1, 1, () => new object());
        cache.GetOrAdd(ctx1, 2, () => new object());
        Assert.Equal(2, cache.Count);

        var rebuilt = cache.GetOrAdd(ctx2, 1, () => new object());

        Assert.NotSame(first, rebuilt);
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void Clear_DropsEntriesAndReleasesContextReference()
    {
        var cache = new ScopedPartCache<FakeResourceContext, int, string>();
        var weak = PopulateAndClear(cache);

        for (int i = 0; i < 4 && weak.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.Equal(0, cache.Count);
        Assert.False(cache.HasContext);
        Assert.False(weak.IsAlive);
    }

    [Fact]
    public void GetOrAdd_AfterClear_RebuildsCleanly()
    {
        var cache = new ScopedPartCache<FakeResourceContext, int, object>();
        var ctx = new FakeResourceContext();
        var before = cache.GetOrAdd(ctx, 7, () => new object());

        cache.Clear();
        Assert.Equal(0, cache.Count);
        Assert.False(cache.HasContext);

        var after = cache.GetOrAdd(ctx, 7, () => new object());
        Assert.NotSame(before, after);
        Assert.Equal(1, cache.Count);
        Assert.True(cache.HasContext);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference PopulateAndClear(ScopedPartCache<FakeResourceContext, int, string> cache)
    {
        var ctx = new FakeResourceContext();
        cache.GetOrAdd(ctx, 1, () => "part");
        var weak = new WeakReference(ctx);
        cache.Clear();
        return weak;
    }
}
