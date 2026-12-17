using System.ComponentModel;
using System.Runtime.InteropServices;

namespace TeamBar;

// Foreground input only, for an explicit Apply request. Hooks distinguish this
// operation's marked input from user input and other automation. The native
// sender/repeat and screen-promotion leases are owned by the caller.
internal sealed class EqUiChatInput : EqUiLayoutCommand.ITransport
{
    private const nuint Marker = 0x54424c59;
    private readonly DetectedClient client;
    private readonly EqUiChatReader reader;
    private readonly Func<bool> stillAllowed;
    private readonly Hook keyboardCallback, mouseCallback;
    private nint keyboardHook, mouseHook;
    private readonly ManualResetEventSlim hookReady = new();
    private Thread? hookThread;
    private uint hookThreadId;
    private Exception? hookFailure;
    private readonly nint originalForeground;
    private readonly GameSession? originalGame;
    private readonly Rect clientBounds;
    private readonly Point clientOrigin;
    private readonly Point originalCursor;
    private readonly nint keyboardLayout;
    private long inputVersion;
    private EqUiLayoutCommand.State? last;
    private bool movedCursor;
    private volatile bool disposed;
    private Point movedPoint;
    private readonly HashSet<ushort> heldScans = [];
    private bool heldMouse;
    public bool SubmissionStarted { get; private set; }

