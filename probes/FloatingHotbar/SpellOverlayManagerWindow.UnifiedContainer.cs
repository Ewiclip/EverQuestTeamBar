using D=System.Drawing;
namespace TeamBar;
public partial class SpellOverlayManagerWindow
{
    private void ReconcileColumnOwners(SpellOverlayDefinition[] configured,Dictionary<string,GameFrame?> frames)
    {
        var hosts=new Dictionary<string,SpellOverlayWindow>();
        var owners=new Dictionary<SpellOverlayWindow,SpellOverlayWindow>();
        foreach(var group in configured.Where(b=>b.ColumnGroup is not null).GroupBy(b=>b.ColumnGroup!))
        {
            if(containers.FirstOrDefault(c=>c.Id==group.Key)?.DockGroups is null) continue;
            var visible=group.Where(b=>frames[b.Id] is not null).OrderBy(b=>b.ColumnOrder).ThenBy(b=>b.Id,StringComparer.Ordinal).ToArray();
            if(visible.Length==0) continue;
            var host=floating[visible[0].Id];hosts[group.Key]=host;
            foreach(var bar in visible.Skip(1)) owners[floating[bar.Id]]=host;
        }
        // Only detach relationships that changed. Detaching unchanged members lets a
        // resized host cover them before placement runs, even when their bounds are unchanged.
        // Release changed links together before reparenting, preventing cycles on host swaps.
        foreach(var window in floating.Values)
            if(window.Owner is SpellOverlayWindow owner && !ReferenceEquals(owner,owners.GetValueOrDefault(window))) window.ReleaseContainerOwner();
        foreach(var pair in containerSlots)
            if(pair.Value.Owner is SpellOverlayWindow owner && !ReferenceEquals(owner,hosts.GetValueOrDefault(pair.Key.Container))) pair.Value.Owner=null;
    }

    private void PlaceUnifiedContainer(SpellBarContainer container,SpellOverlayDefinition[] visible,GameFrame anchor,bool editing,
        HashSet<(string Container,string? Before)> liveSlots)
    {
        var root=visible[0];var host=floating[root.Id];
        foreach(var bar in visible) floating[bar.Id].ConfigureUnified(container.Name,bar.Id==root.Id);
        var inner=visible.ToDictionary(b=>b.Id,b=>floating[b.Id].MeasureInnerColumn(b));
        var widths=new List<double>();var indices=new Dictionary<string,int>();var slots=new List<(int Index,string? Before,string Label)>();
        bool reordering=editing && activeContainerBarDrag?.ContainerId==container.Id;
        if(reordering) { slots.Add((widths.Count,root.Id,"Before "+root.EditorName));widths.Add(SpellContainerSlotWindow.StripWidth); }
        foreach(var bar in visible)
        {
            if(bar!=visible[0] && !reordering) widths.Add(SpellOverlayWindow.ColumnGap);
            indices[bar.Id]=widths.Count;widths.Add(inner[bar.Id].Width);
            if(editing && (reordering || bar==visible[^1]))
            {
                int next=Array.IndexOf(visible,bar)+1;var after=next<visible.Length?visible[next]:null;
                slots.Add((widths.Count,after?.Id,after is null?"After "+bar.EditorName:"Before "+after.EditorName));widths.Add(SpellContainerSlotWindow.StripWidth);
            }
        }
        host.ArrangeInnerColumns(widths.ToArray(),Math.Max(inner.Values.Max(v=>v.Height),editing?220:0),indices[root.Id]);
        var natural=host.ColumnNaturalSize(root);
        var areas=System.Windows.Forms.Screen.AllScreens.Select(s=>s.WorkingArea).ToArray();
        var area=root.FollowCharacterWindow?anchor.Area:SpellOverlayLayout.DesktopFrame(root.FreePosition is {} p?new(p.X,p.Y):anchor.Area.Location,areas).Area;
        double fit=Math.Min(1,Math.Min((double)area.Width/natural.Width,(double)area.Height/natural.Height));
        var size=new D.Size(Math.Max(1,(int)(natural.Width*fit)),Math.Max(1,(int)(natural.Height*fit)));
        var origin=root.FollowCharacterWindow?AnchorPositions.Resolve(new(root.Character,new(root.X,root.Y),root.Screens ?? []),size,anchor)
            :root.FreePosition is {} free?new D.Point(free.X,free.Y):AnchorPositions.Project(new(root.X,root.Y),size,area);
        var moving=visible.FirstOrDefault(b=>floating[b.Id].ColumnGestureActive);
        if(moving is not null)
        {
            var offset=columnOffsets.GetValueOrDefault(moving.Id);var point=floating[moving.Id].ColumnBounds.Location;
            origin=new(point.X-offset.X,point.Y-offset.Y);
        }
        origin=PreviewColumnOrigin(container.Id,origin);
        origin=WindowLayouts.Clamp(origin,size,[area]);
        host.PlaceColumn(root,anchor,new(origin,size));
        columnOffsets[root.Id]=D.Point.Empty;columnSizes[root.Id]=size;
        foreach(var bar in visible.Skip(1))
        {
            var bounds=host.InnerSlotBounds(indices[bar.Id]);
            // Keep the same scale as the host; extra row space belongs to its shared background.
            bounds.Height=Math.Max(1,(int)Math.Round(inner[bar.Id].Height*bounds.Width/inner[bar.Id].Width));
            var window=floating[bar.Id];window.KeepAboveContainer(host);window.PlaceColumn(bar,anchor,bounds);
            columnOffsets[bar.Id]=new(bounds.X-origin.X,bounds.Y-origin.Y);columnSizes[bar.Id]=size;
        }
        foreach(var slot in slots)
        {
            PlaceContainerSlot(container,slot.Before,slot.Label,host.InnerSlotBounds(slot.Index),liveSlots);
            containerSlots[(container.Id,slot.Before)].Owner=host;
            if(reordering) containerSlots[(container.Id,slot.Before)].ShowDropHint(true);
        }
    }
}
