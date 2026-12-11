using W=System.Windows;
using C=System.Windows.Controls;
using System.Text.Json;
namespace TeamBar;

public partial class SpellOverlayManagerWindow
{
    internal static void TestContainerReordering(Action<bool,string> check,string output)
    {
        var fixture=SpellOverlayTests.Fixture();
        var bars=Enumerable.Range(0,5).Select(i=>fixture.Definition with
        { Id="move"+i,Name="Saved bar "+i,Character="Alder",PersonaClass="Shaman",FollowCharacterWindow=false,FreePosition=new(60,80),Scale=ColumnTestScale }).ToArray();
        var library=new SpellOverlayLibrary(3,bars) { Containers=[new("move-team","Team",["move0","move1","move2","move3"],FreePosition:new(60,80),Scale:ColumnTestScale),new("other","Other",["move4"],FreePosition:new(100,500),Scale:ColumnTestScale)] };
        var path=output+".reorder.json";SpellOverlayStore.Save(path,library,null);
        var manager=ColumnTestManager(path);
        var frame=new GameFrame("fixture","Fixture",ColumnTestDesktop);
        void Layout()
        {
            var active=manager.ActiveBars();
            var removed=manager.floating.Where(p=>!active.Any(b=>b.Id==p.Key)).Select(p=>p.Value).ToHashSet();
            foreach(var window in manager.floating.Values.Where(w=>w.Owner is SpellOverlayWindow owner && removed.Contains(owner))) window.ReleaseContainerOwner();
            foreach(var slot in manager.containerSlots.Values.Where(s=>s.Owner is SpellOverlayWindow owner && removed.Contains(owner))) slot.Owner=null;
            foreach(var id in manager.floating.Keys.Where(id=>!active.Any(b=>b.Id==id)).ToArray()) { manager.floating[id].Close();manager.floating.Remove(id); }
            foreach(var bar in active)
            {
                if(!manager.floating.TryGetValue(bar.Id,out var window)) { window=manager.CreateColumnTestOverlay(FloatingThemes.Presets[1]);manager.floating.Add(bar.Id,window); }
                window.Render(bar,new("Practice target","Fixture",[]) { TargetHealthPercent=100,CharacterClass="Shaman" });
            }
            manager.PlaceCharacterColumns(active,active.ToDictionary(b=>b.Id,b=>b.Id=="move1"?null:(GameFrame?)frame));
            manager.CheckColumnTestBounds(check);
            foreach(var group in active.Where(b=>b.Id!="move1").GroupBy(b=>b.ColumnGroup))
            {
                var ordered=group.OrderBy(b=>b.ColumnOrder).ThenBy(b=>b.Id,StringComparer.Ordinal).ToArray();
                var host=manager.floating[ordered[0].Id];
                check(ordered.Skip(1).All(b=>ReferenceEquals(manager.floating[b.Id].Owner,host) && ContainerWindowAbove(manager.floating[b.Id],host)),
                    "Reordered and remaining character windows stay above their current host, including host swaps and removals.");
            }
        }
        string[] Order()=>SpellOverlayStore.Load(path).Library.Containers!.Single(c=>c.Id=="move-team").BarIds;
        static W.DragEventArgs Route(SpellContainerSlotWindow slot,W.DataObject data,W.RoutedEvent routed)
        {
            var args=(W.DragEventArgs)Activator.CreateInstance(typeof(W.DragEventArgs),System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance,null,
                [data,W.DragDropKeyStates.None,W.DragDropEffects.Move,slot.Add,new W.Point()],null)!;
            args.RoutedEvent=routed;slot.Add.RaiseEvent(args);return args;
        }
        try
        {
            Layout();var source=manager.floating["move3"];
            check(!source.ContainerBarGrip.IsVisible && !source.RemoveContainerBarButton.IsVisible,"Bar drag and remove controls are absent outside pencil mode.");
            source.RemoveContainerBarButton.RaiseEvent(new W.RoutedEventArgs(C.Button.ClickEvent));
            check(Order().SequenceEqual(library.Containers![0].BarIds),"An out-of-mode remove event cannot change membership.");
            source.ToggleButtonEditing();
            check(source.ContainerBarGrip.IsVisible && source.RemoveContainerBarButton.IsVisible,"Pencil mode exposes the bar grip and remove button immediately.");
            check(manager.containerSlots.Count==1 && manager.containerSlots.ContainsKey(("move-team",null)),"Pencil mode keeps only the rightmost add control until a reorder drag starts.");
            var startBytes=File.ReadAllBytes(path);var data=manager.BeginContainerBarDrag(source);
            var first=manager.containerSlots[("move-team","move0")];
            check(Route(first,data,W.DragDrop.DragOverEvent).Effects==W.DragDropEffects.Move && first.Add.BorderThickness.Left==3,"A valid bar drag highlights its insertion sample.");
            source.Resources["Surface"]=new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(FloatingThemes.Presets[1].Bar));
            GroupEditorTests.Screenshot((W.FrameworkElement)source.Content,output+".bar-controls.png");
            GroupEditorTests.Screenshot((W.FrameworkElement)first.Content,output+".bar-drop.png");
            manager.EndContainerBarDrag();
            check(File.ReadAllBytes(path).SequenceEqual(startBytes) && first.Add.BorderThickness.Left==1 && !manager.CanDropContainerBar(data,"move-team"),"Cancelling a drag resets its hint and invalidates its token without saving.");
            check(manager.containerSlots.Count==1 && !first.IsVisible,"Cancelling a reorder removes the temporary insertion guides.");
            check(Route(first,new W.DataObject(W.DataFormats.Text,"external"),W.DragDrop.DropEvent).Effects==W.DragDropEffects.None,"External payloads cannot change a container.");
            data=manager.BeginContainerBarDrag(source);
            first=manager.containerSlots[("move-team","move0")];
            check(!manager.CanDropContainerBar(data,"other"),"Dragging cannot accidentally move a bar into another container.");
            check(Route(first,data,W.DragDrop.DropEvent).Effects==W.DragDropEffects.Move && Order().SequenceEqual(["move3","move0","move1","move2"]),"Dropping on the first sample saves the new order, retaining the hidden persona reference.");
            Layout();data=manager.BeginContainerBarDrag(source);
            var end=manager.containerSlots[("move-team",null)];
            check(Route(end,data,W.DragDrop.DropEvent).Effects==W.DragDropEffects.Move && Order().SequenceEqual(["move0","move1","move2","move3"]),"Dropping on the end sample moves the whole bar to the end.");
            Layout();data=manager.BeginContainerBarDrag(source);startBytes=File.ReadAllBytes(path);
            check(manager.DropContainerBar(data,"move-team","move3") && File.ReadAllBytes(path).SequenceEqual(startBytes),"Dropping immediately before the source bar is a no-op.");
            data=manager.BeginContainerBarDrag(source);var current=manager.containers.Single(c=>c.Id=="move-team");
            int index=manager.containers.IndexOf(current);manager.containers[index]=current with { BarIds=current.BarIds.Reverse().ToArray() };
            check(!manager.DropContainerBar(data,"move-team","move0") && File.ReadAllBytes(path).SequenceEqual(startBytes),"A membership change during a drag rejects the stale drop.");
            manager.containers[index]=current;manager.EndContainerBarDrag();
            data=manager.BeginContainerBarDrag(source);
            var external=SpellOverlayStore.Load(path).Library with { Containers=library.Containers.Select(c=>c with { Name=c.Name+" edited elsewhere" }).ToArray() };
            SpellOverlayStore.Save(path,external,startBytes);var externalBytes=File.ReadAllBytes(path);
            check(!manager.DropContainerBar(data,"move-team","move0") && File.ReadAllBytes(path).SequenceEqual(externalBytes)
                && manager.containers.Single(c=>c.Id=="move-team").BarIds.SequenceEqual(current.BarIds),"A concurrent file edit is preserved and a failed save leaves the displayed order unchanged.");
            File.WriteAllBytes(path,startBytes);
            data=manager.BeginContainerBarDrag(source);source.ToggleButtonEditing();
            check(!manager.CanDropContainerBar(data,"move-team") && manager.containerSlots.Count==0,"Done cancels active bar dragging and removes its drop samples.");
            source.ToggleButtonEditing();source.RemoveContainerBarButton.RaiseEvent(new W.RoutedEventArgs(C.Button.ClickEvent));Layout();
            check(Order().SequenceEqual(["move0","move1","move2"]) && !manager.IsVisible,"The inline remove control saves membership without opening settings.");
            check(JsonSerializer.Serialize(SpellOverlayStore.Load(path).Library.Overlays,SpellOverlayStore.Json)==JsonSerializer.Serialize(bars,SpellOverlayStore.Json),"Reordering and removal preserve every saved spell, action, persona and appearance setting.");
            manager.RemoveFloatingContainerBar(manager.floating["move2"]);Layout();
            // A hidden persona can only be removed after it becomes visible.
            var hidden=manager.floating["move1"];hidden.Render(manager.ActiveBars().Single(b=>b.Id=="move1"),new("Practice","Fixture",[]));
            var allFrames=manager.ActiveBars().ToDictionary(b=>b.Id,_=>(GameFrame?)frame);manager.PlaceCharacterColumns(manager.ActiveBars(),allFrames);
            manager.RemoveFloatingContainerBar(hidden);Layout();manager.RemoveFloatingContainerBar(manager.floating["move0"]);Layout();
            manager.PruneContainerSlots(manager.ActiveBars());
            var empty=manager.containerSlots[("move-team",null)];
            check(Order().Length==0 && empty.IsVisible && empty.Done.IsVisible && manager.definitions.Count==5,"Removing the final bar leaves an editable empty sample and preserves the library.");
            empty.Add.RaiseEvent(new W.RoutedEventArgs(C.Button.ClickEvent));
            var select=OverlayTestControls(empty.Picker!).OfType<C.Button>().Single(b=>W.Automation.AutomationProperties.GetName(b)=="Select Saved bar 0");
            select.RaiseEvent(new W.RoutedEventArgs(C.Button.ClickEvent));Layout();
            check(Order().SequenceEqual(["move0"]) && manager.floating["move0"].ContainerEditing,"An empty container can be refilled from its sample without settings.");
            manager.RemoveFloatingContainerBar(manager.floating["move0"]);Layout();empty=manager.containerSlots[("move-team",null)];
            empty.Done.RaiseEvent(new W.RoutedEventArgs(C.Button.ClickEvent));
            check(!manager.editingContainers.Contains("move-team") && manager.containerSlots.Count==0 && !empty.IsVisible,"Done dismisses the last empty sample cleanly.");
        }
        finally { manager.StopOverlays();manager.Close(); }
    }
}
