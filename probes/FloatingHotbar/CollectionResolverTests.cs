using System.Security.Cryptography;

// Real PE bytes are offline fixtures only. Mutations are never executed or
// written back to an installation, and these tests never open a game process.
internal static class CollectionResolverTests
{
    internal static void Run(string path, string output)
    {
        var checks = new List<string>();
        void Check(bool ok, string name) { if (!ok) throw new InvalidOperationException(name); checks.Add(name); }
        void Reject(Action action, string name)
        { bool rejected = false; try { action(); } catch (InvalidDataException) { rejected = true; } Check(rejected, name); }
        var image = IdentityResolver.FileLayout(path);
        var resolved = CollectionLayoutResolver.Resolve(image);
        const CollectorCapability all = CollectorCapability.Inventory | CollectorCapability.Inspection | CollectorCapability.Recipes
            | CollectorCapability.Merchants | CollectorCapability.AdvancedLoot;
        Check(resolved.Capabilities == all, "Every collection surface resolves: " + string.Join("; ", resolved.Errors.Values));
        var definitions = CollectionLayoutResolver.Patterns.Groups.Values.SelectMany(d => d).ToDictionary(d => d.Id);
        var evidence = resolved.Surfaces.Values.SelectMany(s => s.Evidence).DistinctBy(e => e.Id).ToDictionary(e => e.Id);
        var inventorySurface = resolved.Require(CollectorCapability.Inventory);
        Check(inventorySurface.Definition.ReadExtended && resolved.Require(CollectorCapability.Inspection).Definition.ReadExtended,
            "Full definition-schema evidence enables extended inventory and inspected item properties");
        Reject(() => _ = (inventorySurface with { Evidence = inventorySurface.Evidence.Where(e => e.Id != "item-definition-schema").ToArray() }).Definition,
            "An item surface without the complete definition schema cannot enable extended details");
        int Raw(uint rva) { var s = image.Sections.Single(s => rva >= s.Rva && rva - s.Rva < s.RawSize); return s.Raw + (int)(rva - s.Rva); }
        uint Rva(int raw) { var s = image.Sections.Single(s => raw >= s.Raw && raw - s.Raw < s.RawSize); return s.Rva + (uint)(raw - s.Raw); }
        byte[] Copy() => (byte[])image.Image.Clone();
        CollectionLayoutResolver.Resolved Resolve(byte[] bytes) => CollectionLayoutResolver.Resolve(image with
            { Image = bytes, Hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() });
        void Field(byte[] bytes, string id, string name, uint value, int? location = null)
        {
            var operand = definitions[id].Fields[name];
            int at = location ?? Raw(evidence[id].Rva);
            if (operand[0] < 0) throw new InvalidOperationException("Function address is not an operand.");
            if (operand[1] == 1) bytes[at + operand[0]] = checked((byte)value);
            else BitConverter.GetBytes(operand[2] == 0 ? value : unchecked(value - Rva(at) - (uint)operand[2])).CopyTo(bytes, at + operand[0]);
        }
        void GroupField(byte[] bytes, string group, string field, uint value)
        {
            foreach (var d in CollectionLayoutResolver.Patterns.Groups[group].Where(d => d.Fields.ContainsKey(field))) Field(bytes, d.Id, field, value);
        }
        CollectorCapability Affected(string group) => group switch
        {
            "item" => all & ~CollectorCapability.AdvancedLoot,
            "window" => CollectorCapability.Recipes | CollectorCapability.Merchants,
            "inventory" => CollectorCapability.Inventory, "inspection" => CollectorCapability.Inspection,
            "recipe" => CollectorCapability.Recipes, "merchant" => CollectorCapability.Merchants, "loot" => CollectorCapability.AdvancedLoot,
            _ => throw new InvalidOperationException()
        };
        void OnlyReject(byte[] bytes, CollectorCapability rejected, string name) => Check(Resolve(bytes).Capabilities == (all & ~rejected), name);
        if (image.Hash == AdvancedLootMemoryLayout.DecemberBuildHash)
        {
            Check(resolved.Require(CollectorCapability.Inventory).Inventory == InventoryMemoryLayout.December, "Inventory matches the independently live-validated layout");
            Check(resolved.Require(CollectorCapability.Inspection).Inspection == InspectionMemoryLayout.December, "Inspection matches the independently live-validated layout");
            Check(resolved.Require(CollectorCapability.Recipes).Recipe == LiveRecipeMemoryLayout.December, "Recipes match the independently live-validated layout");
            Check(resolved.Require(CollectorCapability.Merchants).Merchant == MerchantMemoryLayout.December, "Merchants match the independently live-validated layout");
            Check(resolved.Require(CollectorCapability.AdvancedLoot).Loot == AdvancedLootMemoryLayout.December, "Loot matches the independently live-validated layout");
        }
        byte[] changed = Copy(); changed[0x40] ^= 1;
        var unknown = IdentityResolver.Resolve(changed);
        Check(unknown.Hash != image.Hash && CollectionLayoutResolver.Resolve(unknown).Capabilities == all,
            "An unknown executable fingerprint retains capabilities when identity and collection evidence agree");
        string folder = Directory.CreateDirectory(Path.GetFullPath(output) + ".custom-installation").FullName;
        string executable = Path.Combine(folder, "eqgame.exe");
        File.WriteAllBytes(executable, changed);
        File.WriteAllText(Path.Combine(folder, "LaunchPad.ini"), "[Settings]\nid=eq\nappName=EverQuest\n");
        var client = new DetectedClient(1, 2, 3, 0, new("Fixture", 10, 130), BuildSha256: unknown.Hash) { ExecutablePath = executable };
        Check((CollectorBuild.ForClient(client).Capabilities & all) == all,
            "An unknown executable in a custom folder reaches the application's collection capability registry");
        CollectorBuild RegistryFor(byte[] bytes, string name)
        {
            string location = Directory.CreateDirectory(Path.Combine(folder, name)).FullName;
            string file = Path.Combine(location, "eqgame.exe");
            File.WriteAllBytes(file, bytes);
            File.WriteAllText(Path.Combine(location, "LaunchPad.ini"), "[Settings]\nid=eq\nappName=EverQuest\n");
            return CollectorBuild.ForClient(client with { ExecutablePath = file,
                BuildSha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() });
        }
        changed = Copy();
        var targetEvidence = TargetLayoutResolver.Resolve(image).Evidence.Single(e => e.Id == "target-selection");
        changed[Raw(targetEvidence.Rva)] ^= 1;
        var independent = RegistryFor(changed, "unsupported-target");
        var independentSurfaces = CollectorCapability.Inventory | CollectorCapability.Inspection | CollectorCapability.Recipes;
        try { _ = CollectionDepotLayoutResolver.ForImage(image); independentSurfaces |= CollectorCapability.CollectionDepot; }
        catch (InvalidDataException) { }
        try { _ = BazaarLayoutResolver.ForImage(image); independentSurfaces |= CollectorCapability.Bazaar; }
        catch (InvalidDataException) { }
        Check(independent.Capabilities == (CollectorCapability.Identity | independentSurfaces),
            "Broken target evidence preserves independently validated inventory, inspection, recipes, depot and bazaar while blocking target-dependent merchant and loot capture");
        Check(independent.DiscoveryErrors.ContainsKey(CollectorCapability.Target)
            && independent.DiscoveryErrors.ContainsKey(CollectorCapability.Merchants)
            && independent.DiscoveryErrors.ContainsKey(CollectorCapability.AdvancedLoot),
            "Unavailable target-dependent surfaces retain an explicit discovery reason");
        changed = Copy(); changed[Raw(image.Evidence[0].Rva)] ^= 1;
        Reject(() => RegistryFor(changed, "unsupported-identity"),
            "Independent collection capabilities cannot bypass missing identity evidence");
        foreach (var (group, patterns) in CollectionLayoutResolver.Patterns.Groups)
            foreach (var d in patterns)
            {
                changed = Copy(); changed[Raw(evidence[d.Id].Rva)] ^= 1;
                OnlyReject(changed, Affected(group), "Missing " + d.Id + " disables only its dependent readers");
            }
        foreach (int member in new[] { 0xcc, 0xf0, 0x160, 0x174, 0x17c, 0x180, 0x560, 0x5ac })
        {
            byte[] write = [0x89, 0x8f, .. BitConverter.GetBytes(member)];
            var schema = evidence["item-definition-schema"];
            int within = schema.Bytes.AsSpan().IndexOf(write);
            Check(within >= 0, $"Definition schema covers extended member +{member:x}");
            changed = Copy(); changed[Raw(schema.Rva) + within + 2] ^= 1;
            OnlyReject(changed, Affected("item"), $"A moved extended member +{member:x} cannot enter captured properties");
        }
        changed = Copy(); Field(changed, "recipe-registration", "RootAgain", resolved.Require(CollectorCapability.Recipes).Fields["Root"] + 8);
        OnlyReject(changed, CollectorCapability.Recipes, "Independent recipe-root disagreement is rejected");
        changed = Copy(); Field(changed, "merchant-registration", "WindowConstructor", resolved.Require(CollectorCapability.Merchants).Fields["WindowConstructor"] + 16);
        OnlyReject(changed, CollectorCapability.Merchants, "Merchant registration must call its named constructor");
        changed = Copy(); Field(changed, "loot-copy-schema", "SourceResize", resolved.Require(CollectorCapability.AdvancedLoot).Fields["SourceResize"] + 16);
        OnlyReject(changed, CollectorCapability.AdvancedLoot, "Source record schema must belong to the loot array's resize function");
        changed = Copy(); Field(changed, "recipe-registration", "WindowSize", 0x200);
        OnlyReject(changed, CollectorCapability.Recipes, "Recipe fields outside their window allocation are rejected");
        changed = Copy(); GroupField(changed, "recipe", "Selected", resolved.Require(CollectorCapability.Recipes).Fields["Container"]);
        OnlyReject(changed, CollectorCapability.Recipes, "Overlapping window members are rejected");
        changed = Copy(); GroupField(changed, "item", "Definition", 0x10001);
        OnlyReject(changed, Affected("item"), "Unbounded item offsets cannot enable any item-backed reader");
        changed = Copy(); GroupField(changed, "item", "PreferredDefinition", 0xf0);
        OnlyReject(changed, Affected("item"), "Negative x64 short displacements cannot be interpreted as positive item offsets");
        changed = Copy(); GroupField(changed, "merchant", "StockQuantity", 0xf0);
        OnlyReject(changed, CollectorCapability.Merchants, "Negative merchant member displacement fails closed");
        foreach (var cap in new[] { CollectorCapability.Inspection, CollectorCapability.Recipes, CollectorCapability.Merchants, CollectorCapability.AdvancedLoot })
        {
            changed = Copy(); changed[Raw(resolved.Require(cap).Fields["WindowName"])] ^= 1;
            OnlyReject(changed, cap, cap + " requires the correct named window");
        }
        changed = Copy(); GroupField(changed, "merchant", "ActiveNpcRoot", evidence["merchant-constructor"].Rva);
        OnlyReject(changed, CollectorCapability.Merchants, "Executable code cannot substitute for a writable NPC root");
        changed = Copy();
        GroupField(changed, "item", "Definition", 0x128); GroupField(changed, "item", "PreferredDefinition", 0x50);
        GroupField(changed, "item", "InstanceId", 0x3c); GroupField(changed, "inventory", "ChildContainer", 0xe0);
        GroupField(changed, "inventory", "ProfileContainer", 0x40); GroupField(changed, "inventory", "ProfileArray", 0x48); GroupField(changed, "inventory", "ProfileLength", 0x50);
        var moved = Resolve(changed);
        Check(moved.Capabilities == all && moved.Require(CollectorCapability.Inventory).Inventory.ProfileContainer == 0x40
            && moved.Require(CollectorCapability.Inspection).Item.Definition == 0x128, "Coherent item and inventory field moves resolve without a build allowlist");
        changed = Copy(); var recipe = resolved.Require(CollectorCapability.Recipes);
        foreach (string key in recipe.Fields.Keys.Where(k => k.StartsWith("Results") || k.StartsWith("Count") || k.StartsWith("Container") || k == "Selected"))
            GroupField(changed, "recipe", key, recipe.Fields[key] + 0x80);
        moved = Resolve(changed);
        Check(moved.Capabilities == all && moved.Require(CollectorCapability.Recipes).Recipe.Results == recipe.Recipe.Results + 0x80,
            "Recipe result, container and selection fields can move coherently");
        changed = Copy();
        foreach (var (group, capability) in new[] { ("inspection", CollectorCapability.Inspection), ("recipe", CollectorCapability.Recipes),
            ("merchant", CollectorCapability.Merchants), ("loot", CollectorCapability.AdvancedLoot) })
            foreach (string key in resolved.Require(capability).Fields.Keys.Where(k => k is "Root" or "RootAgain" or "RootRegistered" or "ManagerRoot" or "ManagerRootAgain" or "ActiveNpcRoot"))
                GroupField(changed, group, key, resolved.Require(capability).Fields[key] + 0x100);
        Check(Resolve(changed).Capabilities == all, "All window, manager and NPC roots relocate without fixed addresses");
        var code = image.Sections.First(s => s.Code);
        int destination = code.Raw + code.RawSize - 0x1800;
        void Relocate(byte[] bytes, string id, int at, bool erase)
        {
            var e = evidence[id]; e.Bytes.CopyTo(bytes, at);
            foreach (var (key, op) in definitions[id].Fields.Where(f => f.Value[0] >= 0 && f.Value[2] != 0))
            {
                uint value = unchecked(e.Rva + (uint)op[2] + (uint)BitConverter.ToInt32(e.Bytes, op[0]));
                Field(bytes, id, key, value, at);
            }
            if (erase) bytes[Raw(e.Rva)] ^= 1;
        }
        changed = Copy(); Relocate(changed, "merchant-active-npc", destination, true);
        Check(Resolve(changed).Capabilities == all, "Relocated code with rebased RIP references resolves");
        changed = Copy(); Relocate(changed, "merchant-active-npc", destination, false);
        OnlyReject(changed, CollectorCapability.Merchants, "Duplicate coherent signatures are rejected instead of selecting the first");
        changed = Copy(); Relocate(changed, "inspection-window-index", Raw(resolved.Require(CollectorCapability.Inspection).Fields["ManagerCreate"]) + 0x80, false);
        OnlyReject(changed, CollectorCapability.Inspection, "Ambiguous index assignments inside the proven manager factory are rejected");
        changed = Copy(); Relocate(changed, "item-definition-getter", destination, true);
        ulong preferred = BitConverter.ToUInt64(image.Image, BitConverter.ToInt32(image.Image, 0x3c) + 48);
        BitConverter.GetBytes(preferred + Rva(destination)).CopyTo(changed, Raw(resolved.Require(CollectorCapability.Inventory).Fields["ItemVtable"]) + 40);
        Check(Resolve(changed).Capabilities == all, "Relocated item getter is rediscovered through its virtual method table");
        const ulong imageBase = 0x180000000;
        foreach (var (cap, surface) in resolved.Surfaces)
        {
            byte[] Read(ulong address, int count)
            {
                uint rva = checked((uint)(address - imageBase)); byte[] bytes = image.FileBytes(rva, count);
                if (surface.Tables.Any(t => t.Rva == rva && t.Entries * 8 == count))
                    for (int i = 0; i < count; i += 8) BitConverter.GetBytes(imageBase + BitConverter.ToUInt64(bytes, i) - preferred).CopyTo(bytes, i);
                return bytes;
            }
            surface.VerifyLoaded(Read, imageBase);
            Check(true, cap + " supports an ASLR-relocated live image");
            foreach (var e in surface.Evidence)
                Reject(() => surface.VerifyLoaded((at, size) => { var b = Read(at, size); if (at == imageBase + e.Rva) b[0] ^= 1; return b; }, imageBase),
                    cap + " rejects changed loaded " + e.Id);
            foreach (var (rva, _) in surface.Tables)
                Reject(() => surface.VerifyLoaded((at, size) => { var b = Read(at, size); if (at == imageBase + rva) b[0] ^= 1; return b; }, imageBase),
                    cap + " rejects changed loaded object metadata " + rva.ToString("x"));
        }
        Check(ReferenceEquals(CollectionLayoutResolver.ForImage(image), CollectionLayoutResolver.ForImage(image)), "Resolved layouts are cached per executable image");
        CollectorFormat.WriteNew(output, new { passed = true, tests = checks, sourceHash = image.Hash,
            capabilities = resolved.Capabilities.ToString(), processMemoryRead = false, gameInputSent = false,
            surfaces = resolved.Surfaces.ToDictionary(x => x.Key.ToString(), x => new { x.Value.Fields, evidence = x.Value.Evidence.Select(e => new { e.Id, e.Rva, length = e.Bytes.Length }) }) });
    }
}
