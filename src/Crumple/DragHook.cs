using System.Runtime.InteropServices;
using static Crumple.Native;

namespace Crumple;

/// <summary>
/// A low-level mouse hook on its own thread (Windows quietly drops hooks that answer slowly, and the UI
/// thread is busy animating). Left button held and moved 10 px = a drag started; button up = it ended.
/// It can't tell a file drag from a window move or a text selection; the corners only light up for
/// real file drags because they ask the drag itself what it carries.
/// </summary>
internal sealed class DragHook : IDisposable
{
    const int Threshold = 10;

    readonly SynchronizationContext _ui;
    readonly Thread _thread;
    readonly HookProc _proc;   // kept alive while Windows holds it
    uint _threadId;
    bool _down, _dragging;
    POINT _downAt;

    public event Action? Started;
    public event Action? Ended;

    public DragHook(SynchronizationContext ui)
    {
        _ui = ui;
        _proc = OnMouse;
        _thread = new Thread(Run) { IsBackground = true, Name = "Crumple mouse hook" };
        _thread.Start();
    }

    void Run()
    {
        _threadId = GetCurrentThreadId();
        var hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(null), 0);
        if (hook == IntPtr.Zero) { Log.Write($"mouse hook failed ({Marshal.GetLastWin32Error()})"); return; }
        while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0) { }
        UnhookWindowsHookEx(hook);
    }

    IntPtr OnMouse(int code, IntPtr w, IntPtr l)
    {
        if (code >= 0)
        {
            switch ((int)w)
            {
                case WM_LBUTTONDOWN:
                    _down = true;
                    _dragging = false;
                    _downAt = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(l).pt;
                    break;
                case WM_MOUSEMOVE when _down && !_dragging:
                    var pt = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(l).pt;
                    if (Math.Abs(pt.X - _downAt.X) > Threshold || Math.Abs(pt.Y - _downAt.Y) > Threshold)
                    {
                        _dragging = true;
                        _ui.Post(_ => Started?.Invoke(), null);
                    }
                    break;
                case WM_LBUTTONUP:
                    bool was = _dragging;
                    _down = _dragging = false;
                    if (was) _ui.Post(_ => Ended?.Invoke(), null);
                    break;
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, w, l);
    }

    public void Dispose()
    {
        if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
    }
}
