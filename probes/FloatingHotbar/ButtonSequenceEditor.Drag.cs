using C = System.Windows.Controls;
using D = System.Windows.Documents;
using I = System.Windows.Input;
using M = System.Windows.Media;
using W = System.Windows;

namespace TeamBar;

public partial class ButtonSequenceEditor
{
    // WPF routes a drop to the strip with AllowDrop, even above a nested book.
    // Use the same geometry to resolve both ends, including wrapped lists.
    internal sealed record RuleHit(SequenceActionStrip Strip, RuleRow Row, C.Button Button,
        bool Delay, AbilityStep? Ability = null, int Entry = -1, W.FrameworkElement? Tile = null);

    private static IEnumerable<RuleHit> Hits(SequenceActionStrip strip)
    {
        foreach (var frame in strip.Children.OfType<C.Border>())
        {
            if (frame.Child is not C.Button button || frame.Visibility != W.Visibility.Visible) continue;
            if (frame.Tag is RuleRow delay) { yield return new(strip, delay, button, true); continue; }
            if (frame.DataContext is not RuleRow row) continue;
            var ability = AbilityStep.Parse(row.Chord);
            if (button.Content is C.WrapPanel group)
            {
                int i = 0;
                foreach (var tile in group.Children.OfType<C.Border>())
                    yield return new(strip, row, button, false, ability, i++, tile);
                yield return new(strip, row, button, false, ability, Tile: (C.TextBlock)group.Children[0]);
            }
            else yield return new(strip, row, button, false, ability);
        }
    }
    internal static RuleHit? HitRule(SequenceActionStrip strip, W.Point point) =>
        Hits(strip).FirstOrDefault(h => new W.Rect((h.Tile ?? h.Button).TranslatePoint(new(), strip),
            (h.Tile ?? h.Button).RenderSize).Contains(point));

    private RuleHit? pendingRuleDrag;
    private InlineSequenceRow? dragView;
    private readonly List<DropSite> sites = [];
    private readonly List<DropMark> marks = [];
    private DropMark? dropMark;
    private string dragName = "";
    private W.Point ruleDragStart;
    private void RuleGrip_MouseDown(object sender, I.MouseButtonEventArgs e)
    {
        var strip = (SequenceActionStrip)sender;
        pendingRuleDrag = HitRule(strip, e.GetPosition(strip));
        ruleDragStart = e.GetPosition(RuleList);
    }

    private void Rule_MouseUp(object sender, I.MouseButtonEventArgs e) => pendingRuleDrag = null;
    private void Rule_MouseMove(object sender, I.MouseEventArgs e)
    {
        if (e.LeftButton != I.MouseButtonState.Pressed) { pendingRuleDrag = null; return; }
        if (pendingRuleDrag is not { } drag) return;
        var point = e.GetPosition(RuleList);
        if (Math.Abs(point.X - ruleDragStart.X) < W.SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(point.Y - ruleDragStart.Y) < W.SystemParameters.MinimumVerticalDragDistance) return;
        pendingRuleDrag = null;
        if (!drag.Button.IsMouseCaptured) return;
        drag.Button.ReleaseMouseCapture();
        e.Handled = true;
        try
        {
            BeginDrag(drag);
            W.DragDrop.DoDragDrop(drag.Strip, new W.DataObject("TeamBar.SequenceMove", "move"), W.DragDropEffects.Move);
        }
        finally { EndDrag(); }
    }

    private void BeginDrag(RuleHit from)
    {
        var view = dragView = RecipientRows.Single(v => v.Steps == from.Strip);
        foreach (var to in Hits(view.Steps))
            if (PlanDrop(from, to) is { } site) sites.Add(site);
        bool member = from.Entry >= 0;
        dragName = member ? from.Ability!.Entries[from.Entry].Name : from.Ability?.Summary ?? "";
        view.TrashLabel.Text = !member && from.Ability is { Mode: not AbilityMode.Single } ? "Remove list" : "Remove";
        sites.Add(TrashSite(from, view));
        view.DragTray.Visibility = W.Visibility.Visible;
        Highlight(null);
        view.UpdateLayout();
        view.DragTray.BringIntoView();
        foreach (var site in sites)
        {
            if (site.Apply == null || D.AdornerLayer.GetAdornerLayer(site.Element) is not { } layer) continue;
            var mark = new DropMark(site, layer, (M.Brush)view.FindResource(site.Trash ? "Error" : "Accent"));
            marks.Add(mark);
            layer.Add(mark);
        }
    }

