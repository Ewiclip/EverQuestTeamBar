using System.Text.Json;

namespace TeamBar;

// Opt-in diagnostics against an already-running game. Uses production readers
// and click validation, but never creates a sender or dispatches any input.
internal static class InstallationInputPathTests
{
    internal static void Run(int pid, string output)
    {
        if (File.Exists(output)) throw new IOException("Choose a new installation-path test output.");
        var checks = new List<string>();
        var skipped = new List<string>();
        string? executable = null, error = null, effectsStatus = null;
        bool passed = false;
        void Check(bool condition, string description)
        {
            if (!condition) throw new InvalidDataException(description);
            checks.Add(description);
        }
        try
        {
            var window = ClientSessions.ReadWindow(pid);
            executable = window.Installation!.Executable;
            Check(!MemoryReader.MatchesExecutablePath(executable, MemoryReader.LiveExecutablePath),
                "The running fixture uses a custom Live installation rather than the historical default.");
            foreach (var feature in new[] { MemoryFeature.ScreenDetection, MemoryFeature.SpellBarData, MemoryFeature.DataCollection })
            {
                if (!GameDataAccess.IsEnabled(feature)) { skipped.Add(feature.ToString()); continue; }
                using var memory = new MemoryReader(pid, feature);
                Check(MemoryReader.MatchesExecutablePath(memory.Path, executable) && memory.StartedUtcTicks == window.StartedUtcTicks &&
                    memory.Read(memory.Base, 2).SequenceEqual("MZ"u8.ToArray()),
                    $"The default {feature} reader opens the actual custom-folder executable and expected process lifetime.");
                var identity = Identity.Read(pid, feature);
                Check(MemoryReader.MatchesExecutablePath(identity.ExecutablePath!, executable) && identity.SupportsNativeInput &&
                    identity.StartedUtcTicks == window.StartedUtcTicks && identity.Window == window.Window,
                    $"Production {feature} identity detection retains the actual installation and native-input eligibility.");
            }
            if (!GameDataAccess.IsEnabled(MemoryFeature.SpellBarData))
                throw new InvalidDataException(GameDataAccess.DisabledReason(MemoryFeature.SpellBarData));

            var client = Identity.Read(pid, MemoryFeature.SpellBarData);
            var current = TargetDecoder.Capture(pid, client.StartedUtcTicks, MemoryFeature.SpellBarData);
            Check(current.ProcessId == pid && current.ProcessStartedUtcTicks == client.StartedUtcTicks &&
                current.CharacterName == client.Character.Name && current.CharacterClass == client.Character.Class,
                "Production target capture agrees with the custom-folder character identity.");
            var withEffects = TargetBuffDecoder.CaptureTarget(pid, client.StartedUtcTicks, MemoryFeature.SpellBarData);
            effectsStatus = withEffects.Buffs?.Status ?? withEffects.BuffsError;
            Check(withEffects.ProcessId == pid && withEffects.ProcessStartedUtcTicks == client.StartedUtcTicks &&
                withEffects.CharacterName == client.Character.Name && withEffects.BuffsError is null && withEffects.Buffs is not null,
                "The spell-bar target/effect reader succeeds from the same custom installation.");
            Check(withEffects.Buffs!.SpellNamesError is null,
                "The spell-bar reader obtains spell definitions beside the running executable.");
            bool staleRejected = false;
            try { TargetDecoder.Capture(pid, client.StartedUtcTicks + 1, MemoryFeature.SpellBarData); }
            catch (InvalidDataException failure) { staleRejected = failure.Message.Contains("restarted", StringComparison.OrdinalIgnoreCase); }
            Check(staleRejected, "Custom-folder reading still rejects a replaced process lifetime.");

            // Create a transient mapping only in memory. The production click
            // resolvers perform fresh target reads before returning a route.
            const string chord = "Ctrl+Shift+T";
            var button = new StandaloneButton(1, "path-check", "Path check",
                [new("owner", client.Character.Name)], [new("persona", "owner", client.Character.Class)],
                [new(new(CharacterId: "owner"), chord)], []);
            var saved = new SavedButton("read-only-path-check.json", button, JsonSerializer.SerializeToUtf8Bytes(button, Program.Json));
            var definition = new SpellOverlayDefinition("path-check", "Path check", client.Character.Name,
                [new(1, "Path check", SpellTargetKind.Either, ClickKey: chord)], PersonaClass: client.Character.Class,
                DockGroups: [new("buttons", "Buttons", SpellDockSide.Top, [button.Id])]);
            var library = new SpellOverlayLibrary(3, [definition]);
            var described = SpellDockRules.Describe(button.Id, [saved], [client]);
            Check(described.Available, "A transient docked hotkey resolves its custom-folder recipient.");
            current = TargetDecoder.Capture(pid, client.StartedUtcTicks, MemoryFeature.SpellBarData);
            var request = new SpellClickRequest("dock-tap", OverlayId: definition.Id, ProcessId: pid,
                Started: client.StartedUtcTicks, TargetId: current.Target?.SpawnId ?? 0, TargetName: current.Target?.Name,
                Class: client.Character.Class, ZoneId: current.Zone.Id, GroupId: "buttons", ButtonId: button.Id,
                ButtonRevision: described.Revision, Recipients: described.Recipients);
            int targetReads = 0;
            TargetCapture ReadFresh(int process, long? started)
            {
                targetReads++;
                return TargetDecoder.Capture(process, started, MemoryFeature.SpellBarData);
            }
            var docked = SpellDockRules.Resolve(library, [saved], request, [client], ReadFresh);
            Check(docked is [{ ProcessId: var recipient, Scan: 20, Modifiers: 3 }] && recipient == pid && targetReads == 1,
                "Docked hotkey validation rereads the production target and returns the intended custom-folder chord without sending it.");
            var spellRequest = request with { Kind = "tap", SpellId = 1, Target = SpellTargetKind.Either, Key = chord };
            if (current.Target is { RawType: 0 or 1 })
            {
                var spell = SpellOverlayClickRules.Resolve(library, spellRequest, [client], ReadFresh);
                Check(spell.ProcessId == pid && spell.Scan == 20 && spell.Modifiers == 3 && targetReads == 2,
                    "Watched-spell click validation rereads the production target and returns the same custom-folder route.");
            }
            else
            {
                bool rejected = false;
                try { SpellOverlayClickRules.Resolve(library, spellRequest, [client], ReadFresh); }
                catch (InvalidDataException failure) { rejected = failure.Message.StartsWith("Target changed.", StringComparison.Ordinal); }
                Check(rejected && targetReads == 2,
                    "With no valid spell target, production spell-click validation reads successfully then declines the cast.");
            }
            passed = true;
        }
        catch (Exception failure) { error = failure.Message; }
        CollectorFormat.WriteNew(output, new { passed, processId = pid, executable, checks, skippedFeatures = skipped,
            effectsStatus, error, gameInputSent = false, processMemoryRead = true, processMemoryWritten = false });
        if (!passed) throw new InvalidDataException("Installation-path diagnostic failed: " + error);
    }
}
