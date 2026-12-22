// FileFluss Windows fork - GPL-3.0-or-later.
// A projection of the actual Shell menu, not a reconstruction of registry
// command strings. Keep the menu, COM object and selection alive until close.
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FileFluss.App.Services;

public static partial class NativeContextMenu
{
    internal sealed record InlineItem(uint Id,string Title,string? Verb,bool Enabled,bool Checked,
        bool Separator,nint Submenu,int Position,nint ParentMenu,ImageSource? Icon);

    private static readonly HashSet<string> OwnVerbs=new(StringComparer.OrdinalIgnoreCase)
    {
        "open","openas","openwith","cut","copy","paste","delete","rename","properties","copypath"
    };

    internal static bool IsOwnVerb(string? verb)=>verb is not null&&OwnVerbs.Contains(verb);
    internal static string DisplayMenuTitle(string title)
    {
        var label=title.Split('\t')[0];
        var result=new StringBuilder(label.Length);
        for(int i=0;i<label.Length;i++)
        {
            if(label[i]!='&'){result.Append(label[i]);continue;}
            if(i+1<label.Length&&label[i+1]=='&'){result.Append('&');i++;}
        }
        return result.ToString().Trim();
    }

    internal static InlineSession? OpenInline(Window owner,IReadOnlyList<string> paths)
    {
        // BHID_SFUIObject is defined only for a flat selection. Never stage
        // cloud/archive entries or hand out guessed filesystem paths here.
        if(paths.Count is 0 or >100||paths.Any(p=>!Path.IsPathFullyQualified(p))||
           paths.Select(Path.GetDirectoryName).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=1)return null;
        return new InlineSession(new WindowInteropHelper(owner).Handle,paths);
    }

    internal sealed class InlineSession:IDisposable
    {
        private readonly nint _owner;
        private readonly nint[] _pidls;
        private IShellItemArray? _array;
        private IContextMenu? _context;
        private nint _menu;
        private bool _disposed,_invoked;
        private uint _maxId;
        private readonly HashSet<nint> _initialized=[];
        private readonly HashSet<nint> _knownMenus=[];
        public bool HasUnprojectedItems {get;private set;}

        internal InlineSession(nint owner,IReadOnlyList<string> paths)
        {
            _owner=owner;_pidls=new nint[paths.Count];
            try
            {
                for(int i=0;i<paths.Count;i++)
                    Marshal.ThrowExceptionForHR(SHParseDisplayName(paths[i],0,out _pidls[i],0,out _));
                Marshal.ThrowExceptionForHR(SHCreateShellItemArrayFromIDLists((uint)_pidls.Length,_pidls,out _array));
                var bhid=SfUiObject;var iid=typeof(IContextMenu).GUID;
                Marshal.ThrowExceptionForHR(_array.BindToHandler(0,ref bhid,ref iid,out var obj));
                _context=(IContextMenu)obj;
                _menu=CreatePopupMenu();
                if(_menu==0)throw new System.ComponentModel.Win32Exception();
                int hr=_context.QueryContextMenu(_menu,0,1,0x7fff,0);
                Marshal.ThrowExceptionForHR(hr);
                _maxId=Math.Min((uint)(hr&0xffff),0x7ffeu);
                _knownMenus.Add(_menu);
            }
            catch{Dispose();throw;}
        }

        public IReadOnlyList<InlineItem> RootItems()=>Read(_menu,true);

        public IReadOnlyList<InlineItem> Children(InlineItem item)
        {
            if(_disposed||item.Submenu==0||!_knownMenus.Contains(item.ParentMenu)||!_knownMenus.Contains(item.Submenu))return [];
            if(_initialized.Add(item.Submenu))
            {
                // Some extensions populate their menu only on WM_INITMENUPOPUP.
                if(_context is IContextMenu3 newer)
                    newer.HandleMenuMsg2(0x117,item.Submenu,(nint)(item.Position&0xffff),out _);
                else if(_context is IContextMenu2 older)
                    older.HandleMenuMsg(0x117,item.Submenu,(nint)(item.Position&0xffff));
            }
            return Read(item.Submenu,false);
        }

