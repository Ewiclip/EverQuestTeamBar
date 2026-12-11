using System.IO;
using System.IO.Compression;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Imaging;

// Exercise the exact public-release assembly, not a second build of its source.
// The only process/window started is an isolated checker fixture. No real game,
// application startup, input session or native hook is started.
internal static class Program
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly List<object> Checks = [];
    private static readonly Dictionary<string, string> NativeHashes = [];
    private static readonly Dictionary<string, int> BundledIconCounts = [];
    private static bool passed = true;
    private static bool isolatedFixtureRead;
    private static int fixtureProcessesStarted;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--reader-process-fixture"]) return ReaderProcessFixture.Run();
        bool readersOnly = args.Length == 3 && args[0] == "--reader-check-only";
        if (!readersOnly && args.Length != 2) { Console.Error.WriteLine("Usage: ReleaseInputCheck <payload-directory> <new-report.json> or --reader-check-only <assembly> <new-report.json>"); return 2; }
        string assemblyPath = Path.GetFullPath(readersOnly ? args[1] : Path.Combine(args[0], "TeamBar.dll"));
        string payload = Path.GetDirectoryName(assemblyPath)!, report = Path.GetFullPath(args[readersOnly ? 2 : 1]);
        if (File.Exists(report)) { Console.Error.WriteLine("Use a new compatibility report path."); return 2; }
        string? error = null;
        try
        {
            var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(assemblyPath);
            var metadata = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().ToDictionary(a => a.Key, a => a.Value);
            if (!readersOnly)
            {
                Check(metadata.GetValueOrDefault("TeamBarArtifactFlavor") == "team-bar", "Checks target an actual public release assembly.");
                CheckManaged(assembly);
            }
            string fixtures = report + ".fixtures";
            if (Directory.Exists(fixtures)) throw new IOException("Use a new compatibility fixture directory.");
            Directory.CreateDirectory(fixtures);
            if (!readersOnly)
            {
                CheckNative(payload, "TeamBridge.dll", metadata.GetValueOrDefault("NativeBridgeHash"), fixtures);
                CheckNative(payload, "TeamControllerHost.dll", metadata.GetValueOrDefault("NativeCollectorHash"), fixtures);
                CheckBundledIcons(assembly, fixtures);
            }
            CheckReaders(assembly, fixtures);
        }
        catch (Exception exception) { error = exception.ToString(); passed = false; }
        using (var output = new FileStream(report, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            JsonSerializer.Serialize(output, new
            {
                passed, assembly = assemblyPath,
                assemblySha256 = File.Exists(assemblyPath) ? Hash(assemblyPath) : null,
                nativeHashes = NativeHashes, bundledIconCounts = BundledIconCounts,
                checks = Checks, error, gameProcessesOpened = false, gameplayInput = false,
                isolatedFixtureProcessMemoryRead = isolatedFixtureRead, fixtureProcessesStarted, userSettingsChanged = false
            }, new JsonSerializerOptions { WriteIndented = true });
        if (!passed) { Console.Error.WriteLine(error ?? "Packaged input compatibility failed; see the report."); return 1; }
        Console.WriteLine(readersOnly ? "PASS production default readers open isolated custom-folder processes and preserve permission/channel guards; no real game input or memory." :
            "PASS packaged custom-folder input, native validators, built-in icons and production default reader paths; no real game input or memory.");
        return 0;
    }

    private static void CheckReaders(Assembly assembly, string fixtures)
    {
        const BindingFlags staticMembers = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var readerType = assembly.GetType("MemoryReader", throwOnError: true)!;
        var featureType = assembly.GetType("MemoryFeature", throwOnError: true)!;
        var accessType = assembly.GetType("TeamBar.GameDataAccess", throwOnError: true)!;
        var depotCapture = assembly.GetType("CollectionDepotDecoder", throwOnError: true)!.GetMethod("Capture", staticMembers)!;
        var identityLayout = assembly.GetType("IdentityResolver", throwOnError: true)!.GetMethod("FileLayout", staticMembers)!;
        var setEnabled = accessType.GetMethod("SetEnabled", staticMembers)!;
        var isEnabled = accessType.GetMethod("IsEnabled", staticMembers)!;
        var featureValues = Enum.GetValues(featureType).Cast<object>().ToArray();
        var previous = featureValues.ToDictionary(feature => feature, feature => (bool)isEnabled.Invoke(null, [feature])!);
        void Enable(object feature, bool enabled) => setEnabled.Invoke(null, [feature, enabled]);
        bool Reject(Func<object> create, string expected)
        {
            try { using var reader = (IDisposable)create(); return false; }
            catch (TargetInvocationException failure) when (failure.InnerException is InvalidDataException invalid)
            { return invalid.Message.Contains(expected, StringComparison.OrdinalIgnoreCase); }
        }
        static Exception? Failure(Action action)
        {
            try { action(); return null; }
            catch (Exception e)
            {
                while (e is TargetInvocationException { InnerException: { } inner }) e = inner;
                return e;
            }
        }
        try
        {
            foreach (var feature in featureValues) Enable(feature, true);
            for (int index = 1; index <= 2; index++)
            {
                string directory = Path.Combine(fixtures, index == 1 ? "Reader Custom Live \u6e38\u620f" : "Reader Another Live");
                using var fixture = ReaderProcessFixture.Start(directory);
                fixtureProcessesStarted++;
                string path = Path.Combine(directory, "eqgame.exe"), launcher = Path.Combine(directory, "LaunchPad.ini");
                Exception? DepotFailure() => Failure(() => depotCapture.Invoke(null,
                    [fixture.Id, fixture.StartTime.ToUniversalTime().Ticks, null]));
                foreach (var feature in featureValues)
                {
                    bool opened = false;
                    try
                    {
                        using var reader = (IDisposable)Construct(readerType, fixture.Id, feature);
                        string actual = (string)readerType.GetField("Path", Instance)!.GetValue(reader)!;
                        ulong image = (ulong)readerType.GetField("Base", Instance)!.GetValue(reader)!;
                        var magic = (byte[])readerType.GetMethod("Read", Instance)!.Invoke(reader, [image, 2])!;
                        isolatedFixtureRead = true;
                        long started = (long)readerType.GetField("StartedUtcTicks", Instance)!.GetValue(reader)!;
                        opened = string.Equals(Path.GetFullPath(actual), path, StringComparison.OrdinalIgnoreCase) &&
                            started == fixture.StartTime.ToUniversalTime().Ticks && magic.AsSpan().SequenceEqual("MZ"u8);
                    }
                    catch (TargetInvocationException failure) when (failure.InnerException is InvalidDataException) { }
                    Check(opened, $"Production {feature} default reader opens and reads custom-folder fixture {index}.");
                    Enable(feature, false);
                    Check(Reject(() => Construct(readerType, fixture.Id, feature), "is off"),
                        $"Disabled {feature} blocks default readers before accessing fixture {index}.");
                    Enable(feature, true);
                }
                // A real decoder must reach the fixture's unsupported code, not
                // a historical installation path. No fixture has game layouts.
                var expectedLayoutFailure = Failure(() => identityLayout.Invoke(null, [path]));
                var actualDepotFailure = DepotFailure();
                Check(expectedLayoutFailure is InvalidDataException && actualDepotFailure is InvalidDataException
                    && actualDepotFailure.Message == expectedLayoutFailure.Message,
                    $"Collection Depot follows custom-folder fixture {index} and rejects its unvalidated layout.");
                var collectionFeature = Enum.Parse(featureType, "DataCollection");
                Enable(collectionFeature, false);
                Check(DepotFailure() is InvalidDataException denied && denied.Message.Contains("is off", StringComparison.OrdinalIgnoreCase),
                    $"Disabled Data Collection blocks the Collection Depot capture entry point for fixture {index}.");
                Enable(collectionFeature, true);
                var spellFeature = Enum.Parse(featureType, "SpellBarData");
                string other = Path.Combine(directory, "Other Live", "eqgame.exe");
                Check(Reject(() => Construct(readerType, fixture.Id, other, spellFeature), "expected installed EQ"),
                    $"An explicit mismatched executable still rejects fixture {index}.");
                File.WriteAllText(launcher, "[Settings]\nid=eq\nappName=EverQuest\nenvironment=Beta\n");
                foreach (var feature in featureValues)
                    Check(Reject(() => Construct(readerType, fixture.Id, feature), "Live"),
                        $"Production {feature} rereads the channel and rejects a fixture switched to Beta.");
                Check(DepotFailure() is InvalidDataException beta && beta.Message.Contains("Live", StringComparison.OrdinalIgnoreCase),
                    $"Collection Depot capture rejects fixture {index} switched to Beta.");
                File.Delete(launcher);
                foreach (var feature in featureValues)
                    Check(Reject(() => Construct(readerType, fixture.Id, feature), "LaunchPad.ini"),
                        $"Production {feature} rejects missing launcher metadata for fixture {index}.");
                Check(DepotFailure() is InvalidDataException missing && missing.Message.Contains("LaunchPad.ini", StringComparison.OrdinalIgnoreCase),
                    $"Collection Depot capture rejects missing launcher metadata for fixture {index}.");
            }
        }
        finally { foreach (var entry in previous) Enable(entry.Key, entry.Value); }
    }

    private static void CheckManaged(Assembly assembly)
    {
        var identityType = assembly.GetType("CharacterIdentity", throwOnError: true)!;
        var clientType = assembly.GetType("DetectedClient", throwOnError: true)!;
        var optionType = assembly.GetType("TeamBar.ClientOption", throwOnError: true)!;
        var discoveryType = assembly.GetType("Discovery", throwOnError: true)!;
        object MakeClient(int pid, string path, string channel, bool assigned)
        {
            var character = Construct(identityType, "Fixture", 5, 130);
            var client = Construct(clientType, pid, 100L, (long)pid, 0, character, assigned, channel, new string('0', 64));
            clientType.GetProperty("ExecutablePath", Instance)!.SetValue(client, path);
            return client;
        }
        string drive = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows))!;
        object[] clients = [
            MakeClient(11, Path.Combine(drive, "Custom EverQuest", "eqgame.exe"), "Live", false),
            MakeClient(22, Path.Combine(drive, "Games", "Another Live", "eqgame.exe"), "Live", true),
            MakeClient(33, @"C:\EverQuest-Live\eqgame.exe", "Beta", false)
        ];
        for (int index = 0; index < clients.Length; index++)
        {
            bool eligible = index < 2;
            var option = Construct(optionType, clients[index], true);
            Check(Get<bool>(clients[index], "SupportsNativeInput") == eligible,
                eligible ? $"Custom Live folder {index + 1} supports the native sender." : "Beta remains excluded even at the original Live path.");
            Check(Get<bool>(option, "CanConnect") == eligible && Get<bool>(option, "Included") == eligible,
                eligible ? $"Custom Live folder {index + 1} stays selected for Connect hot keys." : "Beta cannot become a selected sender recipient.");
            if (eligible) Check(!Get<string>(option, "Details").Contains("Hotkeys unavailable", StringComparison.OrdinalIgnoreCase),
                $"Custom Live folder {index + 1} has no obsolete unavailable label.");
        }
        var array = Array.CreateInstance(clientType, clients.Length);
        for (int index = 0; index < clients.Length; index++) array.SetValue(clients[index], index);
        var discovery = Construct(discoveryType, array, Array.Empty<string>());
        var filtered = discoveryType.GetMethod("ForNativeInput", Instance)!.Invoke(discovery, null)!;
        var recipients = Get<Array>(filtered, "Clients");
        Check(recipients.Length == 2 && ReferenceEquals(recipients.GetValue(0), clients[0]) && ReferenceEquals(recipients.GetValue(1), clients[1]),
            "Sender discovery retains both custom Live folders and excludes Beta.");
    }

    private static object Construct(Type type, params object[] values) =>
        Activator.CreateInstance(type, Instance, binder: null, args: values, culture: null) ?? throw new InvalidOperationException("Cannot construct " + type.FullName);
    private static T Get<T>(object value, string name) => (T)(value.GetType().GetProperty(name, Instance)?.GetValue(value)
        ?? throw new InvalidOperationException("Missing release property " + name));
    private static void Check(bool condition, string name) { Checks.Add(new { name, passed = condition }); passed &= condition; }
    private static string Hash(string path) { using var stream = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(stream)); }

    private static void CheckBundledIcons(Assembly assembly, string fixtures)
    {
        using var resource = assembly.GetManifestResourceStream("TeamBar.EqIcons.zip");
        Check(resource is not null, "The release embeds its EQ icon pack.");
        if (resource is null) return;
        const BindingFlags staticMembers = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var artworkType = assembly.GetType("TeamBar.EqIconArtwork", throwOnError: true)!;
        var catalogType = assembly.GetType("TeamBar.EqIconCatalog", throwOnError: true)!;
        string missing = Path.Combine(fixtures, "Missing EverQuest installation");
        if (Directory.Exists(missing)) throw new IOException("The icon fixture must not have a local game directory.");
        var keysMethod = artworkType.GetMethod("Keys", Instance)!;
        var unbundled = Construct(artworkType, missing, false);
        Check(!((IEnumerable<string>)keysMethod.Invoke(unbundled, null)!).Any(),
            "No icons are supplied by the nonexistent local installation.");
        var artwork = Construct(artworkType, missing, true);
        Check(Get<string>(artwork, "GameDirectory") == missing,
            "Bundled artwork uses the explicit missing-folder fixture instead of discovering an installed game.");
        var keys = ((IEnumerable<string>)keysMethod.Invoke(artwork, null)!).ToArray();
        BundledIconCounts["items"] = keys.Count(key => key.StartsWith("eq:item:", StringComparison.Ordinal));
        BundledIconCounts["spells"] = keys.Count(key => key.StartsWith("eq:spell:", StringComparison.Ordinal));
        Check(BundledIconCounts["items"] > 10000 && BundledIconCounts["spells"] > 1000,
            "The release provides more than 10,000 item and 1,000 spell icon choices without an EQ folder.");
        var get = artworkType.GetMethod("Get", Instance, binder: null, types: [typeof(string)], modifiers: null)!;
        foreach (string key in new[] { "eq:item:584", "eq:spell:45" })
        {
            var image = get.Invoke(artwork, [key]) as BitmapSource;
            Check(image is { PixelWidth: 40, PixelHeight: 40 }, $"Bundled {key} renders a 40 by 40 icon without local artwork.");
        }
        using var archive = new ZipArchive(resource, ZipArchiveMode.Read);
        var names = archive.GetEntry("spell-names.tsv") ?? throw new InvalidDataException("The bundled spell-name index is missing.");
        using var namesReader = new StreamReader(names.Open());
        string? sampleName = null, sampleKey = null;
        var available = keys.ToHashSet(StringComparer.Ordinal);
        while (namesReader.ReadLine() is { } line)
        {
            int tab = line.IndexOf('\t');
            if (tab <= 0 || tab == line.Length - 1 || !int.TryParse(line.AsSpan(0, tab), out int id)) continue;
            string key = "eq:spell:" + id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!available.Contains(key)) continue;
            sampleName = line[(tab + 1)..]; sampleKey = key; break;
        }
        Check(sampleName is not null, "The bundled spell-name index names an available icon.");
        if (sampleName is null) return;
        var catalog = catalogType.GetMethod("Load", staticMembers)!.Invoke(null, [missing, keys, true])!;
        var matches = (System.Collections.IEnumerable)catalogType.GetMethod("Search", Instance)!.Invoke(catalog, [sampleName, "spell"])!;
        Check(matches.Cast<object>().Any(match => Get<string>(match, "Key") == sampleKey &&
                Get<string>(match, "Name").Equals(sampleName, StringComparison.OrdinalIgnoreCase)),
            "Spell names remain searchable using only the packaged icon index.");
    }

    private static void CheckNative(string payload, string name, string? expectedHash, string fixtures)
    {
        string path = Path.Combine(payload, name);
        NativeHashes[name] = Hash(path);
        Check(string.Equals(NativeHashes[name], expectedHash, StringComparison.OrdinalIgnoreCase), $"{name} matches the managed release's native inventory.");
        nint library = LoadLibraryExW(path, 0, 0x00000100 | 0x00001000); // DLL directory plus safe default directories.
        if (library == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Cannot inspect " + name);
        try
        {
            nint entry = GetProcAddress(library, "TeamBarSupportsLiveInstallation");
            Check(entry != 0, $"{name} exposes its production installation validator.");
            if (entry == 0) return;
            var accepts = Marshal.GetDelegateForFunctionPointer<ValidateInstallation>(entry);
            string folder = Directory.CreateDirectory(Path.Combine(fixtures, Path.GetFileNameWithoutExtension(name), "Custom Live \u6e38\u620f")).FullName;
            string second = Directory.CreateDirectory(Path.Combine(fixtures, Path.GetFileNameWithoutExtension(name), "Another Live")).FullName;
            const string live = "[Settings]\nappName=EverQuest\nid=eq\n";
            string executable = Path.Combine(folder, "eqgame.exe"), launcher = Path.Combine(folder, "LaunchPad.ini");
            string secondExecutable = Path.Combine(second, "eqgame.exe");
            File.WriteAllBytes(executable, []); File.WriteAllText(launcher, live);
            File.WriteAllBytes(secondExecutable, []); File.WriteAllText(Path.Combine(second, "LaunchPad.ini"), live + "environment=Live\n");
            Check(accepts(executable) == 1 && accepts(secondExecutable) == 1, $"{name} accepts two custom Live folders, including spaces and Unicode.");
            File.WriteAllText(launcher, live + "environment=Beta\n");
            Check(accepts(executable) == 0 && accepts(secondExecutable) == 1, $"{name} rereads the channel and rejects Beta without blocking another Live installation.");
            File.Delete(launcher);
            Check(accepts(executable) == 0, $"{name} rejects missing launcher metadata.");
            File.WriteAllText(launcher, live);
            string other = Path.Combine(folder, "other.exe"); File.WriteAllBytes(other, []);
            Check(accepts(other) == 0 && accepts(null) == 0, $"{name} rejects non-game and null executable paths.");
        }
        finally { FreeLibrary(library); }
    }
    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    private delegate int ValidateInstallation([MarshalAs(UnmanagedType.LPWStr)] string? executable);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint LoadLibraryExW(string path, nint file, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)] private static extern nint GetProcAddress(nint module, string name);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool FreeLibrary(nint module);
}
