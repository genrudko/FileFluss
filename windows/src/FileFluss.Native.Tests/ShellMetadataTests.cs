// FileFluss Windows fork — GPL-3.0-or-later.
using FileFluss.Core.Models;

namespace FileFluss.Native.Tests;

public sealed class ShellMetadataTests
{
    [Fact]
    public void UnsupportedRemoteAndPlaceholderInputsNeverReadAPropertyHandler()
    {
        var file=new CloudFileItem("id","file.png",@"C:\fake\file.png",false,10,DateTimeOffset.UtcNow);
        foreach(var item in new[]{
            file with {Path="/cloud/file.png"},
            file with {Path=@"\\server\share\file.png",NativeAttributes=FileAttributes.Normal},
            file with {NativeAttributes=FileAttributes.Offline},
            file with {NativeAttributes=FileAttributes.ReparsePoint},
            file with {NativeAttributes=FileAttributes.Normal,DownloadStatus=CloudDownloadStatus.Evicted},
            file with {NativeAttributes=FileAttributes.Normal,Role=CloudItemRole.VirtualContainer}
        })
        {
            Assert.False(ShellMetadata.CanRead(item));
            Assert.Empty(ShellMetadata.Read(item,[FileListColumn.Width]));
        }
    }

    [Fact]
    public void WindowsPropertySystemReadsActualImageDimensions()
    {
        var temp=Directory.CreateTempSubdirectory("ff-property-test-").FullName;
        try
        {
            var path=Path.Combine(temp,"fixture.bmp");
            // 3x2 pixels, uncompressed BGR with four-byte aligned rows.
            using(var writer=new BinaryWriter(File.Create(path)))
            {
                writer.Write((ushort)0x4D42);writer.Write(78);writer.Write(0);writer.Write(54);
                writer.Write(40);writer.Write(3);writer.Write(2);writer.Write((ushort)1);writer.Write((ushort)24);
                writer.Write(0);writer.Write(24);writer.Write(0);writer.Write(0);writer.Write(0);writer.Write(0);
                writer.Write(new byte[24]);
            }
            var info=new FileInfo(path);
            var item=new CloudFileItem(path,info.Name,path,false,info.Length,info.LastWriteTimeUtc){NativeAttributes=info.Attributes};
            Assert.True(ShellMetadata.CanRead(item));
            var props=ShellMetadata.Read(item,[FileListColumn.Width,FileListColumn.Height]);
            Assert.Equal(3,props[FileListColumn.Width].Number);
            Assert.Equal(2,props[FileListColumn.Height].Number);
        }
        finally{Directory.Delete(temp,true);}
    }
}
