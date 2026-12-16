namespace TeamBar;

internal sealed record EqUiCurrentCharacter(DetectedClient Client, string Installation, string[] SourceFiles, int Width, int Height,
    bool Maximized = false)
{
    public string DisplayName => Client.ToString();
    internal string LayoutKey => Maximized ? $"{Width}x{Height}" : "Windowed";
}

internal sealed record EqUiPendingLoad(EqUiSavedProfile Profile, EqUiLayoutBinding Binding,
    DetectedClient Client, EqUiPreparedProfile Prepared);

internal sealed class EqUiProfileCoordinator
{
    private static readonly SemaphoreSlim Loading = new(1, 1);
    private static CancellationTokenSource? activeLoad;
    internal EqUiProfileStore Store { get; }
    internal EqUiProfileCoordinator(EqUiProfileStore? store = null) => Store = store ?? new();

    internal Task<EqUiCurrentCharacter[]> DiscoverAsync() => Task.Run(() =>
    {
        if (!GameDataAccess.IsEnabled(MemoryFeature.ScreenDetection))
            throw new InvalidOperationException(GameDataAccess.DisabledReason(MemoryFeature.ScreenDetection));
        var result = new List<EqUiCurrentCharacter>();
        foreach (var client in Identity.Discover(feature: MemoryFeature.ScreenDetection).ForNativeInput().Clients)
        {
            if (client.UserAssigned) continue;
            try
            {
                var game = VerifiedWindow(client);
                var bounds = GameViewPlacements.ClientBounds((nint)client.Window, client.ProcessId);
                string folder = game.Installation!.Directory;
                result.Add(new(client, folder, CharacterSources(folder, client), bounds.Width, bounds.Height, IsZoomed((nint)client.Window)));
            }
            catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
                UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
            { /* A relogging or unavailable character does not hide healthy clients. */ }
        }
        return result.ToArray();
    });

    internal static string[] CharacterSources(string installation, DetectedClient client) =>
        Directory.EnumerateFiles(installation, "UI_*.ini").Where(path =>
        {
            try
            {
                var identity = EqUiProfileStore.Identify(Path.GetFileName(path));
                return identity.Character.Equals(client.Character.Name, StringComparison.OrdinalIgnoreCase) &&
                    (identity.Persona is null || identity.Persona.Equals(SpellColumnLayout.ClassBadge(client.Character.Class), StringComparison.OrdinalIgnoreCase));
            }
            catch (InvalidDataException) { return false; }
        }).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();

