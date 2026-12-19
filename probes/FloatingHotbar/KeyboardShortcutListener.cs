using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace TeamBar;

internal sealed partial class KeyboardShortcutListener : IDisposable
{
    private sealed record Press(ShortcutBinding Binding, (int Scan, int Modifiers) Key, nint Foreground, Task<ShortcutFocus> AtPress, long Order)
    {
        internal Task<ShortcutFocus>? BeforeDispatch;
    }
    private readonly Func<nint, Task<ShortcutFocus>> readFocus;
    private readonly Func<ShortcutBinding, ShortcutFocus, bool> allowed;
    private readonly DispatcherTimer releaseTimer;
    private readonly HookCallback callback;
    private readonly Func<ShortcutBinding, nint, bool> eligible;
    private readonly Action<ShortcutBinding, ShortcutFocus> execute;
    private readonly Dictionary<int, Press> pressed = [];
    private Dictionary<(int Scan, int Modifiers), ShortcutBinding[]> bindings = [];
    private readonly List<(Press Press, long Deadline)> awaitingRelease = [];
    private long pressOrder;
    private nint hook;

    internal KeyboardShortcutListener(Dispatcher dispatcher, Func<ShortcutBinding, nint, bool> eligible,
        Action<ShortcutBinding, ShortcutFocus> execute, Func<nint, Task<ShortcutFocus>> readFocus,
        Func<ShortcutBinding, ShortcutFocus, bool> allowed)
    {
        this.readFocus = readFocus;
        this.allowed = allowed;
        this.eligible = eligible;
        this.execute = execute;
        releaseTimer = new(DispatcherPriority.Input, dispatcher) { Interval = TimeSpan.FromMilliseconds(20) };
        releaseTimer.Tick += (_, _) => DispatchReleased(Native.GetForegroundWindow(), Modifiers());
        callback = OnKeyboard;
    }

    private static Dictionary<(int Scan, int Modifiers), ShortcutBinding[]> Index(ShortcutBinding[] choices) =>
        choices.GroupBy(binding =>
        {
            var chord = SpellOverlayKey.Parse(binding.Chord);
            return (chord.Scan, chord.Modifiers);
        }).ToDictionary(group => group.Key, group => group.ToArray());

