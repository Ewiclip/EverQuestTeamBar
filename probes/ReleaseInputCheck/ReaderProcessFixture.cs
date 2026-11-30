using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

// A disposable process with only a game-shaped window and PE image. It never
// loads a game, native sender, application settings or keyboard/mouse hooks.
internal sealed class ReaderProcessFixture : IDisposable
{
    private readonly Process process;
    private ReaderProcessFixture(Process process) { this.process = process; }
    internal int Id => process.Id;
    internal DateTime StartTime => process.StartTime;
    internal static ReaderProcessFixture Start(string directory)
    {
        Directory.CreateDirectory(directory);
        string source = AppContext.BaseDirectory;
        foreach (string name in new[] { "ReleaseInputCheck.dll", "ReleaseInputCheck.deps.json", "ReleaseInputCheck.runtimeconfig.json" })
            File.Copy(Path.Combine(source, name), Path.Combine(directory, name));
        string executable = Path.Combine(directory, "eqgame.exe");
        File.Copy(Path.Combine(source, "ReleaseInputCheck.exe"), executable);
        File.WriteAllText(Path.Combine(directory, "LaunchPad.ini"), "[Settings]\nid=eq\nappName=EverQuest\n");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = directory };
        start.ArgumentList.Add("--reader-process-fixture");
        // The checker may use a private SDK rather than the registered runtime.
        string dotnet = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "../../.."));
        start.Environment["DOTNET_ROOT"] = dotnet;
        start.Environment["DOTNET_ROOT_X64"] = dotnet;
        var process = Process.Start(start) ?? throw new IOException("Cannot start the reader fixture.");
        var result = new ReaderProcessFixture(process);
        try
        {
            string? ready = process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            if (ready != "READER_FIXTURE_READY") throw new IOException("The reader fixture failed to initialize: " +
                (process.HasExited ? process.StandardError.ReadToEnd() : ready));
            process.Refresh();
            if (process.MainWindowHandle == 0) throw new IOException("The reader fixture has no discoverable window.");
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    public void Dispose()
    {
        try
        {
            if (!process.HasExited)
            {
                try { process.StandardInput.WriteLine("stop"); process.StandardInput.Close(); }
                catch (IOException) { }
                if (!process.WaitForExit(3000)) { process.Kill(); process.WaitForExit(3000); }
            }
        }
        finally { process.Dispose(); }
    }

    internal static int Run()
    {
        const string className = "_EverQuestwndclass";
        var procedure = new WindowProcedure(DefWindowProcW);
        nint instance = GetModuleHandleW(null), window = 0;
        var windowClass = new WindowClass { Size = (uint)Marshal.SizeOf<WindowClass>(), Instance = instance,
            Procedure = Marshal.GetFunctionPointerForDelegate(procedure), ClassName = className };
        if (RegisterClassExW(ref windowClass) == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            // Visible to process/window discovery, entirely offscreen and never
            // activated. No input is posted or dispatched to this fixture.
            window = CreateWindowExW(0x08000080, className, "Team Bar reader fixture", 0x10cf0000,
                -32000, -32000, 32, 32, 0, 0, instance, 0);
            if (window == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            Console.WriteLine("READER_FIXTURE_READY");
            Console.Out.Flush();
            var stop = Task.Run(() => Console.In.ReadLine());
            var lifetime = Stopwatch.StartNew();
            while (!stop.IsCompleted && lifetime.Elapsed < TimeSpan.FromSeconds(30) && IsWindow(window))
            {
                while (PeekMessageW(out var message, 0, 0, 0, 1))
                {
                    if (message.Id == 0x0012) return 0;
                    TranslateMessage(ref message); DispatchMessageW(ref message);
                }
                Thread.Sleep(10);
            }
            return 0;
        }
        finally
        {
            if (window != 0 && IsWindow(window)) DestroyWindow(window);
            UnregisterClassW(className, instance);
            GC.KeepAlive(procedure);
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint WindowProcedure(nint window, uint message, nint wParam, nint lParam);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        internal uint Size, Style;
        internal nint Procedure;
        internal int ClassExtra, WindowExtra;
        internal nint Instance, Icon, Cursor, Background;
        internal string? MenuName, ClassName;
        internal nint SmallIcon;
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativeMessage
    {
        internal nint Window;
        internal uint Id;
        internal nuint WParam;
        internal nint LParam;
        internal uint Time;
        internal int X, Y;
        internal uint Private;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassExW(ref WindowClass definition);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnregisterClassW(string name, nint instance);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowExW(uint extendedStyle, string className, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint DefWindowProcW(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PeekMessageW(out NativeMessage message, nint window, uint first, uint last, uint remove);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool TranslateMessage(ref NativeMessage message);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint DispatchMessageW(ref NativeMessage message);
}
