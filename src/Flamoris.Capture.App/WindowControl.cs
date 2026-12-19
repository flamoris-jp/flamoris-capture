using System.Runtime.InteropServices;
using System.Windows.Automation;
using Flamoris.Capture.Core;

namespace Flamoris.Capture.App;

// Never redirect global input or change foreground ownership. Some applications
// ignore posted messages. A queued result is not proof that the UI changed.
internal static class WindowControl
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Point { public int X, Y; }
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
    [DllImport("user32.dll")] private static extern nint ChildWindowFromPointEx(nint parent, Point point, uint flags);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint h);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(nint h, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetClassNameW(nint h, System.Text.StringBuilder name, int size);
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

    private static nint FocusedChild(nint root)
    {
        uint thread = GetWindowThreadProcessId(root, out uint owner);
        var state = new GuiThread { Size = Marshal.SizeOf<GuiThread>() };
        Require(thread != 0 && GetGUIThreadInfo(thread, ref state) && state.Active == root &&
            state.Focus != 0 && GetAncestor(state.Focus, 2) == root &&
            GetWindowThreadProcessId(state.Focus, out uint pid) != 0 && pid == owner &&
            IsWindowEnabled(state.Focus) && IsWindowVisible(state.Focus));
        return state.Focus;
    }

    internal static bool NativeEdit(nint handle)
    {
        var name = new System.Text.StringBuilder(128);
        Require(GetClassNameW(handle, name, name.Capacity) > 0);
        var type = name.ToString();
        if (!type.Equals("Edit", StringComparison.OrdinalIgnoreCase) &&
            !type.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase)) return false;
        // ES_PASSWORD and ES_READONLY. Recheck immediately before each post.
        Require((GetWindowLongW(handle, -16) & 0x820) == 0);
        return true;
    }

    public static nint Focus(nint root, bool editing)
    {
        try
        {
            var recipient = FocusedChild(root);
            bool native = NativeEdit(recipient);
            var focused = AutomationElement.FromHandle(recipient);
            var info = focused.Current;
            Require(!info.IsPassword && info.IsEnabled && info.NativeWindowHandle == recipient);
            if (editing && !native)
                Require((info.ControlType == ControlType.Edit || info.ControlType == ControlType.Document) &&
                    focused.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) &&
                    !((ValuePattern)pattern).Current.IsReadOnly);
            return recipient;
        }
        catch { throw new CaptureFault("focus_unavailable"); }
    }

    // Resolve the selected window's own descendants even when another
    // application covers this point. Never query the desktop hit target.
    internal static nint ChildAt(nint root, Point screen)
    {
        nint parent = root;
        for (int depth = 0; depth < 32; depth++)
        {
            var local = screen;
            Require(ScreenToClient(parent, ref local));
            var next = ChildWindowFromPointEx(parent, local, 1 | 4);
            Require(next != 0 && IsWindowEnabled(next) && GetAncestor(next, 2) == root);
            if (next == parent) return parent;
            parent = next;
        }
        throw new CaptureFault("target_unavailable");
    }

    public static void Send(nint root, ControlCommand action, nint focus)
    {
        GetWindowThreadProcessId(root, out var owner);
        void Post(nint h, uint message, nint w, nint l)
        {
            Require(owner != 0 && owner != Environment.ProcessId && !IsIconic(root) && IsWindowEnabled(root) &&
                IsWindowVisible(root) && IsWindowVisible(h) && IsWindowEnabled(h) &&
                GetAncestor(h, 2) == root && GetWindowThreadProcessId(h, out var pid) != 0 && pid == owner);
            if (focus != 0)
            {
                Require(FocusedChild(root) == h);
                NativeEdit(h);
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
        var child = ChildAt(root, start);
        if (action.Action == "scroll")
        {
            Post(child, 0x20a, (action.Steps!.Value * 120) << 16, Pack(start));
            return;
        }
        var end = action.Action == "drag" ? Screen(action.EndX!.Value, action.EndY!.Value) : start;
        Require(ChildAt(root, end) == child);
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
