using FileFluss.Core.Services;
using FileFluss.Native;
using FileFluss.Core.Diagnostics;

namespace FileFluss.App.Services;

/// <summary>One asynchronous device survey shared by both panels. Failed surveys retain the last snapshot.</summary>
public sealed class PortableDeviceCatalog(ProviderHub hub)
{
    private Task? _scan;
    private bool _again;
    public event EventHandler? Changed;

    // Called on the dispatcher only.
    public Task RefreshAsync()
    {
        if (_scan is { IsCompleted: false }) { _again = true; return _scan; }
        return _scan = SurveyAsync();
    }

    private async Task SurveyAsync()
    {
        do
        {
            _again = false;
            try
            {
                var devices = await Task.Run(PortableDeviceBackend.Discover);
                var old = hub.PortableDevices.ToDictionary(d => d.DeviceId);
                var next = devices.Select(d => old.TryGetValue(d.Id, out var existing) && existing.Name == d.Name
                    ? existing : PortableDeviceBackend.Create(d)).ToArray();
                if (old.Count != next.Length || next.Any(d => !old.TryGetValue(d.DeviceId, out var p) || !ReferenceEquals(p,d)))
                {
                    hub.SetPortableDevices(next);
                    Changed?.Invoke(this, EventArgs.Empty);
                }
            }
            catch (Exception ex) { SupportLogger.Shared.Log($"Portable device survey failed: {ex.Message}", "WPD"); }
        } while (_again);
    }
}