    internal EqUiChatInput(DetectedClient selected, Func<bool> allowed, nint expectedForeground = 0, uint? expectedInputStamp = null)
    {
        client = selected; stillAllowed = allowed;
        var inputStamp = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        if (!GetLastInputInfo(ref inputStamp)) throw new Win32Exception();
        originalForeground = GetForegroundWindow();
        if (expectedForeground != 0 && originalForeground != expectedForeground ||
            expectedInputStamp is { } stamp && inputStamp.Time != stamp)
            throw new InvalidDataException("Focus or input changed before the EQ command could start.");
        if (originalForeground != (nint)client.Window && ClientSessions.IsEverQuestWindow(originalForeground))
        {
            try
            {
                GetWindowThreadProcessId(originalForeground, out uint previousPid);
                var previous = ClientSessions.ReadWindow(checked((int)previousPid));
                if (previous.Window == originalForeground.ToInt64()) originalGame = previous;
            }
            catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException
                or InvalidOperationException or ArgumentException or Win32Exception) { }
        }
        if (!GameViewWindows.Available((nint)client.Window, client.ProcessId)
            || !GetClientRect((nint)client.Window, out clientBounds))
            throw new InvalidDataException("Restore the selected EQ window before sending the command.");
        var origin = new Point();
        if (!ClientToScreen((nint)client.Window, ref origin) || !GetCursorPos(out originalCursor)) throw new Win32Exception();
        clientOrigin = origin;
        uint thread = GetWindowThreadProcessId((nint)client.Window, out uint pid);
        if (pid != client.ProcessId || thread == 0) throw new InvalidDataException("The selected game window changed.");
        keyboardLayout = GetKeyboardLayout(thread);
        reader = new(selected);
        keyboardCallback = (code, message, data) =>
        {
            if (code >= 0 && Marshal.PtrToStructure<KeyboardHookData>(data).ExtraInfo != Marker) Interlocked.Increment(ref inputVersion);
            return CallNextHookEx(0, code, message, data);
        };
        mouseCallback = (code, message, data) =>
        {
            if (code >= 0 && Marshal.PtrToStructure<MouseHookData>(data).ExtraInfo != Marker) Interlocked.Increment(ref inputVersion);
            return CallNextHookEx(0, code, message, data);
        };
        try
        {
            hookThread = new Thread(PumpHooks) { IsBackground = true, Name = "Team Bar UI layout input guard" };
            hookThread.Start();
            if (!hookReady.Wait(TimeSpan.FromSeconds(2))) throw new InvalidOperationException("The EQ input guard did not start in time.");
            if (hookFailure is { } failure) throw new InvalidOperationException("Could not check for user input during EQ chat entry.", failure);
            var latest = new LastInput { Size = inputStamp.Size };
            if (!GetLastInputInfo(ref latest)) throw new Win32Exception();
            if (latest.Time != inputStamp.Time) Interlocked.Increment(ref inputVersion);
        }
        catch { Dispose(); throw; }
    }

    public async ValueTask<EqUiLayoutCommand.State> ReadAsync(ulong? input, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var snapshot = await Task.Run(() => reader.Read(input), cancellation);
        cancellation.ThrowIfCancellationRequested();
        var state = new EqUiLayoutCommand.State(snapshot.Client, GetForegroundWindow(), Available(), AnyHeld(),
            Interlocked.Read(ref inputVersion), snapshot.Focus, snapshot.OtherTextInputFocused, snapshot.HasDraft, snapshot.Input);
        last = state;
        return state;
    }

    public ValueTask<bool> ActivateAsync(EqUiLayoutCommand.State previous, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!Available() || AnyHeld() || Interlocked.Read(ref inputVersion) != previous.InputVersion
            || GetForegroundWindow() != previous.Foreground || previous.Foreground != originalForeground)
            return ValueTask.FromResult(false);
        return ValueTask.FromResult(GameViewWindows.FocusForPreviewClick((nint)client.Window, client.ProcessId));
    }

    public async ValueTask FocusAsync(EqUiLayoutCommand.State previous, CancellationToken cancellation)
    {
        Check(cancellation);
        var current = reader.Read(previous.Input.Address);
        if (current.Input != previous.Input || current.HasDraft || current.OtherTextInputFocused)
            throw new InvalidDataException("The empty chat input moved or changed before it could be focused.");
        var input = current.Input;
        var point = new Point { X = input.Left + (input.Right - input.Left) / 2, Y = input.Top + (input.Bottom - input.Top) / 2 };
        if (point.X < 0 || point.Y < 0 || point.X >= clientBounds.Right || point.Y >= clientBounds.Bottom
            || !ClientToScreen((nint)client.Window, ref point) || !VisibleAt(point))
            throw new InvalidDataException("The empty EQ chat input is offscreen or covered. Bring that game window fully onscreen before sending the command.");
        MovePointer(point);
        movedCursor = true; movedPoint = point;
        await Task.Delay(25, cancellation);
        Check(cancellation);
        if (!GetCursorPos(out var actual) || Math.Abs(actual.X - point.X) > 1 || Math.Abs(actual.Y - point.Y) > 1
            || actual.X < input.Left + clientOrigin.X || actual.X >= input.Right + clientOrigin.X
            || actual.Y < input.Top + clientOrigin.Y || actual.Y >= input.Bottom + clientOrigin.Y || !VisibleAt(actual))
            throw new InvalidDataException("The pointer or visible chat input changed before it could be focused.");
        movedPoint = actual;
        bool hovered = false;
        for (int attempt = 0; attempt < 25; attempt++)
        {
            Check(cancellation);
            if (!GetCursorPos(out var latest) || latest != actual || !VisibleAt(latest))
                throw new InvalidDataException("The pointer or game window changed before the chat click.");
            if (reader.IsHovered(input.Address, actual.X - clientOrigin.X, actual.Y - clientOrigin.Y))
            { hovered = true; break; }
            await Task.Delay(20, cancellation);
        }
        if (!hovered) throw new InvalidDataException("Another EQ window covers the empty chat input, or EQ has not confirmed its position. Move that window away and try again.");
        var beforeClick = reader.Read(input.Address);
        if (beforeClick.Input != input || beforeClick.HasDraft || beforeClick.OtherTextInputFocused)
            throw new InvalidDataException("The empty chat input changed before clicking.");
        Check(cancellation);
        if (!reader.IsHovered(input.Address, actual.X - clientOrigin.X, actual.Y - clientOrigin.Y))
            throw new InvalidDataException("The visible chat input changed before clicking.");
        try
        {
            Mouse(2); heldMouse = true;
            await Task.Delay(35, cancellation);
        }
        finally { if (heldMouse) { Mouse(4); heldMouse = false; } }
    }

    public async ValueTask CharacterAsync(char value, CancellationToken cancellation)
    {
        Check(cancellation);
        ConfirmLastInput();
        if (value is < ' ' or > '~') throw new InvalidDataException("The generated command contains an unsupported character.");
        short key = VkKeyScanExW(value, keyboardLayout);
        if (key == -1 || ((key >> 8) & ~1) != 0)
            throw new InvalidDataException("The active keyboard layout cannot enter this command safely.");
        bool shift = (key & 0x100) != 0;
        if (char.IsAsciiLetter(value) && (GetKeyState(0x14) & 1) != 0) shift = !shift;
        uint mapped = MapVirtualKeyExW((uint)(key & 0xff), 4, keyboardLayout);
        if (mapped == 0 || mapped > ushort.MaxValue) throw new InvalidDataException("The generated command key has no safe keyboard mapping.");
        await KeyAsync((ushort)mapped, shift, cancellation);
    }

    public async ValueTask SubmitAsync(CancellationToken cancellation)
    {
        Check(cancellation);
        ConfirmLastInput();
        try
        {
            Press(0x1c);
            SubmissionStarted = true;
            // Once Return has been accepted by Windows, cancellation cannot
            // honestly claim that nothing was submitted. Never replay it.
            await Task.Delay(45);
        }
        finally { Release(0x1c); }
    }

    private async ValueTask KeyAsync(ushort scan, bool shift, CancellationToken cancellation)
    {
        try
        {
            if (shift) Press(0x2a);
            Press(scan);
            // EQ polls ordinary scan keys. A held interval plus exact readback
            // avoids assuming that back-to-back down/up was ever consumed.
            await Task.Delay(45, cancellation);
        }
        finally
        {
            Release(scan);
            if (shift) Release(0x2a);
        }
    }

    public ValueTask DelayAsync(CancellationToken cancellation) => new(Task.Delay(20, cancellation));

    public async ValueTask<EqUiLayoutCommand.Completion> CompleteAsync(CancellationToken cancellation)
    {
        // Let our final key-up and optional cursor restoration pass through
        // Windows before taking the baseline for a subsequent recipient.
        await Task.Delay(20);
        var before = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        if (!GetLastInputInfo(ref before)) return new(false, null);
        var current = await Task.Run(reader.VerifyClient);
        var after = new LastInput { Size = before.Size };
        if (!GetLastInputInfo(ref after)) return new(false, null);
        bool safe = !cancellation.IsCancellationRequested && Interlocked.Read(ref inputVersion) == 0
            && before.Time == after.Time && Available() && !AnyHeld() && Identity.Same(client, current)
            && GetForegroundWindow() == originalForeground;
        // The original foreground's HWND must still belong to the captured
        // process/session; a recycled handle is not a successful restoration.
        if (safe && originalGame is { } original)
        {
            var restored = ClientSessions.ReadWindow(original.ProcessId);
            safe = restored.Window == original.Window && restored.StartedUtcTicks == original.StartedUtcTicks
                && restored.Installation?.Executable == original.Installation?.Executable;
        }
        else if (safe && originalForeground != (nint)client.Window)
            safe = GetWindowThreadProcessId(originalForeground, out uint pid) != 0 && pid == Environment.ProcessId;
        return new(safe, after.Time);
    }

    private void ConfirmLastInput()
    {
        var prior = last ?? throw new InvalidOperationException("Chat input has not been verified.");
        var current = reader.Read(prior.Input.Address);
        if (!Identity.Same(client, current.Client) || current.Focus != prior.Input.Address
            || current.Input.Text != prior.Input.Text || current.Input != prior.Input)
            throw new InvalidDataException("EQ chat focus, contents or geometry changed before the next key.");
        Check(CancellationToken.None);
    }

    private void Check(CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!Available() || GetForegroundWindow() != (nint)client.Window || Interlocked.Read(ref inputVersion) != 0 || AnyHeld())
            throw new InvalidDataException("Input, focus or window geometry changed. The EQ command was stopped.");
    }

    private bool Available()
    {
        if (disposed || hookThread?.IsAlive != true || hookFailure is not null || !stillAllowed()
            || Interlocked.Read(ref inputVersion) != 0 || !GameViewWindows.Available((nint)client.Window, client.ProcessId)
            || !GetClientRect((nint)client.Window, out var bounds) || bounds != clientBounds) return false;
        var origin = new Point();
        uint thread = GetWindowThreadProcessId((nint)client.Window, out uint pid);
        return pid == client.ProcessId && ClientToScreen((nint)client.Window, ref origin) && origin == clientOrigin
            && GetKeyboardLayout(thread) == keyboardLayout;
    }

    private bool VisibleAt(Point point)
    {
        nint hit = WindowFromPoint(point);
        return hit != 0 && GetAncestor(hit, 2) == (nint)client.Window && MonitorFromPoint(point, 0) != 0;
    }

    internal static bool AnyHeld()
    {
        for (int key = 1; key < 256; key++) if ((GetAsyncKeyState(key) & 0x8000) != 0) return true;
        return false;
    }

    private void Press(ushort scan)
    {
        heldScans.Add(scan);
        Send(new Input { Type = 1, Data = new InputUnion { Keyboard = new KeyboardInput
        { Scan = (ushort)(scan & 0xff), Flags = 8u | ((scan & 0xff00) != 0 ? 1u : 0), ExtraInfo = Marker } } });
    }
    private void Release(ushort scan)
    {
        if (!heldScans.Contains(scan)) return;
        Send(new Input { Type = 1, Data = new InputUnion { Keyboard = new KeyboardInput
        { Scan = (ushort)(scan & 0xff), Flags = 10u | ((scan & 0xff00) != 0 ? 1u : 0), ExtraInfo = Marker } } });
        heldScans.Remove(scan);
    }
    private static void Mouse(uint flags) => Send(new Input { Data = new InputUnion { Mouse = new MouseInput { Flags = flags, ExtraInfo = Marker } } });
    private static void MovePointer(Point point)
    {
        int left = GetSystemMetrics(76), top = GetSystemMetrics(77), width = GetSystemMetrics(78), height = GetSystemMetrics(79);
        if (width < 2 || height < 2 || point.X < left || point.X >= left + width || point.Y < top || point.Y >= top + height)
            throw new InvalidDataException("The chat input is outside the desktop.");
        Send(new Input { Data = new InputUnion { Mouse = new MouseInput
        { X = Math.Clamp((int)Math.Floor((point.X - left + 0.5) * 65536.0 / width), 0, 65535),
            Y = Math.Clamp((int)Math.Floor((point.Y - top + 0.5) * 65536.0 / height), 0, 65535),
            Flags = 0xc001, ExtraInfo = Marker } } });
    }
    private static void Send(Input value)
    {
        if (SendInput(1, [value], Marshal.SizeOf<Input>()) != 1) throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows refused UI-layout input.");
    }

    public void RestoreFocusIfOwned()
    {
        if (disposed || Interlocked.Read(ref inputVersion) != 0 || GetForegroundWindow() != (nint)client.Window) return;
        if (movedCursor && GetCursorPos(out var current) && current == movedPoint)
        {
            try { MovePointer(originalCursor); } catch (Exception error) when (error is InvalidDataException or Win32Exception) { }
            movedCursor = false;
        }
        // Only restore the Team Bar window which owned the Apply click. Never
        // override a later user focus choice or activate an unrelated process.
        if (originalForeground != 0 && originalForeground != (nint)client.Window
            && GetWindowThreadProcessId(originalForeground, out uint pid) != 0 && pid == Environment.ProcessId)
            GameViewWindows.TryFocus(originalForeground);
        else if (originalGame is { } previous)
        {
            try
            {
                var priorSession = ClientSessions.ReadWindow(previous.ProcessId);
                if (priorSession.Window == previous.Window && priorSession.StartedUtcTicks == previous.StartedUtcTicks
                    && priorSession.Installation?.Executable == previous.Installation?.Executable)
                    GameViewWindows.FocusForPreviewClick((nint)priorSession.Window, priorSession.ProcessId);
            }
            catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException
                or InvalidOperationException or ArgumentException or Win32Exception) { }
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (ushort scan in heldScans.ToArray()) { try { Release(scan); } catch (Win32Exception) { } }
        if (heldMouse) { try { Mouse(4); } catch (Win32Exception) { } heldMouse = false; }
        if (hookThreadId != 0) PostThreadMessageW(hookThreadId, 0x12, 0, 0);
        if (hookThread is { } thread && thread != Thread.CurrentThread && thread.Join(1000)) hookReady.Dispose();
        reader.Dispose();
        GC.KeepAlive(keyboardCallback); GC.KeepAlive(mouseCallback);
    }

    private void PumpHooks()
    {
        try
        {
            hookThreadId = GetCurrentThreadId();
            PeekMessageW(out _, 0, 0, 0, 0); // Create the queue before publishing readiness.
            if (disposed) return;
            nint module = GetModuleHandleW(null);
            keyboardHook = SetWindowsHookExW(13, keyboardCallback, module, 0);
            mouseHook = SetWindowsHookExW(14, mouseCallback, module, 0);
            if (keyboardHook == 0 || mouseHook == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            hookReady.Set();
            int result;
            result = 0;
            while (!disposed && (result = GetMessageW(out var message, 0, 0, 0)) > 0)
            { TranslateMessage(ref message); DispatchMessageW(ref message); }
            if (result < 0) Interlocked.Increment(ref inputVersion);
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        { hookFailure = error; Interlocked.Increment(ref inputVersion); }
        finally
        {
            if (keyboardHook != 0) UnhookWindowsHookEx(keyboardHook);
            if (mouseHook != 0) UnhookWindowsHookEx(mouseHook);
            keyboardHook = mouseHook = 0;
            if (!disposed) Interlocked.Increment(ref inputVersion);
            hookReady.Set();
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Point : IEquatable<Point>
    { internal int X, Y; public bool Equals(Point other) => X == other.X && Y == other.Y;
        public override bool Equals(object? other) => other is Point p && Equals(p); public override int GetHashCode() => HashCode.Combine(X, Y);
        public static bool operator ==(Point a, Point b) => a.Equals(b); public static bool operator !=(Point a, Point b) => !a.Equals(b); }
    [StructLayout(LayoutKind.Sequential)] private struct Rect : IEquatable<Rect>
    { internal int Left, Top, Right, Bottom; public bool Equals(Rect other) => Left == other.Left && Top == other.Top && Right == other.Right && Bottom == other.Bottom;
        public override bool Equals(object? other) => other is Rect r && Equals(r); public override int GetHashCode() => HashCode.Combine(Left, Top, Right, Bottom);
        public static bool operator ==(Rect a, Rect b) => a.Equals(b); public static bool operator !=(Rect a, Rect b) => !a.Equals(b); }
    [StructLayout(LayoutKind.Sequential)] private struct KeyboardHookData { internal uint Vk, Scan, Flags, Time; internal nuint ExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct MouseHookData { internal Point Point; internal uint Data, Flags, Time; internal nuint ExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct Input { internal uint Type; internal InputUnion Data; }
    [StructLayout(LayoutKind.Explicit)] private struct InputUnion { [FieldOffset(0)] internal KeyboardInput Keyboard; [FieldOffset(0)] internal MouseInput Mouse; }
    [StructLayout(LayoutKind.Sequential)] private struct KeyboardInput { internal ushort Vk, Scan; internal uint Flags, Time; internal nuint ExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct MouseInput { internal int X, Y; internal uint MouseData, Flags, Time; internal nuint ExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct LastInput { internal uint Size, Time; }
    [StructLayout(LayoutKind.Sequential)] private struct Message { internal nint Window; internal uint Id; internal nuint WParam; internal nint LParam; internal uint Time; internal Point Point; internal uint Private; }
    private delegate nint Hook(int code, nuint message, nint data);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint window, ref Point point);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(Point point, uint flags);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern short GetKeyState(int key);
    [DllImport("user32.dll")] private static extern nint GetKeyboardLayout(uint thread);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern short VkKeyScanExW(char value, nint layout);
    [DllImport("user32.dll")] private static extern uint MapVirtualKeyExW(uint code, uint map, nint layout);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowsHookExW(int id, Hook callback, nint module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nuint message, nint data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput info);
    [DllImport("user32.dll")] private static extern bool PostThreadMessageW(uint thread, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool PeekMessageW(out Message message, nint window, uint first, uint last, uint remove);
    [DllImport("user32.dll")] private static extern int GetMessageW(out Message message, nint window, uint first, uint last);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll")] private static extern nint DispatchMessageW(ref Message message);
}
