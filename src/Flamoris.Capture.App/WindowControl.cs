using System.Runtime.InteropServices;
using System.Windows.Automation;
using Flamoris.Capture.Core;

namespace Flamoris.Capture.App;

// Never redirect global input or change foreground ownership. Some applications
// ignore posted messages. A queued result is not proof that the UI changed.
internal static class WindowControl
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThread
    {
        public int Size, Flags;
        public nint Active, Focus, Capture, Menu, Move, Caret;
        public Rect CaretRect;
    }
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThread state);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint window, ref Point point);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(nint window, ref Point point);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint window, uint message, nint w, nint l);

    private static void Require(bool ok)
    {
        if (!ok) throw new CaptureFault("target_unavailable");
    }

    public static nint Focus(nint root, bool editing)
    {
        // Called on the request worker, outside the session lock.
        try
        {
            var focused = AutomationElement.FocusedElement;
            var info = focused.Current;
            Require(info.HasKeyboardFocus && !info.IsPassword && info.IsEnabled);
            if (editing) Require(info.ControlType == ControlType.Edit &&
                focused.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) &&
                !((ValuePattern)pattern).Current.IsReadOnly);
            nint recipient = info.NativeWindowHandle;
            Require(recipient != 0 && GetAncestor(recipient, 2) == root);
            return recipient;
        }
        catch { throw new CaptureFault("focus_unavailable"); }
    }

    public static void Send(nint root, ControlCommand action, nint focus)
    {
        GetWindowThreadProcessId(root, out var owner);
        void Post(nint h, uint message, nint w, nint l)
        {
            Require(owner != 0 && owner != Environment.ProcessId && GetForegroundWindow() == root &&
                GetAncestor(h, 2) == root && GetWindowThreadProcessId(h, out var pid) != 0 && pid == owner);
            if (focus != 0)
            {
                var state = new GuiThread { Size = Marshal.SizeOf<GuiThread>() };
                Require(GetGUIThreadInfo(0, ref state) && state.Focus == h && state.Active == root);
            }
            Require(PostMessageW(h, message, w, l));
        }
        if (action.Action == "text")
        {
            foreach (char c in action.Text!) Post(focus, 0x102, (int)c, 1);
            return;
        }
        if (action.Action == "key")
        {
            int key = action.Key switch { "Left" => 37, "Up" => 38, "Right" => 39, "Down" => 40,
                "Home" => 36, "End" => 35, "Escape" => 27, "Space" => 32, "Enter" => 13,
                "Tab" => 9, _ => throw new CaptureFault("invalid_request") };
            Post(focus, 0x100, key, 1);
            Post(focus, 0x101, key, unchecked((int)0xc0000001));
            return;
        }
        Require(GetClientRect(root, out var rect));
        Point Screen(int x, int y)
        {
            var p = new Point { X = x, Y = y };
            Require(x >= 0 && y >= 0 && x < rect.Right && y < rect.Bottom && ClientToScreen(root, ref p));
            return p;
        }
        static int Pack(Point p)
        {
            Require(p.X is >= short.MinValue and <= short.MaxValue && p.Y is >= short.MinValue and <= short.MaxValue);
            return (p.X & 65535) | (p.Y << 16);
        }
        var start = Screen(action.X!.Value, action.Y!.Value);
        var child = WindowFromPoint(start);
        if (action.Action == "scroll")
        {
            Post(child, 0x20a, (action.Steps!.Value * 120) << 16, Pack(start));
            return;
        }
        var end = action.Action == "drag" ? Screen(action.EndX!.Value, action.EndY!.Value) : start;
        Require(GetAncestor(WindowFromPoint(end), 2) == root);
        Require(ScreenToClient(child, ref start) && ScreenToClient(child, ref end));
        int last = Pack(start), finish = Pack(end);
        Post(child, 0x201, 1, last);
        try
        {
            if (action.Action == "drag")
                for (int i = 1; i <= 12; i++)
                {
                    last = Pack(new Point { X = start.X + (end.X - start.X) * i / 12,
                                            Y = start.Y + (end.Y - start.Y) * i / 12 });
                    Post(child, 0x200, 1, last);
                }
        }
        finally { Post(child, 0x202, 0, finish); }
    }
}
