using System.IO;
// Adapted from UltraExplorer (MIT), Copyright (c) 2026 UltraExplorer contributors.
// Upstream d78bb1495783fd5bdae0d23a780b9326664a1016: src/UltraExplorer/Picker/Integration/AutomationThread.cs
// See windows/ThirdParty/UltraExplorer/LICENSE for the original notice.
using System.Collections.Concurrent;

namespace FileFluss.WindowsIntegration.Picker.Integration;

/// <summary>UI Automation lives on its own MTA, never the WPF thread or the
/// WinEvent callback. Providers in another application may be slow.</summary>
internal sealed class AutomationThread : IDisposable
{
    private readonly BlockingCollection<Action> _queue = new();
    public AutomationThread()
    {
        var thread = new Thread(() => { foreach (var action in _queue.GetConsumingEnumerable()) action(); })
            { IsBackground = true, Name = "FileFluss dialog automation" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }

    public Task<T> Run<T>(Func<T> action)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _queue.Add(() =>
            {
                try { completion.TrySetResult(action()); }
                catch (Exception ex) { completion.TrySetException(ex); }
            });
        }
        catch (InvalidOperationException) { completion.TrySetException(new ObjectDisposedException(nameof(AutomationThread))); }
        return completion.Task;
    }

    public Task Run(Action action) => Run(() => { action(); return true; });
    public void Dispose() => _queue.CompleteAdding();
}