        private IReadOnlyList<InlineItem> Read(nint menu,bool root)
        {
            if(_disposed||menu==0)return [];
            var result=new List<InlineItem>();
            int count=GetMenuItemCount(menu);
            if(count>200)HasUnprojectedItems=true;
            for(int i=0;i<Math.Min(count,200);i++)
            {
                var info=new NativeItemInfo{Size=(uint)Marshal.SizeOf<NativeItemInfo>(),Mask=0x00000187};
                if(!GetMenuItemInfo(menu,(uint)i,true,ref info)){HasUnprojectedItems=true;continue;}
                bool separator=(info.Type&0x800)!=0;
                if(separator)
                {
                    if(result.Count>0&&!result[^1].Separator)
                        result.Add(new(0,"",null,false,false,true,0,i,menu,null));
                    continue;
                }
                var buffer=new StringBuilder(1024);
                GetMenuString(menu,(uint)i,buffer,buffer.Capacity,0x400);
                var title=DisplayMenuTitle(buffer.ToString());
                if(title.Length==0){HasUnprojectedItems=true;continue;}
                bool leaf=info.Submenu==0;
                if(leaf&&(info.Id==0||info.Id>_maxId)){HasUnprojectedItems=true;continue;}
                string? verb=leaf?CanonicalVerb(info.Id):null;
                bool enabled=(info.State&3)==0;
                var icon=CopyIcon(info.Bitmap);
                if((info.Type&0x100)!=0||info.Bitmap==(nint)(-1))HasUnprojectedItems=true;
                if(!leaf)_knownMenus.Add(info.Submenu);
                result.Add(new(info.Id,title,verb,enabled,(info.State&8)!=0,false,info.Submenu,i,menu,icon));
            }
            if(result.Count>0&&result[^1].Separator)result.RemoveAt(result.Count-1);
            return result;
        }

        private string? CanonicalVerb(uint id)
        {
            const int chars=256;
            nint buffer=Marshal.AllocCoTaskMem(chars*2);
            try
            {
                Marshal.Copy(new byte[chars*2],0,buffer,chars*2);
                if(_context!.GetCommandString((UIntPtr)(id-1),4,0,buffer,chars)==0)
                {
                    string value=Marshal.PtrToStringUni(buffer,chars)!.Split('\0')[0];
                    if(value.Length>0)return value;
                }
                Marshal.Copy(new byte[chars*2],0,buffer,chars*2);
                if(_context.GetCommandString((UIntPtr)(id-1),0,0,buffer,chars)!=0)return null;
                var ansi=Marshal.PtrToStringAnsi(buffer,chars)!.Split('\0')[0];
                return ansi.Length==0?null:ansi;
            }
            catch(COMException){return null;}
            finally{Marshal.FreeCoTaskMem(buffer);}
        }

        public void InvokeItem(InlineItem item)
        {
            if(_disposed||_invoked||item.Separator||!item.Enabled||item.Submenu!=0||
               item.Id==0||item.Id>_maxId||!_knownMenus.Contains(item.ParentMenu))
                throw new InvalidOperationException("The selected shell command is no longer available.");
            // Revalidate this very command in this very menu. No title-based
            // lookup, new selection, guessed command-line or retry on failure.
            var current=new NativeItemInfo{Size=(uint)Marshal.SizeOf<NativeItemInfo>(),Mask=0x107};
            if(!GetMenuItemInfo(item.ParentMenu,(uint)item.Position,true,ref current)||
               current.Id!=item.Id||current.Submenu!=0||(current.State&3)!=0||(current.Type&0x800)!=0)
                throw new InvalidOperationException("The selected shell command has changed.");
            _invoked=true;
            Invoke(_context!,_owner,item.Id);
        }

        public void Dispose()
        {
            if(_disposed)return;_disposed=true;
            if(_menu!=0){DestroyMenu(_menu);_menu=0;}
            if(_context is not null){Marshal.ReleaseComObject(_context);_context=null;}
            if(_array is not null){Marshal.ReleaseComObject(_array);_array=null;}
            foreach(var pidl in _pidls)if(pidl!=0)Marshal.FreeCoTaskMem(pidl);
        }
    }

    private static ImageSource? CopyIcon(nint bitmap)
    {
        // Do not dereference pseudo-handles (HBMMENU_*) or vendor item data.
        if(bitmap.ToInt64()<=16||GetObjectType(bitmap)!=7)return null;
        try
        {
            if(GetObject(bitmap,Marshal.SizeOf<NativeBitmap>(),out var info)==0||
               info.Width is <=0 or >256||Math.Abs((long)info.Height) is <=0 or >256)return null;
            var image=Imaging.CreateBitmapSourceFromHBitmap(bitmap,0,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();return image;
        }
        catch(ArgumentException){return null;}
        catch(System.ComponentModel.Win32Exception){return null;}
    }
    [StructLayout(LayoutKind.Sequential)]private struct NativeItemInfo
    {
        public uint Size,Mask,Type,State,Id;
        public nint Submenu,Checked,Unchecked,ItemData,Text;
        public uint TextLength;
        public nint Bitmap;
    }
    [StructLayout(LayoutKind.Sequential)]private struct NativeBitmap
    {
        public int Type,Width,Height,WidthBytes;
        public ushort Planes,BitsPixel;
        public nint Bits;
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]private static extern bool GetMenuItemInfo(nint menu,uint item,
        [MarshalAs(UnmanagedType.Bool)]bool byPosition,ref NativeItemInfo info);
    [DllImport("gdi32.dll")]private static extern uint GetObjectType(nint obj);
    [DllImport("gdi32.dll",EntryPoint="GetObjectW")]private static extern int GetObject(nint obj,int size,out NativeBitmap bitmap);
}
