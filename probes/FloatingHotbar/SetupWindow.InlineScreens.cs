using W = System.Windows;
using C = System.Windows.Controls;
using System.Windows.Automation;
using DraftScreen = TeamBar.GameViewInlineDraft.Screen;

namespace TeamBar;

public partial class SetupWindow
{
    private sealed record InlineArrangementChoice(GameViewKind Kind, string Label);
    // Browsing and editing use the same local projection. Only an explicit
    // Save commits it, and monitor navigation alone never starts an edit.
    private GameViewInlineDraft? previewDraft;
    private string? previewName;
    private GameViewInlineDraft? ScreenDraft => inlineDraft ?? previewDraft;
    internal Func<GameViewMonitor[]> ScreenMonitors { get; set; } = GameViewMonitor.Connected;
    private GameViewLayout? inlineOriginal;
    private GameViewInlineDraft? inlineDraft;
    private DraftScreen? inlineScreen;
    private int inlineSeat = -1;
    private bool loadingInline;

    private void InitializeInlineEditor()
    {
        ScreenButtonAppearance.Changed += ScreenButtonAppearance_Changed;
        ScreenScaledMaster.CurrentClients = () => GameViewClientResolution.Capture(
            clients.Select(c => c.Client), screensHost?.ActiveGameViewSession);
        ScreenScaledMaster.Changed += ScreenScaledMaster_Changed;
        InlineCapacity.ItemsSource = GameViewCustomDraft.Capacities;
        InlineEdge.ItemsSource = Enum.GetValues<GameViewEdge>();
        ScreenOverview.ScreenSelected += FocusDisplay;
        SavedScreenMap.ScreenSelected += FocusDisplay;
        SavedScreenMap.IsEditing = InlineOfflineMap.IsEditing = true;
        SavedScreenMap.SlotSelected += (device, slot) =>
        {
            if (InlineDisplayedScreen(device) is { } screen) ActivateInlineSlot(screen, slot);
        };
        SavedScreenMap.SlotDropped += PlaceInlineToken;
        InlineOfflineMap.SlotSelected += (_, slot) =>
        {
            if (inlineScreen is { Display: null } screen) ActivateInlineSlot(screen, slot);
        };
        InlineOfflineMap.SlotDropped += (_, slot, token) =>
        {
            if (inlineScreen is { Display: null } screen) PlaceInlineAssignment(screen, slot, token);
        };
    }

    private DraftScreen? InlineDisplayedScreen(string device) => ScreenDraft?.Screens.FirstOrDefault(
        s => StringComparer.OrdinalIgnoreCase.Equals(s.Display?.Device, device));

    internal void ShowScreenLayoutEditor()
    {
        ScreensTab.IsChecked = true;
        SetSettingsTab();
        UpdateLayout();
        if (NewScreenLayout.IsEnabled) BeginInlineEditor(ScreenLayoutPicker.SelectedItem as GameViewLayout);
    }

    private static DraftScreen? StartingScreen(GameViewInlineDraft draft, string? device = null) =>
        draft.Screens.FirstOrDefault(s => device != null && StringComparer.OrdinalIgnoreCase.Equals(device, s.Device))
        ?? draft.Screens.FirstOrDefault(s => s.Count > 0 && s.Display != null)
        ?? draft.Screens.FirstOrDefault(s => s.Display?.Primary == true) ?? draft.Screens.FirstOrDefault();

    private GameViewInlineDraft? EditCurrentPreview()
    {
        if (inlineDraft != null) return inlineDraft;
        if (screensHost == null || previewDraft == null || ScreenLayoutPicker.SelectedItem is not GameViewLayout original) return null;
        StartDraft(previewDraft, original);
        return inlineDraft;
    }

    private void StartDraft(GameViewInlineDraft draft, GameViewLayout? original)
    {
        inlineOriginal = original;
        inlineDraft = draft;
        InlineLayoutName.Text = original?.Name ?? "";
        UpdateSaveLayoutLabel();
        ScreenFeedback("");
        SetInlineMode(true);
        // The draft must remain editable when a character is offline or the
        // roster refresh fails. Keep offline names and retry on the next scan.
        try { RefreshInlineRoster(layoutWindows(), redraw: false); }
        catch (Exception error) { UpdateInlinePalette(); ScreenFeedback(error.Message, error: true); }
    }

