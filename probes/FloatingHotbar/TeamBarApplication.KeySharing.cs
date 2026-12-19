using W = System.Windows;
using C = System.Windows.Controls;
using M = System.Windows.Media;

namespace TeamBar;

internal sealed partial class TeamBarApplication
{
    private KeySharing keySharing = new();
    private int shortcutGeneration, switchRequest;
    private W.Window? sharingIndicator;
    private readonly Queue<(AppInputSession Session, nint Window, int Generation, long Time, string Chord, ShortcutFocus Focus)> sharedKeys = new();
    private bool processingKeys;

    private void RefreshSharingIndicator()
    {
        RefreshCharacterIcons();
        if (!keyboardShortcutsEnabled || !keySharing.Enabled || !keySharing.ShowIndicator)
        {
            sharingIndicator?.Hide();
            return;
        }
        if (sharingIndicator == null)
        {
            var badge = new C.Border
            {
                CornerRadius = new(6), Padding = new(11, 5, 11, 5),
                Background = new M.SolidColorBrush(M.Color.FromRgb(22, 42, 49)),
                BorderBrush = M.Brushes.MediumAquamarine, BorderThickness = new(1),
                Child = new C.TextBlock { Text = "Key pass-through: enabled", Foreground = M.Brushes.Aquamarine,
                    FontWeight = W.FontWeights.SemiBold }
            };
            var window = new W.Window
            {
                Title = "Team Bar key pass-through", WindowStyle = W.WindowStyle.None,
                ResizeMode = W.ResizeMode.NoResize, AllowsTransparency = true, Background = M.Brushes.Transparent,
                SizeToContent = W.SizeToContent.WidthAndHeight, ShowActivated = false, ShowInTaskbar = false,
                Top = W.SystemParameters.WorkArea.Top + 12, Left = W.SystemParameters.WorkArea.Left + 12,
                Content = badge
            };
            badge.MouseLeftButtonDown += (_, _) => window.DragMove();
            window.Closing += (_, args) => { if (!disposed && !exiting) { args.Cancel = true; window.Hide(); } };
            window.Closed += (_, _) => sharingIndicator = null;
            sharingIndicator = window;
        }
        sharingIndicator.Topmost = OverlayTopmost;
        if (!sharingIndicator.IsVisible) sharingIndicator.Show();
    }

    private void ReportKey(string message)
    {
        if (disposed || exiting) return;
        foreach (var setup in setups.Values) setup.ShowKeyboardShortcutStatus(message);
    }

    private async Task SwitchCharacter(string action)
    {
        int request = ++switchRequest, generation = shortcutGeneration;
        var session = AppInputSession.Current;
        if (session == null) return;
        var target = KeySharing.FindCharacter(session.ShortcutClients, action);
        if (target == null) { ReportKey("Connect one verified EQ window for this character."); return; }
        nint original = Native.GetForegroundWindow();
        if (target.Window == original.ToInt64()) return;
        long started = Environment.TickCount64;
        try
        {
            var actual = await Task.Run(() => session.VerifyRecoveryClient(target));
            if (disposed || exiting || generation != shortcutGeneration || request != switchRequest ||
                original != Native.GetForegroundWindow() || Environment.TickCount64 - started > 1500 ||
                session != AppInputSession.Current || !session.Ready || EqUiInputPause.Active) return;
            if (!Identity.SameCharacterSession(target, actual) ||
                KeySharing.FindCharacter(session.ShortcutClients, action) is not { } latest ||
                !Identity.SameCharacterSession(latest, actual))
            { ReportKey("Character changed. Wait for the connection to refresh."); return; }
            ReportKey(GameViewWindows.FocusForPreviewClick((nint)actual.Window, actual.ProcessId)
                ? "Switched to " + actual.Character.Name
                : "Windows could not activate " + actual.Character.Name + ". Check for minimized windows or dialogs.");
        }
        catch (Exception error) when (GroupCommandRunner.ReadFailure(error)) { ReportKey(error.Message); }
    }

    private async Task ForwardKey(ShortcutBinding binding, ShortcutFocus focus)
    {
        if (AppInputSession.Current is not { Ready: true } current || sharedKeys.Count >= 16) return;
        sharedKeys.Enqueue((current, Native.GetForegroundWindow(), shortcutGeneration, Environment.TickCount64, binding.Chord, focus));
        if (processingKeys) return;
        processingKeys = true;
        try
        {
            while (sharedKeys.TryDequeue(out var press))
            {
                var session = press.Session;
                var roster = session.ShortcutClients.ToArray();
                var sharing = keySharing;
                bool Valid() => !disposed && !exiting && keyboardShortcutsEnabled && press.Generation == shortcutGeneration &&
                    Environment.TickCount64 - press.Time < 750 && !EqUiInputPause.Active &&
                    Native.GetForegroundWindow() == press.Window && session == AppInputSession.Current && session.Ready &&
                    GameDataAccess.IsEnabled(MemoryFeature.ScreenDetection) &&
                    roster.Length == session.ShortcutClients.Length &&
                    roster.All(c => session.ShortcutClients.Any(next => Identity.Same(c, next)));
                try
                {
                    if (!GameDataAccess.IsEnabled(MemoryFeature.ScreenDetection))
                    { ReportKey("Enable Screen Detection for pass-through chat protection."); continue; }
                    if (!Valid()) continue;
                    var plan = await Task.Run(() => sharing.Plan(roster, press.Window.ToInt64(), press.Chord, EqUiChatReader.ReadShortcutFocus, press.Focus));
                    if (!Valid()) continue;
                    if (plan.Taps.Length == 0) { ReportKey(plan.Status); continue; }
                    bool sent = await session.SendGroupStep(null, plan.Taps, Valid);
                    if (sent && session == AppInputSession.Current && press.Generation == shortcutGeneration)
                        FlashCharacterIcons(roster, press.Window, plan.Taps);
                    ReportKey(sent ? plan.Status : "Key skipped · sender busy or focus changed.");
                }
                catch (Exception error) when (GroupCommandRunner.ReadFailure(error))
                { ReportKey("Pass-through paused · " + error.Message); }
            }
        }
        finally { processingKeys = false; }
    }
}
