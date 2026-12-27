using W = System.Windows;
using C = System.Windows.Controls;

namespace TeamBar;

public partial class SetupWindow
{
    private TeamBarApplication? screensHost;
    private MonitorIdentification? monitorNumbers;
    private bool loadingScreenOptions;
    private string? fixedSlotOffer;
    private readonly Func<GameSession, bool> requiresWindowedMode;

    private void RefreshScreenFolder(GameSession[]? snapshot = null)
    {
        if (!ScreensView.IsVisible) return;
        var running = review ? [] : ClientSessions.RunningInstallations(snapshot ?? layoutWindows());
        bool offline = running.Length == 0;
        ChooseEqShortcut.Visibility = offline ? W.Visibility.Visible : W.Visibility.Collapsed;
        ChooseEqShortcut.IsEnabled = !review && settingsStore is LocalUserSettingsStore;
        ScreenFolderPath.Text = offline ? "Waiting for EverQuest Live" : string.Join(Environment.NewLine,
            running.OrderBy(i => i.Directory, StringComparer.OrdinalIgnoreCase)
                .Select(i => $"{i.Channel} · {i.Directory}"));
        ScreenFolderPath.Visibility = offline ? W.Visibility.Visible : W.Visibility.Collapsed;
        var files = offline && !review ? EqDesktopShortcuts.Offline(settings) : null;
        ScreenFolderNotice.Text = files is null ? "" : $"Offline files · {files.Channel} · {files.Directory}";
        ScreenFolderNotice.Visibility = files is null ? W.Visibility.Collapsed : W.Visibility.Visible;
    }

