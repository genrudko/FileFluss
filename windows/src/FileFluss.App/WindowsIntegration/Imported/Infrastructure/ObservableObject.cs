using System.IO;
// Adapted from UltraExplorer (MIT), Copyright (c) 2026 UltraExplorer contributors.
// Upstream d78bb1495783fd5bdae0d23a780b9326664a1016: src/UltraExplorer/Infrastructure/ObservableObject.cs
// See windows/ThirdParty/UltraExplorer/LICENSE for the original notice.
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace FileFluss.WindowsIntegration.Infrastructure;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
