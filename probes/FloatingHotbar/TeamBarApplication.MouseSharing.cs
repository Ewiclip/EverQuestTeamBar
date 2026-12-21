namespace TeamBar;

internal sealed partial class TeamBarApplication
{
    private MouseSharingService? mouseSharingService;
    private MouseSharing mouseSharing=new();
    internal string MouseSharingStatus {get;private set;}="Mouse sharing is off.";
    internal void SetMouseSharing(MouseSharing settings)
    {
        mouseSharing=settings;
        mouseSharingService??=new MouseSharingService(message=>
        {
            MouseSharingStatus=message;
            foreach(var setup in setups.Values)setup.RefreshMouseSharingStatus();
        },reason=>
        {
            mouseSharing=mouseSharing with {Enabled=false};
            try {new LocalUserSettingsStore(LocalUserSettingsStore.DefaultPath).SaveMouseSharing(mouseSharing);}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {MouseSharingStatus=reason+" Could not save the disabled setting: "+error.Message;}
            foreach(var setup in setups.Values)setup.MouseSharingChanged(mouseSharing);
        });
        mouseSharingService.Configure(settings);
    }
}
