// FileFluss Windows fork — GPL-3.0-or-later.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FileFluss.App.ViewModels;
using FileFluss.App.Views.Preview;
using FileFluss.Core.Models;
using FileFluss.Core.Settings;
using static FileFluss.Core.Localization;

namespace FileFluss.App;

public partial class MainWindow
{
    private readonly FilePreviewControl _previewPane=new();
    private readonly FileInspectorControl _detailsPane=new();
    private bool _inspectorRefreshPending;

    private void InitializeInspector()
    {
        PreviewHost.Content=_previewPane;
        DetailsHost.Content=_detailsPane;
        _vm.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(MainViewModel.ActiveSide))ScheduleInspector();};
        _vm.Left.PropertyChanged+=InspectorPanelChanged;
        _vm.Right.PropertyChanged+=InspectorPanelChanged;
        _services.SettingsStore.Changed+=(_,name)=>{
            if(name is null or nameof(AppSettings.ShowPreviewPane) or nameof(AppSettings.ShowDetailsPane) or nameof(AppSettings.PreviewPaneWidth))
                ApplyInspector();
        };
        Closed+=(_,_)=>{_previewPane.Dispose();_detailsPane.Dispose();};
        ApplyInspector();
    }

    private void InspectorPanelChanged(object? sender,System.ComponentModel.PropertyChangedEventArgs e)
    {
        if(sender==_vm.ActivePanel&&e.PropertyName is nameof(PanelViewModel.Selection) or nameof(PanelViewModel.Location) or nameof(PanelViewModel.Provider))
            ScheduleInspector();
    }
    private void ScheduleInspector()
    {
        if(_inspectorRefreshPending)return;
        _inspectorRefreshPending=true;
        Dispatcher.BeginInvoke(()=>{_inspectorRefreshPending=false;RefreshInspector();},DispatcherPriority.Background);
    }
    private void ApplyInspector()
    {
        var s=_services.Settings;
        bool shown=s.ShowPreviewPane||s.ShowDetailsPane;
        InspectorDock.Visibility=shown?Visibility.Visible:Visibility.Collapsed;
        InspectorSplitter.Visibility=shown?Visibility.Visible:Visibility.Collapsed;
        InspectorColumn.MinWidth=shown?220:0;
        InspectorColumn.Width=shown?new GridLength(s.PreviewPaneWidth):new GridLength(0);
        PreviewHost.Visibility=s.ShowPreviewPane?Visibility.Visible:Visibility.Collapsed;
        DetailsHost.Visibility=s.ShowDetailsPane?Visibility.Visible:Visibility.Collapsed;
        PreviewRow.Height=s.ShowPreviewPane?new GridLength(1,GridUnitType.Star):new GridLength(0);
        DetailsRow.Height=s.ShowDetailsPane?new GridLength(1,GridUnitType.Star):new GridLength(0);
        RefreshInspector();
    }
    private void RefreshInspector()
    {
        var panel=_vm.ActivePanel;var row=panel.Selection.FirstOrDefault();
        _previewPane.ShowItem(panel,_services.Settings.ShowPreviewPane?row:null);
        _detailsPane.ShowItem(panel,_services.Settings.ShowDetailsPane?row:null);
    }
    private void TogglePreview()=>_services.Settings.ShowPreviewPane=!_services.Settings.ShowPreviewPane;
    private void ToggleDetails()=>_services.Settings.ShowDetailsPane=!_services.Settings.ShowDetailsPane;

    private void ShowInspectorProperties(PanelViewModel panel,CloudFileItem item)
    {
        var row=panel.AllRows.FirstOrDefault(r=>r.Item==item)??new FileRowViewModel(item,panel.IsLocal,false,panel.Provider as Core.Providers.CloudProvider);
        using var control=new FileInspectorControl();
        var window=new Window{Owner=this,Title=L("Properties"),Width=460,Height=670,MinWidth=360,MinHeight=300,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false,Content=control};
        control.ShowItem(panel,row);
        window.ShowDialog();
    }
}
