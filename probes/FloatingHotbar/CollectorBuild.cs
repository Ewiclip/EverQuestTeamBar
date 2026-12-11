[Flags]
internal enum CollectorCapability
{
    None = 0, Identity = 1, Inventory = 2, Recipes = 4, Inspection = 8,
    Target = 16, TargetBuffs = 32, AdvancedLoot = 64, Merchants = 128, CollectionDepot = 256, Bazaar = 512
}

// This registry grants passive decoder capabilities only. It is deliberately
// separate from Identity.Read/Discover and the native Live-only input policy.
internal sealed class CollectorBuild
{
    internal const string BetaBuildHash = "2d97f027f290568514a79990ba4ca2e7efe47b1d9fee690badf288aa218f72ac";
    internal static readonly CollectorBuild Live = new("Live", MemoryReader.LiveExecutablePath, Identity.BuildHash,
        Identity.LiveLayout, CollectorCapability.Identity | CollectorCapability.Inventory | CollectorCapability.Recipes
            | CollectorCapability.Inspection | CollectorCapability.Target | CollectorCapability.TargetBuffs | CollectorCapability.AdvancedLoot);
    // Historical format for saved captures and offline decoder fixtures only.
    internal static readonly CollectorBuild Beta = new("Beta", @"C:\Everquest-Beta\eqgame.exe", BetaBuildHash,
        new(0xf351d8, 0xf37a78, 0xfb6530, 0x5e4, 0x2890, 0x135, 0xb4, 0x2fe8, 0x2f58, 0x2f50, 0xfbc, 0x17cc, 0x17e8),
        CollectorCapability.None);

    internal string Channel { get; }
    internal string ExecutablePath { get; }
    internal string InstallationPath => Path.GetDirectoryName(ExecutablePath)!;
    internal string BuildSha256 { get; }
    private readonly IdentityLayout identityLayout;
    internal bool UsesResolvedIdentity { get; private init; }
    internal IdentityLayout IdentityLayout => UsesResolvedIdentity
        ? throw new InvalidDataException("This build requires its resolved identity layout.") : identityLayout;
    internal CollectorCapability Capabilities { get; }
    internal IReadOnlyDictionary<CollectorCapability, string> DiscoveryErrors { get; private init; } = new Dictionary<CollectorCapability, string>();
    private CollectorBuild(string channel, string path, string hash, IdentityLayout identity, CollectorCapability capabilities)
    { Channel = channel; ExecutablePath = path; BuildSha256 = hash; identityLayout = identity; Capabilities = capabilities; }

