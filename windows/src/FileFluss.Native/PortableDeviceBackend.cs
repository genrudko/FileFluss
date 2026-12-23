// FileFluss adapter for MediaDevices (MIT), GPL-3.0-or-later.
using FileFluss.Core.Models;
using FileFluss.Core.Providers;
using MediaDevices;
using static FileFluss.Core.Localization;

namespace FileFluss.Native;

public sealed record PortableDeviceDescriptor(string Id, string Name, string NativeId);

public static class PortableDeviceBackend
{
    public static IReadOnlyList<PortableDeviceDescriptor> Discover()
    {
        var devices = MediaDeviceManager.Instance.GetDevices();
        if (devices is null) return [];
        var result = new List<PortableDeviceDescriptor>();
        foreach (var device in devices)
        {
            using (device)
            {
                string name = !string.IsNullOrWhiteSpace(device.FriendlyName) ? device.FriendlyName :
                    !string.IsNullOrWhiteSpace(device.Description) ? device.Description : L("Portable device");
                if (!string.IsNullOrEmpty(device.DeviceId))
                    result.Add(new(PortableDeviceFileProvider.KeyFor(device.DeviceId), name, device.DeviceId));
            }
        }
        return result.DistinctBy(d => d.Id).ToArray();
    }

    public static PortableDeviceFileProvider Create(PortableDeviceDescriptor d)
        => new(d.Id, d.Name, write => new Session(d.NativeId, write));

    private sealed class Session : IPortableDeviceSession
    {
        private readonly MediaDevice _device;
        public Session(string nativeId, bool write)
        {
            MediaDevice? match = null;
            try
            {
                foreach (var device in MediaDeviceManager.Instance.GetDevices() ?? [])
                {
                    if (match is null && string.Equals(device.DeviceId, nativeId, StringComparison.OrdinalIgnoreCase))
                        match = device;
                    else device.Dispose();
                }
                if (match is null) throw CloudProviderException.CommandFailed(L("Portable device not connected."));
                var access = MediaDeviceAccess.GenericRead;
                if (write) access |= MediaDeviceAccess.GenericWrite;
                match.Connect(access, MediaDeviceShare.Read | MediaDeviceShare.Write, enableCache: false);
                _device = match;
            }
            catch
            {
                match?.Dispose();
                throw;
            }
        }

        private static string NativePath(string path) => path.Replace('/', '\\');
        private static DateTimeOffset Date(DateTime? date) => date is { } value && value != DateTime.MinValue
            ? new DateTimeOffset(value) : CloudFileItem.UnknownDate;

        public IReadOnlyList<PortableDeviceEntry> List(string path, CancellationToken ct)
        {
            var directory = path == "/" ? _device.GetRootDirectory() : _device.GetDirectoryInfo(NativePath(path));
            var rows = new List<PortableDeviceEntry>();
            foreach (var item in directory.EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                bool folder = item is MediaDirectoryInfo;
                string id = string.IsNullOrEmpty(item.PersistentUniqueId) ? item.Id : item.PersistentUniqueId;
                rows.Add(new(id, item.Name, folder, folder ? 0 : checked((long)item.Length),
                    Date(item.LastWriteTime), Date(item.CreationTime)));
            }
            return rows;
        }

        public void Download(string path, Stream target) => _device.DownloadFile(NativePath(path), target);
        public void Upload(string path, Stream source) => _device.UploadFile(source, NativePath(path));
        public void CreateDirectory(string path) => _device.CreateDirectory(NativePath(path));
        public void Rename(string path, string name) => _device.Rename(NativePath(path), name);
        public void Delete(string path, bool directory, bool recursive)
        {
            if (directory) _device.DeleteDirectory(NativePath(path), recursive);
            else _device.DeleteFile(NativePath(path));
        }
        public (long Free, long Total)? Capacity(string path)
        {
            if (path == "/") return null;
            var root = path.Split('/')[1];
            foreach (var drive in _device.GetDrives())
            {
                if (string.Equals(drive.RootDirectory?.Name, root, StringComparison.OrdinalIgnoreCase))
                    return (drive.AvailableFreeSpace, drive.TotalSize);
            }
            return null;
        }
        public void Dispose()
        {
            try { _device.Disconnect(); }
            finally { _device.Dispose(); }
        }
    }
}
