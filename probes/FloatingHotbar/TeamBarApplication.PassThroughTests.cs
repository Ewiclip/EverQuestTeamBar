namespace TeamBar;

internal sealed partial class TeamBarApplication
{
    internal static void TestLinkedMouseStop(Action<bool,string> check)
    {
        var initial=new UserSettings {LinkPassThroughs=true,Sharing=new(){Enabled=true},MouseSharing=new(){Enabled=true}};
        foreach(var failSave in new[]{false,true})
        {
            IUserSettingsStore store=failSave ? new UserSettingsTests.FailingStore(initial) : new MemoryUserSettingsStore(initial);
            using var host=new TeamBarApplication(System.Windows.Application.Current,preferences:store);
            host.keySharing=initial.Sharing;host.mouseSharing=initial.MouseSharing;host.passThroughsLinked=true;
            host.MouseSharingStopped("Fixture emergency stop");
            check(!host.keySharing.Enabled && !host.mouseSharing.Enabled,
                "Mouse emergency stop or startup failure disables both live linked channels even if saving fails.");
            check(failSave ? host.MouseSharingStatus.Contains("Could not save") :
                store.Load() is {Sharing.Enabled:false,MouseSharing.Enabled:false},
                "Linked mouse stop persists both disabled switches or reports the save failure.");
        }
    }
}
