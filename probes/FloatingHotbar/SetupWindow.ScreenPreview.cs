using C = System.Windows.Controls;
using W = System.Windows;

namespace TeamBar;

public partial class SetupWindow
{
    private GameViewClientResolution[] previewClients = [];
    private bool loadingSlot;

    private void FocusDisplay(string device)
    {
        if (InlineDisplayedScreen(device) is { } screen) SelectInlineScreen(screen);
    }

    private void AllScreensView_Click(object sender, W.RoutedEventArgs e)
    {
        inlineSeat = -1;
        DrawInlineEditor();
    }

    private GameViewClientResolution[] CurrentPreviewClients(GameViewInlineDraft draft) =>
        draft.PreserveCurrentUi && draft.MaintainAspectRatio ? ScreenScaledMaster.CurrentClients?.Invoke() ?? [] : [];

    private void RefreshScreenPreview(GameSession[] windows)
    {
        if (ScreenDraft is not { } draft || !SavedScreenLayoutsPanel.IsVisible ||
            System.Windows.Input.Mouse.LeftButton == System.Windows.Input.MouseButtonState.Pressed ||
            SlotOccupant.IsDropDownOpen) return;
        if (inlineDraft != null) RefreshInlineRoster(windows);
        var clients = CurrentPreviewClients(draft);
        if (!clients.SequenceEqual(previewClients)) DrawScreenPreview(draft, clients);
    }

