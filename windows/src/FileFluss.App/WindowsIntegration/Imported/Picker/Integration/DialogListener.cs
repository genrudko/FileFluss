using System.IO;
// Adapted from UltraExplorer (MIT), Copyright (c) 2026 UltraExplorer contributors.
// Upstream d78bb1495783fd5bdae0d23a780b9326664a1016: src/UltraExplorer/Picker/Integration/DialogAgent.cs
// See windows/ThirdParty/UltraExplorer/LICENSE.
using System.Runtime.InteropServices;
using System.Windows.Interop;
namespace FileFluss.WindowsIntegration.Picker.Integration;

/// <summary>
/// The listener's WinEvent hooks - windows shown and destroyed, and the
/// foreground - on a thread of their own that only pumps their events, so
/// an event is taken in the moment it arrives, whatever the listener's
/// dispatcher is doing. Out of context: nothing is loaded into another
/// process.
/// </summary>
internal sealed class DialogEventThread : IDisposable
{
    private readonly DialogNative.EventCallback _callback;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private uint _threadId;

    public bool Started { get; private set; }

    public DialogEventThread(DialogNative.EventCallback callback)
    {
        _callback = callback;
        _thread = new Thread(Run) { IsBackground = true, Name = "FileFluss dialog listener" };
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(5));
    }

    private void Run()
    {
        _threadId = GetCurrentThreadId();
        var foreground = DialogNative.SetWinEventHook(DialogNative.ForegroundEvent, DialogNative.ForegroundEvent, 0, _callback, 0, 0, 2);
        var shown = DialogNative.SetWinEventHook(DialogNative.ObjectDestroyEvent, DialogNative.ObjectShowEvent, 0, _callback, 0, 0, 2);
        Started = foreground != 0 && shown != 0;
        _ready.Set();
        try
        {
            if (Started)
                while (GetMessage(out var message, 0, 0, 0) > 0) DispatchMessage(ref message);
        }
        finally
        {
            if (foreground != 0) DialogNative.UnhookWinEvent(foreground);
            if (shown != 0) DialogNative.UnhookWinEvent(shown);
        }
    }

    public void Dispose()
    {
        if (_threadId != 0) PostThreadMessage(_threadId, 0x12, 0, 0); // WM_QUIT
        _thread.Join(TimeSpan.FromSeconds(2));
        _ready.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)] private struct Message { public nint Window; public uint Id; public nint W, L; public uint Time; public int X, Y; }
    [DllImport("user32.dll")] private static extern int GetMessage(out Message message, nint window, uint minimum, uint maximum);
    [DllImport("user32.dll")] private static extern nint DispatchMessage(ref Message message);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint message, nint wparam, nint lparam);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}

/// <summary>Visible control of the resident integration, including recovery
/// when the foreground application is in its modal file-dialog loop.</summary>
internal sealed class DialogAgentTray : IDisposable
{
    private readonly HwndSource _source;
    private readonly Action _settings, _recover;
    private NotifyIconData _data;
    private const uint CallbackMessage = 0x8000 + 42;

    /// <summary>Sent to every top-level window once the taskbar exists: at
    /// sign-in when it comes up after this listener, and whenever Explorer
    /// restarts, which takes every notification icon with the old one.</summary>
    private static readonly uint TaskbarCreated = RegisterWindowMessage("TaskbarCreated");

    public DialogAgentTray(Action settings, Action recover, bool showIcon = true)
    {
        _settings = settings; _recover = recover;
        _source = new(new HwndSourceParameters("FileFluss dialog integration") { Width = 0, Height = 0, WindowStyle = 0 });
        _source.AddHook(Message);
        RegisterHotKey(_source.Handle, 1, 1 | 2 | 4 | 0x4000, 0x1B); // Alt+Ctrl+Shift+Esc, no autorepeat.
        if (!showIcon) { _data = new() { Tip = "", Info = "", InfoTitle = "" }; return; }
        ExtractIconEx(DialogSelfProcess.ExecutablePath, 0, out var large, out var small, 1);
        if (large != 0) DestroyIcon(large);
        _data = new() { Size = Marshal.SizeOf<NotifyIconData>(), Window = _source.Handle, Id = 1,
            Flags = 1 | 2 | 4, Callback = CallbackMessage, Icon = small,
            Tip = "FileFluss is showing Open and Save dialogs. Right-click to restore Windows dialogs.", Info = "", InfoTitle = "" };
        // At sign-in the taskbar may not be there yet, or too busy to answer.
        // The listener and its hotkey work without the icon, which is added
        // once the taskbar says it is there.
        if (!ShellNotifyIcon(0, ref _data))
            DialogIntegrationStore.Log($"The integration tray icon is not shown yet (error {Marshal.GetLastWin32Error()}); it is added when the taskbar is ready.");
    }

    private nint Message(nint window, int message, nint wparam, nint lparam, ref bool handled)
    {
        if (message == 0x312) { handled = true; _recover(); }
        else if (TaskbarCreated != 0 && (uint)message == TaskbarCreated)
        {
            if (_data.Window != 0) ShellNotifyIcon(0, ref _data);
        }
        else if ((uint)message == CallbackMessage)
        {
            if (lparam == 0x203) _settings();
            else if (lparam == 0x205)
            {
                GetCursorPos(out var point);
                var menu = CreatePopupMenu();
                try
                {
                    AppendMenu(menu, 0, 1, "Open settings");
                    AppendMenu(menu, 0, 2, "Restore Windows dialogs and pause");
                    DialogNative.SetForegroundWindow(_source.Handle);
                    var selected = TrackPopupMenu(menu, 0x100 | 0x80, point.X, point.Y, 0, _source.Handle, 0);
                    if (selected == 1) _settings(); else if (selected == 2) _recover();
                }
                finally { DestroyMenu(menu); }
            }
        }
        return 0;
    }

    public void Dispose()
    {
        // Whether or not the taskbar answered when it was added: one it was
        // too busy to confirm can still have appeared.
        if (_data.Window != 0) ShellNotifyIcon(2, ref _data);
        UnregisterHotKey(_source.Handle, 1);
        if (_data.Icon != 0) DestroyIcon(_data.Icon);
        _source.Dispose();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct NotifyIconData
    {
        public int Size; public nint Window; public uint Id, Flags, Callback; public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Timeout;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags; public Guid ItemGuid; public nint BalloonIcon;
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool ShellNotifyIcon(uint command, ref NotifyIconData data);
    [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint ExtractIconEx(string file, int index, out nint large, out nint small, uint count);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint window, int id);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(nint menu, uint flags, nuint id, string text);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint window, nint rectangle);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(nint menu);
}