    internal static void ValidateRecipient(EqUiProfileMetadata metadata, DetectedClient client, string installation)
    {
        if (client.UserAssigned || client.ClientChannel != "Live" || client.Character.ClassId is < 1 or > 16 ||
            !metadata.Character.Equals(client.Character.Name, StringComparison.OrdinalIgnoreCase) ||
            !ScreenInstallation.Same(metadata.Installation, installation) ||
            metadata.Persona is not null && !metadata.Persona.Equals(SpellColumnLayout.ClassBadge(client.Character.Class), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("This saved UI belongs to a different character, persona or game installation.");
    }

    internal static EqUiLayoutPreview ValidatePreview(EqUiSavedProfile profile, EqUiLayoutBinding binding)
    {
        if (profile.Metadata.Id != binding.SnapshotId) throw new InvalidDataException("The selected saved UI changed.");
        var document = EqUiLayoutParser.Parse(profile.Text);
        if (!document.LayoutKeys.Contains(binding.LayoutKey, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("That resolution is not present in this saved UI.");
        var preview = EqUiGameplayGeometry.Preview(document, binding.LayoutKey, binding.Width, binding.Height);
        if (document.HasErrors || document.Preview(binding.LayoutKey, binding.Width, binding.Height).HasErrors ||
            preview.HasErrors || !preview.HasUsableWindows)
            throw new InvalidDataException("Resolve the saved UI preview errors before loading it.");
        return preview;
    }

    internal EqUiPendingLoad Prepare(EqUiSavedProfile selected, EqUiLayoutBinding binding, DetectedClient expected)
    {
        // Reload the immutable copy and verify identity before any game-folder write.
        var profile = Store.Load(selected.Metadata.Id);
        ValidatePreview(profile, binding);
        var game = VerifiedWindow(expected);
        string installation = game.Installation!.Directory;
        ValidateRecipient(profile.Metadata, expected, installation);
        var source = Store.Inspect(Path.Combine(installation, profile.Metadata.SourceFileName));
        if (!source.UiSkin.Equals(profile.Metadata.UiSkin, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("This saved UI uses a different skin. Select that skin in EQ first, then refresh the preview.");
        // The rollback copy is explicitly the last on-disk save, not unflushed in-memory positions.
        if (!HasVerifiedCopy(source))
        {
            var size = GameViewPlacements.ClientBounds((nint)expected.Window, expected.ProcessId).Size;
            Store.Save("Before UI load · " + expected.Character.Name, source, size.Width, size.Height);
        }
        return new(profile, binding, expected, Store.Prepare(profile.Metadata.Id, installation));
    }

    internal bool HasVerifiedCopy(EqUiProfileSource source)
    {
        foreach (var candidate in Store.List().Where(p => p.Sha256 == source.Sha256 &&
            ScreenInstallation.Same(p.Installation, source.Installation) &&
            p.SourceFileName.Equals(source.Identity.FileName, StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                // A catalog entry alone does not prove its rollback bytes still
                // exist. Verify the immutable payload before relying on the copy.
                var verified = Store.Load(candidate.Id);
                if (verified.Metadata.Sha256 == source.Sha256 && verified.Text == source.Text &&
                    ScreenInstallation.Same(verified.Metadata.Installation, source.Installation) &&
                    verified.Metadata.SourceFileName.Equals(source.Identity.FileName, StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
                System.Text.Json.JsonException or ArgumentException)
            { /* Preserve the damaged copy and capture a fresh rollback snapshot. */ }
        }
        return false;
    }

    internal EqUiPendingLoad[] PrepareForLayout(GameViewLayout layout, GameSession?[] seats)
    {
        if (layout.UiLayouts is not { Length: > 0 } bindings) return [];
        var result = new List<EqUiPendingLoad>();
        // Only the explicitly occupied sessions may receive this application. Offline
        // characters are not queued for later logins or background roster refreshes.
        var clients = seats.OfType<GameSession>().Select(game => Identity.Read(game, MemoryFeature.ScreenDetection)).ToArray();
        foreach (var binding in bindings)
        {
            var profile = Store.Load(binding.SnapshotId);
            var matches = clients.Where(c => profile.Metadata.Character.Equals(c.Character.Name, StringComparison.OrdinalIgnoreCase) &&
                (profile.Metadata.Persona is null || profile.Metadata.Persona.Equals(SpellColumnLayout.ClassBadge(c.Character.Class), StringComparison.OrdinalIgnoreCase)) &&
                c.ExecutablePath is not null && ScreenInstallation.Same(profile.Metadata.Installation, Path.GetDirectoryName(c.ExecutablePath)!)).ToArray();
            if (matches.Length == 0) continue;
            if (matches.Length != 1 || result.Any(p => p.Client.ProcessId == matches[0].ProcessId))
                throw new InvalidDataException("More than one saved UI matches a character in this screen preset. Assign one UI per character and persona.");
            if (CharacterSources(profile.Metadata.Installation, matches[0])
                .Select(path => EqUiProfileStore.Identify(Path.GetFileName(path)).Server)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
                throw new InvalidDataException($"{profile.Metadata.Character} has saved UI files for multiple servers. Load its chosen UI directly after checking the server; this preset will not guess.");
            result.Add(Prepare(profile, binding, matches[0]));
        }
        return result.ToArray();
    }

    internal async Task<string> ApplyAsync(EqUiSavedProfile profile, string layoutKey, int width, int height,
        DetectedClient expected, CancellationToken token)
    {
        var pending = Prepare(profile, new(profile.Metadata.Id, layoutKey, width, height), expected);
        return (await ApplyPreparedAsync(pending, token)).Message;
    }

    internal async Task<EqUiLayoutCommand.Result> ApplyPreparedAsync(EqUiPendingLoad pending, CancellationToken token,
        uint? expectedInputStamp = null, Func<bool>? stillAllowed = null)
    {
        uint initialInput = InputStamp();
        if (expectedInputStamp is { } expectedStamp && initialInput != expectedStamp)
            throw new OperationCanceledException("Saved UI loading stopped because input changed between characters.");
        if (!await Loading.WaitAsync(0, token)) throw new InvalidOperationException("Another saved UI is loading. Wait for it to finish.");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        activeLoad = cancellation;
        token = cancellation.Token;
        try
        {
            using var pause = await AppInputSession.PauseForUiLayout(token);
            var view = TeamBarApplication.Current?.ActiveGameViewSession;
            using var promotion = view?.SuspendAutomaticPromotion();
            var expected = pending.Client;
            var bounds = await SettledBounds(expected, token);
            var binding = pending.Binding;
            var sync = pending.Profile.Metadata.Sync;
            bool maximized = IsZoomed((nint)expected.Window);
            if (sync is not null)
            {
                var matching = sync.ForMode(pending.Profile.Metadata.Id, maximized);
                if (stillAllowed is not null && binding != matching)
                    throw new InvalidDataException("The restored EQ window changed modes before loading its saved UI.");
                binding = matching;
            }
            // Canvas dimensions are the reviewed destination, not a promise that EQ
            // rescales saved geometry. Only the observed one-pixel variation is tolerated.
            if (!EqUiSyncSettings.Fits(binding, bounds.Size))
                throw new InvalidDataException($"The game client is now {bounds.Width} × {bounds.Height}; preview this UI at that size before loading it.");
            ValidatePreview(Store.Load(pending.Profile.Metadata.Id), binding);
            var prepared = Store.Prepare(pending.Profile.Metadata.Id, pending.Profile.Metadata.Installation);
            if (prepared != pending.Prepared) throw new InvalidDataException("The prepared UI file changed.");
            VerifiedWindow(expected);
            if (InputStamp() != initialInput) throw new OperationCanceledException("Saved UI loading stopped because mouse or keyboard input changed.");
            bool Allowed() => ReferenceEquals(view, TeamBarApplication.Current?.ActiveGameViewSession) &&
                (sync is null || IsZoomed((nint)expected.Window) == maximized) && (stillAllowed?.Invoke() ?? true);
            if (!Allowed()) throw new OperationCanceledException("The screen configuration changed before the UI could load.");
            var result = await EqUiLayoutCommand.ApplyAsync(expected, prepared.FileName, binding.LayoutKey, token, Allowed);
            if (!result.Submitted) throw new InvalidOperationException(result.Message);
            return result;
        }
        finally { activeLoad = null; Loading.Release(); }
    }

    internal static async Task CancelAndWait()
    {
        activeLoad?.Cancel();
        await Loading.WaitAsync();
        Loading.Release();
    }

    internal static uint InputStamp()
    {
        var info = new LastInput { Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<LastInput>() };
        if (!GetLastInputInfo(ref info)) throw new InvalidOperationException("Windows could not verify idle input.");
        return info.Time;
    }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct LastInput { internal uint Size, Time; }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInput info);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    internal static extern bool IsZoomed(nint window);

    internal static EqUiCurrentCharacter RefreshSize(EqUiCurrentCharacter current)
    {
        VerifiedWindow(current.Client);
        var bounds = GameViewPlacements.ClientBounds((nint)current.Client.Window, current.Client.ProcessId);
        return current with { Width = bounds.Width, Height = bounds.Height, Maximized = IsZoomed((nint)current.Client.Window) };
    }

    private static async Task<Rectangle> SettledBounds(DetectedClient expected, CancellationToken token)
    {
        Rectangle? prior = null;
        long stableSince = Environment.TickCount64, until = stableSince + 6000;
        while (Environment.TickCount64 < until)
        {
            token.ThrowIfCancellationRequested(); VerifiedWindow(expected);
            var bounds = GameViewPlacements.ClientBounds((nint)expected.Window, expected.ProcessId);
            if (bounds.Width <= 0 || bounds.Height <= 0) throw new InvalidDataException("The game client has no usable size.");
            if (bounds != prior) { prior = bounds; stableSince = Environment.TickCount64; }
            else if (Environment.TickCount64 - stableSince >= 600) return bounds;
            await Task.Delay(100, token);
        }
        throw new InvalidOperationException("The game window is still changing size. Try loading the saved UI after it settles.");
    }

    private static GameSession VerifiedWindow(DetectedClient expected)
    {
        if (!GameDataAccess.IsEnabled(MemoryFeature.ScreenDetection))
            throw new InvalidOperationException(GameDataAccess.DisabledReason(MemoryFeature.ScreenDetection));
        if (!Identity.Same(expected, ClientSessions.Verify(expected, MemoryFeature.ScreenDetection)))
            throw new InvalidDataException("The selected character session changed. Refresh the character list.");
        var game = ClientSessions.ReadWindow(expected.ProcessId);
        if (!GameViewWindow.From(game).Matches(expected)) throw new InvalidDataException("The selected game window changed.");
        return game;
    }
}
