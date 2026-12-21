using System.ComponentModel;
using System.Runtime.InteropServices;

namespace TeamBar.InputVirtualization;

// Shared by the launcher and the no-EQ registration test. Acquire before
// attaching to clients, and roll back completely if either registration fails.
internal sealed class InputRegistration : IDisposable
{
    internal const int StopId=40;
    internal const uint StopModifiers=0x4003,StopKey=0x7A; // no repeat + Ctrl + Alt + F11
    internal const string StopShortcut="Ctrl+Alt+F11";
    private readonly nint window;
    private bool raw,hotkey;
    private InputRegistration(nint window)=>this.window=window;
    internal static InputRegistration Start(nint window)
    {
        var registration=new InputRegistration(window);
        try
        {
            registration.hotkey=MouseInputNative.RegisterHotKey(window,StopId,StopModifiers,StopKey);
            if(!registration.hotkey) throw Failure($"Cannot register the {StopShortcut} stop shortcut",Marshal.GetLastPInvokeError());
            registration.raw=MouseInputNative.RegisterRawInputDevices([new MouseInputNative.RawDevice {UsagePage=1,Usage=2,Flags=0x100,Target=window}],1,(uint)Marshal.SizeOf<MouseInputNative.RawDevice>());
            if(!registration.raw) throw Failure("Cannot register the mouse observer",Marshal.GetLastPInvokeError());
            return registration;
        }
        catch {registration.Dispose();throw;}
    }
    private static Exception Failure(string operation,int error)=>new Win32Exception(error,$"{operation}. Windows error {error}: {new Win32Exception(error).Message}");
    public void Dispose()
    {
        if(raw) MouseInputNative.RegisterRawInputDevices([new MouseInputNative.RawDevice {UsagePage=1,Usage=2,Flags=1}],1,(uint)Marshal.SizeOf<MouseInputNative.RawDevice>());
        if(hotkey) MouseInputNative.UnregisterHotKey(window,StopId);
        raw=hotkey=false;
    }
    internal static object Test()
    {
        using var first=new Form();using var conflict=new Form();
        // Creating handles does not show/activate either window or open a game.
        var firstHandle=first.Handle;var conflictHandle=conflict.Handle;
        bool legacyF12=MouseInputNative.RegisterHotKey(firstHandle,StopId+1,0x4000,0x7B);
        int legacyError=legacyF12?0:Marshal.GetLastPInvokeError();
        if(legacyF12) MouseInputNative.UnregisterHotKey(firstHandle,StopId+1);
        using(var registration=Start(firstHandle))
        {
            bool rejected=false;
            try {using var duplicate=Start(conflictHandle);}
            catch(Win32Exception e) {rejected=e.NativeErrorCode==1409 && e.Message.Contains(StopShortcut);}
            if(!rejected) throw new InvalidOperationException("Conflicting stop shortcuts must fail with an actionable error");
        }
        // A failed/conflicting attempt and a normal close must leave the key reusable.
        using(var again=Start(conflictHandle)) {}
        return new {passed=true,legacyF12Registered=legacyF12,legacyF12Error=legacyError,
            stopShortcut=StopShortcut,rawMouseRegistration=true,conflictReported=true,reconnectAfterCleanup=true,noEqOpened=true};
    }
}