    private void EndDrag()
    {
        foreach (var mark in marks) mark.Layer.Remove(mark);
        marks.Clear();
        dropMark = null;
        sites.Clear();
        if (dragView != null) dragView.DragTray.Visibility = W.Visibility.Collapsed;
        dragView = null;
    }

    private sealed class DropMark : D.Adorner
    {
        internal readonly D.AdornerLayer Layer;
        internal readonly DropSite Site;
        private readonly M.Brush color;
        private bool active, right;
        internal DropMark(DropSite site, D.AdornerLayer layer, M.Brush color) : base(site.Element)
        {
            Layer = layer;
            Site = site;
            this.color = color;
            IsHitTestVisible = false;
        }
        internal void Show(bool selected, bool trailing = false)
        {
            if (active == selected && right == trailing) return;
            active = selected;
            right = trailing;
            InvalidateVisual();
        }
        protected override void OnRender(M.DrawingContext dc)
        {
            var bounds = new W.Rect(AdornedElement.RenderSize);
            if (bounds.Width < 4 || bounds.Height < 4) return;
            bounds.Inflate(-1,-1);
            var pen = new M.Pen(color, active ? 2 : 1.25);
            if (!active) pen.DashStyle = M.DashStyles.Dot;
            dc.DrawRoundedRectangle(null, pen, bounds, 4, 4);
            if (active && Site.RightApply != null)
            {
                double x = right ? bounds.Right - 2 : bounds.Left + 2;
                dc.DrawLine(pen, new(x, 4), new(x, bounds.Bottom - 3));
            }
        }
    }

    private void Highlight(DropSite? site, bool right = false)
    {
        var next = site == null ? null : marks.FirstOrDefault(m => m.Site == site);
        if (next != dropMark) dropMark?.Show(false);
        dropMark = next;
        dropMark?.Show(true, right);
        if (dragView == null) return;
        string hint = (right ? site?.RightHint : site?.Hint) ?? "Drop on a dotted target or press Esc to cancel.";
        if (dragName.Length > 0 && site?.Trash != true && (site == null || site.Apply != null))
            hint += " · " + dragName;
        dragView.DragHint.Text = hint;
    }

    private Action? Locate(object sender, W.DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = W.DragDropEffects.None;
        if (dragView == null || !RecipientRows.Contains(dragView) || (sender != dragView.Steps && sender != dragView.DragTray)) return null;
        foreach (var site in sites)
        {
            var p = e.GetPosition(site.Element);
            if (!new W.Rect(site.Element.RenderSize).Contains(p)) continue;
            bool right = site.RightApply != null && p.X > site.Element.ActualWidth / 2;
            Highlight(site, right);
            if (site.Apply != null) e.Effects = W.DragDropEffects.Move;
            return right ? site.RightApply : site.Apply;
        }
        Highlight(null);
        return null;
    }

    private void Rule_DragOver(object sender, W.DragEventArgs e) => Locate(sender, e);

    private void Rule_Drop(object sender, W.DragEventArgs e)
    {
        var apply = Locate(sender, e);
        EndDrag();
        apply?.Invoke();
    }

    internal void MoveRule(RuleRow row, int insertionIndex)
    {
        int from = rows.IndexOf(row); if (from < 0) return;
        int to = Math.Clamp(insertionIndex - (insertionIndex > from ? 1 : 0), 0, rows.Count - 1);
        if (from == to) return;
        rows.Move(from, to); FinishSequenceChange();
    }
}
