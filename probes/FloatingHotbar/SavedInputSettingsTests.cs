namespace TeamBar;

internal static class SavedInputSettingsTests
{
    internal static void Run(string output)
    {
        var checks = new List<string>();
        void Check(bool ok, string why) { if (!ok) throw new InvalidOperationException(why); checks.Add(why); }
        void Wait(Func<bool> done)
        {
            var end = Environment.TickCount64 + 5000;
            while (Environment.TickCount64 < end)
            {
                try { if (done()) return; } catch (InputSettingsPendingException) { }
                Thread.Sleep(10);
            }
            throw new InvalidOperationException("Snapshot did not refresh after save.");
        }
        string root = Path.GetFullPath(output) + ".fixtures";
        if (Directory.Exists(root) || File.Exists(output)) throw new IOException("Use a new fixture output.");
        Directory.CreateDirectory(root);
        string profiles = Path.Combine(root, "profiles");
        string profile = InstalledAppData.EnsureDefaultProfile(profiles);
        var value = new StandaloneButton(1, "spam", "Spam", [new("runa", "Runa")], [new("runa-sk", "runa", "Shadowknight")],
            [new(new(CharacterId: "runa"), "1")], []);
        string button = StandaloneButtons.PathFor(profile, value.Id);
        byte[] bytes = StandaloneButtons.Save(button, value, null);
        int resolutions = 0;
        using var reader = new SpellDockButtonReader(() => { resolutions++; return InstalledAppData.EnsureDefaultProfile(profiles); });
        var original = reader.Load();
        using (var migration = new FileStream(Path.Combine(root, ".profiles-migration.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        using (var locked = new FileStream(button, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            for (int i = 0; i < 1000; i++)
                if (!ReferenceEquals(reader.Load(), original)) throw new InvalidOperationException("Input polling reread saved files.");
        Check(resolutions == 1, "One thousand cached reads need no disk reads or repeated profile initialization, even with the migration and button files locked.");
        bytes = StandaloneButtons.Save(button, value with { Label = "Saved change" }, bytes);
        Wait(() => reader.Load().Single().Value.Label == "Saved change");
        Check(reader.Load().Single().Bytes.SequenceEqual(bytes), "Successful button saves publish the exact saved revision to memory.");
        Thread.Sleep(150); Wait(() => reader.Load().Single().Value.Label == "Saved change");
        var saved = reader.Load();
        File.WriteAllText(button + ".bar-position.json", "{}");
        Thread.Sleep(150);
        Check(ReferenceEquals(saved, reader.Load()), "Position sidecars do not reload input settings.");
        string replacement = button + ".tmp";
        File.WriteAllBytes(replacement, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(value with { Label = "External save" }, Program.Json));
        File.Move(replacement, button, true);
        Wait(() => reader.Load().Single().Value.Label == "External save");
        Check(true, "Atomic saves from another process refresh the snapshot through a file notification.");
        StandaloneButtons.Remove(button, File.ReadAllBytes(button));
        Wait(() => reader.Load().Length == 0);
        Check(true, "Deleting a saved button removes it from the snapshot.");
        int reads = 0;
        string overlayPath = Path.Combine(root, "spell-overlays.json");
        var library = new SpellOverlayLibrary(3, []);
        using var overlays = new SavedInputSnapshot<SpellOverlayLibrary>(root,
            path => path == overlayPath, () => { reads++; return SpellOverlayStore.Load(overlayPath).Library; });
        var before = overlays.Read();
        for (int i = 0; i < 1000; i++) CheckSame();
        void CheckSame() { if (!ReferenceEquals(before, overlays.Read())) throw new InvalidOperationException("Overlay snapshot changed without a save."); }
        Check(reads == 1, "Repeated overlay reads use the same immutable snapshot.");
        SpellOverlayStore.Save(overlayPath, library, null);
        Wait(() => overlays.Read().Version == 3);
        Check(true, "Overlay saves refresh the input snapshot as well as button saves.");
        using (var locked = new FileStream(overlayPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            SavedInputSettings.NotifySaved(overlayPath);
            bool pending = false; try { overlays.Read(); } catch (InputSettingsPendingException) { pending = true; }
            Check(pending, "A temporary saved-file sharing conflict defers input instead of returning stale settings.");
        }
        Wait(() => overlays.Read().Version == 3);
        Check(true, "A brief sharing conflict refreshes automatically when the saved file is readable again.");
        File.WriteAllText(overlayPath, "invalid"); SavedInputSettings.NotifySaved(overlayPath);
        bool invalid = false; try { overlays.Read(); } catch (InputSettingsReadException) { invalid = true; } catch (InputSettingsPendingException) { }
        if (!invalid) Wait(() => { try { overlays.Read(); return false; } catch (InputSettingsReadException) { return true; } });
        Check(true, "Invalid saved settings never fall back to an old input mapping.");
        // Reopening a reader must not accumulate process-lifetime save listeners.
        var savedEvent = typeof(SavedInputSettings).GetField("Saved", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        int Listeners() => (savedEvent.GetValue(null) as Delegate)?.GetInvocationList().Length ?? 0;
        int listeners = Listeners(), cycleReads = 0;
        string cyclePath = Path.Combine(root, "lifetime-only.json");
        for (int cycle = 0; cycle < 40; cycle++)
        {
            var snapshot = new SavedInputSnapshot<object>(root, file => file == cyclePath, () => { cycleReads++; return new(); });
            if (Listeners() != listeners + 1) throw new InvalidOperationException("Reader did not acquire exactly one save subscription.");
            SavedInputSettings.NotifySaved(cyclePath);
            snapshot.Dispose();
            if (Listeners() != listeners) throw new InvalidOperationException("Disposed reader retained a save subscription.");
            int afterDispose = cycleReads;
            SavedInputSettings.NotifySaved(cyclePath);
            if (cycleReads != afterDispose) throw new InvalidOperationException("A disposed reader accepted a later save.");
        }
        Check(cycleReads == 80 && Listeners() == listeners, "Forty reader open/save/close cycles release save subscriptions and never refresh a disposed snapshot.");
        CollectorFormat.WriteNew(output, new { passed = true, checks, gameplayInput = false });
    }
}