    internal bool Supports(CollectorCapability capability) => capability != CollectorCapability.None && (Capabilities & capability) == capability;
    internal string UnavailableReason(CollectorCapability capability) => DiscoveryErrors.GetValueOrDefault(capability,
        $"{Channel} {capability} collection could not be verified for this build.");
    internal void Require(CollectorCapability capability)
    {
        if (!Supports(capability))
            throw new InvalidDataException(UnavailableReason(capability) + " Nothing was read.");
    }
    internal static CollectorBuild ForPath(string path)
    {
        // Legacy standalone probe registration; application readers use ForClient.
        if (MemoryReader.MatchesExecutablePath(path, Live.ExecutablePath)) return Live;
        throw new InvalidDataException("This installation has no registered passive collector build.");
    }
#if TEAMBAR_APPLICATION
    internal static CollectorBuild ForInstallation(TeamBar.EqInstallation installation)
    {
        if (installation.Channel != "Live") throw new InvalidDataException("Data collection requires EverQuest Live.");
        if (MemoryReader.MatchesExecutablePath(Live.ExecutablePath, installation.Executable)) return Live;
        // Moving an unchanged executable does not change its validated decoder capabilities.
        // Open still checks the running path, channel, process lifetime and exact image hash.
        return new("Live", installation.Executable, Live.BuildSha256, Live.identityLayout, Live.Capabilities);
    }
#endif
    internal static CollectorBuild ForClient(DetectedClient client)
    {
        if (client.ClientChannel != "Live" || client.UserAssigned)
            throw new InvalidDataException("This client has no validated passive collector identity. Refresh the character list.");
#if TEAMBAR_PUBLIC_RELEASE
        if (string.IsNullOrWhiteSpace(client.ExecutablePath))
            throw new InvalidDataException("The selected client's installation is unavailable. Refresh the character list.");
#endif
        var build = Live;
#if TEAMBAR_APPLICATION
        if (client.ExecutablePath is { } path)
        {
            var installation = TeamBar.EqInstallationDiscovery.FromExecutable(path);
            if (installation.Channel != client.ClientChannel)
                throw new InvalidDataException("The installation channel changed. Refresh the character list.");
            build = ForInstallation(installation);
        }
#endif
        if (client.BuildSha256 != build.BuildSha256)
        {
            var resolved = IdentityResolver.FileLayout(build.ExecutablePath);
            if (client.BuildSha256 == resolved.Hash)
                build = ResolvedLive(resolved, build.ExecutablePath);
        }
        if (client.BuildSha256 != build.BuildSha256)
            throw new InvalidDataException("This client has no validated passive collector identity. Refresh the character list.");
        return build;
    }
    private static readonly object ResolvedLock = new();
    private static readonly Dictionary<string, (IdentityResolver.Resolved Image, CollectorBuild Build)> ResolvedBuilds = new(StringComparer.OrdinalIgnoreCase);
    private static CollectorBuild ResolvedLive(IdentityResolver.Resolved image, string path)
    {
        lock (ResolvedLock)
        {
            path = Path.GetFullPath(path);
            if (ResolvedBuilds.TryGetValue(path, out var cached) && ReferenceEquals(image, cached.Image)) return cached.Build;
            var capabilities = CollectorCapability.Identity;
            var errors = new Dictionary<CollectorCapability, string>();
            bool targetContext = false;
            try
            {
                var targets = TargetLayoutResolver.FileLayout(path);
                if (!ReferenceEquals(targets.Image, image)) throw new InvalidDataException("The executable changed during capability discovery.");
                targetContext = true;
                capabilities |= CollectorCapability.Target | CollectorCapability.TargetBuffs;
            }
            catch (InvalidDataException error)
            { errors[CollectorCapability.Target] = errors[CollectorCapability.TargetBuffs] = error.Message; }
            if (targetContext && image.Hash is Identity.BuildHash or AdvancedLootMemoryLayout.NovemberBuildHash)
                capabilities |= CollectorCapability.AdvancedLoot;
            if (image.Hash == AdvancedLootMemoryLayout.NovemberBuildHash)
            {
                capabilities |= CollectorCapability.Inspection | CollectorCapability.Recipes;
                if (targetContext) capabilities |= CollectorCapability.Merchants;
            }
            // Inventory, inspected items and recipes validate their own object
            // evidence and identity. A changed target window must not block them.
            // Merchant/loot captures still need verified spawn/zone context.
            var collection = CollectionLayoutResolver.ForImage(image);
            foreach (var error in collection.Errors) errors[error.Key] = error.Value;
            foreach (var capability in collection.Surfaces.Keys)
                if (targetContext || capability is not (CollectorCapability.Merchants or CollectorCapability.AdvancedLoot))
                    capabilities |= capability;
                else errors[capability] = "Target and spawn context could not be verified for this collection surface.";
            try
            {
                // Depot stock is independent of target context and ordinary inventory.
                _ = CollectionDepotLayoutResolver.ForImage(image);
                capabilities |= CollectorCapability.CollectionDepot;
            }
            catch (InvalidDataException error)
            { errors[CollectorCapability.CollectionDepot] = "Collection Depot discovery is inconclusive: " + error.Message; }
            try
            {
                _ = BazaarLayoutResolver.ForImage(image);
                capabilities |= CollectorCapability.Bazaar;
            }
            catch (InvalidDataException error)
            { errors[CollectorCapability.Bazaar] = "Bazaar search discovery is inconclusive: " + error.Message; }
            var build = new CollectorBuild("Live", path, image.Hash, Live.identityLayout, capabilities)
                { UsesResolvedIdentity = true, DiscoveryErrors = errors };
            if (!ResolvedBuilds.ContainsKey(path) && ResolvedBuilds.Count >= 6) ResolvedBuilds.Remove(ResolvedBuilds.Keys.First());
            ResolvedBuilds[path] = (image, build);
            return build;
        }
    }
    internal MemoryReader Open(int pid, long? expectedStartedUtcTicks, CollectorCapability capability)
    {
        Require(capability);
        var memory = new MemoryReader(pid, ExecutablePath, MemoryFeature.DataCollection);
        try
        {
            if (expectedStartedUtcTicks is not null && memory.StartedUtcTicks != expectedStartedUtcTicks)
                throw new InvalidDataException("The selected client restarted. Refresh the character list.");
            Identity.VerifyFile(memory.Path, BuildSha256);
            return memory;
        }
        catch { memory.Dispose(); throw; }
    }
}
