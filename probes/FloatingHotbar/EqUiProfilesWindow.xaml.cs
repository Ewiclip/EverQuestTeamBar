using System.Globalization;
using C = System.Windows.Controls;
using M = System.Windows.Media;
using W = System.Windows;

namespace TeamBar;

public partial class EqUiProfilesWindow : W.Window
{
    private sealed record SavedChoice(EqUiProfileMetadata Metadata)
    {
        public string Name => Metadata.Name;
        public string Character => Metadata.Character + (Metadata.Persona is { Length: > 0 } persona ? " · " + persona : "") + " · " + Metadata.Server;
        public string SavedAt => Metadata.CapturedAtUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) +
            (Metadata.Sync is null ? "" : " · Synced");
    }
    private sealed record SourceChoice(string Path)
    {
        public string Label => System.IO.Path.GetFileName(Path);
    }
    private sealed record CharacterChoice(EqUiCurrentCharacter Current)
    {
        public string DisplayName => Current.Client.ToString();
    }

    private readonly EqUiProfileCoordinator coordinator;
    private readonly string? presetName;
    private readonly Action<EqUiLayoutBinding>? saveBinding;
    private readonly CancellationTokenSource closing = new();
    private EqUiCurrentCharacter[] characters = [];
    private EqUiSavedProfile? selectedProfile;
    private EqUiProfileSource? inspectedSource;
    private EqUiLayoutDocument? document;
    private string documentText = "";
    private EqUiCurrentCharacter? capture;
    private EqUiSyncSettings? syncPreview;
    private string? syncError;
    private EqUiLayoutPreview? preview;
    private int? observedWidth, observedHeight;
    private bool initialized, updating, busy, closed;
    private EqUiCurrentCharacter? CurrentCharacter => (CharacterPicker.SelectedItem as CharacterChoice)?.Current;

    internal EqUiProfilesWindow(SetupWindow owner, EqUiProfileCoordinator coordinator, string? presetName = null,
        Action<EqUiLayoutBinding>? saveBinding = null)
        : this(owner, coordinator, presetName, saveBinding, autoDiscovery: true) { }

    private EqUiProfilesWindow(SetupWindow owner, EqUiProfileCoordinator coordinator, string? presetName,
        Action<EqUiLayoutBinding>? saveBinding, bool autoDiscovery)
    {
        this.coordinator = coordinator;
        this.presetName = presetName;
        this.saveBinding = saveBinding;
        if (autoDiscovery) Owner = owner;
        Resources.MergedDictionaries.Add(owner.Resources);
        InitializeComponent();
        Icon = AppBranding.WindowIcon;
        AssignProfile.Visibility = saveBinding is null ? W.Visibility.Collapsed : W.Visibility.Visible;
        AssignProfile.Content = presetName is { Length: > 0 } ? "Use with “" + presetName + "”" : "Use with screen layout";
        AssignProfile.MaxWidth = 420;
        AssignOnSave.Visibility = saveBinding is null ? W.Visibility.Collapsed : W.Visibility.Visible;
        AssignOnSaveText.Text = $"Use on Apply and End layout for “{presetName}”";
        PresetSizeHint.Visibility = saveBinding is null ? W.Visibility.Collapsed : W.Visibility.Visible;
        initialized = true;
        UpdateButtons();
        if (autoDiscovery)
            Loaded += async (_, _) => await RunBusy(async () =>
            {
                await ReloadProfiles();
                await RefreshCharactersCore();
                SetStatus("Preview a saved profile, or preview a character's saved file to create one.");
            });
        Closed += (_, _) => { closed = true; closing.Cancel(); closing.Dispose(); };
    }

    private async Task RunBusy(Func<Task> action)
    {
        if (busy || closed) return;
        busy = true; UpdateButtons();
        try { await action(); }
        catch (OperationCanceledException) when (closed || closing.IsCancellationRequested) { }
        catch (Exception error) { if (!closed) SetStatus(error.Message, error: true); }
        finally { busy = false; if (!closed) UpdateButtons(); }
    }

    private async Task ReloadProfiles(string? selectId = null)
    {
        var entries = await Task.Run(coordinator.Store.List);
        if (closed) return;
        updating = true;
        try
        {
            SavedProfiles.ItemsSource = entries.Select(metadata => new SavedChoice(metadata)).ToArray();
            SavedProfiles.SelectedItem = SavedProfiles.Items.OfType<SavedChoice>().FirstOrDefault(choice => choice.Metadata.Id == selectId);
            EmptyProfiles.Visibility = entries.Length == 0 ? W.Visibility.Visible : W.Visibility.Collapsed;
        }
        finally { updating = false; }
        if (coordinator.Store.ListWarnings.Length > 0) SetStatus(string.Join(" ", coordinator.Store.ListWarnings), error: true);
    }

    private async Task RefreshCharactersCore()
    {
        var previous = CurrentCharacter;
        var discovered = await coordinator.DiscoverAsync();
        if (closed) return;
        characters = discovered;
        updating = true;
        try
        {
            CharacterPicker.ItemsSource = characters.Select(current => new CharacterChoice(current)).ToArray();
            var preferred = characters.FirstOrDefault(current => previous is not null && current.Client.ProcessId == previous.Client.ProcessId &&
                current.Client.StartedUtcTicks == previous.Client.StartedUtcTicks && current.Client.Character.ClassId == previous.Client.Character.ClassId)
                ?? characters.FirstOrDefault(current => selectedProfile is not null && Matches(selectedProfile.Metadata, current))
                ?? (characters.Length == 1 ? characters[0] : null);
            CharacterPicker.SelectedItem = CharacterPicker.Items.OfType<CharacterChoice>().FirstOrDefault(choice => ReferenceEquals(choice.Current, preferred));
        }
        finally { updating = false; }
        RefreshSourceChoices();
        if (capture is not null && CurrentCharacter != capture && (CurrentCharacter is not { } refreshed ||
            capture.Client.ProcessId != refreshed.Client.ProcessId || capture.Client.StartedUtcTicks != refreshed.Client.StartedUtcTicks ||
            capture.Width != refreshed.Width || capture.Height != refreshed.Height || capture.Maximized != refreshed.Maximized ||
            inspectedSource is null || !SourceMatches(inspectedSource, refreshed)))
        {
            ClearSource();
            SetStatus("The game session or client area changed. Preview the current UI again.");
        }
        UpdateButtons();
    }

    private void RefreshSourceChoices()
    {
        string? previous = (SourcePicker.SelectedItem as SourceChoice)?.Path;
        var sources = CurrentCharacter?.SourceFiles ?? [];
        SourcePicker.ItemsSource = sources.Select(path => new SourceChoice(path)).ToArray();
        SourcePicker.SelectedItem = SourcePicker.Items.OfType<SourceChoice>().FirstOrDefault(choice => string.Equals(choice.Path, previous, StringComparison.OrdinalIgnoreCase))
            ?? (sources.Length == 1 ? SourcePicker.Items[0] : null);
        SourceHint.Text = CurrentCharacter is null
            ? characters.Length == 0 ? "No loaded character is available. Saved profiles can still be inspected." : "Choose the character whose UI you want to inspect or load."
            : $"Detected client area: {CurrentCharacter.Width} × {CurrentCharacter.Height}. " + (sources.Length == 0
                ? "No matching character UI file was found in this installation."
                : sources.Length > 1 ? "Choose the exact server/persona file to preview." : System.IO.Path.GetFileName(sources[0]));
    }

    private async void RefreshProfiles_Click(object sender, W.RoutedEventArgs e) => await RunBusy(() => ReloadProfiles(selectedProfile?.Metadata.Id));
    private async void RefreshCharacters_Click(object sender, W.RoutedEventArgs e) => await RunBusy(RefreshCharactersCore);

    private async void SavedProfiles_Changed(object sender, C.SelectionChangedEventArgs e)
    {
        if (!initialized || updating || busy || SavedProfiles.SelectedItem is not SavedChoice choice) return;
        await RunBusy(async () =>
        {
            var loaded = await Task.Run(() => coordinator.Store.Load(choice.Metadata.Id));
            if (closed) return;
            ShowProfile(loaded);
            SetStatus("Inspect the saved positions and warnings before loading this profile.");
        });
    }

    private void ShowProfile(EqUiSavedProfile profile)
    {
        selectedProfile = profile; inspectedSource = null; capture = null;
        observedWidth = profile.Metadata.ClientWidth; observedHeight = profile.Metadata.ClientHeight;
        var metadata = profile.Metadata;
        PreviewTitle.Text = metadata.Name;
        ProfileDetails.Text = $"{metadata.Character} · {metadata.Persona ?? "shared UI"} · {metadata.Server} · Skin: {metadata.UiSkin}\n" +
            $"Snapshot: {metadata.CapturedAtUtc.ToLocalTime():g} · EQ file last saved: {metadata.SourceLastWriteUtc.ToLocalTime():g}";
        if (metadata.Sync is { } sync)
            ProfileDetails.Text += $"\nSynced · Windowed {sync.WindowedWidth} × {sync.WindowedHeight} · Maximized {sync.MaximizedWidth} × {sync.MaximizedHeight}";
        try
        {
            if (coordinator.Store.ExportName(metadata) is { } file)
                ProfileDetails.Text += metadata.ExportLayoutKey is { } key ? $"\nEQ copy · {key} only · {file}" : $"\nEQ copy · {file}";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        { ProfileDetails.Text += "\n" + error.Message; }
        SaveSourcePanel.Visibility = W.Visibility.Collapsed;
        var match = characters.FirstOrDefault(current => Matches(metadata, current));
        if (match is not null)
        {
            updating = true;
            CharacterPicker.SelectedItem = CharacterPicker.Items.OfType<CharacterChoice>().FirstOrDefault(choice => ReferenceEquals(choice.Current, match));
            updating = false;
            RefreshSourceChoices();
        }
        SetDocument(profile.Text, metadata.ClientWidth, metadata.ClientHeight);
    }

    private async void PreviewSource_Click(object sender, W.RoutedEventArgs e)
    {
        if (SourcePicker.SelectedItem is SourceChoice source) await InspectSource(source.Path);
    }

    private async Task InspectSource(string path) => await RunBusy(async () =>
    {
        var source = await Task.Run(() => coordinator.Store.Inspect(path));
        if (closed) return;
        var match = characters.FirstOrDefault(current => SourceMatches(source, current));
        capture = match is null ? null : await Task.Run(() => EqUiProfileCoordinator.RefreshSize(match));
        if (closed) return;
        inspectedSource = source; selectedProfile = null;
        updating = true; SavedProfiles.SelectedItem = null; updating = false;
        PreviewTitle.Text = "Saved file · " + source.Identity.Character;
        ProfileDetails.Text = $"{source.Identity.FileName} · Skin: {source.UiSkin}\nEQ file last saved: {source.LastWriteUtc.ToLocalTime():g}";
        SaveSourcePanel.Visibility = W.Visibility.Visible;
        string suggestion = source.Identity.Character + (source.Identity.Persona is { } persona ? " · " + persona : "") +
            (presetName is { Length: > 0 } ? " · " + presetName : " · UI");
        SnapshotName.Text = suggestion.Length <= 100 ? suggestion : suggestion[..100];
        if (match is not null)
        {
            characters = characters.Select(c => c == match ? capture! : c).ToArray();
            updating = true;
            CharacterPicker.ItemsSource = characters.Select(c => new CharacterChoice(c)).ToArray();
            CharacterPicker.SelectedItem = CharacterPicker.Items.OfType<CharacterChoice>().FirstOrDefault(choice => choice.Current == capture);
            updating = false; RefreshSourceChoices();
            SourcePicker.SelectedItem = SourcePicker.Items.OfType<SourceChoice>().FirstOrDefault(c =>
                string.Equals(c.Path, source.SourcePath, StringComparison.OrdinalIgnoreCase));
        }
        observedWidth = capture?.Width; observedHeight = capture?.Height;
        SetDocument(source.Text, observedWidth, observedHeight);
        SetStatus("This is the last file EQ saved. Arrange the UI and let EQ save it before keeping a known-good snapshot.");
    });

    private async void ImportProfile_Click(object sender, W.RoutedEventArgs e)
    {
        if (busy) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose a saved character UI file from its EQ installation",
            Filter = "EverQuest character UI files (UI_*.ini)|UI_*.ini|INI files (*.ini)|*.ini",
            CheckFileExists = true,
            Multiselect = false
        };
        if (CurrentCharacter is { } current) dialog.InitialDirectory = current.Installation;
        if (dialog.ShowDialog(this) == true) await InspectSource(dialog.FileName);
    }

    private void SetDocument(string text, int? width, int? height)
    {
        documentText = text;
        document = EqUiLayoutParser.Parse(text);
        updating = true;
        try
        {
            SyncModes.IsChecked = PreviewOther.IsChecked = AssignOnSave.IsChecked = false;
            SyncPanel.Visibility = W.Visibility.Collapsed;
            LayoutPicker.ItemsSource = selectedProfile?.Metadata.Sync is { } synced
                ? new[] { "Windowed", synced.ForMode("", true).LayoutKey } : document.LayoutKeys;
            string? matching = width.HasValue && height.HasValue
                ? document.LayoutKeys.FirstOrDefault(key => key == $"{width.Value}x{height.Value}") : null;
            string? sourceMode = capture?.LayoutKey ?? selectedProfile?.Metadata.ExportLayoutKey ??
                (selectedProfile?.Metadata.Sync is { } sync ? sync.ForMode("", sync.SourceMaximized).LayoutKey : null);
            if (sourceMode is not null) matching = document.LayoutKeys.FirstOrDefault(key => key == sourceMode);
            LayoutPicker.SelectedItem = matching ?? document.LayoutKeys.FirstOrDefault();
            InspectRestore.IsChecked = false;
            CanvasWidthField.Text = width?.ToString(CultureInfo.InvariantCulture) ?? "";
            CanvasHeightField.Text = height?.ToString(CultureInfo.InvariantCulture) ?? "";
            if (LayoutPicker.SelectedItem is string key && EqUiLayoutParser.TryGetLayoutSize(key, out var known))
            { CanvasWidthField.Text = known.Width.ToString(CultureInfo.InvariantCulture); CanvasHeightField.Text = known.Height.ToString(CultureInfo.InvariantCulture); }
            CanvasSourceHint.Text = matching == "Windowed"
                ? "Using the windowed client area and saved edge offsets."
                : matching is not null
                ? $"Selected {matching} saved geometry to match the {(inspectedSource is null ? "recorded" : "detected")} client size. Check the positions before loading."
                : LayoutPicker.SelectedItem is string chosen && chosen != "Windowed"
                    ? $"Selected {chosen} saved geometry. Verify the destination client size before loading."
                    : width.HasValue && height.HasValue
                        ? "Windowed positions use edge and center offsets at the recorded client size."
                        : "Windowed has no intrinsic size, and no client size was recorded or detected. Enter the intended destination size.";
        }
        finally { updating = false; }
        RefreshPreview();
    }

    private void CharacterPicker_Changed(object sender, C.SelectionChangedEventArgs e)
    {
        if (!initialized || updating || busy) return;
        RefreshSourceChoices();
        if (inspectedSource is not null && (CurrentCharacter is null || !SourceMatches(inspectedSource, CurrentCharacter)))
            ClearSource();
        if (LayoutPicker.SelectedItem is string key && key == "Windowed" && CurrentCharacter is { } current &&
            (string.IsNullOrWhiteSpace(CanvasWidthField.Text) || string.IsNullOrWhiteSpace(CanvasHeightField.Text)))
        {
            updating = true;
            CanvasWidthField.Text = current.Width.ToString(CultureInfo.InvariantCulture);
            CanvasHeightField.Text = current.Height.ToString(CultureInfo.InvariantCulture);
            updating = false; RefreshPreview();
            CanvasSourceHint.Text = "Windowed size comes from the selected running client; it does not establish which size EQ last saved.";
        }
        UpdateButtons();
    }
    private void SourcePicker_Changed(object sender, C.SelectionChangedEventArgs e)
    {
        if (!initialized || updating || busy) return;
        if (inspectedSource is not null && SourcePicker.SelectedItem is SourceChoice choice &&
            !string.Equals(choice.Path, inspectedSource.SourcePath, StringComparison.OrdinalIgnoreCase)) ClearSource();
        UpdateButtons();
    }
    private void SnapshotName_Changed(object sender, C.TextChangedEventArgs e) { if (initialized) UpdateButtons(); }

    private void LayoutPicker_Changed(object sender, C.SelectionChangedEventArgs e)
    {
        if (!initialized || updating || LayoutPicker.SelectedItem is not string key) return;
        updating = true;
        try
        {
            if (EqUiLayoutParser.TryGetLayoutSize(key, out var size))
            {
                CanvasWidthField.Text = size.Width.ToString(CultureInfo.InvariantCulture); CanvasHeightField.Text = size.Height.ToString(CultureInfo.InvariantCulture);
                CanvasSourceHint.Text = selectedProfile?.Metadata.Sync is null
                    ? $"Selected {key} saved geometry. Preview size can be changed for the intended destination client."
                    : "Showing synced maximized positions at the reviewed client size.";
            }
            else
            {
                int? width = selectedProfile?.Metadata.Sync?.WindowedWidth ?? selectedProfile?.Metadata.ClientWidth ?? capture?.Width ?? CurrentCharacter?.Width;
                int? height = selectedProfile?.Metadata.Sync?.WindowedHeight ?? selectedProfile?.Metadata.ClientHeight ?? capture?.Height ?? CurrentCharacter?.Height;
                CanvasWidthField.Text = width?.ToString(CultureInfo.InvariantCulture) ?? "";
                CanvasHeightField.Text = height?.ToString(CultureInfo.InvariantCulture) ?? "";
                CanvasSourceHint.Text = "Windowed positions use edge and center offsets. Check the destination client size.";
            }
        }
        finally { updating = false; }
        if (SyncModes.IsChecked == true) SuggestOtherMode();
        RefreshPreview();
    }
    private void CanvasSize_Changed(object sender, C.TextChangedEventArgs e) { if (initialized && !updating) RefreshPreview(); }
    private void PreviewOptions_Changed(object sender, W.RoutedEventArgs e) { if (initialized && !updating) RefreshPreview(); }
    private void UseDetectedSize_Click(object sender, W.RoutedEventArgs e)
    {
        if (busy || CurrentCharacter is not { } current) return;
        updating = true;
        try
        {
            CanvasWidthField.Text = current.Width.ToString(CultureInfo.InvariantCulture);
            CanvasHeightField.Text = current.Height.ToString(CultureInfo.InvariantCulture);
        }
        finally { updating = false; }
        CanvasSourceHint.Text = "Size comes from the last character refresh. Refresh characters again if the game window has changed.";
        RefreshPreview();
    }

    private bool TryCanvas(out int width, out int height)
    {
        bool validWidth = int.TryParse(CanvasWidthField.Text, NumberStyles.None, CultureInfo.InvariantCulture, out width);
        bool validHeight = int.TryParse(CanvasHeightField.Text, NumberStyles.None, CultureInfo.InvariantCulture, out height);
        return validWidth && validHeight && width is > 0 and <= EqUiLayoutParser.MaximumCanvasDimension &&
            height is > 0 and <= EqUiLayoutParser.MaximumCanvasDimension;
    }

    private async void SaveSnapshot_Click(object sender, W.RoutedEventArgs e)
    {
        if (!SaveSnapshot.IsEnabled || inspectedSource is not { } source || LayoutPicker.SelectedItem is not string layoutKey) return;
        string name = SnapshotName.Text;
        string previewWidth = CanvasWidthField.Text, previewHeight = CanvasHeightField.Text;
        bool restore = InspectRestore.IsChecked == true;
        var sync = syncPreview;
        var measured = capture;
        bool assign = sync is not null && saveBinding is not null && AssignOnSave.IsChecked == true;
        await RunBusy(async () =>
        {
            var saved = await Task.Run(() =>
            {
                if (measured is not null && (layoutKey != measured.LayoutKey || EqUiProfileCoordinator.RefreshSize(measured) != measured))
                    throw new InvalidDataException("EQ changed size or mode. Preview the current UI again before saving.");
                var from = sync?.ForMode("", sync.SourceMaximized);
                return coordinator.Store.Save(name, source, from?.Width ?? observedWidth, from?.Height ?? observedHeight,
                    sync, namedBackup: true, exportLayoutKey: layoutKey);
            });
            string? exportError = null, exported = null;
            try { exported = await Task.Run(() => coordinator.Store.ExportNamed(saved.Metadata.Id)); }
            catch (Exception error) { exportError = error.Message; }
            if (closed) return;
            await ReloadProfiles(saved.Metadata.Id);
            if (closed) return;
            ShowProfile(saved);
            updating = true;
            try
            {
                LayoutPicker.SelectedItem = layoutKey;
                CanvasWidthField.Text = previewWidth; CanvasHeightField.Text = previewHeight;
                InspectRestore.IsChecked = restore;
            }
            finally { updating = false; }
            CanvasSourceHint.Text = "Kept the source layout and destination size you were inspecting before this snapshot was saved.";
            RefreshPreview();
            if (exportError is not null)
            {
                SetStatus($"Team Bar backup saved. EQ export failed. {exportError} Use Copy saved layout to EQ to retry. No assignment changed.", true);
                return;
            }
            if (assign && sync is not null)
            {
                try { saveBinding!(sync.ForMode(saved.Metadata.Id, sync.SourceMaximized)); }
                catch (Exception error) { SetStatus($"Both copies saved. Could not assign the UI. {error.Message}", true); return; }
            }
            SetStatus($"Saved in Team Bar · EQ copy includes {layoutKey} only · {exported}" + (assign ? $" · Assigned to {presetName} for Apply and End layout." : ""));
        });
    }

    private async void ApplyProfile_Click(object sender, W.RoutedEventArgs e)
    {
        if (!CanApply() || selectedProfile is not { } profile || preview is not { } ready || CurrentCharacter is not { } current) return;
        await RunBusy(async () =>
        {
            SetStatus("Loading the saved UI on " + current.Client.Character.Name + "…");
            string message = await coordinator.ApplyAsync(profile, ready.LayoutKey, ready.CanvasWidth, ready.CanvasHeight, current.Client, closing.Token);
            if (!closed) SetStatus(message);
        });
    }

    private void AssignProfile_Click(object sender, W.RoutedEventArgs e)
    {
        if (busy || saveBinding is null || selectedProfile is not { } profile || !CanUsePreview() || preview is not { } ready) return;
        try
        {
            saveBinding(new(profile.Metadata.Id, ready.LayoutKey, ready.CanvasWidth, ready.CanvasHeight));
            SetStatus($"Assigned to “{presetName}” for " + (profile.Metadata.Sync is null ? "Apply layout." : "Apply and End layout."));
        }
        catch (Exception error) { SetStatus(error.Message, error: true); }
    }

    private bool CanUsePreview() => preview is { HasUsableWindows: true, HasErrors: false } && InspectRestore.IsChecked != true;
    private bool CanApply() => !busy && selectedProfile is { } profile && CanUsePreview() && CurrentCharacter is { } current && Matches(profile.Metadata, current);
    private void UpdateButtons()
    {
        if (!initialized) return;
        SavedProfiles.IsEnabled = CharacterPicker.IsEnabled = SourcePicker.IsEnabled = RefreshProfiles.IsEnabled = RefreshCharacters.IsEnabled = ImportProfile.IsEnabled = !busy;
        LayoutPicker.IsEnabled = ShowHidden.IsEnabled = !busy && document is not null;
        CanvasWidthField.IsEnabled = CanvasHeightField.IsEnabled = LayoutPicker.IsEnabled && selectedProfile?.Metadata.Sync is null;
        InspectRestore.IsEnabled = LayoutPicker.IsEnabled && SyncModes.IsChecked != true;
        ExportCopy.IsEnabled = !busy && selectedProfile is not null;
        SyncModes.IsEnabled = !busy && inspectedSource is not null;
        OtherWidth.IsEnabled = OtherHeight.IsEnabled = PreviewOther.IsEnabled = AssignOnSave.IsEnabled = !busy;
        PreviewSource.IsEnabled = !busy && SourcePicker.SelectedItem is SourceChoice;
        string? sourceMode = LayoutPicker.SelectedItem as string;
        SaveSnapshot.IsEnabled = !busy && inspectedSource is not null && !string.IsNullOrWhiteSpace(SnapshotName.Text)
            && sourceMode is not null && (capture is null || capture.LayoutKey == sourceMode)
            && (SyncModes.IsChecked != true || syncPreview is not null && syncError is null);
        SnapshotName.IsEnabled = !busy;
        if (inspectedSource is { } source)
        {
            if (capture is { } live && sourceMode != live.LayoutKey)
                NameHint.Text = document?.LayoutKeys.Contains(live.LayoutKey) == true
                    ? $"Choose {live.LayoutKey} to save the current game layout."
                    : $"EQ has no saved {live.LayoutKey} positions yet. Let EQ save the UI and refresh the preview.";
            else try { NameHint.Text = $"EQ copy · {sourceMode} only · " + EqUiNamedCopy.FileName(SnapshotName.Text, source.Identity) + " · version increases if taken"; }
            catch (InvalidDataException error) { NameHint.Text = error.Message; SaveSnapshot.IsEnabled = false; }
        }
        ApplyProfile.IsEnabled = CanApply();
        UseDetectedSize.IsEnabled = !busy && document is not null && CurrentCharacter is not null && selectedProfile?.Metadata.Sync is null;
        AssignProfile.IsEnabled = !busy && saveBinding is not null && selectedProfile is not null && CanUsePreview();
        ApplyHint.Text = InspectRestore.IsChecked == true ? "Restore rectangles are inspection only. Turn this option off before loading or assigning the profile."
            : preview?.HasErrors == true ? "This file contains ambiguous or invalid layout values. Review the errors before using it."
            : selectedProfile is null ? "Save a layout before loading it. Previewing a file leaves EQ unchanged."
            : CurrentCharacter is null || !Matches(selectedProfile.Metadata, CurrentCharacter)
                ? "Choose the matching character and persona from this profile's EQ installation before loading."
                : selectedProfile.Metadata.Sync is not null ? "EQ loads the synced layout for its actual window mode. An assigned copy loads on Apply and End layout. Keep input idle."
                : "Loading brings the selected character forward and loads the saved UI. Finish any chat entry first.";
        if (selectedProfile is not null && CurrentCharacter is { } current && MultipleServers(current))
            ApplyHint.Text += " Confirm the saved server matches your character; its live server is not verified.";
    }

    private static bool MultipleServers(EqUiCurrentCharacter current) => current.SourceFiles
        .Select(path => EqUiProfileStore.Identify(System.IO.Path.GetFileName(path)).Server)
        .Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any();

    private static bool Matches(EqUiProfileMetadata metadata, EqUiCurrentCharacter current) =>
        metadata.Character.Equals(current.Client.Character.Name, StringComparison.OrdinalIgnoreCase) &&
        ScreenInstallation.Same(metadata.Installation, current.Installation) &&
        (metadata.Persona is null || metadata.Persona.Equals(SpellColumnLayout.ClassBadge(current.Client.Character.Class), StringComparison.OrdinalIgnoreCase));
    private static bool SourceMatches(EqUiProfileSource source, EqUiCurrentCharacter current) =>
        source.Identity.Character.Equals(current.Client.Character.Name, StringComparison.OrdinalIgnoreCase) &&
        ScreenInstallation.Same(source.Installation, current.Installation) &&
        (source.Identity.Persona is null || source.Identity.Persona.Equals(SpellColumnLayout.ClassBadge(current.Client.Character.Class), StringComparison.OrdinalIgnoreCase));

    private void SetStatus(string message, bool error = false)
    {
        ActionStatus.Text = message;
        ActionStatus.Foreground = error ? new M.SolidColorBrush(M.Color.FromRgb(244, 177, 115)) : Brush("Muted", M.Colors.Gray);
    }
    private void Close_Click(object sender, W.RoutedEventArgs e) => Close();
}
