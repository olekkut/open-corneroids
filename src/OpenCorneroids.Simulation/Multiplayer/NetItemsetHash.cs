// Ours: deterministic Godot-free SHA-256 itemset hash for multiplayer handshake validation.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using OpenCorneroids.Content.Itemsets;

namespace OpenCorneroids.Simulation.Multiplayer;

/// <summary>
/// Computes a stable hexadecimal SHA-256 fingerprint for an <see cref="ItemsetDef"/> so multiplayer servers and
/// clients verify identical block, item, projectile, and blueprint definitions during the handshake.
/// </summary>
public static class NetItemsetHash
{
    /// <summary>
    /// Computes a deterministic 64-character lowercase hexadecimal SHA-256 hash over <paramref name="itemset"/>'s
    /// identity, items, blocks, projectiles, blueprints, and default items.
    /// </summary>
    public static string Compute(ItemsetDef itemset)
    {
        ArgumentNullException.ThrowIfNull(itemset);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        AppendField(hash, "v", "1");
        AppendField(hash, "key", itemset.Header.Key);
        AppendField(hash, "name", itemset.Header.Name);
        AppendField(hash, "ver", itemset.Header.Version?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
        AppendField(hash, "fp", itemset.Fingerprint);

        // Sort items by ItemId so identical definitions in different declaration orders produce the same hash.
        var sortedItems = itemset.Items.OrderBy(i => i.ItemId).ToArray();
        AppendField(hash, "items", sortedItems.Length.ToString(CultureInfo.InvariantCulture));
        for (int i = 0; i < sortedItems.Length; i++)
        {
            var item = sortedItems[i];
            AppendField(hash, "id", item.ItemId.ToString(CultureInfo.InvariantCulture));
            AppendField(hash, "kind", item.Kind);
            AppendField(hash, "cat", item.Category);
            AppendField(hash, "in", item.Name);
            AppendField(hash, "stack", item.MaxStackSize.ToString(CultureInfo.InvariantCulture));
            AppendField(hash, "pwr", item.PowerUsage.ToString(CultureInfo.InvariantCulture));

            if (item.Block is { } block)
            {
                AppendField(hash, "bid", block.BlockId.ToString(CultureInfo.InvariantCulture));
                AppendFloat(hash, "mass", block.Mass);
                AppendField(hash, "hp", block.Health.ToString(CultureInfo.InvariantCulture));
                AppendField(hash, "drill", block.PowerToDrill.ToString(CultureInfo.InvariantCulture));
                AppendFloat(hash, "sx", block.Size.X);
                AppendFloat(hash, "sy", block.Size.Y);
                AppendFloat(hash, "sz", block.Size.Z);
                AppendFloat(hash, "msx", block.ModelSize.X);
                AppendFloat(hash, "msy", block.ModelSize.Y);
                AppendFloat(hash, "msz", block.ModelSize.Z);
                AppendFloat(hash, "mpx", block.ModelPlacement.X);
                AppendFloat(hash, "mpy", block.ModelPlacement.Y);
                AppendFloat(hash, "mpz", block.ModelPlacement.Z);
                AppendField(hash, "bpwr", block.Power?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
            }
            else
            {
                AppendField(hash, "bid", "-");
            }
        }

        var sortedProjectiles = itemset.Projectiles.Values.OrderBy(p => p.ProjectileId).ToArray();
        AppendField(hash, "projs", sortedProjectiles.Length.ToString(CultureInfo.InvariantCulture));
        for (int i = 0; i < sortedProjectiles.Length; i++)
        {
            var proj = sortedProjectiles[i];
            AppendField(hash, "pid", proj.ProjectileId.ToString(CultureInfo.InvariantCulture));
            AppendField(hash, "dmg", proj.Damage.ToString(CultureInfo.InvariantCulture));
            AppendField(hash, "life", proj.LifetimeMs.ToString(CultureInfo.InvariantCulture));
            AppendFloat(hash, "spd", proj.Speed);
            AppendFloat(hash, "psx", proj.Size.X);
            AppendFloat(hash, "psy", proj.Size.Y);
            AppendFloat(hash, "psz", proj.Size.Z);
        }

        var sortedBlueprints = itemset.Blueprints
            .OrderBy(b => (int)b.Usage)
            .ThenBy(b => b.Result.ItemId)
            .ThenBy(b => b.Result.Quantity)
            .ThenBy(b => b.Name, StringComparer.Ordinal)
            .ToArray();
        AppendField(hash, "bps", sortedBlueprints.Length.ToString(CultureInfo.InvariantCulture));
        for (int i = 0; i < sortedBlueprints.Length; i++)
        {
            var bp = sortedBlueprints[i];
            AppendField(hash, "bpu", ((int)bp.Usage).ToString(CultureInfo.InvariantCulture));
            AppendField(hash, "bpr", FormattableString.Invariant($"{bp.Result.ItemId}:{bp.Result.Quantity}"));
            foreach (var ing in bp.Ingredients.OrderBy(x => x.ItemId).ThenBy(x => x.Quantity))
                AppendField(hash, "bpi", FormattableString.Invariant($"{ing.ItemId}:{ing.Quantity}"));
        }

        AppendField(hash, "defs", string.Join(",", itemset.DefaultItems.Select(id => id.ToString(CultureInfo.InvariantCulture))));

        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    static void AppendFloat(IncrementalHash hash, string tag, float value)
    {
        // Canonicalize -0.0f to 0.0f so bit-equivalent zeros hash identically.
        float normalized = value == 0f ? 0f : value;
        AppendField(hash, tag, BitConverter.SingleToInt32Bits(normalized).ToString("x8", CultureInfo.InvariantCulture));
    }

    static void AppendField(IncrementalHash hash, string tag, string? value)
    {
        hash.AppendData(Encoding.UTF8.GetBytes(tag));
        hash.AppendData("\u001f"u8);
        if (!string.IsNullOrEmpty(value))
            hash.AppendData(Encoding.UTF8.GetBytes(value));
        hash.AppendData("\u001e"u8);
    }
}