    private void BeginInlineEditor(GameViewLayout? selected)
    {
        if (screensHost is null || inlineDraft is not null) return;
        try
        {
            if (selected == null)
            {
                var draft = new GameViewInlineDraft(null, ScreenMonitors());
                inlineScreen = StartingScreen(draft);
                inlineSeat = -1;
                AllScreensView.IsChecked = draft.Screens.Count > 1;
                ScreenButtonAppearance.Load(draft.SwapButtonStyle, "");
                StartDraft(draft, null);
            }
            else if (EditCurrentPreview() == null) return;
            DrawInlineEditor();
            if (selected is null) InlineLayoutName.Focus();
        }
        catch (Exception error)
        {
            if (inlineDraft is not null) EndInlineEditor(selected?.Name);
            ScreenFeedback(error.Message, error: true);
        }
    }

    private void SetInlineMode(bool editing)
    {
        var edit = editing ? W.Visibility.Visible : W.Visibility.Collapsed;
        var browse = editing ? W.Visibility.Collapsed : W.Visibility.Visible;
        InlineNameRow.Visibility = InlineTools.Visibility = edit;
        ScreenPresetActions.Visibility = NewScreenLayout.Visibility = browse;
        ScreenUiButton.Visibility = browse;
        if (!editing) return;
        ScreenUiAssignments.Visibility = W.Visibility.Collapsed;
        SetScreenWindowedWarning("");
        EmptyScreenLayouts.Visibility = W.Visibility.Collapsed;
        SavedScreenLayoutsPanel.Visibility = W.Visibility.Visible;
        ScreenSwitches.IsEnabled = true;
    }

    private void EndInlineEditor(string? preferred)
    {
        inlineDraft = null;
        inlineScreen = null;
        inlineOriginal = null;
        inlineSeat = -1;
        ScreenPaletteExpander.IsExpanded = false;
        ResetInlinePalette();
        SetInlineMode(false);
        LoadScreenLayouts(preferred);
    }

    private void CancelInline_Click(object sender, W.RoutedEventArgs e)
    {
        ScreenFeedback("");
        EndInlineEditor(inlineOriginal?.Name);
        (SavedScreenLayoutsPanel.IsVisible ? EditScreenLayout : NewScreenLayout).Focus();
    }

    private void InlineName_Changed(object sender, C.TextChangedEventArgs e)
        => UpdateSaveLayoutLabel();

    private void UpdateSaveLayoutLabel()
    {
        if (inlineDraft is null) return;
        bool copy = inlineOriginal is not null && !StringComparer.OrdinalIgnoreCase.Equals(inlineOriginal.Name, InlineLayoutName.Text.Trim());
        bool active = inlineOriginal is not null && screensHost?.IsActiveGameView(profilePath, inlineOriginal.Name) == true;
        SaveInlineLayout.Content = copy ? "Save copy" : "Save layout";
        SaveInlineLayout.Visibility = active && !copy ? W.Visibility.Collapsed : W.Visibility.Visible;
        SaveAndApplyLayout.Content = copy ? "Save copy and apply" : "Save and apply";
    }

    private void SaveInline_Click(object sender, W.RoutedEventArgs e)
    {
        if (inlineDraft is null || screensHost is not { } host) return;
        try
        {
            var name = InlineLayoutName.Text.Trim();
            if (name.Length == 0) { InlineLayoutName.Focus(); throw new InvalidOperationException("Enter a layout name."); }
            inlineDraft.SwapButtonText = ScreenButtonAppearance.ButtonText;
            var layout = GameViewLayouts.SaveEdit(profilePath, inlineOriginal, inlineDraft.Build(name));
            bool apply = sender == SaveAndApplyLayout;
            try
            {
                if (inlineOriginal is { } original && StringComparer.OrdinalIgnoreCase.Equals(original.Name, layout.Name) &&
                    host.IsActiveGameView(profilePath, layout.Name))
                    ApplySavedScreenChange(host, original, layout);
                else if (apply) ApplyTrayLayout(host, layout);
            }
            finally
            {
                EndInlineEditor(layout.Name);
                EditScreenLayout.Focus();
            }
            ScreenFeedback(apply ? $"Saved and applied {layout.Name}." : $"Saved {layout.Name}.");
        }
        catch (Exception error) { ScreenFeedback(error.Message, error: true); }
    }

    private void RefreshInlineDisplays()
    {
        if (inlineDraft is null) return;
        inlineDraft.RefreshDisplays(ScreenMonitors());
        if (inlineScreen is null || !inlineDraft.Screens.Contains(inlineScreen))
        {
            inlineScreen = inlineDraft.Screens.FirstOrDefault();
            inlineSeat = -1;
        }
        DrawInlineEditor();
    }

