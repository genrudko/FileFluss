// FileFluss Windows fork — GPL-3.0-or-later.
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace FileFluss.App.Services;

/// <summary>Bind the actual Windows shell menu for a flat selection. Only explicitly chosen
/// commands are invoked; the registry's command strings are never evaluated by FileFluss.</summary>
public static partial class NativeContextMenu
{
    private static readonly Guid SfUiObject=new("3981e225-f559-11d3-8e3a-00c04f6837d5");
    // Only the intended share command, not unrelated verbs that merely contain a brand name.
    internal static bool IsQuickShareVerb(string text)
    {
        var title=text.Split('\t')[0].Replace("&","").Trim().TrimEnd('…').Trim();
        return new[]{"Quick Share","Send with Quick Share","Send using Quick Share",
            "Nearby Share","Send with Nearby Share",
            "Отправить с помощью Quick Share","Отправить через Quick Share",
            "Отправить с Quick Share","Mit Quick Share senden","Mit Quick Share teilen",
            "Enviar con Quick Share","Partager avec Quick Share","Envoyer avec Quick Share",
            "使用 Quick Share 发送","透過 Quick Share 傳送"}.Contains(title,StringComparer.OrdinalIgnoreCase);
    }
    public static bool InvokeQuickShare(Window owner,IReadOnlyList<string> paths)
    {
        bool invoking=false;
        try{
            return WithMenu(owner,paths,(menu,ctx,hwnd)=>{
                var count=GetMenuItemCount(menu);
                for(uint i=0;i<count;i++){
                    var title=new StringBuilder(512);GetMenuString(menu,i,title,title.Capacity,0x400);
                    var id=GetMenuItemID(menu,(int)i);
                    if(id is >0 and <0x8000 && IsQuickShareVerb(title.ToString())){
                        invoking=true;Invoke(ctx,hwnd,id);return true;
                    }
                }
                return false;
            });
        }
        // A modern packaged extension may have no classic IContextMenu binding.
        // Do not retry a command whose invocation has already begun.
        catch(COMException)when(!invoking){return false;}
    }
    /// <summary>Invoke the installed Google package's real modern shell command,
    /// out of process through COM. The caller must first verify the package and
    /// signed external files via QuickShareIntegration.Discover.</summary>
    internal static bool InvokePackagedQuickShare(IReadOnlyList<string> paths)
    {
        bool invoking=false;
        try{
            return WithSelection(paths,array=>{
                var clsid=QuickShareIntegration.CommandClass;
                var iid=typeof(IExplorerCommand).GUID;
                // CLSCTX_LOCAL_SERVER only: the vendor registers a COM surrogate.
                int hr=CoCreateInstance(ref clsid,IntPtr.Zero,4,ref iid,out var command);
                if(hr<0||command is null){
                    Core.Diagnostics.SupportLogger.Shared.Log($"Quick Share modern COM unavailable: 0x{hr:X8}","Share");
                    return false;
                }
                try{
                    int stateResult=command.GetState(array,false,out var state);
                    int flagsResult=command.GetFlags(out var flags);
                    if(!CanInvokeExplorerCommand(stateResult,state,flagsResult,flags)){
                        Core.Diagnostics.SupportLogger.Shared.Log($"Quick Share modern command unavailable: state=0x{stateResult:X8}/{state}, flags=0x{flagsResult:X8}/{flags}","Share");
                        return false;
                    }
                    // Delegate foreground permission only while this user-initiated
                    // command owns foreground. Denial must never break the file handoff.
                    if(GetForegroundWindow() is var foreground&&foreground!=IntPtr.Zero)
                    {
                        GetWindowThreadProcessId(foreground,out uint foregroundPid);
                        if(foregroundPid==(uint)Environment.ProcessId)
                        {
                            int grant=CoAllowSetForegroundWindow(command,IntPtr.Zero);
                            Core.Diagnostics.SupportLogger.Shared.Log($"Quick Share foreground delegation: 0x{grant:X8}","Share");
                        }
                    }
                    invoking=true;
                    hr=command.Invoke(array,IntPtr.Zero);
                    Marshal.ThrowExceptionForHR(hr);
                    // S_FALSE is not a successful handoff. Do not retry after invoking.
                    if(hr!=0)throw new COMException("Quick Share did not accept the selected files.",hr);
                    return true;
                }finally{Marshal.ReleaseComObject(command);}
            });
        }catch(COMException)when(!invoking){return false;}
    }
    internal static bool CanInvokeExplorerCommand(int stateResult,uint state,int flagsResult,uint flags)
        =>stateResult==0&&state==0&&flagsResult==0&&(flags&(0x1u|0x2u|0x8u|0x10u|0x80u))==0;