    private void ChooseEqShortcut_Click(object sender, W.RoutedEventArgs e)
    {
        if (review || settingsStore is not LocalUserSettingsStore localStore) return;
        try
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Choose your EverQuest Live desktop shortcut",
                Filter = "Windows shortcuts (*.lnk)|*.lnk",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                DereferenceLinks = false,
                CheckFileExists = true
            };
            if (dialog.ShowDialog(this) != true) return;
            localStore.SaveEqShortcut(dialog.FileName);
            settings = localStore.Load();
            RefreshScreenFolder();
            if (EqIconArtwork.RefreshDirectory()) RefreshButtonIconPreviews();
            ScreenFeedback("");
        }
        catch (Exception error) { ScreenFeedback(error.Message, error: true); }
    }

    private void IdentifyScreens_Click(object sender, W.RoutedEventArgs e)
    {
        monitorNumbers?.Dispose();
        monitorNumbers = new MonitorIdentification(ScreenMonitors(),
            message => ScreenFeedback(message));
    }

    private void ScreensVisibility_Changed(object sender, W.DependencyPropertyChangedEventArgs e)
    {
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= DisplaysChanged;
        monitorNumbers?.Dispose();
        monitorNumbers = null;
        inlineIdentification?.Dispose();
        inlineIdentification = null;
        if (screensHost is not null) screensHost.GameViewChanged -= ScreenLayoutStateChanged;
        screensHost = null;
        SetScreenWindowedWarning("");
        if (!ScreensView.IsVisible) return;
        RefreshScreenFolder();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += DisplaysChanged;
        screensHost = review ? null : TeamBarApplication.Current;
        if (screensHost is not null) screensHost.GameViewChanged += ScreenLayoutStateChanged;
        ScreenFeedback("");
        var activeName = screensHost?.ActiveGameViewName;
        LoadScreenLayouts(activeName is not null && screensHost?.IsActiveGameView(profilePath, activeName) == true ? activeName : null);
        if (inlineDraft is not null) RefreshInlineDisplays();
        RefreshScreenLayoutStatus();
    }

    private void LoadScreenLayouts(string? preferred = null)
    {
        preferred ??= (ScreenLayoutPicker.SelectedItem as GameViewLayout)?.Name ?? screensHost?.ActiveGameViewName;
        try
        {
            var saved = GameViewLayouts.Load(profilePath);
            ScreenLayoutPicker.ItemsSource = saved;
            ScreenLayoutPicker.SelectedItem = saved.FirstOrDefault(layout => layout.Name.Equals(preferred, StringComparison.OrdinalIgnoreCase)) ??
                saved.FirstOrDefault();
            ScreenPresetActions.Visibility = saved.Length > 0 && inlineDraft is null ? W.Visibility.Visible : W.Visibility.Collapsed;
            EmptyScreenLayouts.Visibility = saved.Length == 0 && inlineDraft is null ? W.Visibility.Visible : W.Visibility.Collapsed;
            SavedScreenLayoutsPanel.Visibility = saved.Length == 0 && inlineDraft is null ? W.Visibility.Collapsed : W.Visibility.Visible;
            NewScreenLayout.IsEnabled = screensHost is not null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ScreenLayoutPicker.ItemsSource = null;
            ScreenPresetActions.Visibility = W.Visibility.Collapsed;
            EmptyScreenLayouts.Visibility = SavedScreenLayoutsPanel.Visibility = W.Visibility.Collapsed;
            NewScreenLayout.IsEnabled = false;
            ScreenFeedback(error.Message, error: true);
        }
    }

    private void DisplaysChanged(object? sender, EventArgs e) => Dispatcher.InvokeAsync(() =>
    {
        if (!ScreensView.IsVisible) return;
        if (inlineDraft is not null) RefreshInlineDisplays();
        else ShowSelectedScreenLayout();
    });

    private void ScreenLayoutSelection_Changed(object sender, C.SelectionChangedEventArgs e)
    {
        if (ScreenUiAssignments is not null && ScreenUiSummary is not null)
        {
            int count = (ScreenLayoutPicker.SelectedItem as GameViewLayout)?.UiLayouts?.Length ?? 0;
            ScreenUiAssignments.Visibility = inlineDraft is null && count > 0 ? W.Visibility.Visible : W.Visibility.Collapsed;
            ScreenUiSummary.Text = count > 0 ? $"{count} saved UI {(count == 1 ? "assignment" : "assignments")} · Applied after resizing. End layout loads synced copies." : "";
        }
        ShowSelectedScreenLayout();
        RefreshScreenWindowedWarning();
    }

    // Return whether an open fullscreen window could need a fresh character lookup.
    // The existing roster monitor can then verify named assignments even on a same-window relog.
    private bool RefreshScreenWindowedWarning(GameSession[]? windows = null)
    {
        if (screensHost is null || inlineDraft is not null || ScreenLayoutPicker.SelectedItem is not GameViewLayout layout)
        {
            SetScreenWindowedWarning("");
            return false;
        }
        try
        {
            windows ??= layoutWindows();
            var fullscreen = windows.Where(requiresWindowedMode).Select(GameViewWindow.From).ToHashSet();
            if (fullscreen.Count == 0)
            {
                SetScreenWindowedWarning("");
                return false;
            }
            var roster = clients.Select(c => c.Client).ToArray();
            var seats = layout.Resolve(windows, roster, screensHost.PreviousLayoutSeats(layout));
            var names = new List<string>();
            bool hasNamedLookup = false;
            for (int i = 0; i < seats.Length; i++)
            {
                var seat = seats[i];
                var key = seat is null ? null : GameViewWindow.From(seat);
                bool pinned = key is not null && layout.Windows?[i] == key;
                hasNamedLookup |= !pinned && layout.Characters[i].Length > 0;
                if (key is null || !fullscreen.Contains(key)) continue;
                if (pinned) fullscreen.Remove(key);
                var name = InlineWindowCharacter(key) ?? layout.Characters[i];
                names.Add(name.Length > 0 ? name : $"Slot {i + 1} (EQ window {key.ProcessId})");
            }
            SetScreenWindowedWarning(names.Count > 0 ? GameViewWindowedModeException.Describe(names) : "");
            return hasNamedLookup && fullscreen.Count > 0;
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            // A client can disappear between enumeration and reading its window style.
            // Applying a layout independently verifies every window again.
            SetScreenWindowedWarning("");
            return false;
        }
    }

    private void SetScreenWindowedWarning(string message)
    {
        if (ScreenWindowedWarning.Text == message) return;
        ScreenWindowedWarning.Text = message;
        ScreenWindowedWarning.Visibility = message.Length == 0 ? W.Visibility.Collapsed : W.Visibility.Visible;
    }

    private void ShowSelectedScreenLayout()
    {
        if (inlineDraft is not null || ScreenLayoutPicker.SelectedItem is not GameViewLayout layout) return;
        if (fixedSlotOffer is not null && !layout.Name.Equals(fixedSlotOffer, StringComparison.OrdinalIgnoreCase))
            ScreenFeedback("");
        var restore = string.Equals(previewName, layout.Name, StringComparison.OrdinalIgnoreCase);
        var previous = restore ? inlineScreen?.Device : null;
        previewName = layout.Name;
        previewDraft = new GameViewInlineDraft(layout, ScreenMonitors());
        inlineScreen = StartingScreen(previewDraft, previous);
        inlineSeat = -1;
        if (!restore) AllScreensView.IsChecked = layout.ScreenPlans.Length > 1;
        ScreenButtonAppearance.Load(layout.SwapButtonStyle, layout.SwapButtonText ?? "");
        SetInlineMode(false);
        DrawInlineEditor();
        ScreenSwitches.IsEnabled = screensHost is not null;
        EditScreenLayout.IsEnabled = ApplyScreenLayout.IsEnabled = screensHost is not null;
    }

    private void ScreenOption_Changed(object sender, W.RoutedEventArgs e)
    {
        if (loadingScreenOptions || sender is not C.CheckBox toggle) return;
        bool enabled = toggle.IsChecked == true;
        if (EditCurrentPreview() is not { } draft) return;
        if (toggle == ScreenSwappingSwitch) draft.SwapOnClick = enabled;
        else if (toggle == ScreenAddSwapButton) draft.AddSwapButton = enabled;
        else if (toggle == ScreenHideTitleBarsSwitch) draft.HideTitleBars = enabled;
        else if (toggle == ScreenOverlapTaskbarSwitch) draft.AvoidTaskbar = !enabled;
        else if (toggle == ScreenAlwaysOnTopSwitch) draft.AlwaysOnTop = enabled;
        else if (toggle == ScreenBlockAltEnterSwitch) draft.BlockAltEnter = enabled;
        DrawInlineEditor();
    }

    private void ScreenScaledMaster_Changed(object? sender, EventArgs e)
    {
        if (loadingScreenOptions || EditCurrentPreview() is not { } draft) return;
        draft.PreserveCurrentUi = ScreenScaledMaster.PreserveCurrentUi;
        draft.MaintainAspectRatio = ScreenScaledMaster.MaintainAspectRatio;
        draft.MatchMasterResolution = ScreenScaledMaster.MatchMasterResolution;
        draft.ScaledMaster = ScreenScaledMaster.Value;
        DrawInlineEditor();
    }

    private void ScreenButtonAppearance_Changed(object? sender, EventArgs e)
    {
        if (loadingScreenOptions || EditCurrentPreview() is not { } draft) return;
        draft.SwapButtonStyle = ScreenButtonAppearance.ButtonStyle;
        draft.SwapButtonText = ScreenButtonAppearance.ButtonText;
    }

    private void ApplySavedScreenChange(TeamBarApplication host, GameViewLayout previous, GameViewLayout updated)
    {
        if (!host.IsActiveGameView(profilePath, updated.Name)) return;
        try { host.ApplyProfileLayout(profilePath, updated, layoutWindows, layoutRoster, keepFocus: true); }
        catch (Exception error) when (host.IsActiveGameView(profilePath, updated.Name))
        {
            // The running session rolled back. Restore the preset and its switches
            // as well, but preserve any newer edit made by another Settings window.
            try { GameViewLayouts.SaveEdit(profilePath, updated, previous); }
            catch (Exception rollback)
            {
                throw new InvalidOperationException($"The active layout could not apply the change. {error.Message} " +
                    $"The saved preset could not be restored. {rollback.Message}", error);
            }
            if (error is GameViewWindowedModeException) throw;
            throw new InvalidOperationException($"The previous layout settings are still active. {error.Message}", error);
        }
    }

    private void RefreshScreenLayoutStatus()
    {
        UpdateSaveLayoutLabel();
        ScreenLayoutStatus.Text = string.IsNullOrWhiteSpace(screensHost?.GameViewStatus) ? "No active layout" : screensHost.GameViewStatus;
        EndScreenLayout.Visibility = screensHost?.ActiveGameViewName is null ? W.Visibility.Collapsed : W.Visibility.Visible;
    }

    private void ScreenLayoutStateChanged(object? sender, EventArgs e) => RefreshScreenLayoutStatus();

    private void ScreenFeedback(string message, bool error = false)
    {
        fixedSlotOffer = null;
        UseFixedSlotSizes.Visibility = W.Visibility.Collapsed;
        ScreenActionFeedback.Text = message;
        ScreenActionFeedback.SetResourceReference(C.TextBlock.ForegroundProperty, error ? "Error" : "Muted");
        ScreenActionFeedback.Visibility = message.Length > 0 ? W.Visibility.Visible : W.Visibility.Collapsed;
    }

    private void ScreenApplyError(Exception error)
    {
        if (error is GameViewWindowedModeException)
        {
            ScreenFeedback("");
            SetScreenWindowedWarning(error.Message);
            return;
        }
        ScreenFeedback(error.Message, error: true);
        if (error.GetBaseException() is FixedSlotResolutionException && ScreenLayoutPicker.SelectedItem is GameViewLayout layout)
        {
            fixedSlotOffer = layout.Name;
            UseFixedSlotSizes.Visibility = W.Visibility.Visible;
        }
    }

    private void UseFixedSlotSizes_Click(object sender, W.RoutedEventArgs e)
    {
        if (screensHost is not { } host || ScreenLayoutPicker.SelectedItem is not GameViewLayout selected ||
            !selected.Name.Equals(fixedSlotOffer, StringComparison.OrdinalIgnoreCase)) return;
        ScreenFeedback("");
        try
        {
            var fixedSlots = selected with { SwapOnClick = false, MatchMasterResolution = false, ScaledMaster = null, PreserveCurrentUi = false };
            // Save only after the runtime has accepted both switches together.
            // If the preset changed concurrently, reapply its latest saved settings.
            host.ApplyProfileLayout(profilePath, fixedSlots, layoutWindows, layoutRoster, keepFocus: true);
            try { GameViewLayouts.SaveEdit(profilePath, selected, fixedSlots); }
            catch
            {
                var latest = GameViewLayouts.Load(profilePath).FirstOrDefault(l => l.Name.Equals(selected.Name, StringComparison.OrdinalIgnoreCase));
                if (latest is null) host.EndGameView();
                else host.ApplyProfileLayout(profilePath, latest, layoutWindows, layoutRoster, keepFocus: true);
                throw;
            }
        }
        catch (Exception error) { ScreenApplyError(error); }
        LoadScreenLayouts();
    }

    private void NewScreenLayout_Click(object sender, W.RoutedEventArgs e) => BeginInlineEditor(null);

    private void EditScreenLayout_Click(object sender, W.RoutedEventArgs e)
    {
        if (ScreenLayoutPicker.SelectedItem is not GameViewLayout layout) return;
        BeginInlineEditor(layout);
    }

    private void ApplyScreenLayout_Click(object sender, W.RoutedEventArgs e)
    {
        if (screensHost is not { } host || ScreenLayoutPicker.SelectedItem is not GameViewLayout selected) return;
        ScreenFeedback("");
        try
        {
            var current = GameViewLayouts.Load(profilePath).FirstOrDefault(layout => layout.Name.Equals(selected.Name, StringComparison.OrdinalIgnoreCase));
            if (current is null)
            {
                LoadScreenLayouts();
                ScreenFeedback("That layout is no longer saved.", error: true);
                return;
            }
            ApplyTrayLayout(host, current);
            LoadScreenLayouts();
        }
        catch (Exception error) { ScreenApplyError(error); }
    }

    private void EndScreenLayout_Click(object sender, W.RoutedEventArgs e)
    {
        ScreenFeedback("");
        try { screensHost?.EndGameViewWithUi(); }
        catch (Exception error) { ScreenFeedback(error.Message, error: true); }
    }
}
