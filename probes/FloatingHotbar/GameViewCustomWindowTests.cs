using C = System.Windows.Controls;
using W = System.Windows;
using System.Windows.Threading;

namespace TeamBar;

public partial class GameViewCustomWindow
{
    private static void ClickControl(C.Button button) => button.RaiseEvent(new W.RoutedEventArgs(C.Primitives.ButtonBase.ClickEvent));

    // Drive the same modal and the same pointer transform used by the desktop.
    private static void Exercise(W.Window owner, Action open, Action<GameViewCustomWindow> inspect)
    {
        Exception? error = null;
        bool found = false;
        owner.Dispatcher.BeginInvoke(() =>
        {
            var dialog = owner.OwnedWindows.OfType<GameViewCustomWindow>().SingleOrDefault();
            if (dialog is null) return;
            found = true;
            try { dialog.UpdateLayout(); inspect(dialog); }
            catch (Exception ex) { error = ex; }
            finally { if (dialog.IsVisible) dialog.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        open();
        owner.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        if (error is not null) throw new InvalidOperationException("Custom layout dialog check failed.", error);
        if (!found) throw new InvalidOperationException("The custom layout dialog did not open.");
    }

    internal static void TestWizard(GameViewLayoutWindow owner, Action<bool, string> check)
    {
        owner.Capacity.SelectedItem = 2;
        var name = owner.SlotRows[0].Character;
        name.Text = "Oak";
        Exercise(owner, () => owner.Capacity.SelectedItem = GameViewCustomDraft.Option, dialog =>
        {
            check(dialog.draft.Seats.Length == 2 && dialog.draft.Seats[0].Character == "Oak" &&
                !dialog.draft.Seats[0].Bounds.IntersectsWith(dialog.draft.Seats[1].Bounds),
                "The wizard imports existing positions and characters into Custom.");
            ClickControl(dialog.AddWindow);
            ClickControl(dialog.Done);
        });
        check(owner.EditCustom.IsVisible && owner.Diagram.Children.Count == 3 && name.Text == "Oak",
            "The wizard shows the new slots after closing the designer.");
        Exercise(owner, () => ClickControl(owner.EditCustom), dialog => ClickControl(dialog.RemoveWindow));
        check(owner.Diagram.Children.Count == 3, "Closing the custom wizard without Done preserves its draft.");
        owner.Capacity.SelectedItem = 1;
        name.Text = "";
        check(!owner.EditCustom.IsVisible && owner.Diagram.Children.Count == 1, "A numeric preset clears the wizard's custom geometry.");
    }

    internal static void TestInline(SetupWindow owner, string profile, Action<bool, string> check)
    {
        var source = new GameViewScreen("Desk", GameViewKind.Custom, 1)
            { Custom = new(1921, 1081, [new(13, 17, 983, 721)]) };
        var scaled = new GameViewCustomDraft(source, new Rectangle(-1440, 0, 1440, 900), ["Oak"], [null], 0);
        scaled.Assign("Elm", null);
        check(scaled.Geometry.Width == 1440 && scaled.GeometryToSave.Equals(source.Custom),
            "Editing only a character on a resized monitor preserves the saved pixel coordinates.");
        scaled.Resize(new Rectangle(20, 50, 800, 650), true);
        check(scaled.GeometryToSave.Equals(scaled.Geometry), "An actual position change saves at the current resolution.");
        scaled.Undo();
        check(scaled.GeometryToSave.Equals(source.Custom), "Undo restores the original reference size.");
        var wide = new GameViewResolution(3440, 1440);
        scaled.SetAspectRatio(wide);
        var fitted = scaled.Current.Bounds;
        check(scaled.GeometryToSave.AspectRatios?[0] == wide && Math.Abs(fitted.Width * 18 - fitted.Height * 43) <= 21,
            "Enabling a fixed master ratio fits the slot immediately, even when the source monitor changes.");
        scaled.Undo();
        check(scaled.Current.AspectRatio == null && scaled.GeometryToSave.Equals(source.Custom),
            "Undoing the lock restores the previous shape and the original monitor pixels.");
        var linkedDraft = new GameViewCustomDraft(source, new Rectangle(0, 0, 1921, 1081), ["Oak"], [null], 0);
        Exercise(owner, () => new GameViewCustomWindow(owner, linkedDraft, "Desk", true, false, false, ["Oak", "Elm"],
            [], [], [], [], preserveRatios: [new("Oak", Rectangle.Empty, new(1920, 1080)),
                new("Elm", Rectangle.Empty, new(1600, 1200))]).ShowDialog(), dialog =>
        {
            dialog.SetValue(dialog.WidthField);
            check(dialog.MaintainAspectRatio.IsChecked == true && !dialog.MaintainAspectRatio.IsEnabled &&
                linkedDraft.GeometryToSave.Equals(source.Custom) && !linkedDraft.CanUndo,
                "The linked designer previews the character’s proportions without modifying an existing custom slot on focus.");
            dialog.WidthField.Text = "800";
            dialog.SetValue(dialog.WidthField);
            check(dialog.HeightField.Text == "450", "Width follows the assigned character’s live 16:9 UI.");
            dialog.Character.SelectedItem = dialog.choices.Single(choice => choice.Character == "Elm");
            dialog.HeightField.Text = "480";
            dialog.SetValue(dialog.HeightField);
            check(dialog.WidthField.Text == "640" && linkedDraft.Current.Bounds.Size == new Size(640, 480),
                "Reassignment changes the linked proportions to the next character’s UI for height edits.");
        });
        check(GameViewCustomAspect.Resize(new(808, 480), new(1920, 1080), new(1920, 1080), true, 968, new(8, 30)) ==
            new Size(968, 570), "Linked sizing excludes the visible caption and border from the game’s aspect ratio.");
        ClickControl(owner.NewScreenLayout);
        owner.UpdateLayout();
        owner.InlineLayoutName.Text = "Overlapping";
        owner.ScreenHideTitleBarsSwitch.IsChecked = true;
        owner.ScreenAlwaysOnTopSwitch.IsChecked = true;
        owner.ScreenScaledMaster.ModePicker.SelectedValue = GameViewScalingMode.Native;
        void ChooseCustom() => owner.InlineCapacity.SelectedItem = GameViewCustomDraft.Option;
        Exercise(owner, ChooseCustom, dialog => ClickControl(dialog.AddWindow));
        check(Equals(owner.InlineCapacity.SelectedItem, 0), "Cancel leaves an unused monitor unused.");
        GameViewCustom? expected = null;
        string[]? assigned = null;
        Exercise(owner, ChooseCustom, d =>
        {
            check(d.draft.Seats.Length == 1 && d.draft.Current.Bounds == new Rectangle(0, 0, d.draft.Width, d.draft.Height) &&
                !d.RemoveWindow.IsEnabled && !d.Undo.IsEnabled, "Custom starts with a single full-area window.");
            d.Character.SelectedIndex = 1;
            string first = d.draft.Current.Character;
            ClickControl(d.AddWindow);
            d.Character.SelectedIndex = 1;
            check(first.Length > 0 && d.draft.Current.Character.Length > 0 && first != d.draft.Current.Character,
                "Assigned names are removed from other windows' choices.");
            var before = d.draft.Current.Bounds;
            var slot = d.Surface.Bounds(1);
            var start = new W.Point(slot.Left + slot.Width / 2, slot.Top + slot.Height / 2);
            check(d.Surface.BeginDrag(start), "The selected window can be dragged.");
            d.Surface.MoveDrag(start + new W.Vector(-20, 20));
            d.Surface.EndDrag(start + new W.Vector(-48, 40));
            var moved = d.draft.Current.Bounds;
            check(moved != before && moved.Size == before.Size && moved.Left % 40 == 0 && moved.Top % 40 == 0,
                "A drag snaps to the grid and keeps the window size.");
            ClickControl(d.Undo);
            check(d.draft.Current.Bounds == before, "One undo reverses the entire drag.");
            ClickControl(d.Redo);
            check(d.draft.Current.Bounds == moved, "Redo restores the moved window.");
            var corner = d.Surface.Bounds(1).BottomRight;
            d.Surface.BeginDrag(corner);
            d.Surface.EndDrag(corner + new W.Vector(32, 23));
            check(d.draft.Current.Bounds.Width > moved.Width && d.draft.Current.Bounds.Height > moved.Height,
                "A corner handle resizes both dimensions.");
            d.LeftField.Text = "17";
            d.SetValue(d.LeftField);
            check(d.draft.Current.Bounds.Left == 17, "Exact pixel placement works independently of snapping.");
            void SetLock(bool value)
            {
                d.MaintainAspectRatio.IsChecked = value;
                d.MaintainAspectRatio.RaiseEvent(new W.RoutedEventArgs(C.Primitives.ButtonBase.ClickEvent));
            }
            void Enter(C.TextBox field, int value)
            {
                field.Text = value.ToString();
                d.SetValue(field);
            }
            Enter(d.WidthField, 800);
            Enter(d.HeightField, 450);
            SetLock(true);
            Enter(d.WidthField, 640);
            check(d.draft.Current.Bounds.Size == new Size(640, 360) && d.HeightField.Text == "360",
                "Typing width automatically updates the locked height.");
            Enter(d.HeightField, 405);
            check(d.draft.Current.Bounds.Size == new Size(720, 405) && d.WidthField.Text == "720",
                "Typing height preserves the same reference proportions.");
            var rightEdge = d.Surface.Bounds(1);
            var rightHandle = new W.Point(rightEdge.Right, rightEdge.Top + rightEdge.Height / 2);
            d.Surface.BeginDrag(rightHandle);
            d.Surface.EndDrag(rightHandle - new W.Vector(50, 0));
            var narrower = d.draft.Current.Bounds;
            check(narrower.Width < 720 && narrower.Right % 40 == 0 && narrower.Height == (int)Math.Round(narrower.Width * 9d / 16),
                "The dragged edge snaps to the grid while the other dimension follows the aspect ratio.");
            ClickControl(d.Undo);
            check(d.draft.Current.Bounds.Size == new Size(720, 405) && d.MaintainAspectRatio.IsChecked == true,
                "A locked resize reverses as a single edit.");
            var anchor = d.draft.Current.Bounds;
            var topLeft = d.Surface.Bounds(1).TopLeft;
            d.Surface.BeginDrag(topLeft);
            d.Surface.EndDrag(topLeft + new W.Vector(24, 22), true);
            var cornerSize = d.draft.Current.Bounds;
            check(cornerSize.Right == anchor.Right && cornerSize.Bottom == anchor.Bottom && cornerSize.Width < anchor.Width &&
                Math.Abs(cornerSize.Width * 9 - cornerSize.Height * 16) <= 8,
                "A free corner drag keeps the opposite corner fixed and does not unlock the ratio.");
            SetLock(false);
            check(d.draft.Geometry.AspectRatios is null, "Turning off the last lock returns to unconstrained custom positioning.");
            ClickControl(d.Undo);
            check(d.MaintainAspectRatio.IsChecked == true, "Undo restores the per-window aspect lock.");
            ClickControl(d.AddWindow);
            check(d.MaintainAspectRatio.IsChecked == false, "A new window resizes independently of the previous one.");
            d.Character.SelectedIndex = 1;
            for (int i = 0; i < 3; i++) ClickControl(d.AddWindow);
            check(!d.AddWindow.IsEnabled && d.draft.Seats.Length == 6, "Each monitor allows up to six windows.");
            for (int i = 0; i < 3; i++) ClickControl(d.RemoveWindow);
            ClickControl(d.rows[1]);
            expected = d.draft.Geometry;
            assigned = d.draft.Characters;
            string folder = Path.GetDirectoryName(profile)!;
            GroupEditorTests.Screenshot((W.FrameworkElement)d.Content, Path.Combine(folder, "custom-editor.png"));
            d.Preview.IsChecked = true;
            d.UpdateLayout();
            ClickControl(d.rows[0]);
            var p = d.Surface.Bounds(0).TopLeft + new W.Vector(18, 18);
            d.Surface.BeginDrag(p);
            d.Surface.EndDrag(p + new W.Vector(150, 100));
            check(d.draft.Selected == 0 && !d.Inspector.IsVisible && d.draft.Geometry.Equals(expected) &&
                d.draft.Characters.SequenceEqual(assigned), "Preview changes focus without moving or reassigning windows.");
            GroupEditorTests.Screenshot((W.FrameworkElement)d.Content, Path.Combine(folder, "custom-preview.png"));
            ClickControl(d.rows[2]);
            ClickControl(d.rows[1]);
            GroupEditorTests.Screenshot((W.FrameworkElement)d.Content, Path.Combine(folder, "custom-overlap.png"));
            check(d.draft.Selected == 1, "The window list can bring a completely hidden window forward.");
            ClickControl(d.Done);
        });
        check(owner.InlineEditCustom.IsVisible && !GameViewLayouts.Load(profile).Any(l => l.Name == "Overlapping"),
            "Done only updates the Screens draft.");
        owner.ScreenScaledMaster.ModePicker.SelectedValue = GameViewScalingMode.Match;
        check(owner.ScreenMasterResolutionClickNotice.Text.Contains("Overlapping windows"),
            "The resolution setting explains how direct input is preserved for overlapping windows.");
        owner.ScreenScaledMaster.ModePicker.SelectedValue = GameViewScalingMode.Native;
        Exercise(owner, () => ClickControl(owner.InlineEditCustom), d =>
        {
            check(d.draft.Geometry.Equals(expected), "Opening Custom again restores the same draft.");
            ClickControl(d.rows[1]);
            check(d.MaintainAspectRatio.IsChecked == true, "Opening the saved window restores its aspect checkbox.");
            ClickControl(d.RemoveWindow);
        });
        ClickControl(owner.SaveInlineLayout);
        var saved = GameViewLayouts.Load(profile).Single(l => l.Name == "Overlapping");
        check(saved.ScreenPlans.Single().Custom!.Equals(expected) && saved.Characters.SequenceEqual(assigned!) &&
            saved.AlwaysOnTop && saved.HideTitleBars && !saved.MatchMasterResolution,
            "The saved layout preserves exact positions, assignments and independent screen settings.");
        ClickControl(owner.EditScreenLayout);
        owner.UpdateLayout();
        check(owner.InlineCapacity.SelectedItem is GameViewCustomDraft.Option && owner.InlineEditCustom.IsVisible,
            "The saved custom monitor reopens as Custom.");
        owner.InlineCapacity.SelectedItem = 3;
        owner.UpdateLayout();
        check(!owner.InlineEditCustom.IsVisible && owner.InlineArrangement.IsVisible && owner.InlineArrangement.SelectedValue is GameViewKind.EqualSplit,
            $"The inline editor can return to a preset. Slots {owner.InlineCapacity.SelectedItem}, arrangement {owner.InlineArrangement.SelectedValue}.");
        ClickControl(owner.CancelInlineLayout);
    }
}
