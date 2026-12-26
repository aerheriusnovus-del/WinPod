using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace AirToss;

// Route callbacks also catch TUN policy changes that leave the local IP unchanged.
internal sealed class RouteWatch : IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate void Changed(IntPtr context, IntPtr row, int kind);
    [DllImport("iphlpapi.dll")]
    static extern uint NotifyRouteChange2(ushort family, Changed callback, IntPtr context, [MarshalAs(UnmanagedType.U1)] bool initial, out IntPtr handle);
    [DllImport("iphlpapi.dll")]
    static extern uint CancelMibChangeNotify2(IntPtr handle);
    readonly Changed callback;
    IntPtr handle;
    public RouteWatch(Action notify)
    {
        callback = (_, _, _) => { try { notify(); } catch { } };
        if (NotifyRouteChange2(0, callback, IntPtr.Zero, false, out var h) == 0)
        {
            handle = h;
        }
    }
    public static string? Source(string address)
    {
        if (!IPAddress.TryParse(address, out var ip)) return null;
        try
        {
            using var socket = new Socket(ip.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(ip, 7000);
            return ((IPEndPoint?)socket.LocalEndPoint)?.Address.ToString();
        }
        catch (SocketException) { return null; }
    }
    public void Dispose()
    {
        var h = Interlocked.Exchange(ref handle, IntPtr.Zero);
        if (h != IntPtr.Zero) CancelMibChangeNotify2(h);
        GC.KeepAlive(callback);
    }
}
