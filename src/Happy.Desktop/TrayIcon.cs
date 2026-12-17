using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Happy.Desktop;

// Use the editor HWND so a hidden window still receives tray and Explorer events.
internal sealed class TrayIcon : IDisposable
{
    const int LeftButtonUp = 0x202,
        RightButtonUp = 0x205;
    const int Callback = 0x8000 + 47;
    const int ContextMenu = 0x007B,
        Select = 0x400,
        KeySelect = 0x401;
    const uint Add = 0,
        Modify = 1,
        Delete = 2,
        SetVersion = 4;
    const uint Message = 1,
        Icon = 2,
        Tip = 4,
        ShowTip = 0x80;

    readonly HwndSource source;
    readonly int taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    IconData data;
    bool version4;
    public bool Available { get; private set; }
    public event Action? Open;
    public event Action? Menu;

    internal TrayIcon(HwndSource source)
    {
        this.source = source;
        // The small icon comes directly from the running Happy executable.
        ExtractIconEx(Environment.ProcessPath!, 0, 0, out var icon, 1);
        data = new IconData
        {
            Size = (uint)Marshal.SizeOf<IconData>(),
            Window = source.Handle,
            Id = 1,
            Flags = Message | Icon | Tip | ShowTip,
            CallbackMessage = Callback,
            Handle = icon,
            Tooltip = "Happy",
            Version = 4,
        };
        source.AddHook(Receive);
        Register();
    }

    void Register()
    {
        Available =
            data.Handle != 0
            && (Shell_NotifyIcon(Add, ref data) || Shell_NotifyIcon(Modify, ref data));
        version4 = Available && Shell_NotifyIcon(SetVersion, ref data);
    }

    public void Update(string tip)
    {
        if (tip == data.Tooltip)
            return;
        data.Tooltip = tip;
        if (!Available || !Shell_NotifyIcon(Modify, ref data))
        {
            Register();
            if (!Available)
                source.Dispatcher.InvokeAsync(() => Open?.Invoke());
        }
    }

    nint Receive(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == taskbarCreated && taskbarCreated != 0)
        {
            Register();
            if (!Available)
                source.Dispatcher.InvokeAsync(() => Open?.Invoke());
        }
        if (message != Callback)
            return 0;
        handled = true;
        int action = (int)(lParam & 0xffff);
        if (version4 ? action is Select or KeySelect : action == LeftButtonUp)
            source.Dispatcher.InvokeAsync(() => Open?.Invoke());
        else if (action == ContextMenu || (!version4 && action == RightButtonUp))
        {
            SetForegroundWindow(hwnd);
            source.Dispatcher.InvokeAsync(() => Menu?.Invoke());
        }
        return 0;
    }

    public void Dispose()
    {
        if (!source.IsDisposed)
            source.RemoveHook(Receive);
        Shell_NotifyIcon(Delete, ref data);
        if (data.Handle != 0)
            DestroyIcon(data.Handle);
        Available = false;
        data.Handle = 0;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct IconData
    {
        public uint Size;
        public nint Window;
        public uint Id,
            Flags,
            CallbackMessage;
        public nint Handle;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Tooltip;
        public uint State,
            StateMask;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string? Info;
        public uint Version;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string? Title;
        public uint InfoFlags;
        public Guid Guid;
        public nint Balloon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern bool Shell_NotifyIcon(uint command, ref IconData data);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern uint ExtractIconEx(
        string file,
        int index,
        nint large,
        out nint small,
        uint count
    );

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(nint hwnd);

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(nint icon);
}
