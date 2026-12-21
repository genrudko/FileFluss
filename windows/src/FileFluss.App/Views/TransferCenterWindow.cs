using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using FileFluss.App.Services;
using FileFluss.App.Views.Dialogs;
using FileFluss.Core.Transfers;
using static FileFluss.Core.Localization;
namespace FileFluss.App.Views;

internal static class TransferCenterWindow
{
    private static Window? _window;
    public static void Show(Window owner,TransferCenter center)
    {
        if(_window is {IsLoaded:true}){_window.Activate();return;}
        var window=new Window{Owner=owner,Title=L("Transfer center"),Width=980,Height=510,MinWidth=650,MinHeight=300,WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false};
        _window=window;
        var grid=new DataGrid{ItemsSource=center.All,AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,EnableRowVirtualization=true,SelectionMode=DataGridSelectionMode.Single};
        foreach(var (label,property,width) in new[]{("Status","StatusText",300),("Source","SourceDescription",180),("Destination","DestinationDescription",180),("Speed","LiveSpeedText",100),("Time Left","EtaText",100)})
            grid.Columns.Add(new DataGridTextColumn{Header=L(label),Binding=new Binding(property),Width=width});
        var root=new DockPanel{Margin=new Thickness(12)};var bar=new WrapPanel{Margin=new Thickness(0,0,0,8)};
        Button Add(string name,Action action){var b=new Button{Content=L(name),Padding=new Thickness(12,5,12,5),Margin=new Thickness(3)};b.Click+=(_,_)=>action();bar.Children.Add(b);return b;}
        TransferProgress? Selected()=>grid.SelectedItem as TransferProgress;
        var details=Add("Details",()=>{if(Selected() is {} t)TransferDetailsWindow.Show(window,t);});
        var pause=Add("Pause",()=>{if(Selected() is {} t){if(t.IsPaused)t.Resume();else t.Pause();}});
        var cancel=Add("Cancel",()=>{if(Selected() is {} t&&MessageDialog.Confirm(window,L("Cancel Transfer"),L("Files already transferred will remain. Any partial file currently in flight will be discarded."),L("Cancel Transfer")))t.Cancel();});
        var retry=Add("Retry failed files",()=>{if(Selected()?.RetryFailed is {} run)_=RunAsync(run);});
        var hold=Add("Pause queue",()=>{center.QueuePaused=!center.QueuePaused;});
        Add("Clear Finished",center.ClearFinished);
        bar.Children.Add(new TextBlock{Text=L("Concurrent jobs"),VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(14,0,6,0)});
        var jobs=new ComboBox{ItemsSource=Enumerable.Range(1,4),SelectedItem=center.MaxConcurrentJobs,MinWidth=65,VerticalAlignment=VerticalAlignment.Center};
        jobs.SelectionChanged+=(_,_)=>{if(jobs.SelectedItem is int n)center.MaxConcurrentJobs=n;};bar.Children.Add(jobs);
        void Refresh(){var t=Selected();details.IsEnabled=t is not null;pause.IsEnabled=t is {IsRunning:true,CanPause:true,IsQueued:false};pause.Content=L(t?.IsPaused==true?"Resume":"Pause");cancel.IsEnabled=t?.IsRunning==true;retry.IsEnabled=t is {IsComplete:true,RetryFailed:not null}&&t.FailureCount+t.PartialCount>0;hold.Content=L(center.QueuePaused?"Resume queue":"Pause queue");}
        async Task RunAsync(Func<Task> run){try{await run();}catch(Exception e){MessageDialog.Error(window,L("Transfer center"),e.Message);}}
        grid.SelectionChanged+=(_,_)=>Refresh();grid.MouseDoubleClick+=(_,_)=>{if(Selected() is {} t)TransferDetailsWindow.Show(window,t);};
        System.ComponentModel.PropertyChangedEventHandler changed=(_,_)=>Refresh();
        center.PropertyChanged+=changed;window.Closed+=(_,_)=>{center.PropertyChanged-=changed;_window=null;};
        DockPanel.SetDock(bar,Dock.Top);root.Children.Add(bar);root.Children.Add(grid);window.Content=root;Refresh();window.Show();
    }
}