    public static bool Show(Window owner,IReadOnlyList<string> paths)
        => WithMenu(owner,paths,(menu,ctx,hwnd)=>{
            var source=HwndSource.FromHwnd(hwnd);
            HwndSourceHook hook=(IntPtr h,int msg,IntPtr wp,IntPtr lp,ref bool handled)=>{
                if(msg is 0x117 or 0x2b or 0x2c or 0x120){
                    if(ctx is IContextMenu3 extended&&extended.HandleMenuMsg2((uint)msg,wp,lp,out var result)>=0){handled=true;return result;}
                    if(ctx is IContextMenu2 old&&old.HandleMenuMsg((uint)msg,wp,lp)>=0)handled=true;
                }
                return IntPtr.Zero;
            };
            source?.AddHook(hook);
            try{
                GetCursorPos(out var pt);
                var id=TrackPopupMenuEx(menu,0x100|0x2,pt.X,pt.Y,hwnd,IntPtr.Zero);
                if(id>0)Invoke(ctx,hwnd,id);
                return true;
            }finally{source?.RemoveHook(hook);}
        });
    private static void Invoke(IContextMenu context,IntPtr hwnd,uint id){
        var info=new CommandInfo{Size=Marshal.SizeOf<CommandInfo>(),Window=hwnd,Verb=(IntPtr)(id-1),Show=1};
        Marshal.ThrowExceptionForHR(context.InvokeCommand(ref info));
    }
    private static bool WithMenu(Window owner,IReadOnlyList<string> paths,Func<IntPtr,IContextMenu,IntPtr,bool> action)
    {
        if(paths.Count is 0 or >100)return false;
        if(paths.Select(Path.GetDirectoryName).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=1)return false;
        return WithSelection(paths,array=>{
            IContextMenu? ctx=null;IntPtr menu=IntPtr.Zero;
            try{
                var bhid=SfUiObject;var iid=typeof(IContextMenu).GUID;
                Marshal.ThrowExceptionForHR(array.BindToHandler(IntPtr.Zero,ref bhid,ref iid,out var obj));
                ctx=(IContextMenu)obj;
                menu=CreatePopupMenu();if(menu==IntPtr.Zero)return false;
                Marshal.ThrowExceptionForHR(ctx.QueryContextMenu(menu,0,1,0x7fff,0));
                return action(menu,ctx,new WindowInteropHelper(owner).Handle);
            }finally{
                if(menu!=IntPtr.Zero)DestroyMenu(menu);
                if(ctx is not null)Marshal.ReleaseComObject(ctx);
            }
        });
    }

    private static bool WithSelection(IReadOnlyList<string> paths,Func<IShellItemArray,bool> action)
    {
        if(paths.Count is 0 or >100||paths.Any(p=>!Path.IsPathFullyQualified(p)))return false;
        var pidls=new IntPtr[paths.Count];IShellItemArray? array=null;
        try{
            for(int i=0;i<paths.Count;i++)Marshal.ThrowExceptionForHR(SHParseDisplayName(paths[i],IntPtr.Zero,out pidls[i],0,out _));
            Marshal.ThrowExceptionForHR(SHCreateShellItemArrayFromIDLists((uint)pidls.Length,pidls,out array));
            return action(array);
        }finally{
            if(array is not null)Marshal.ReleaseComObject(array);
            foreach(var pidl in pidls)if(pidl!=IntPtr.Zero)Marshal.FreeCoTaskMem(pidl);
        }
    }

    // Test the real shell item array on Windows, not a string-only fake.
    internal static IReadOnlyList<string> SelectionPaths(IReadOnlyList<string> paths)
    {
        var result=new List<string>();
        WithSelection(paths,array=>{
            Marshal.ThrowExceptionForHR(array.GetCount(out uint count));
            for(uint i=0;i<count;i++){
                Marshal.ThrowExceptionForHR(array.GetItemAt(i,out var item));
                IntPtr value=IntPtr.Zero;
                try{
                    Marshal.ThrowExceptionForHR(item.GetDisplayName(0x80058000,out value)); // SIGDN_FILESYSPATH
                    result.Add(Marshal.PtrToStringUni(value)!);
                }finally{
                    if(value!=IntPtr.Zero)Marshal.FreeCoTaskMem(value);
                    Marshal.ReleaseComObject(item);
                }
            }
            return true;
        });
        return result;
    }

