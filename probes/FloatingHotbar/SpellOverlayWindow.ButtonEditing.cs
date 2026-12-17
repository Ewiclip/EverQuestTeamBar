using D = System.Drawing;
using W = System.Windows;
using C = System.Windows.Controls;
using I = System.Windows.Input;
using M = System.Windows.Media;
using System.Windows.Interop;

namespace TeamBar;

internal sealed partial class SpellOverlayWindow
{
    private C.ControlTemplate? editControlTemplate;
    private C.ControlTemplate EditControlTemplate() => editControlTemplate ??= (C.ControlTemplate)W.Markup.XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
          <Border x:Name="Face" CornerRadius="5" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}"
                  BorderThickness="{TemplateBinding BorderThickness}" Padding="{TemplateBinding Padding}">
            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Face" Property="Opacity" Value=".78"/></Trigger>
            <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Face" Property="BorderBrush" Value="{Binding Foreground, RelativeSource={RelativeSource TemplatedParent}}"/><Setter TargetName="Face" Property="BorderThickness" Value="2"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);
    private bool editingButtons;
    internal bool ContainerEditing => editingButtons;
    internal Action<SpellOverlayWindow, bool>? ContainerEditingChanged;
    internal void SetContainerEditing(bool value)
    { if(editingButtons != value) ToggleButtonEditing(); }
    private Action<SpellOverlayWindow, W.FrameworkElement, SpellDockSide, string?, string?, int, bool, int?>? openButtonEditor;
    private string? buttonEditError;
    private W.Window? buttonEditor;
    private W.FrameworkElement? editorAnchor;
    private (string Group, string Button)? editorSource;
    private C.Border? sourceOutline;
    private ShortcutEditorConnector? sourceConnector;
    private SpellDockSide editorSide;
    private D.Rectangle lastAnchorInDisplay;
    private D.Point? editShellOrigin;
    private GameFrame? editAnchorFrame;

    internal string? ButtonEditorOverlayId => currentDefinition?.Id;
    internal Action<SpellOverlayWindow, W.FrameworkElement, SpellDockSide, string?, string?, int, bool, int?>? OpenButtonEditor
    {
        get => openButtonEditor;
        set
        {
            openButtonEditor = value;
            if (value is null) EndButtonEditing();
            UpdateButtonChrome();
        }
    }

    private void UpdateButtonChrome()
    {
        layoutLock?.SetButtonEditing(openButtonEditor is not null, editingButtons);
        nameplate.Margin = new(0, 0, unifiedContainer || layoutLock is null ? 0 : layoutLock.ButtonCount * 28 + 6, 10);
        measureNeeded = true;
    }

    internal void ToggleButtonEditing()
    {
        if (openButtonEditor is null || currentDefinition is null || clickBusy) return;
        CancelLayoutEdit(); CancelSpellClick();
        if (editingButtons)
        {
            if (!FinishDockTitle(save: true)) return;
            EndButtonEditing();
        }
        else
        {
            if (IsVisible && W.PresentationSource.FromVisual(shell) is not null)
            {
                var origin = shell.PointToScreen(new(0, 0));
                editShellOrigin = new((int)Math.Round(origin.X), (int)Math.Round(origin.Y));
                editAnchorFrame = currentFrame;
            }
            editingButtons = true;
            buttonEditError = null;
            UpdateButtonChrome();
        }
        RefreshLayout();
        ContainerEditingChanged?.Invoke(this,editingButtons);
    }

    private void EndButtonEditing()
    {
        if (!editingButtons) return;
        CancelColumnWidth();
        EndContainerBarPress();
        EndDockButtonDrag();
        FinishDockTitle(save: false);
        editingButtons = false; editShellOrigin = null; editAnchorFrame = null;
        buttonEditError = null; CancelSpellClick();
        buttonEditor?.Close();
        UpdateButtonChrome();
    }

    private void RequestButtonEditor(W.FrameworkElement anchor, SpellDockSide side, string? group, string? id, int column, bool addColumn = false, int? row = null)
    {
        if (!editingButtons || currentDefinition is null || openButtonEditor is null) return;
        try
        {
            buttonEditError = null; UpdateClickHint();
            openButtonEditor(this, anchor, side, group, id, column, addColumn, row);
        }
        catch (Exception error)
        {
            buttonEditError = error.Message; UpdateClickHint();
        }
    }

    internal void TrackButtonEditor(W.Window editor)
    {
        if (ReferenceEquals(buttonEditor, editor)) return;
        buttonEditor?.Close();
        buttonEditor = editor;
        editor.Closed += ButtonEditorClosed;
    }
    internal void KeepButtonEditorAboveContainer()
    {
        if (!TeamBarApplication.OverlayTopmost || buttonEditor is not { IsVisible: true } editor) return;
        // Column/slot ownership can change during a poll. Editors are the top
        // layer of the container, without taking keyboard focus from the user.
        SetWindowPos(new WindowInteropHelper(editor).Handle, new(-1), 0, 0, 0, 0, 0x13);
    }

    private void ButtonEditorClosed(object? sender, EventArgs e)
    {
        if (sender is not W.Window editor || !ReferenceEquals(buttonEditor, editor)) return;
        editor.Closed -= ButtonEditorClosed;
        editor.SizeChanged -= ButtonEditorSizeChanged;
        editor.LocationChanged -= ButtonEditorLocationChanged;
        buttonEditor = null; editorAnchor = null; editorSource = null;
        RemoveSourceOutline();
        sourceConnector?.Dispose(); sourceConnector = null;
    }

    internal void ShowButtonEditor(W.Window editor, W.FrameworkElement anchor, SpellDockSide side)
    {
        if (!editingButtons || !IsVisible) return;
        TrackButtonEditor(editor);
        editorAnchor = anchor; editorSide = side;
        lastAnchorInDisplay = D.Rectangle.Empty;
        if (editor is OverlayButtonEditor { IsShortcutEditor: true } &&
            anchor.Tag is DockDropTarget { ButtonId: { } id } placement)
        {
            editorSource = (placement.Group.Id, id);
            RefreshEditorSource();
            editor.LocationChanged += ButtonEditorLocationChanged;
        }
        editor.Owner = this; editor.WindowStartupLocation = W.WindowStartupLocation.Manual;
        if (!TeamBarApplication.OverlayTopmost) editor.Topmost = false;
        editor.Left = Left; editor.Top = Top;
        var cursor = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(this).Handle).WorkingArea;
        var dpi = M.VisualTreeHelper.GetDpi(this);
        editor.MaxWidth = Math.Min(editor.MaxWidth, cursor.Width / dpi.DpiScaleX);
        editor.MaxHeight = Math.Min(editor.MaxHeight, cursor.Height / dpi.DpiScaleY);
        editor.SizeChanged += ButtonEditorSizeChanged;
        try
        {
            editor.Show(); PositionButtonEditor(); editor.Activate();
        }
        catch { editor.Close(); throw; }
    }

    private void ButtonEditorSizeChanged(object sender, W.SizeChangedEventArgs e) => PositionButtonEditor();
    private void ButtonEditorLocationChanged(object? sender, EventArgs e) => RefreshSourceConnector();

    private void RemoveSourceOutline()
    {
        if (sourceOutline?.Parent is C.Grid grid) grid.Children.Remove(sourceOutline);
        sourceOutline = null;
    }

    // The same saved button can appear in several groups. Follow only the placement that opened this editor.
    private void RefreshEditorSource()
    {
        if (editorSource is not { } source) return;
        var button = dockRows.FirstOrDefault(row => row.Group == source.Group && row.Button.Id == source.Button).Border;
        RemoveSourceOutline();
        editorAnchor = button;
        if (button?.Parent is not C.Grid grid) { sourceConnector?.Hide(); return; }

        var pencil = new W.Shapes.Path
        {
            Data = M.Geometry.Parse(SpellOverlayLockWindow.PencilShape), Stroke = M.Brushes.Black,
            StrokeThickness = 1.7, StrokeLineJoin = M.PenLineJoin.Round, Stretch = M.Stretch.Uniform,
            Width = 10, Height = 10, HorizontalAlignment = W.HorizontalAlignment.Center, VerticalAlignment = W.VerticalAlignment.Center
        };
        var badge = new C.Border
        {
            Background = ShortcutEditHighlight.GoldBrush, CornerRadius = new(3), Width = 14, Height = 14, Margin = new(0, -3, -3, 0),
            HorizontalAlignment = W.HorizontalAlignment.Right, VerticalAlignment = W.VerticalAlignment.Top, Child = pencil
        };
        sourceOutline = new C.Border
        {
            CornerRadius = button.CornerRadius, Margin = button.Margin
        };
        ShortcutEditHighlight.Apply(sourceOutline, badge);
        W.Automation.AutomationProperties.SetName(sourceOutline, "Editing this button");
        C.Panel.SetZIndex(sourceOutline, 1);
        C.Grid.SetRow(sourceOutline, C.Grid.GetRow(button)); C.Grid.SetColumn(sourceOutline, C.Grid.GetColumn(button));
        grid.Children.Add(sourceOutline);
    }

    private static D.Rectangle ButtonScreenBounds(W.FrameworkElement element)
    {
        if (element.ActualWidth <= 0 || element.ActualHeight <= 0 || W.PresentationSource.FromVisual(element) is null)
            return D.Rectangle.Empty;
        var start = element.PointToScreen(new(0, 0));
        var end = element.PointToScreen(new(element.ActualWidth, element.ActualHeight));
        return D.Rectangle.FromLTRB((int)Math.Round(start.X), (int)Math.Round(start.Y), (int)Math.Round(end.X), (int)Math.Round(end.Y));
    }

    private void RefreshSourceConnector()
    {
        if (buttonEditor is OverlayButtonEditor { IsVisible: true, IsShortcutEditor: true } editor && editorSource.HasValue &&
            editorAnchor is { } anchor && ButtonScreenBounds(anchor) is { Width: > 0, Height: > 0 } source &&
            ButtonScreenBounds(editor.EditorOutline) is { Width: > 0, Height: > 0 } panel)
        {
            sourceConnector ??= new();
            sourceConnector.Show(editor, source, panel);
        }
        else sourceConnector?.Hide();
    }

    private void PositionButtonEditor()
    {
        if (buttonEditor is not { IsVisible: true } editor || editorAnchor is null) return;
        if (editor is OverlayButtonEditor { HasBeenMovedByUser: true }) { RefreshSourceConnector(); return; }
        var handle = new WindowInteropHelper(editor).Handle;
        if (handle == 0 || !GetWindowRect(handle, out var actual)) return;
        // A normal live poll can rebuild the clicked row while its editor is open.
        // Retain the last position relative to the overlay across those rebuilds.
        if (ButtonScreenBounds(editorAnchor) is { Width: > 0, Height: > 0 } bounds)
        {
            bounds.Offset(-wholeBounds.X, -wholeBounds.Y);
            lastAnchorInDisplay = bounds;
        }
        if (lastAnchorInDisplay.IsEmpty) return;
        var anchor = lastAnchorInDisplay; anchor.Offset(wholeBounds.Location);
        var workArea = System.Windows.Forms.Screen.FromRectangle(anchor).WorkingArea;
        var size = new D.Size(actual.Right - actual.Left, actual.Bottom - actual.Top);
        if (size.Width <= 0 || size.Height <= 0) return;
        var point = EditorPosition(anchor, size, workArea, editorSide);
        if (point.X != actual.Left || point.Y != actual.Top)
            SetWindowPos(handle, 0, point.X, point.Y, 0, 0, 0x15); // Keep size, z-order and activation.
        RefreshSourceConnector();
    }

    private static D.Point EditorPosition(D.Rectangle anchor, D.Size panel, D.Rectangle area, SpellDockSide side)
    {
        const int gap = 5;
        int right = anchor.Right + gap, left = anchor.Left - panel.Width - gap;
        int below = anchor.Bottom + gap, above = anchor.Top - panel.Height - gap;
        int x = anchor.Left, y = anchor.Top;
        switch (side)
        {
            case SpellDockSide.Left: x = left >= area.Left || right + panel.Width > area.Right ? left : right; break;
            case SpellDockSide.Right: x = right + panel.Width <= area.Right || left < area.Left ? right : left; break;
            case SpellDockSide.Top: y = above >= area.Top || below + panel.Height > area.Bottom ? above : below; break;
            case SpellDockSide.Bottom: y = below + panel.Height <= area.Bottom || above < area.Top ? below : above; break;
            case SpellDockSide.Inline: x = right + panel.Width <= area.Right || left < area.Left ? right : left; break;
        }
        return new(Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - panel.Width)),
            Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - panel.Height)));
    }

    private C.Button MakeAddButton(string action, SpellDockSide side, string? group = null,
        int column = 0, bool addColumn = false, int? row = null)
    {
        bool edge = group is null;
        var button = new C.Button { Content = "+", FontSize = edge ? 19 : 16, Padding = new(3, 0, 3, 0), Margin = new(1),
            MinWidth = 26, MinHeight = edge ? 26 : 24, Foreground = Brush(theme.Accent), Background = Brush(theme.Bar),
            BorderBrush = Brush(theme.ButtonBorder), BorderThickness = new(1), Template = EditControlTemplate(),
            ToolTip = action, Cursor = I.Cursors.Hand };
        W.Automation.AutomationProperties.SetName(button, action);
        button.Click += (_, _) => RequestButtonEditor(button, side, group, null, column, addColumn, row);
        return button;
    }
}
