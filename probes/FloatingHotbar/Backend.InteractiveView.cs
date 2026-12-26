using System.Runtime.InteropServices;

internal sealed partial class Backend
{
    // Match TeamInteractive::Packet. A token belongs to a foreground input
    // claim, not to an EQ client or the number of its displayed regions.
    internal enum ViewOperation { Open, Pointer, Key, Pulse, Close }
    [StructLayout(LayoutKind.Sequential)]
    internal struct ViewPacket
    {
        internal long Token;
        internal nint Viewer, Target;
        internal int Pid;
        internal ViewOperation Op;
        internal int X, Y, DX, DY, Buttons, PrimaryOnly;
    }

    internal bool ViewInput(ViewPacket packet)
    {
        lock (lifecycle) return !disposed && nativeHost?.ViewInput(ref packet) == true;
    }

    private sealed partial class NativeHost
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int SendViewInput(nint controller, uint bytes, in ViewPacket packet);
        private SendViewInput? sendView;
        private static readonly uint ViewPacketSize = (uint)Marshal.SizeOf<ViewPacket>();

        private void LoadViewExport()
        {
            // Leave older controllers usable for the original screen layouts.
            if (NativeLibrary.TryGetExport(module, "TeamControllerViewInput", out var address))
                sendView = Marshal.GetDelegateForFunctionPointer<SendViewInput>(address);
        }

        internal bool ViewInput(ref ViewPacket packet)
        {
            lock (lifecycle)
                return !stopping && host != 0 && sendView?.Invoke(host, ViewPacketSize, in packet) == 1;
        }
    }
}
