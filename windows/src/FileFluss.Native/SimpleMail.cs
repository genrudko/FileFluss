// FileFluss Windows fork — GPL-3.0-or-later.
using System.Runtime.InteropServices;
namespace FileFluss.Native;

/// <summary>Open the installed Simple MAPI client's compose dialog. Never supply recipients
/// or use a silent send flag.</summary>
public static class SimpleMail
{
    public static uint Compose(IntPtr hwnd,IReadOnlyList<string> paths)
    {
        if(paths.Count is 0 or >100||paths.Any(p=>!File.Exists(p)))return 2;
        var size=Marshal.SizeOf<Attachment>();var memory=Marshal.AllocHGlobal(size*paths.Count);int built=0;
        try{
            foreach(var path in paths){
                Marshal.StructureToPtr(new Attachment{Position=uint.MaxValue,Path=path,Name=System.IO.Path.GetFileName(path)},memory+built*size,false);built++;
            }
            var message=new Message{Subject="FileFluss",Count=(uint)paths.Count,Files=memory};
            return MAPISendMailW(IntPtr.Zero,hwnd,ref message,0x1|0x8,0);
        }finally{
            for(int i=0;i<built;i++)Marshal.DestroyStructure<Attachment>(memory+i*size);
            Marshal.FreeHGlobal(memory);
        }
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]private struct Attachment{public uint Reserved,Flags,Position;[MarshalAs(UnmanagedType.LPWStr)]public string Path,Name;public IntPtr Type;}
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]private struct Message{
        public uint Reserved;[MarshalAs(UnmanagedType.LPWStr)]public string Subject;public IntPtr Note,Type,Date,Conversation;public uint Flags;public IntPtr Originator;public uint Recipients;public IntPtr Recips;public uint Count;public IntPtr Files;
    }
    [DllImport("mapi32.dll",ExactSpelling=true)]private static extern uint MAPISendMailW(IntPtr session,IntPtr window,ref Message message,uint flags,uint reserved);
}
