using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TapAsk;

internal sealed record TrayMenuItem(string? Title, Action? OnClick = null, bool Checked = false,
                                    bool Enabled = true, string? Shortcut = null,
                                    string? Key = null, bool KeepOpen = false)
{
    public static TrayMenuItem Separator { get; } = new(Title: null);
}

internal sealed class NativeTrayMenu : NativeWindow, IDisposable
{
    private const uint MfString = 0, MfGrayed = 1, MfChecked = 8, MfSeparator = 0x800;
    private const uint TpmReturnCommand = 0x100, TpmRightButton = 2, TpmRightAlign = 8, TpmBottomAlign = 0x20;
    private const int WhMsgFilter = -1, MsgfMenu = 2, WmMenuSelect = 0x011F, WmRunAction = 0x8001;
    private const uint WmKeyDown = 0x0100, WmLeftButtonUp = 0x0202, WmRightButtonUp = 0x0205;
    private const int VkReturn = 0x0D;
    private readonly Queue<(uint Id, Action Action)> queuedActions = new();
    private readonly HashSet<uint> queuedIds = new();
    private MenuHandle? activeMenu;
    private Dictionary<uint, TrayMenuItem>? activeItems;
    private Dictionary<uint, Action>? activeActions;
    private Dictionary<string, uint>? activeKeys;
    private IntPtr activeOwner, hook;
    private HookProc? hookCallback;
    private Win32Exception? hookError;
    private uint selectedItem;
    private readonly Func<IntPtr, bool> activate;

    public NativeTrayMenu(Func<IntPtr, bool>? activate = null)
    {
        this.activate = activate ?? SetForegroundWindow;
        CreateHandle(new CreateParams());
    }

    public Action? Show(Point anchor, IReadOnlyList<TrayMenuItem> items)
    {
        uint selected;
        Dictionary<uint, Action> actions;
        using (var menu = Build(items, out actions, out var entries, out var keys))
        {
            var previous = GetForegroundWindow();
            var owner = Handle;
            if (!activate(owner))
                throw new InvalidOperationException("无法激活托盘菜单。");
            try
            {
                activeMenu = menu;
                activeItems = entries;
                activeActions = actions;
                activeKeys = keys;
                activeOwner = owner;
                selectedItem = 0;
                hookError = null;
                hookCallback = FilterMenuMessage;
                hook = SetWindowsHookEx(WhMsgFilter, hookCallback, IntPtr.Zero, GetCurrentThreadId());
                if (hook == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
                selected = TrackPopupMenuEx(menu, TpmReturnCommand | TpmRightButton | TpmRightAlign | TpmBottomAlign,
                                            anchor.X, anchor.Y, owner, IntPtr.Zero);
            }
            finally
            {
                bool unhooked = hook == IntPtr.Zero || UnhookWindowsHookEx(hook);
                int unhookError = unhooked ? 0 : Marshal.GetLastWin32Error();
                hook = IntPtr.Zero;
                activeMenu = null;
                activeItems = null;
                activeActions = null;
                activeKeys = null;
                activeOwner = IntPtr.Zero;
                bool posted = PostMessage(owner, 0, IntPtr.Zero, IntPtr.Zero);
                int postError = posted ? 0 : Marshal.GetLastWin32Error();
                if (ShouldRestoreFocus(previous, owner, GetForegroundWindow()) &&
                    IsWindow(previous) && IsWindowVisible(previous) && !IsIconic(previous) && !SetForegroundWindow(previous))
                    NavigationLog.Write("app", "tray-menu-focus", null, "restore-failed");
                GC.KeepAlive(hookCallback);
                if (!unhooked) throw new Win32Exception(unhookError);
                if (hookError is not null) throw hookError;
                if (!posted) throw new Win32Exception(postError);
            }
        }
        return actions.GetValueOrDefault(selected);
    }

    public bool HasItem(string key) => activeKeys?.ContainsKey(key) == true;

    public void UpdateItem(string key, TrayMenuItem item)
    {
        if (activeMenu is null || activeKeys is null || activeItems is null || activeActions is null ||
            !activeKeys.TryGetValue(key, out var id)) return;
        if (!ModifyMenu(activeMenu, id, Flags(item), new UIntPtr(id), Title(item)))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        activeItems[id] = item;
        if (item.Enabled && item.OnClick is not null) activeActions[id] = item.OnClick;
        else activeActions.Remove(id);
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == WmMenuSelect)
        {
            selectedItem = activeMenu is not null && message.LParam == activeMenu.DangerousGetHandle()
                ? (uint)(message.WParam.ToInt64() & 0xffff) : 0;
        }
        else if (message.Msg == WmRunAction && queuedActions.Count > 0)
        {
            var (id, action) = queuedActions.Dequeue();
            queuedIds.Remove(id);
            action();
            return;
        }
        base.WndProc(ref message);
    }

