using System.IO;
using FileFluss.App.ViewModels;
using FileFluss.Core.Models;
using FileFluss.Core.Providers;

namespace FileFluss.App.Tests;

public sealed class PortableDevicePanelTests
{
    [Fact]
    public async Task DeviceRowNavigatesToItsProviderAndDisconnectClearsPanel()
    {
        var services = new AppServices(Directory.CreateTempSubdirectory("FileFluss-wpd-").FullName);
        var id = PortableDeviceFileProvider.KeyFor("fake-reader");
        var provider = new PortableDeviceFileProvider(id, "Reader", _ => new Session());
        services.Hub.SetPortableDevices([provider]);
        var panel = new PanelViewModel(PanelSide.Left, services);
        await panel.NavigateAsync(PanelLocation.Local(string.Empty));
        var row = Assert.Single(panel.Rows, r=>r.Item.NavigationLocation?.DriveId==id);
        Assert.Equal("Reader", row.Name);
        Assert.False(row.Item.IsModifiable);
        Assert.Equal(PanelLocation.PortableDevice(id),panel.Location.AtItem(row.Item));
        await panel.NavigateAsync(panel.Location.AtItem(row.Item));
        Assert.Same(provider,panel.Provider);
        Assert.Equal("Reader",panel.Title);
        Assert.True(panel.IsReadOnly);
        await panel.NavigateAsync(PanelLocation.PortableDevice(id,"/Storage"));
        Assert.True(panel.CanCreateFolders);
        services.Hub.SetPortableDevices([]);
        await panel.PortableDevicesChangedAsync();
        Assert.Null(panel.Provider);
        Assert.Empty(panel.Rows);
        Assert.NotNull(panel.Error);
        var reconnected = new PortableDeviceFileProvider(id, "Reader", _ => new Session());
        services.Hub.SetPortableDevices([reconnected]);
        await panel.PortableDevicesChangedAsync();
        Assert.Same(reconnected,panel.Provider);
        await panel.NavigateAsync(PanelLocation.PortableDevice(id));
        await panel.GoUpAsync();
        Assert.Equal(PanelLocation.Local(string.Empty),panel.Location);
    }

    private sealed class Session : IPortableDeviceSession
    {
        public IReadOnlyList<PortableDeviceEntry> List(string path,CancellationToken ct) => path=="/"
            ? [new("storage","Storage",true,0,CloudFileItem.UnknownDate,CloudFileItem.UnknownDate)] : [];
        public void Download(string path,Stream target)=>throw new NotSupportedException();
        public void Upload(string path,Stream source)=>throw new NotSupportedException();
        public void CreateDirectory(string path)=>throw new NotSupportedException();
        public void Rename(string path,string name)=>throw new NotSupportedException();
        public void Delete(string path,bool directory,bool recursive)=>throw new NotSupportedException();
        public (long Free,long Total)? Capacity(string path)=>(50,100);
        public void Dispose(){}
    }
}
