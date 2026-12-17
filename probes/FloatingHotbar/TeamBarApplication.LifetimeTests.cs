using C = System.Windows.Controls;
using F = System.Windows.Forms;
using W = System.Windows;
namespace TeamBar;

internal sealed partial class TeamBarApplication
{
    internal static async Task TestOverlayForeground(Func<Action<nint>, Task> checkVisibility)
    {
        using var host = new TeamBarApplication(W.Application.Current, preferences: new MemoryUserSettingsStore());
        nint foreground = 0;
        host.overlayForegroundWindow = () => foreground;
        Current = host;
        try
        {
            await checkVisibility(window =>
            {
                foreground = window;
                host.SetOverlayFocusPinning(true);
                host.RefreshOverlayTopmost();
            });
        }
        finally { Current = null; }
    }

    internal static async Task TestConnectionNotifications(W.Application app, string profile, LiveSetup live,
        SavedButton[] buttons, IUserSettingsStore preferences, Action<FloatingWorkspace> configure,
        Func<Task> disconnectAndReconnect, Action<bool, string> check)
    {
        var client = live.Identities!.Single();
        var notifications = new List<(string Message, F.ToolTipIcon Icon)>();
        using var host = new TeamBarApplication(app, (file, controller) =>
            new SetupWindow(file, controller, () => new([client], []), reviewOnly: true, userSettings: preferences)
                { ShowActivated = false }, preferences,
            inputBalloon: (_, _, message, icon) => notifications.Add((message, icon)));
        Current = host;
        try
        {
            host.profile = profile;
            host.controller = live.Controller;
            var setup = host.EnsureSetup(profile, live.Controller);
            await disconnectAndReconnect();
            check(notifications.Count == 0 && !setup.IsVisible,
                "Losing and reconnecting characters keeps Settings hidden and sends no Windows notifications.");

            using var memoryOff = GameDataAccess.FixtureScope(false);
            var manual = live with { Identities = [client with { UserAssigned = true }] };
            FloatingWorkspace? workspace = null;
            Task<AppInputSession> StartManual(string log) => AppInputSession.Start(manual, buttons, profile,
                Path.Combine(Path.GetDirectoryName(profile)!, log), preferences, window => { configure(window); workspace = window; });

            var disconnected = await StartManual("disconnect-without-recovery.jsonl");
            workspace!.DisconnectRecoveryFixture();
            check(disconnected.IsClosed && !AppInputSession.HasPendingReconnect && !setup.IsVisible
                && notifications.Count == 0 && setup.StatusText.Text == workspace.LastError,
                "A character disconnect without automatic recovery updates Settings quietly.");

            var failed = await StartManual("controller-failure.jsonl");
            const string failure = "The controller did not acknowledge the tap. Reconnect input controls.";
            workspace!.DisconnectRecoveryFixture(failure);
            check(failed.IsClosed, "A controller failure closes the failed input session.");
            check(notifications.SequenceEqual([(failure, F.ToolTipIcon.Warning)]),
                $"A controller failure emits one Windows warning (observed {notifications.Count}: {string.Join(", ", notifications)}).");
            check(setup.IsVisible, "A controller failure opens Settings.");
        }
        finally
        {
            foreach (var setup in host.setups.Values.ToArray()) setup.CloseForExit();
            Current = null;
        }
    }

    // Shares the existing runtime suite's isolated controller and synthetic clients.
    // Exercise the actual host, close handler, reopen path, and Exit button together.
    internal static void TestSettingsLifetime(W.Application app, string profile, string controller,
        DetectedClient client, IUserSettingsStore preferences, AppInputSession session, FloatingWorkspace workspace,
        Action<bool, string> check)
    {
        check(Current is null && SpellOverlayManagerWindow.CurrentManager is null && Backend.WaitForNativeShutdown().IsCompleted,
            "Settings lifetime fixture starts without a product host, spell manager, or native game controller.");
        int created = 0;
        using var host = new TeamBarApplication(app, (selectedProfile, selectedController) =>
        {
            created++;
            return new SetupWindow(selectedProfile, selectedController, () => new([client], []),
                reviewOnly: true, userSettings: preferences) { ShowActivated = false };
        });
        Current = host;
        try
        {
            host.ShowSetup(profile, controller);
            var setup = host.setups[Path.GetFullPath(profile)];
            nint teamBarWindow = new System.Windows.Interop.WindowInteropHelper(setup).Handle;
            host.overlayForegroundWindow = () => teamBarWindow;
            host.SetOverlayFocusPinning(true);
            workspace.TestOverlayPinningDuringRepeat(visible =>
            {
                host.overlayForegroundWindow = () => visible ? teamBarWindow : 0;
                host.RefreshOverlayTopmost();
            }, check);
            host.SetOverlayFocusPinning(false);
            bool closed = false;
            setup.Closed += (_, _) => closed = true;
            var footer = (W.FrameworkElement)setup.FindName("ApplicationLifetimeFooter");
            var exit = (C.Button)setup.FindName("ExitTeamBarButton");
            check(footer.IsVisible && exit.IsVisible && exit.IsEnabled,
                "Hosted settings expose the close-to-tray explanation and explicit Exit Team Bar action.");
            setup.Close();
            check(!closed && !setup.IsVisible && host.setups.Count == 1 && session.Ready
                && ReferenceEquals(AppInputSession.Current, session),
                "The actual settings close handler hides the window and preserves its active input runtime.");
            host.ShowSetup(profile, controller);
            check(created == 1 && ReferenceEquals(host.setups[Path.GetFullPath(profile)], setup) && setup.IsVisible,
                "Reopening hosted settings reuses the hidden window and its draft state.");
            // This suite uses an external input-free fixture controller, whose Dispose
            // joins synchronously. There is no native cleanup task to delay the click.
            exit.RaiseEvent(new W.RoutedEventArgs(C.Primitives.ButtonBase.ClickEvent));
            check(closed && host.setups.Count == 0 && session.IsClosed && AppInputSession.Current is null,
                "Clicking Exit Team Bar closes hosted settings and stops the application input runtime.");
        }
        finally
        {
            foreach (var setup in host.setups.Values.ToArray()) setup.CloseForExit();
            Current = null;
        }
    }
}