    internal void Configure(ShortcutBinding[] choices)
    {
        var next = Index(choices);
        if (next.Count > 0 && hook == 0)
        {
            hook = SetWindowsHookExW(13, callback, GetModuleHandleW(null), 0);
            if (hook == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not start keyboard shortcuts.");
        }
        bindings = next;
        pressed.Clear();
        ClearPending();
        if (next.Count == 0 && pressed.Count == 0) Unhook();
    }

    private nint OnKeyboard(int code, nint message, nint data)
    {
        if (code == 0)
        {
            var key = Marshal.PtrToStructure<KeyEvent>(data);
            Observe(key, Native.GetForegroundWindow(), Modifiers(), Down);
        }
        // Never consume the key. EQ must receive both edges, including Shift+F in chat.
        return CallNextHookEx(0, code, message, data);
    }

    private void Observe(KeyEvent key, nint foreground, int modifiers, Func<int, bool> down)
    {
        if ((key.Flags & 0x12) != 0) return; // Ignore injected input.
        int scan = (int)key.Scan | ((key.Flags & 1) == 0 ? 0 : 0x80);
        if ((key.Flags & 0x80) != 0)
        {
            if (pressed.Remove(scan, out var press) && press.Foreground == foreground && awaitingRelease.Count < 32)
            {
                // Typing can overlap. The later letter may be released first.
                int index = awaitingRelease.FindIndex(item => item.Press.Order > press.Order);
                awaitingRelease.Insert(index < 0 ? awaitingRelease.Count : index, (press, Environment.TickCount64 + 3000));
                releaseTimer.Start();
            }
            return;
        }
        // Enter and Escape can dismiss chat before a pending focus read completes.
        // Never carry an earlier chord across that text-entry boundary.
        if (scan is 0x1c or 0x9c or 0x01 && !down((int)key.VirtualKey))
        {
            pressed.Clear();
            ClearPending();
        }
        if (pressed.ContainsKey(scan) || !bindings.TryGetValue((scan, modifiers), out var matches) ||
            down(0x5b) || down(0x5c) || down((int)key.VirtualKey)) return;
        var selected = KeySharing.Select(matches, candidate => eligible(candidate, foreground));
        // Start the check on key-down. Never wait for a game read in the keyboard hook.
        if (selected is not null) pressed.Add(scan, new(selected, (scan, modifiers), foreground, readFocus(foreground), ++pressOrder));
    }

    private void DispatchReleased(nint foreground, int modifiers)
    {
        if (awaitingRelease.Count == 0) { ClearPending(); return; }
        var pending = awaitingRelease[0];
        var press = pending.Press;
        if (Environment.TickCount64 >= pending.Deadline || press.Foreground != foreground ||
            !bindings.TryGetValue(press.Key, out var current) ||
            !current.Contains(press.Binding))
        { awaitingRelease.RemoveAt(0); return; }
        if (!press.AtPress.IsCompleted) return;
        if (!press.AtPress.IsCompletedSuccessfully) { awaitingRelease.RemoveAt(0); return; }
        var focus = press.AtPress.Result;
        var binding = press.Binding;
        if (focus == ShortcutFocus.Chat && !allowed(binding, focus))
        {
            // A gameplay shortcut such as Shift+F is inactive in chat. Share
            // the letter if its chord is included, without executing Follow.
            var forward = current.FirstOrDefault(b => KeyboardShortcuts.IsForward(b.Action));
            if (forward == null) { awaitingRelease.RemoveAt(0); return; }
            binding = forward;
        }
        if (!eligible(binding, press.Foreground) || !allowed(binding, focus))
        { awaitingRelease.RemoveAt(0); return; }
        if (focus == ShortcutFocus.Chat && KeyboardShortcuts.IsForward(binding.Action) &&
            pressed.Values.Any(earlier => earlier.Order < press.Order && earlier.Foreground == foreground &&
                (!earlier.AtPress.IsCompleted || earlier.AtPress.IsCompletedSuccessfully && earlier.AtPress.Result == ShortcutFocus.Chat)))
            return;
        // The existing game sender needs physically neutral modifiers. Wait for
        // release so a trigger chord cannot alter the mapped key in the game.
        if ((KeyboardShortcuts.IsForward(binding.Action) || KeyboardShortcuts.IsButton(binding.Action) || GroupCommand.FromTrigger(binding.Action) != null)
            && modifiers != 0) { press.BeforeDispatch = null; return; }
        // Chat might also have opened while the chord was held. Recheck after
        // the modifier wait, without blocking the dispatcher or reordering taps.
        press.BeforeDispatch ??= readFocus(foreground);
        if (!press.BeforeDispatch.IsCompleted) return;
        awaitingRelease.RemoveAt(0);
        if (press.BeforeDispatch.IsCompletedSuccessfully && press.BeforeDispatch.Result == focus)
            execute(binding, focus);
    }

    private void ClearPending()
    {
        awaitingRelease.Clear();
        releaseTimer.Stop();
        if (bindings.Count == 0 && pressed.Count == 0) Unhook();
    }

    private void Unhook()
    {
        if (hook != 0) UnhookWindowsHookEx(hook);
        hook = 0;
    }

    public void Dispose()
    {
        ClearPending();
        pressed.Clear();
        Unhook();
    }

    private static bool Down(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;
    private static int Modifiers() => (Down(0x10) ? 1 : 0) | (Down(0x11) ? 2 : 0) | (Down(0x12) ? 4 : 0);
    [StructLayout(LayoutKind.Sequential)]
    private struct KeyEvent { internal uint VirtualKey, Scan, Flags, Time; internal nuint ExtraInfo; }
    private delegate nint HookCallback(int code, nint message, nint data);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowsHookExW(int type, HookCallback callback, nint module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);
}