    private IntPtr FilterMenuMessage(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code == MsgfMenu && activeMenu is not null && activeItems is not null)
        {
            var message = Marshal.PtrToStructure<NativeMessage>(lParam);
            uint id = 0;
            bool mouseRelease = message.Message is WmLeftButtonUp or WmRightButtonUp;
            if (message.Message == WmKeyDown && message.WParam.ToInt64() == VkReturn) id = selectedItem;
            else if (mouseRelease)
            {
                int index = MenuItemFromPoint(activeOwner, activeMenu, message.Point);
                if (index >= 0) id = GetMenuItemID(activeMenu, index);
            }
            if (activeItems.TryGetValue(id, out var item) && item.KeepOpen && item.Enabled && item.OnClick is not null)
            {
                if (queuedIds.Contains(id))
                    return mouseRelease ? CallNextHookEx(hook, code, wParam, lParam) : new IntPtr(1);
                // Let Windows process the mouse release so its menu-tracking state is reset.
                if (mouseRelease && !ModifyMenu(activeMenu, id, Flags(item) | MfGrayed, new UIntPtr(id), Title(item)))
                {
                    hookError = new Win32Exception(Marshal.GetLastWin32Error());
                    EndMenu();
                    return new IntPtr(1);
                }
                if (!PostMessage(activeOwner, WmRunAction, IntPtr.Zero, IntPtr.Zero))
                {
                    hookError = new Win32Exception(Marshal.GetLastWin32Error());
                    EndMenu();
                    return new IntPtr(1);
                }
                queuedIds.Add(id);
                queuedActions.Enqueue((id, item.OnClick));
                return mouseRelease ? CallNextHookEx(hook, code, wParam, lParam) : new IntPtr(1);
            }
        }
        return CallNextHookEx(hook, code, wParam, lParam);
    }

    internal static bool ShouldRestoreFocus(IntPtr previous, IntPtr owner, IntPtr current) =>
        previous != IntPtr.Zero && previous != owner && current == owner;

    internal static MenuHandle Build(IReadOnlyList<TrayMenuItem> items, out Dictionary<uint, Action> actions)
        => Build(items, out actions, out _, out _);

    private static MenuHandle Build(IReadOnlyList<TrayMenuItem> items, out Dictionary<uint, Action> actions,
                                    out Dictionary<uint, TrayMenuItem> entries, out Dictionary<string, uint> keys)
    {
        var raw = CreatePopupMenu();
        if (raw == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        var menu = new MenuHandle(raw);
        actions = new Dictionary<uint, Action>();
        entries = new Dictionary<uint, TrayMenuItem>();
        keys = new Dictionary<string, uint>(StringComparer.Ordinal);
        try
        {
            uint id = 1;
            foreach (var item in items)
            {
                if (item.Title is null)
                {
                    if (!AppendMenu(menu, MfSeparator, UIntPtr.Zero, null))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    continue;
                }
                if (!AppendMenu(menu, Flags(item), new UIntPtr(id), Title(item)))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                entries.Add(id, item);
                if (item.Key is not null) keys.Add(item.Key, id);
                if (item.Enabled && item.OnClick is not null) actions.Add(id, item.OnClick);
                id++;
            }
            return menu;
        }
        catch { menu.Dispose(); throw; }
    }

    private static uint Flags(TrayMenuItem item) => MfString | (item.Checked ? MfChecked : 0) | (item.Enabled ? 0 : MfGrayed);

    private static string Title(TrayMenuItem item)
    {
        string title = item.Title!.Replace("&", "&&", StringComparison.Ordinal);
        return string.IsNullOrEmpty(item.Shortcut) ? title : title + "\t" + item.Shortcut.Replace("&", "&&", StringComparison.Ordinal);
    }

    public void Dispose() => DestroyHandle();

    internal sealed class MenuHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public MenuHandle(IntPtr handle) : base(true) => SetHandle(handle);
        protected override bool ReleaseHandle() => DestroyMenu(handle);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMessage
    {
        public IntPtr Hwnd;
        public uint Message;
        public IntPtr WParam, LParam;
        public uint Time;
        public Point Point;
        public uint Private;
    }

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", EntryPoint = "AppendMenuW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool AppendMenu(MenuHandle menu, uint flags, UIntPtr item, string? text);
    [DllImport("user32.dll", EntryPoint = "ModifyMenuW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ModifyMenu(MenuHandle menu, uint item, uint flags, UIntPtr newItem, string text);
    [DllImport("user32.dll")]
    private static extern int MenuItemFromPoint(IntPtr window, MenuHandle menu, Point point);
    [DllImport("user32.dll")]
    private static extern uint GetMenuItemID(MenuHandle menu, int position);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint TrackPopupMenuEx(MenuHandle menu, uint flags, int x, int y, IntPtr owner, IntPtr parameters);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int id, HookProc callback, IntPtr module, uint thread);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")]
    private static extern bool EndMenu();
    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
