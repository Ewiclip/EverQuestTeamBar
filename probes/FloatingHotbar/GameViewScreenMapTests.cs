using System.Windows.Automation;
using C = System.Windows.Controls;
using W = System.Windows;

namespace TeamBar;

internal static class GameViewScreenMapTests
{
    internal static void Run(SetupWindow setup, Action<bool, string> check)
    {
        // Use a synthetic desktop, including negative coordinates, and the real tile template.
        static GameViewMonitor Display(int number, int x, int y)
        {
            var bounds = new Rectangle(x, y, 3440, 1440);
            return new($"DISPLAY{number}", bounds, bounds);
        }
        GameViewMonitor[] monitors = [Display(1, -3440, -1440), Display(2, 0, 0),
            Display(3, 0, -1440), Display(4, -3440, 0)];
        var selected = monitors[1];
        GameViewMapSlot[] fitted = [new(new(514, 0, 2412, 960), "Fern", true),
            new(new(514, 960, 1206, 480), "Maple", false), new(new(1720, 960, 1206, 480), "Ivy", false)];
        GameViewMapSlot[] Slots(string device) => device == selected.Device ? fitted : [];

        GameViewScreenMap Create(bool overview)
        {
            var map = new GameViewScreenMap { IsOverview = overview, IsDetail = !overview, IsEditing = !overview };
            map.Resources["ScreenMapTile"] = setup.FindResource("ScreenMapTile");
            ThemePalette.Apply(map.Resources, AppearanceTheme.Dark);
            var size = overview ? new W.Size(450, 120) : new W.Size(688, 288);
            map.Measure(size);
            map.Arrange(new W.Rect(size));
            return map;
        }
        var strip = Create(true);
        string? chosen = null;
        strip.ScreenSelected += device => chosen = device;
        strip.Update(monitors, selected.Device, Slots);
        strip.UpdateLayout();
        var tiles = strip.Children.OfType<C.Button>().ToDictionary(b => ((GameViewMonitor)b.Tag).Device);
        var tile = tiles[selected.Device];
        check(tiles.Count == 4 && C.Canvas.GetLeft(tiles["DISPLAY1"]) < C.Canvas.GetLeft(tile) &&
            C.Canvas.GetTop(tiles["DISPLAY3"]) < C.Canvas.GetTop(tile) && tile.ActualWidth > 0 &&
            AutomationProperties.GetName(tile).Contains("3 slots") && AutomationProperties.GetName(tile).Contains("master") &&
            AutomationProperties.GetItemStatus(tile) == "Selected",
            "The overview shows all four monitors in their physical arrangement and identifies the master and slot count.");
        tiles["DISPLAY4"].RaiseEvent(new W.RoutedEventArgs(C.Button.ClickEvent));
        check(chosen == "DISPLAY4" && AutomationProperties.GetName(tiles["DISPLAY4"]).Contains("Unused"),
            "A connected, unused monitor remains selectable from the overview.");

        var preview = Create(false);
        preview.Update(monitors, null, Slots);
        preview.UpdateLayout();
        check(preview.Children.OfType<C.Button>().Count() == 4 &&
            preview.SlotAnchor(selected.Device, 2) is C.Button { AllowDrop: true } small &&
            AutomationProperties.GetName(small).Contains("Ivy") && AutomationProperties.GetName(small).Contains("1206 × 480"),
            "All screens exposes every monitor plus the full name and size of a small fitted slot.");
        preview.Update([selected], selected.Device, Slots);
        preview.UpdateLayout();
        C.Button Seat(int index) => (C.Button)preview.SlotAnchor(selected.Device, index)!;
        var master = Seat(0);
        var left = Seat(1);
        var right = Seat(2);
        check(preview.Children.OfType<C.Button>().Count() == 1 && master.ActualHeight > 0 &&
            Math.Abs(C.Canvas.GetLeft(master) - 102.8) < 1.1 &&
            Math.Abs(C.Canvas.GetTop(left) - master.Height) < .001 &&
            Math.Abs(C.Canvas.GetLeft(left) + left.Width - C.Canvas.GetLeft(right)) < .001 &&
            Math.Abs(C.Canvas.GetLeft(right) + right.Width - C.Canvas.GetLeft(master) - master.Width) < .001,
            "Single-screen hit targets follow the fitted picture, keeping the unused sides and shared seams exact.");
        int clicks = 0;
        preview.SlotSelected += (device, index) => { if (device == selected.Device && index == 2) clicks++; };
        right.RaiseEvent(new W.RoutedEventArgs(C.Button.ClickEvent));
        preview.Update([monitors[0]], monitors[0].Device, Slots);
        right.RaiseEvent(new W.RoutedEventArgs(C.Button.ClickEvent));
        check(clicks == 1 && preview.SlotAnchor(selected.Device, 2) == null,
            "Selecting another monitor retires old slot buttons and their popup anchors.");
    }
}
