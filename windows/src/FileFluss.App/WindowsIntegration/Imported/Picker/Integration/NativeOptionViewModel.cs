using System.IO;
// Adapted from UltraExplorer (MIT), Copyright (c) 2026 UltraExplorer contributors.
// Upstream d78bb1495783fd5bdae0d23a780b9326664a1016: src/UltraExplorer/Picker/Integration/NativeOptionViewModel.cs
// See windows/ThirdParty/UltraExplorer/LICENSE for the original notice.
using System.Collections.ObjectModel;
using FileFluss.WindowsIntegration.Infrastructure;
using System.Windows.Input;

namespace FileFluss.WindowsIntegration.Picker.Integration;

internal sealed class NativeOptionViewModel : ObservableObject
{
    private NativeOptionSnapshot _snapshot;
    private readonly Action<NativeOptionSnapshot> _changed;
    private bool _quiet;
    public NativeOptionViewModel(NativeOptionSnapshot snapshot, Action<NativeOptionSnapshot> changed)
    {
        _snapshot = snapshot;
        _changed = changed;
        ActionCommand = new RelayCommand(() => _changed(_snapshot), () => IsEnabled);
        Synchronize(snapshot);
    }
    public ICommand ActionCommand { get; }
    public string Key => _snapshot.Key;
    public NativeOptionKind Kind => _snapshot.Kind;
    public string Label => _snapshot.Label;
    public bool IsEnabled => _snapshot.Enabled;
    public bool IsThreeState => _snapshot.Kind == NativeOptionKind.CheckBox && _snapshot.Checked is null;
    public string AutomationId => "NativeOption_" + Key;
    public string RadioGroup => "NativeRadio_" + _snapshot.Text;
    public ObservableCollection<string> Choices { get; } = [];
    public bool? Checked
    {
        get => _snapshot.Checked;
        set { if (value != _snapshot.Checked) { _snapshot = _snapshot with { Checked = value }; OnPropertyChanged(); Notify(); } }
    }
    public int SelectedIndex
    {
        get => _snapshot.SelectedIndex;
        set { if (value != _snapshot.SelectedIndex) { _snapshot = _snapshot with { SelectedIndex = value }; OnPropertyChanged(); Notify(); } }
    }
    public string Text
    {
        get => _snapshot.Text;
        set { if (value != _snapshot.Text) { _snapshot = _snapshot with { Text = value }; OnPropertyChanged(); Notify(); } }
    }
    private void Notify() { if (!_quiet) _changed(_snapshot); }
    public void Synchronize(NativeOptionSnapshot snapshot)
    {
        var old=_snapshot;
        var items=snapshot.Choices??[];
        bool choicesChanged=!Choices.SequenceEqual(items);
        _quiet=true;
        try
        {
            _snapshot=snapshot;
            if(choicesChanged){Choices.Clear();foreach(var item in items)Choices.Add(item);}
            _snapshot=snapshot;
            if(old.Label!=snapshot.Label)OnPropertyChanged(nameof(Label));
            if(old.Enabled!=snapshot.Enabled){OnPropertyChanged(nameof(IsEnabled));((RelayCommand)ActionCommand).RaiseCanExecuteChanged();}
            if((old.Checked is null)!=(snapshot.Checked is null))OnPropertyChanged(nameof(IsThreeState));
            if(old.Checked!=snapshot.Checked)OnPropertyChanged(nameof(Checked));
            if(old.Text!=snapshot.Text){OnPropertyChanged(nameof(Text));OnPropertyChanged(nameof(RadioGroup));}
            if(choicesChanged||old.SelectedIndex!=snapshot.SelectedIndex)OnPropertyChanged(nameof(SelectedIndex));
        }
        finally{_quiet=false;}
    }
}
