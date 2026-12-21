// FileFluss Windows fork — GPL-3.0-or-later.
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace FileFluss.App.Services;

/// <summary>Bind the actual Windows shell menu for a flat selection. Only explicitly chosen
/// commands are invoked; the registry's command strings are never evaluated by FileFluss.</summary>
public static class NativeContextMenu
{
    private static readonly Guid SfUiObject=new("3981e225-f559-11d3-8e3a-00c04f6837d5");
    public static bool InvokeNamed(Window owner,IReadOnlyList<string> paths,string label)
        => WithMenu(owner,paths,(menu,ctx,hwnd)=>{
            var count=GetMenuItemCount(menu);
            for(uint i=0;i<count;i++){
                var title=new StringBuilder(512);GetMenuString(menu,i,title,title.Capacity,0x400);
                var id=GetMenuItemID(menu,(int)i);
                if(id is >0 and <0x8000 && title.ToString().Replace("&","").Contains(label,StringComparison.OrdinalIgnoreCase)){
                    Invoke(ctx,hwnd,id);return true;
                }
            }
            return false;
        });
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
    private static bool WithMenu(Window owner,IReadOnlyList<string> paths,Func<IntPtr,IContextMenu,IntPtr,bool> action){
        if(paths.Count is 0 or >100)return false;
        var parents=paths.Select(Path.GetDirectoryName).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        if(parents!=1)return false;
        var pidls=new IntPtr[paths.Count];IShellItemArray? array=null;IContextMenu? ctx=null;IntPtr menu=IntPtr.Zero;
        try{
            for(int i=0;i<paths.Count;i++)Marshal.ThrowExceptionForHR(SHParseDisplayName(paths[i],IntPtr.Zero,out pidls[i],0,out _));
            Marshal.ThrowExceptionForHR(SHCreateShellItemArrayFromIDLists((uint)pidls.Length,pidls,out array));
            var bhid=SfUiObject;var iid=typeof(IContextMenu).GUID;
            Marshal.ThrowExceptionForHR(array.BindToHandler(IntPtr.Zero,ref bhid,ref iid,out var obj));
            ctx=(IContextMenu)obj;
            menu=CreatePopupMenu();if(menu==IntPtr.Zero)return false;
            Marshal.ThrowExceptionForHR(ctx.QueryContextMenu(menu,0,1,0x7fff,0));
            return action(menu,ctx,new WindowInteropHelper(owner).Handle);
        }finally{
            if(menu!=IntPtr.Zero)DestroyMenu(menu);
            if(ctx is not null)Marshal.ReleaseComObject(ctx);
            if(array is not null)Marshal.ReleaseComObject(array);
            foreach(var pidl in pidls)if(pidl!=IntPtr.Zero)Marshal.FreeCoTaskMem(pidl);
        }
    }
    [ComImport,Guid("b63ea76d-1f85-456f-a19c-48159efa858b"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemArray{[PreserveSig]int BindToHandler(IntPtr bind,ref Guid bhid,ref Guid iid,[MarshalAs(UnmanagedType.Interface)]out object obj);}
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
