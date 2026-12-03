namespace TeamBar;
public partial class SpellOverlayManagerWindow
{
    private SpellOverlayDefinition SaveSharedDockLayout(SpellOverlayDefinition original,SpellOverlayLayoutChange change)
    {
        if(!FlushAutoSave()) throw new IOException("Finish saving settings before changing these buttons.");
        var current=SpellContainers.Editable(savedLibrary,original.Id);
        if(current.Locked && change.GroupScale is not null) throw new InvalidDataException("Unlock the container before resizing its buttons.");
        var updated=change.Apply(current);
        var library=SpellContainers.ReplaceDocks(savedLibrary,updated);
        savedBytes=SpellOverlayStore.Save(path,library,savedBytes);savedLibrary=library;RestoreSavedDraft();
        generation++;applied=ActiveBars();
        foreach(var bar in applied) if(floating.TryGetValue(bar.Id,out var window)) window.AcceptColumnLayout(bar);
        Status("Container buttons saved");return updated;
    }
    private void OpenFloatingContainerSettings(string barId)
    {
        var container=containers.FirstOrDefault(c=>c.BarIds.Contains(barId));
        if(container is null) { OpenOverlaySettings(barId);return; }
        ReopenSettings();selectedContainerId=container.Id;ShowContainerEditor();
    }
}