    private void DrawInlineEditor()
    {
        if (ScreenDraft is not { } draft) return;
        loadingInline = loadingScreenOptions = true;
        try
        {
            ScreenSwappingSwitch.IsEnabled = draft.TotalSlots > 1 || draft.SwapOnClick;
            ScreenSwappingSwitch.IsChecked = draft.SwapOnClick;
            ScreenAddSwapButton.IsEnabled = draft.TotalSlots > 1 || draft.AddSwapButton;
            ScreenAddSwapButton.IsChecked = draft.AddSwapButton;
            ScreenButtonAppearance.Visibility = draft.AddSwapButton ? W.Visibility.Visible : W.Visibility.Collapsed;
            ScreenScaledMaster.Load(draft.PreserveCurrentUi, draft.MatchMasterResolution, draft.ScaledMaster, draft.UiLayouts, draft.MaintainAspectRatio);
            ScreenMasterResolutionClickNotice.Tag = draft.Screens.Any(s => s.Plan.Custom?.HasOverlap == true) ? "Overlap" : null;
            ScreenHideTitleBarsSwitch.IsChecked = draft.HideTitleBars;
            ScreenSwappingSwitch.ToolTip = draft.TotalSlots > 1 ? "Swap to the starred slot." : "Configure two slots to enable swapping.";
            ScreenOverlapTaskbarSwitch.IsChecked = !draft.AvoidTaskbar;
            ScreenAlwaysOnTopSwitch.IsChecked = draft.AlwaysOnTop;
            ScreenBlockAltEnterSwitch.IsChecked = draft.BlockAltEnter;
            InlineScreenPicker.ItemsSource = draft.Screens.ToArray();
            InlineScreenPicker.SelectedItem = inlineScreen;
            InlineCapacity.IsEnabled = inlineScreen is not null;
            var screen = inlineScreen;
            bool custom = screen?.Kind == GameViewKind.Custom;
            InlineCapacity.SelectedItem = custom ? GameViewCustomDraft.Option : screen?.Count;
            InlineArrangementOptions.Visibility = custom || screen is not { Count: > 1 } ? W.Visibility.Collapsed : W.Visibility.Visible;
            InlineCustomOptions.Visibility = custom ? W.Visibility.Visible : W.Visibility.Collapsed;
            InlineCustomCount.Text = screen?.Count == 1 ? "1 window" : $"{screen?.Count} windows";
            var kinds = screen is null || custom ? [] : Enum.GetValues<GameViewKind>().Where(kind => kind != GameViewKind.Custom &&
                GameViewGeometry.SupportsCount(kind, screen.Count) &&
                (screen.Count != 1 || kind == GameViewKind.EqualSplit || kind == screen.Kind))
                .OrderBy(k => k == GameViewKind.EqualSplit ? 0 : 1)
                .Select(kind => new InlineArrangementChoice(kind, GameViewGeometry.Label(kind, screen.Count))).ToArray();
            InlineArrangement.ItemsSource = kinds;
            InlineArrangement.SelectedValue = custom ? null : screen?.Kind;
            InlineArrangement.IsEnabled = kinds.Length > 1;
            InlineEdge.SelectedItem = screen?.Edge;
            InlineEdgeOptions.Visibility = screen is { Count: > 0, Kind: GameViewKind.MainStrip } ? W.Visibility.Visible : W.Visibility.Collapsed;
            var offline = screen is { Display: null };
            var unused = draft.Screens.Where(s => s is { Display: not null, Count: 0 }).ToArray();
            InlineReplacement.ItemsSource = unused;
            InlineReplacement.SelectedIndex = 0;
            InlineOfflineRow.Visibility = offline && unused.Length > 0 ? W.Visibility.Visible : W.Visibility.Collapsed;
            var sources = CurrentPreviewClients(draft);
            DrawScreenPreview(draft, sources);
            UpdateInlinePalette();
            UpdateSlotEditor();
        }
        finally { loadingInline = loadingScreenOptions = false; }
    }

    private void InlineScreen_Changed(object sender, C.SelectionChangedEventArgs e)
    {
        if (!loadingInline && InlineScreenPicker.SelectedItem is DraftScreen screen) SelectInlineScreen(screen);
    }

    private void SelectInlineScreen(DraftScreen screen)
    {
        if (inlineScreen == screen && AllScreensView.IsChecked != true && inlineSeat == -1) return;
        AllScreensView.IsChecked = false;
        inlineScreen = screen;
        inlineSeat = -1;
        DrawInlineEditor();
    }

