namespace TeamBar;

internal static class EqUiProfileCoordinatorTests
{
    internal static void Run(string output)
    {
        var checks = new List<string>();
        void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); checks.Add(message); }
        void Reject(Action action, string message)
        {
            try { action(); }
            catch (InvalidDataException) { checks.Add(message); return; }
            throw new InvalidOperationException(message);
        }
        string folder = Path.GetFullPath(output) + ".fixtures";
        Directory.CreateDirectory(folder);
        const string id = "0123456789abcdef0123456789abcdef";
        var metadata = new EqUiProfileMetadata(1, id, "Example", "Caster", "Example", "SHM", folder, "dark", "UI_Caster_Example_SHM.ini",
            new string('a', 64), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 1600, 900);
        var client = new DetectedClient(1, 2, 3, 0, new("Caster", 10, 130));
        EqUiProfileCoordinator.ValidateRecipient(metadata, client, folder);
        checks.Add("Exact character, persona and installation can select the saved UI.");
        Reject(() => EqUiProfileCoordinator.ValidateRecipient(metadata, client with { Character = new("Other", 10, 130) }, folder), "A different character cannot load another character's UI.");
        Reject(() => EqUiProfileCoordinator.ValidateRecipient(metadata, client with { Character = new("Caster", 16, 130) }, folder), "A persona switch rejects the old assignment.");
        Reject(() => EqUiProfileCoordinator.ValidateRecipient(metadata, client with { UserAssigned = true }, folder), "A manually named window cannot authorize a UI command.");
        Reject(() => EqUiProfileCoordinator.ValidateRecipient(metadata, client, Path.Combine(folder, "other")), "Matching names in another installation are rejected.");
        const string text = "[Main]\nUISkin=dark\n[PlayerWindow]\nXPosWindowed=1200\nYPosWindowed=800\nWidthWindowed=150\nHeightWindowed=60\nShow=1\n";
        var saved = new EqUiSavedProfile(metadata, text);
        var binding = new EqUiLayoutBinding(id, "Windowed", 1600, 900);
        Check(!EqUiProfileCoordinator.ValidatePreview(saved, binding).Windows[0].Offscreen,
            "A valid saved geometry set uses the reviewed destination canvas.");
        Check(EqUiProfileCoordinator.ValidatePreview(saved, binding with { Width = 1000, Height = 700 }).Windows[0].Offscreen,
            "Smaller destination previews expose offscreen positions without silently scaling them.");
        Reject(() => EqUiProfileCoordinator.ValidatePreview(saved, binding with { LayoutKey = "1920x1080" }), "Missing saved resolutions cannot be selected by a stale binding.");
        Reject(() => EqUiProfileCoordinator.ValidatePreview(saved, binding with { SnapshotId = new string('b', 32) }), "A changed snapshot identity cannot reuse an earlier preview.");
        Reject(() => EqUiProfileCoordinator.ValidatePreview(saved with { Text = text + "XPosWindowed=40\n" }, binding), "Ambiguous duplicate positions are blocked before file preparation.");
        Check(!EqUiInputPause.Active, "Normal input starts unpaused.");
        var first = EqUiInputPause.Enter(); var second = EqUiInputPause.Enter();
        first.Dispose(); first.Dispose();
        Check(EqUiInputPause.Active, "Nested UI operations cannot prematurely resume input, including duplicate disposal.");
        second.Dispose();
        Check(!EqUiInputPause.Active, "Releasing the final UI operation restores normal input availability.");
        string installation = Path.Combine(folder, "Custom Live");
        Directory.CreateDirectory(installation);
        string sourcePath = Path.Combine(installation, "UI_Caster_Example_SHM.ini");
        File.WriteAllText(sourcePath, text);
        byte[] sourceBytes = File.ReadAllBytes(sourcePath);
        var store = new EqUiProfileStore(Path.Combine(folder, "snapshots"), Path.GetFullPath);
        var coordinator = new EqUiProfileCoordinator(store);
        var source = store.Inspect(sourcePath);
        Check(!coordinator.HasVerifiedCopy(source), "A missing rollback copy requires a new snapshot.");
        var earlier = store.Save("Before load", source);
        Check(coordinator.HasVerifiedCopy(source), "An intact matching snapshot can be reused as the saved-file rollback copy.");
        File.AppendAllText(Path.Combine(store.RootDirectory, earlier.Metadata.Id, "layout.ini"), "; altered after capture\n");
        Check(!coordinator.HasVerifiedCopy(source),
            "Matching catalog metadata cannot substitute for a damaged rollback payload.");
        string otherInstallation = Path.Combine(folder, "Other Live");
        Directory.CreateDirectory(otherInstallation);
        string otherSource = Path.Combine(otherInstallation, Path.GetFileName(sourcePath));
        File.WriteAllBytes(otherSource, sourceBytes);
        store.Save("Same bytes elsewhere", otherSource);
        Check(!coordinator.HasVerifiedCopy(source),
            "A valid equal-hash snapshot from another installation cannot satisfy the selected character's rollback check.");
        var replacement = store.Save("Fresh rollback", source);
        Check(coordinator.HasVerifiedCopy(source) && replacement.Metadata.Id != earlier.Metadata.Id,
            "A new verified copy satisfies rollback without deleting or overwriting the damaged snapshot.");
        Check(File.ReadAllBytes(sourcePath).SequenceEqual(sourceBytes), "Rollback verification leaves the live-source fixture INI unchanged.");
        var prepared = store.Prepare(replacement.Metadata.Id, installation);
        var pending = new EqUiPendingLoad(replacement, new(replacement.Metadata.Id, "Windowed", 1600, 900), client, prepared);
        uint staleInput = ~EqUiProfileCoordinator.InputStamp();
        try
        {
            coordinator.ApplyPreparedAsync(pending, CancellationToken.None, staleInput).GetAwaiter().GetResult();
            throw new InvalidOperationException("Changed input between recipients was not rejected.");
        }
        catch (OperationCanceledException)
        { checks.Add("Input between completed recipients stops the next load before input pause, identity reads or command submission."); }
        CollectorFormat.WriteNew(output, new { passed = true, checks, gameInputSent = false, processMemoryRead = false });
    }
}