    private void DrawScreenPreview(GameViewInlineDraft draft, GameViewClientResolution[] clients)
    {
        previewClients = clients;
        var screen = inlineScreen;
        var displays = draft.Screens.Select(s => s.Display).OfType<GameViewMonitor>().ToArray();
        var all = AllScreensView.IsChecked == true;
        var offline = !all && screen is { Display: null, Count: > 0 };
        GameViewMapSlot[] Slots(GameViewInlineDraft.Screen s)
        {
            var views = draft.PreviewSlots(s, inlineDraft == null ? null : InlineWindowLabel, clients);
            if (s.Kind == GameViewKind.Stacked && views.Length > 0)
            {
                int front = s == screen && inlineSeat >= 0 && inlineSeat < views.Length
                    ? inlineSeat : Math.Max(0, Array.FindIndex(views, v => v.SwapTarget));
                views[front] = views[front] with { Front = true };
            }
            return views;
        }
        var slots = draft.Screens.Where(s => s.Display != null).ToDictionary(s => s.Device, Slots, StringComparer.OrdinalIgnoreCase);
        var selectedViews = screen == null ? [] : offline ? Slots(screen) : slots.GetValueOrDefault(screen.Device) ?? [];
        ScreenOverview.Update(displays, screen?.Display?.Device, device => slots[device]);
        SavedScreenMap.Update(all ? displays : screen?.Display is { } display ? [display] : [],
            all ? null : screen?.Device, device => slots[device]);
        SavedScreenMap.SelectSlot(screen?.Display?.Device, inlineSeat);
        SavedScreenMap.Visibility = offline ? W.Visibility.Collapsed : W.Visibility.Visible;
        InlineOfflineMap.Visibility = offline ? W.Visibility.Visible : W.Visibility.Collapsed;
        if (offline)
        {
            var bounds = new Rectangle(0, 0, screen!.Plan.Custom?.Width ?? 1920, screen.Plan.Custom?.Height ?? 1080);
            InlineOfflineMap.Update([new GameViewMonitor(screen.Device, bounds, bounds)], screen.Device,
                _ => selectedViews);
            InlineOfflineMap.SelectSlot(screen.Device, inlineSeat);
        }

        static string Count(int n, string unit) => n + " " + unit + (n == 1 ? "" : "s");
        var active = draft.Screens.Where(s => s.Count > 0).ToArray();
        var disconnected = active.Where(s => s.Display == null).Select(s => MonitorIdentification.Label(s.Device)).ToArray();
        ScreenOfflineNotice.Visibility = disconnected.Length > 0 ? W.Visibility.Visible : W.Visibility.Collapsed;
        ScreenOfflineNotice.Text = $"Disconnected: {string.Join(", ", disconnected)}. Select a saved screen under Arrangement to edit or move its slots.";
        var resolution = screen?.Display is { } monitor ? $"  ·  {monitor.Bounds.Width} × {monitor.Bounds.Height}" : "";
        ScreenLayoutDescription.Text = all
            ? $"All screens  ·  {Count(displays.Length, "display")} connected  ·  {Count(draft.TotalSlots, "slot")}"
            : $"{screen?.Label}{resolution}  ·  {Count(screen?.Count ?? 0, "slot")}";
        ScreenMapHint.Text = draft.TotalSlots == 0 || (!all && screen?.Count == 0)
            ? "Choose a slot count under Arrangement to start."
            : "Select a slot to assign a character or choose the master.";
        StackLayers.Children.Clear();
        StackLayers.Visibility = W.Visibility.Collapsed;
        if (screen is { Kind: GameViewKind.Stacked } && selectedViews.Length > 0)
        {
            StackLayers.Visibility = W.Visibility.Visible;
            ScreenMapHint.Text = "Select a layer to edit it. The focused game comes to the front.";
            for (int i = 0; i < selectedViews.Length; i++)
            {
                int index = i;
                var slot = selectedViews[i];
                var layer = new C.Primitives.ToggleButton
                {
                    Content = $"{(slot.SwapTarget ? "★ " : "")}{i + 1} · {(slot.Label.Length == 0 ? "Unassigned" : slot.Label)}",
                    Style = (W.Style)FindResource("LayoutAssignmentChip"), IsChecked = slot.Front,
                    Margin = new W.Thickness(0, 0, 6, 4), Padding = new W.Thickness(10, 5, 10, 5)
                };
                layer.Click += (_, _) => ActivateInlineSlot(screen, index);
                StackLayers.Children.Add(layer);
            }
        }
        ShowFitPosition(selectedViews.ElementAtOrDefault(inlineSeat)?.Travel ?? default);
        ScreenFitStatus.Text = "";
        if (draft.PreserveCurrentUi && screen is { Count: > 0 })
        {
            int known = Enumerable.Range(0, screen.Count).Count(i =>
                GameViewClientResolution.ForSlot(clients, screen.Characters[i], screen.Windows[i]) != null);
            ScreenFitStatus.Text = !draft.MaintainAspectRatio ? "Views stretch to fill each slot. The UI may distort."
                : known == screen.Count ? "Each view fits its slot without stretching."
                : "Slots fit automatically as each character’s UI size becomes available.";
        }
        ScreenFitStatus.Visibility = ScreenFitStatus.Text.Length > 0 ? W.Visibility.Visible : W.Visibility.Collapsed;
        ScreenButtonAppearance.SampleCharacter =
            new[] { screen?.Characters.ElementAtOrDefault(inlineSeat), draft.MasterScreen?.Characters.ElementAtOrDefault(draft.MasterSeat) }
                .Concat(active.SelectMany(s => s.Characters)).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? "";
    }

    private bool updatingFit;

    private void ShowFitPosition(Rectangle travel)
    {
        FitPosition.Visibility = W.Visibility.Collapsed;
        if (inlineDraft is not { PreserveCurrentUi: true, MaintainAspectRatio: true } ||
            inlineScreen is not { } screen || inlineSeat < 0 || inlineSeat >= screen.Count) return;
        var position = screen.Plan.Offsets?[inlineSeat] ?? default;
        if (travel.Width <= 1 && travel.Height <= 1 && position == default) return;
        static void Axis(C.DockPanel row, C.Slider slider, int min, int max, int value)
        {
            row.Visibility = max - min > 1 ? W.Visibility.Visible : W.Visibility.Collapsed;
            slider.Minimum = min < 0 ? -100 : 0;
            slider.Maximum = max > 0 ? 100 : 0;
            slider.Value = value;
        }
        updatingFit = true;
        try
        {
            Axis(FitHorizontal, FitX, travel.Left, travel.Right, position.X);
            Axis(FitVertical, FitY, travel.Top, travel.Bottom, position.Y);
            ResetFitPosition.IsEnabled = position != default;
            FitPosition.Visibility = W.Visibility.Visible;
        }
        finally { updatingFit = false; }
    }