    private void InlineGeometry_Changed(object sender, C.SelectionChangedEventArgs e)
    {
        if (loadingInline || inlineScreen is not { } screen || EditCurrentPreview() is not { } draft) return;
        if (InlineCapacity.SelectedItem is GameViewCustomDraft.Option)
        {
            InlineCapacity.IsDropDownOpen = false;
            Dispatcher.InvokeAsync(() =>
            {
                if (IsVisible && inlineScreen == screen && InlineCapacity.SelectedItem is GameViewCustomDraft.Option)
                    OpenInlineDesigner();
            });
            return;
        }
        if (InlineCapacity.SelectedItem is not int count) return;
        var kind = screen.Kind != GameViewKind.Custom && InlineArrangement.SelectedValue is GameViewKind selected
            ? selected : GameViewKind.EqualSplit;
        var edge = InlineEdge.SelectedItem is GameViewEdge side ? side : screen.Edge;
        draft.Configure(screen, count, kind, edge);
        if (inlineSeat >= count) inlineSeat = -1;
        DrawInlineEditor();
    }

    private void InlineEditCustom_Click(object sender, W.RoutedEventArgs e) => OpenInlineDesigner();

    private void OpenInlineDesigner()
    {
        if (inlineScreen is not { } screen || EditCurrentPreview() is not { } draft) return;
        try
        {
            var area = draft.AvoidTaskbar ? screen.Display?.WorkArea : screen.Display?.Bounds;
            var design = new GameViewCustomDraft(screen.Plan, area, screen.Characters, screen.Windows, inlineSeat);
            var others = draft.Screens.Where(s => s != screen);
            var dialog = new GameViewCustomWindow(this, design, screen.Label, draft.HideTitleBars, draft.AlwaysOnTop, draft.SwapOnClick,
                inlineNames, clients.Select(c => c.Client),
                inlineWindows.Select(GameViewWindow.From).Select(w => (w, InlineWindowLabel(w), InlineWindowCharacter(w))),
                others.SelectMany(s => s.Characters), others.SelectMany(s => s.Windows), draft.ScaledMaster,
                draft.PreserveCurrentUi && draft.MaintainAspectRatio ? CurrentPreviewClients(draft) : null);
            if (dialog.ShowDialog() != true || draft != inlineDraft || screen != inlineScreen) return;
            draft.ConfigureCustom(screen, design.GeometryToSave, design.Characters, design.Windows, design.OriginalSeats);
            inlineSeat = design.Selected;
            SelectInlineToken(null);
            ScreenFeedback("");
        }
        catch (Exception error) { ScreenFeedback(error.Message, error: true); }
        finally { DrawInlineEditor(); }
    }

    private void MoveInlineScreen_Click(object sender, W.RoutedEventArgs e)
    {
        if (inlineScreen is not { Display: null } screen || InlineReplacement.SelectedItem is not DraftScreen replacement ||
            EditCurrentPreview() is not { } draft) return;
        draft.MoveScreen(screen, replacement);
        DrawInlineEditor();
    }

    private void ActivateInlineSlot(DraftScreen screen, int slot)
    {
        if (EditCurrentPreview() == null) return;
        if (inlineToken is { } token) { PlaceInlineAssignment(screen, slot, token); return; }
        inlineScreen = screen;
        inlineSeat = slot;
        if (!inlineChips.Any(c => c.Token != GameViewMapToken.Star)) ScreenPaletteExpander.IsExpanded = true;
        DrawInlineEditor();
    }

    internal void PlaceInlineToken(string device, int slot, GameViewMapToken token)
    {
        if (InlineDisplayedScreen(device) is { } screen) PlaceInlineAssignment(screen, slot, token);
    }

    private void PlaceInlineAssignment(DraftScreen screen, int slot, GameViewMapToken token)
    {
        if (EditCurrentPreview() is not { } draft) return;
        try
        {
            if (token == GameViewMapToken.Star) draft.SetMaster(screen, slot);
            else AssignInlineCharacter(screen, slot, token);
            ScreenFeedback("");
            SelectInlineToken(null);
            inlineScreen = screen;
            inlineSeat = slot;
            DrawInlineEditor();
        }
        catch (Exception error) { ScreenFeedback(error.Message, error: true); }
    }

    private void InlineClear_Click(object sender, W.RoutedEventArgs e)
    {
        if (inlineDraft is null || inlineScreen is null || inlineSeat < 0 || inlineSeat >= inlineScreen.Count) return;
        inlineDraft.Clear(inlineScreen, inlineSeat);
        SelectInlineToken(null);
        DrawInlineEditor();
    }
}
