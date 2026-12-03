internal static class CollectorInstallationTests
{
    internal static void Run(string executable, string output, Action<bool, string> check)
    {
        var image = IdentityResolver.FileLayout(executable);
        string area = Path.GetFullPath(output) + ".collector-installations";
        var builds = new List<CollectorBuild>();
        var clients = new List<DetectedClient>();
        foreach (string name in new[] { "Custom Live", "Second Live" })
        {
            string directory = Directory.CreateDirectory(Path.Combine(area, name)).FullName;
            string path = Path.Combine(directory, "eqgame.exe");
            File.WriteAllBytes(path, image.Image);
            File.WriteAllText(Path.Combine(directory, "LaunchPad.ini"), "[Settings]\nid=eq\nappName=EverQuest\n");
            var client = new DetectedClient(1, 2, 3, 0, new("Fixture", 10, 130), BuildSha256: image.Hash)
                { ExecutablePath = path };
            clients.Add(client);
            var build = CollectorBuild.ForClient(client); builds.Add(build);
            check(build.ExecutablePath == path && build.BuildSha256 == image.Hash &&
                build.Supports(CollectorCapability.Identity | CollectorCapability.Target | CollectorCapability.TargetBuffs),
                "The actual validated image retains target and spell collection in " + name + ".");
        }
        check(builds[0].ExecutablePath != builds[1].ExecutablePath && builds[0].Capabilities == builds[1].Capabilities &&
            builds.All(build => build.UsesResolvedIdentity == (image.Hash != Identity.BuildHash)),
            "Two custom folders for the same image have identical validated capabilities and independent source paths.");
        if (image.Hash != Identity.BuildHash)
            check(ReferenceEquals(builds[0], CollectorBuild.ForClient(clients[0])) &&
                ReferenceEquals(builds[1], CollectorBuild.ForClient(clients[1])),
                "Interleaved collector discovery reuses each installation's resolved build without rebinding to another folder.");
        if (image.Hash == AdvancedLootMemoryLayout.NovemberBuildHash)
            check(builds.All(build => build.Supports(CollectorCapability.AdvancedLoot | CollectorCapability.Inspection |
                    CollectorCapability.Merchants | CollectorCapability.Recipes) && !build.Supports(CollectorCapability.Inventory)),
                "Custom folders retain the validated current-build surfaces while unvalidated inventory remains blocked.");
        if (image.Hash == AdvancedLootMemoryLayout.DecemberBuildHash)
            check(builds.All(build => build.Supports(CollectorCapability.AdvancedLoot | CollectorCapability.Inspection |
                    CollectorCapability.Merchants | CollectorCapability.Inventory | CollectorCapability.Recipes)),
                "December inventory, recipes, inspection, loot and merchants retain their validated capabilities in either custom folder.");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(clients[1].ExecutablePath!)!, "LaunchPad.ini"),
            "[Settings]\nid=eq\nappName=EverQuest\nenvironment=Beta\n");
        bool rejected = false;
        try { CollectorBuild.ForClient(clients[1]); } catch (InvalidDataException) { rejected = true; }
        check(rejected && CollectorBuild.ForClient(clients[0]).Capabilities == builds[0].Capabilities,
            "A channel change rejects only the affected installation while the other custom Live collector stays available.");
    }
}