    private void FitPosition_Changed(object sender, W.RoutedPropertyChangedEventArgs<double> e)
    {
        if (updatingFit || loadingInline || inlineScreen == null || inlineSeat < 0) return;
        var position = inlineScreen.Plan.Offsets?[inlineSeat] ?? default;
        int value = (int)Math.Round(e.NewValue);
        MoveFittedSlot(sender == FitX ? position with { X = value } : position with { Y = value });
    }

    private void ResetFitPosition_Click(object sender, W.RoutedEventArgs e) => MoveFittedSlot(default);

    private void MoveFittedSlot(GameViewOffset position)
    {
        if (inlineDraft is not { } draft || inlineScreen is not { } screen ||
            inlineSeat < 0 || inlineSeat >= screen.Count) return;
        screen.SetOffset(inlineSeat, position);
        DrawScreenPreview(draft, previewClients);
    }

    private void UpdateSlotEditor()
    {
        if (inlineDraft is not { } draft || inlineScreen is not { } screen || inlineSeat < 0 || inlineSeat >= screen.Count)
        {
            SlotEditor.Visibility = W.Visibility.Collapsed;
            return;
        }
        loadingSlot = true;
        try
        {
            SlotEditor.Visibility = W.Visibility.Visible;
            SelectedSlotLabel.Text = $"Slot {inlineSeat + 1}";
            var master = draft.ShowMaster && draft.MasterScreen == screen && draft.MasterSeat == inlineSeat;
            SetSlotMaster.Content = master ? "★  Master" : "★  Make master";
            SetSlotMaster.ToolTip = draft.ShowMaster ? "Use this slot as the master." : "Enable Quick Swap with this slot as the master.";
            SetSlotMaster.IsEnabled = !master && draft.TotalSlots > 1;
            var character = screen.Characters[inlineSeat];
            var window = screen.Windows[inlineSeat];
            InlineClearSlot.IsEnabled = character.Length > 0 || window != null;
            var choices = inlineChips.Where(c => c.Token != GameViewMapToken.Star).ToList();
            var selected = choices.FirstOrDefault(c => window != null && c.Token.Window == window &&
                    (character.Length == 0 || string.Equals(c.Token.Character, character, StringComparison.OrdinalIgnoreCase)))
                ?? choices.FirstOrDefault(c => c.Token.Window == null &&
                    string.Equals(c.Token.Character, character, StringComparison.OrdinalIgnoreCase));
            if (selected == null && window != null)
                choices.Add(selected = new(new(null, window), InlineWindowLabel(window), ""));
            var empty = new InlineChip(new(""), "Unassigned", "");
            choices.Insert(0, empty);
            SlotOccupant.ItemsSource = choices;
            SlotOccupant.SelectedItem = selected ?? empty;
        }
        finally { loadingSlot = false; }
    }

    private void SlotOccupant_Changed(object sender, C.SelectionChangedEventArgs e)
    {
        if (loadingSlot || loadingInline || inlineDraft == null || inlineScreen == null || inlineSeat < 0 ||
            SlotOccupant.SelectedItem is not InlineChip choice) return;
        if (choice.Token.Character == "") InlineClear_Click(sender, e);
        else PlaceInlineAssignment(inlineScreen, inlineSeat, choice.Token);
    }

    private void SetSlotMaster_Click(object sender, W.RoutedEventArgs e)
    {
        if (inlineScreen != null && inlineSeat >= 0) PlaceInlineAssignment(inlineScreen, inlineSeat, GameViewMapToken.Star);
    }

    private void CloseSlot_Click(object sender, W.RoutedEventArgs e)
    {
        inlineSeat = -1;
        DrawInlineEditor();
    }
}
