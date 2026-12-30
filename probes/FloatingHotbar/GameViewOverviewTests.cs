using W = System.Windows;
using C = System.Windows.Controls;
using M = System.Windows.Media;

namespace TeamBar;

internal static class GameViewOverviewTests
{
    internal static void Run(SetupWindow setup, Action<bool, string> check, string profile)
    {
        static GameViewMonitor Monitor(int n, int x, int y)
        {
            var area = new Rectangle(x, y, 3440, 1440);
            return new($"DISPLAY{n}", area, area, n == 2);
        }
        static IEnumerable<W.DependencyObject> Elements(W.DependencyObject parent)
        {
            for (int i = 0; i < M.VisualTreeHelper.GetChildrenCount(parent); ++i)
            {
                var child = M.VisualTreeHelper.GetChild(parent, i);
                yield return child;
                foreach (var element in Elements(child)) yield return element;
            }
        }
        void Click(W.FrameworkElement control)
        {
            control.RaiseEvent(new W.RoutedEventArgs(C.Primitives.ButtonBase.ClickEvent));
            setup.UpdateLayout();
        }
        var overview = setup.ScreenOverview;
        var map = setup.SavedScreenMap;
        C.Button Display(int n) => overview.Children.OfType<C.Button>().Single(b => ((GameViewMonitor)b.Tag).Device == $"DISPLAY{n}");
        W.FrameworkElement Slot(int i) => map.SlotAnchor("DISPLAY2", i) ?? throw new InvalidOperationException("Missing screen 2 slot.");
        var scaling = setup.ScreenScaledMaster;
        var previousDisplays = setup.ScreenMonitors;
        var previousClients = scaling.CurrentClients;
        setup.ScreenMonitors = () => [Monitor(1, -3440, -1440), Monitor(2, -3440, 0), Monitor(3, 0, 0), Monitor(4, 0, -1440)];
        scaling.CurrentClients = () => [new("Paladin", new(-3440, 0, 3440, 1440), new(3440, 1440))];
        try
        {
            Click(setup.NewScreenLayout);
            setup.InlineLayoutName.Text = "Four displays";
            check(overview.Children.OfType<C.Button>().Count() == 4 && map.Children.OfType<C.Button>().Count() == 4 &&
                setup.AllScreensView.IsChecked == true && setup.InlineScreenPicker.Items.Count == 4,
                "A new layout shows all connected displays, including all unused monitors.");
            Click(Display(2));
            setup.InlineCapacity.SelectedItem = 3;
            setup.ScreenHideTitleBarsSwitch.IsChecked = true;
            setup.ScreenAddSwapButton.IsChecked = true;
            setup.PlaceInlineToken("DISPLAY2", 2, new("Paladin"));
            setup.UpdateLayout();
            Click(Slot(0));
            setup.SlotOccupant.SelectedValue = "Paladin";
            setup.UpdateLayout();
            check(setup.SlotEditor.IsVisible && setup.AllScreensView.IsChecked == false &&
                map.Children.OfType<C.Button>().Count() == 1 && overview.Children.OfType<C.Button>().Count() == 4 &&
                Slot(0).Tag is GameViewMapSlot { Label: "Paladin" } && setup.ScreenButtonAppearance.NameSample.Text == "Paladin",
                "A focused screen retains the complete overview and picks up the assigned character in the swap samples.");
            var aspect = Elements(scaling).OfType<C.CheckBox>().Single(c => c.IsVisible && Equals(c.Content, "Maintain aspect ratio"));
            check(aspect.IsChecked == true && Elements(scaling).OfType<C.Expander>().Any(c =>
                c.IsVisible && Equals(c.Header, "Advanced scaling") && !c.IsExpanded),
                "Preserve current UI locks the aspect ratio by default and keeps advanced options collapsed.");
            var fitted = ((GameViewMapSlot)Slot(0).Tag).Bounds;
            aspect.SetCurrentValue(C.Primitives.ToggleButton.IsCheckedProperty, false);
            Click(aspect);
            var stretched = ((GameViewMapSlot)Slot(0).Tag).Bounds;
            check(fitted != stretched && !scaling.MaintainAspectRatio && setup.ScreenFitStatus.Text.Contains("stretch"),
                "Clearing Maintain aspect ratio fills the slot and explains the change in shape.");
            aspect.SetCurrentValue(C.Primitives.ToggleButton.IsCheckedProperty, true);
            Click(aspect);
            Click(Slot(1));
            Click(setup.SetSlotMaster);
            check(Slot(1).Tag is GameViewMapSlot { SwapTarget: true } && ((GameViewMapSlot)Slot(0).Tag).Bounds == fitted,
                "The master can move independently of the fitted character assignment.");
            Click(setup.CloseSlot);
            void Capture(string file) => GroupEditorTests.Screenshot((W.FrameworkElement)setup.ScreensView.Content,
                Path.Combine(Path.GetDirectoryName(profile)!, file));
            Capture("focused-screen.png");
            Click(Display(4));
            setup.InlineCapacity.SelectedItem = 2;
            setup.AllScreensView.IsChecked = true;
            Click(setup.AllScreensView);
            check(map.Children.OfType<C.Button>().Count() == 4 && Slot(0).Tag is GameViewMapSlot { Label: "Paladin" } &&
                map.SlotAnchor("DISPLAY4", 1) is C.Button && setup.ScreenLayoutDescription.Text.Contains("5 slots"),
                "All screens preserves the first screen's slots while configuring an unused monitor.");
            Capture("all-screens.png");
            Click(Display(2));
            setup.InlineCapacity.SelectedItem = 4;
            setup.InlineArrangement.SelectedValue = GameViewKind.MainStrip;
            Click(Slot(0));
            var home = ((GameViewMapSlot)Slot(0).Tag).Bounds;
            setup.FitX.Value = -100;
            setup.UpdateLayout();
            check(setup.FitHorizontal.IsVisible && ((GameViewMapSlot)Slot(0).Tag).Bounds.Left == -3440 &&
                setup.ResetFitPosition.IsEnabled, "Selecting a fitted window exposes its space and moves it to the left edge.");
            Capture("fit-position.png");
            Click(setup.ResetFitPosition);
            check(((GameViewMapSlot)Slot(0).Tag).Bounds == home, "Reset returns the master to the default position.");
            setup.InlineArrangement.SelectedValue = GameViewKind.Stacked;
            setup.UpdateLayout();
            check(setup.StackLayers.IsVisible && setup.StackLayers.Children.Count == 4, "Stacked exposes all covered slots.");
            Click((W.FrameworkElement)setup.StackLayers.Children[2]);
            check(Slot(2).Tag is GameViewMapSlot { Front: true } && setup.SelectedSlotLabel.Text == "Slot 3" &&
                C.Panel.GetZIndex(Slot(2)) > C.Panel.GetZIndex(Slot(3)), "The chosen stack layer is editable above its peers.");
            Capture("stacked.png");
        }
        finally
        {
            setup.ScreenMonitors = previousDisplays;
            scaling.CurrentClients = previousClients;
            if (setup.CancelInlineLayout.IsVisible) Click(setup.CancelInlineLayout);
        }
        check(!GameViewLayouts.Load(profile).Any(l => l.Name == "Four displays"),
            "Cancel leaves the saved layouts unchanged.");
    }
}
