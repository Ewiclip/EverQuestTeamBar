using W = System.Windows;

namespace TeamBar;

internal sealed partial class TeamBarApplication
{
    internal static void RunCollectorStartupTests(string output)
    {
        if (File.Exists(output)) throw new IOException("Use a new collector-startup output.");
        using var permissions = GameDataAccess.FixtureScope(false);
        var app = new W.Application { ShutdownMode = W.ShutdownMode.OnExplicitShutdown };
        var passed = new List<string>(); Exception? failure = null;
        void Check(bool condition, string name)
        { if (!condition) throw new InvalidOperationException(name); passed.Add(name); }
        app.Startup += async (_, _) =>
        {
            var settings = new MemoryUserSettingsStore(new() { EnableDataCollection = true });
            int created = 0, closed = 0, setupsCreated = 0;
            using var host = new TeamBarApplication(app, (file, controller) =>
            {
                setupsCreated++;
                return new SetupWindow(file, controller, () => new([], []), reviewOnly: true,
                    userSettings: settings, windowProvider: () => []) { ShowActivated = false };
            }, settings, collectorFactory: () =>
            {
                created++;
                // Preview collectors cannot enumerate game processes, open contribution
                // settings/credentials, or upload; lifecycle uses the actual host path.
                var collector = new ItemCollectorWindow(reviewOnly: true);
                collector.Closed += (_, _) => closed++;
                return collector;
            });
            Current = host;
            // The test owns application shutdown, including empty-roster transitions.
            host.idleShutdownPending = true;
            host.profile = Path.Combine(AppContext.BaseDirectory, "team.json");
            host.controller = Path.Combine(AppContext.BaseDirectory, "fixture-controller.exe");
            try
            {
                await host.RestoreDataCollection();
                Check(created == 0 && host.collector is null && setupsCreated == 0,
                    "Startup with Data Collection disabled creates no collector or Settings window.");

                GameDataAccess.Initialize(settings);
                await host.RestoreDataCollection();
                var original = host.collector;
                Check(created == 1 && original is { IsVisible: false } && setupsCreated == 0 && !host.IsIdle,
                    "An enabled startup creates a hidden app-owned collector without opening Settings and keeps the app alive.");
                await host.RestoreDataCollection();
                Check(created == 1 && ReferenceEquals(original, host.collector),
                    "Repeated startup restoration reuses the same collector.");

                host.ShowData();
                var setup = host.setups[Path.GetFullPath(host.profile!)];
                Check(created == 1 && ReferenceEquals(original, host.collector) && original!.Content is null
                    && setup.DataSettingsHost.Content is not null && setup.DataCollectionTab.IsChecked == true,
                    "Opening Data Collection attaches the existing background collector to Settings.");
                setup.Close();
                Check(!setup.IsVisible && closed == 0 && ReferenceEquals(original, host.collector),
                    "Closing Settings to the tray preserves the background collection session.");
                host.ShowData();
                Check(created == 1 && setupsCreated == 1 && ReferenceEquals(original, host.collector),
                    "Reopening Data Collection reuses both the settings view and collector.");

                GameDataAccess.SetEnabled(MemoryFeature.DataCollection, false);
                await host.MemoryPreferenceChanged(MemoryFeature.DataCollection, false);
                Check(closed == 1 && host.collector is null && setup.DataSettingsHost.Content is null,
                    "Disabling Data Collection closes its runtime and detaches its settings view.");
                await host.RestoreDataCollection();
                Check(created == 1, "A disabled collector does not restart on later startup restoration.");

                bool hotKeysSelected = setup.HotKeysTab.IsChecked == true;
                GameDataAccess.SetEnabled(MemoryFeature.DataCollection, true);
                await host.MemoryPreferenceChanged(MemoryFeature.DataCollection, true);
                var resumed = host.collector;
                Check(created == 2 && resumed is { IsVisible: false } && !ReferenceEquals(original, resumed)
                    && setup.DataSettingsHost.Content is null && setup.HotKeysTab.IsChecked == hotKeysSelected,
                    "Enabling Data Collection starts a fresh hidden collector without switching Settings tabs.");
                await host.MemoryPreferenceChanged(MemoryFeature.DataCollection, true);
                Check(created == 2 && ReferenceEquals(resumed, host.collector),
                    "Repeated enabled notifications preserve the active collector.");

                host.exiting = true;
                resumed!.Close();
                await host.RestoreDataCollection();
                Check(created == 2 && host.collector is null,
                    "A queued startup cannot create another collector after exit begins.");
                host.exiting = false;
                await host.RestoreDataCollection();
                Check(created == 3 && host.collector is not null,
                    "A cancelled exit can restore enabled collection.");
                await host.Exit();
                Check(closed == 3 && host.collector is null && host.setups.Count == 0,
                    "Exit closes the background collector and Settings together.");
                Check(ContributionLifetime.Shared.Completion.IsCompleted && !GameDataAccess.IsEnabled(MemoryFeature.ScreenDetection)
                    && !GameDataAccess.IsEnabled(MemoryFeature.SpellBarData),
                    "Startup fixtures never open an uploader or enable unrelated reading permissions.");
                CollectorFormat.WriteNew(output, new { passed = true, checks = passed });
            }
            catch (Exception error) { failure = error; }
            finally
            {
                host.exiting = true;
                foreach (var setup in host.setups.Values.ToArray()) setup.CloseForExit();
                host.collector?.Close();
                Current = null;
                app.Shutdown();
            }
        };
        app.Run();
        if (failure is not null) throw new InvalidOperationException("Collector startup test failed.", failure);
    }
}