    [ComImport,Guid("b63ea76d-1f85-456f-a19c-48159efa858b"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemArray{
        [PreserveSig]int BindToHandler(IntPtr bind,ref Guid bhid,ref Guid iid,[MarshalAs(UnmanagedType.Interface)]out object obj);
        [PreserveSig]int GetPropertyStore(int flags,ref Guid iid,out IntPtr value);
        [PreserveSig]int GetPropertyDescriptionList(IntPtr key,ref Guid iid,out IntPtr value);
        [PreserveSig]int GetAttributes(uint flags,uint mask,out uint value);
        [PreserveSig]int GetCount(out uint count);
        [PreserveSig]int GetItemAt(uint index,out IShellItem item);
    }
    [ComImport,Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem{
        [PreserveSig]int BindToHandler(IntPtr bind,ref Guid bhid,ref Guid iid,out IntPtr obj);
        [PreserveSig]int GetParent(out IntPtr parent);
        [PreserveSig]int GetDisplayName(uint sigdn,out IntPtr name);
    }
    [ComImport,Guid("a08ce4d0-fa25-44ab-b57c-c7b1c323e0b9"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IExplorerCommand{
        [PreserveSig]int GetTitle(IShellItemArray items,out IntPtr title);
        [PreserveSig]int GetIcon(IShellItemArray items,out IntPtr icon);
        [PreserveSig]int GetToolTip(IShellItemArray items,out IntPtr tip);
        [PreserveSig]int GetCanonicalName(out Guid guid);
        [PreserveSig]int GetState(IShellItemArray items,[MarshalAs(UnmanagedType.Bool)]bool okToBeSlow,out uint state);
        [PreserveSig]int Invoke(IShellItemArray items,IntPtr bind);
        [PreserveSig]int GetFlags(out uint flags);
        [PreserveSig]int EnumSubCommands(out IntPtr commands);
    }
    [DllImport("ole32.dll")]private static extern int CoAllowSetForegroundWindow([MarshalAs(UnmanagedType.IUnknown)]object server,IntPtr reserved);
    [DllImport("user32.dll")]private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]private static extern uint GetWindowThreadProcessId(IntPtr window,out uint processId);
    [DllImport("ole32.dll")]private static extern int CoCreateInstance(ref Guid clsid,IntPtr outer,uint context,ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)]out IExplorerCommand? command);
    [ComImport,Guid("000214e4-0000-0000-c000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu{
        [PreserveSig]int QueryContextMenu(IntPtr menu,uint index,uint first,uint last,uint flags);
        [PreserveSig]int InvokeCommand(ref CommandInfo info);
        [PreserveSig]int GetCommandString(UIntPtr id,uint flags,IntPtr reserved,IntPtr name,uint max);
    }
    [ComImport,Guid("000214f4-0000-0000-c000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu2{
        [PreserveSig]int QueryContextMenu(IntPtr menu,uint index,uint first,uint last,uint flags);
        [PreserveSig]int InvokeCommand(ref CommandInfo info);
        [PreserveSig]int GetCommandString(UIntPtr id,uint flags,IntPtr reserved,IntPtr name,uint max);
        [PreserveSig]int HandleMenuMsg(uint msg,IntPtr wp,IntPtr lp);
    }
    [ComImport,Guid("bcfce0a0-ec17-11d0-8d10-00a0c90f2719"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu3{
        [PreserveSig]int QueryContextMenu(IntPtr menu,uint index,uint first,uint last,uint flags);
        [PreserveSig]int InvokeCommand(ref CommandInfo info);
        [PreserveSig]int GetCommandString(UIntPtr id,uint flags,IntPtr reserved,IntPtr name,uint max);
        [PreserveSig]int HandleMenuMsg(uint msg,IntPtr wp,IntPtr lp);
        [PreserveSig]int HandleMenuMsg2(uint msg,IntPtr wp,IntPtr lp,out IntPtr result);
    }
    [StructLayout(LayoutKind.Sequential)]private struct CommandInfo{public int Size;public uint Mask;public IntPtr Window,Verb,Parameters,Directory;public int Show;public uint HotKey;public IntPtr Icon;}
    [StructLayout(LayoutKind.Sequential)]private struct Point{public int X,Y;}
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)]private static extern int SHParseDisplayName(string name,IntPtr bind,out IntPtr pidl,uint attr,out uint result);
    [DllImport("shell32.dll")]private static extern int SHCreateShellItemArrayFromIDLists(uint count,[In]IntPtr[] ids,out IShellItemArray array);
    [DllImport("user32.dll")]private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")]private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")]private static extern uint TrackPopupMenuEx(IntPtr menu,uint flags,int x,int y,IntPtr window,IntPtr parameters);
    [DllImport("user32.dll")]private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")]private static extern int GetMenuItemCount(IntPtr menu);
    [DllImport("user32.dll")]private static extern uint GetMenuItemID(IntPtr menu,int pos);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern int GetMenuString(IntPtr menu,uint id,StringBuilder text,int max,uint flags);
}
