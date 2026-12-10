namespace Switcher.Core;

public sealed record StorageProfileStat(string Harness, string Id, string Name, int Sessions, long SessionBytes, long SharedBytes,
    long AppDataBytes, long DataBytes);

/// <summary>
/// Get-StorageStats: sizes by harness, by profile and for the CLI-only group, every session counted once. A profile's
/// SessionBytes holds every session it lists, SharedBytes those another one lists too, so the profiles add up to more than the
/// harness total. AppDataBytes is the profile folder without the session parts inside it. Archived sessions are not in an
/// inventory: they come from the archive stores.
/// </summary>
public sealed record StorageStats(IReadOnlyDictionary<string, StorageTotal> ByHarness, IReadOnlyList<StorageProfileStat> ByProfile,
    StorageTotal CliOnly)
{
    public static StorageStats From(StorageInventoryResult inventory)
    {
        var profiles = inventory.Profiles.Select(p =>
        {
            var mine = inventory.Sessions.Where(s => s.Harness == p.Harness &&
                s.Profiles.Any(x => x.Id.Equals(p.Id, StringComparison.OrdinalIgnoreCase))).ToList();
            var inside = mine.SelectMany(s => s.Parts)
                .Where(part => StorageInventory.Under(part.Path, p.DataDir) || StorageInventory.Under(part.Path, p.SessionRoot))
                .Sum(part => part.Bytes);
            return new StorageProfileStat(p.Harness, p.Id, p.Name, mine.Count, mine.Sum(s => s.Bytes),
                mine.Where(s => s.Profiles.Count > 1).Sum(s => s.Bytes), Math.Max(0, p.DataBytes - inside), p.DataBytes);
        }).ToList();
        var cli = inventory.Sessions.Where(s => s.Harness == "claude" && s.Profiles.Count == 0).ToList();
        return new StorageStats(inventory.ByHarness, profiles, new StorageTotal(cli.Count, cli.Sum(s => s.Bytes)));
    }
}
