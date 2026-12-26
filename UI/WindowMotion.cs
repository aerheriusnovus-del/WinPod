using System.Runtime.InteropServices;
namespace AirToss.UI;

// The native caption owns hit testing and the modal move/size loop.
internal sealed class WindowMotion : IDisposable
{
    const uint EnterMove = 0x0231, ExitMove = 0x0232, Size = 0x0005;
    readonly nint hwnd;
    readonly SubclassProc callback;
    readonly Action<bool> pause;
    readonly Action moved;
    readonly Action openSettings;
    bool moving, minimized, paused;
    public WindowMotion(nint hwnd,Action<bool> pause,Action moved,Action openSettings)
    {
        this.hwnd=hwnd;this.pause=pause;this.moved=moved;this.openSettings=openSettings;
        callback=Receive;
        if(!SetWindowSubclass(hwnd,callback,1,0)) throw new InvalidOperationException("无法监听窗口移动。");
    }
    nint Receive(nint window,uint msg,nuint w,nint l,nuint id,nuint data)
    {
        if(msg==Wire.ShowSettingsMessage){openSettings();return 0;}
        if(msg==EnterMove) moving=true;
        else if(msg==ExitMove) moving=false;
        else if(msg==Size) minimized=w==1;
        if(msg is EnterMove or ExitMove or Size)
        {
            bool next=moving||minimized;
            if(next!=paused){paused=next;pause(next);}
            if(msg==ExitMove)moved();
        }
        return DefSubclassProc(window,msg,w,l);
    }
    public void Dispose(){RemoveWindowSubclass(hwnd,callback,1);GC.KeepAlive(callback);}
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate nint SubclassProc(nint h,uint m,nuint w,nint l,nuint id,nuint data);
    [DllImport("comctl32.dll")]static extern bool SetWindowSubclass(nint h,SubclassProc proc,nuint id,nuint data);
    [DllImport("comctl32.dll")]static extern bool RemoveWindowSubclass(nint h,SubclassProc proc,nuint id);
    [DllImport("comctl32.dll")]static extern nint DefSubclassProc(nint h,uint m,nuint w,nint l);
}
