using System.IO;
using System.Windows;
using System.Windows.Controls;
using FileFluss.App.ViewModels;
using FileFluss.App.Views.Dialogs;
using FileFluss.Core.Formatting;
using FileFluss.Core.IO;
using FileFluss.Core.Models;
using FileFluss.Core.Providers;
using FileFluss.Core.Transfers;
using static FileFluss.Core.Localization;

namespace FileFluss.App.Views;

internal sealed record PreparedTransfer(PanelLocation Destination,bool IsMove,bool PreserveDates,TransferOptions Options);
internal sealed class TransferPreparationWindow : Window
{
    private sealed record Target(string Name,Guid? Id,FileProvider Provider,string? DeviceId=null);
    private readonly FileProvider _source;
    private readonly IReadOnlyList<CloudFileItem> _items;
    private readonly ComboBox _target=new(){DisplayMemberPath="Name",MinWidth=220};
    private readonly TextBox _path=new(),_include=new(),_exclude=new(),_min=new(),_max=new(),_rate=new(){Text="0"};
    private readonly LocalizedDatePicker _after=new(),_before=new();
    private readonly CheckBox _move=new(){Content=L("Move files")},_preserve=new(){Content=L("Preserve modification dates"),IsChecked=true},
        _verify=new(){Content=L("Verify SHA-256 after copying")};
    private readonly ComboBox _policy=new(),_parallel=new(){ItemsSource=Enumerable.Range(1,8),SelectedIndex=3};
    private readonly TextBlock _estimate=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,6)};
    private readonly Button _start=new(){Content=L("Start transfer"),IsDefault=true},_queue=new(){Content=L("Add to queue")},_calculate=new(){Content=L("Calculate size and free space")};
    private readonly Button _cancel=new(){Content=L("Cancel"),IsCancel=true};
    private readonly Button _browse=new(){Content=L("Browse…")};
    private CancellationTokenSource? _calculation;
    private bool _closing;
    private readonly PanelLocation _initial;
    public PreparedTransfer? Result {get;private set;}

    public TransferPreparationWindow(MainViewModel main,FileProvider source,IReadOnlyList<CloudFileItem> items,PanelLocation initial,bool move)
    {
        _source=source;_items=items;_initial=initial;
        System.Windows.Automation.AutomationProperties.SetAutomationId(_path,"TransferDestinationPath");
        System.Windows.Automation.AutomationProperties.SetAutomationId(_include,"TransferIncludeMasks");
        System.Windows.Automation.AutomationProperties.SetAutomationId(_rate,"TransferRateLimit");
        System.Windows.Automation.AutomationProperties.SetAutomationId(_verify,"TransferVerifySha256");
        System.Windows.Automation.AutomationProperties.SetAutomationId(_start,"TransferStart");
        System.Windows.Automation.AutomationProperties.SetAutomationId(_calculate,"TransferCalculate");
        System.Windows.Automation.AutomationProperties.SetAutomationId(_estimate,"TransferEstimate");
        System.Windows.Automation.AutomationProperties.SetAutomationId(_queue,"TransferQueue");
        Title=L("Copy or move files");Owner=main.Shell.Window;Width=740;Height=690;MinWidth=560;MinHeight=450;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;ShowInTaskbar=false;
        _move.IsChecked=move;_move.IsEnabled=items.All(i=>i.IsModifiable)&&!main.ActivePanel.IsReadOnly;
        if(!_move.IsEnabled)_move.IsChecked=false;
        var targets=new List<Target>{new(L("This PC"),null,LocalFileProvider.Shared)};
        foreach(var account in main.Services.Accounts.Accounts)
            if(!account.IsEffectivelyOffline&&!account.ProviderType.IsReadOnly()&&main.Services.Accounts.ProviderFor(account.Id) is {} p)
                targets.Add(new(account.DisplayName,account.Id,p));
        foreach (var device in main.Services.Hub.PortableDevices)
            targets.Add(new(device.Name,null,device,device.DeviceId));
        bool SameTarget(Target t) => t.Id == initial.AccountId && t.DeviceId == (initial.IsPortableDevice ? initial.DriveId : null);
        _target.ItemsSource=targets;_target.SelectedItem=targets.FirstOrDefault(SameTarget)??targets[0];
        _path.Text=initial.IsLocal&&initial.Path.Length==0?Environment.GetFolderPath(Environment.SpecialFolder.UserProfile):initial.Path;
        foreach(var (value,key) in new[]{(TransferConflictPolicy.Ask,"Ask each time"),(TransferConflictPolicy.Replace,"Replace"),(TransferConflictPolicy.Skip,"Skip"),(TransferConflictPolicy.KeepBoth,"Keep Both"),(TransferConflictPolicy.Newer,"Replace if newer")})
            _policy.Items.Add(new ComboBoxItem{Content=L(key),Tag=value});
        _policy.SelectedIndex=0;
        var body=new StackPanel{Margin=new Thickness(18)};
        body.Children.Add(new TextBlock{Text=L("Source"),FontWeight=FontWeights.SemiBold});
        body.Children.Add(new TextBlock{Text=string.Join(Environment.NewLine,items.Take(3).Select(i=>i.Path))+(items.Count>3?$"\n… +{items.Count-3}":""),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,10)});
        Add("Destination account",_target);
        var dest=new DockPanel();DockPanel.SetDock(_browse,Dock.Right);_browse.Margin=new Thickness(6,0,0,0);dest.Children.Add(_browse);dest.Children.Add(_path);Add("Destination folder",dest);
        body.Children.Add(_move);
        Add("Include masks (; separated)",_include);Add("Exclude masks (; separated)",_exclude);
        Add("Minimum file size (bytes)",_min);Add("Maximum file size (bytes)",_max);
        Add("Modified after",_after);Add("Modified before",_before);
        body.Children.Add(_preserve);body.Children.Add(_verify);
        Add("Conflict policy",_policy);Add("Parallel files",_parallel);Add("Rate limit (KiB/s; 0 = unlimited)",_rate);
        body.Children.Add(new TextBlock{Text=L("Filters are copy-only; folder structure is preserved. Some providers cannot resume or limit server-side operations."),TextWrapping=TextWrapping.Wrap,Opacity=.8,Margin=new Thickness(0,8,0,4)});
        body.Children.Add(_estimate);
        var root=new DockPanel();var footer=new WrapPanel{Margin=new Thickness(12),HorizontalAlignment=HorizontalAlignment.Right};
        foreach(var b in new[]{_calculate,_queue,_start,_cancel}){b.Margin=new Thickness(4);b.Padding=new Thickness(12,6,12,6);footer.Children.Add(b);}
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);root.Children.Add(new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});Content=root;
        _target.SelectionChanged+=(_,_)=>{if(_target.SelectedItem is Target t){_path.Text=t.Provider.IsLocal?(initial.IsLocal&&initial.Path.Length>0?initial.Path:Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)):(SameTarget(t)?_initial.Path:"/");_browse.IsEnabled=t.Provider.IsLocal;}Invalidate();};
        void UpdateParallel(){_parallel.IsEnabled=_target.SelectedItem is Target t&&_source.IsLocal!=t.Provider.IsLocal&&(_source is CloudProvider||t.Provider is CloudProvider);}
        _target.SelectionChanged+=(_,_)=>UpdateParallel();UpdateParallel();
        _browse.IsEnabled=(_target.SelectedItem as Target)?.Provider.IsLocal == true;
        _browse.Click+=(_,_)=>{var d=new Microsoft.Win32.OpenFolderDialog();if(Directory.Exists(_path.Text))d.InitialDirectory=_path.Text;if(d.ShowDialog(this)==true)_path.Text=d.FolderName;};
        foreach(var t in new[]{_path,_include,_exclude,_min,_max,_rate})t.TextChanged+=(_,_)=>Invalidate();
        _after.SelectedDateChanged+=(_,_)=>Invalidate();_before.SelectedDateChanged+=(_,_)=>Invalidate();
        _move.Checked+=(_,_)=>Invalidate();_move.Unchecked+=(_,_)=>Invalidate();
        _calculate.Click+=async (_,_)=>await CalculateAsync();
        _start.Click+=(_,_)=>Accept(false);_queue.Click+=(_,_)=>Accept(true);
        Closed+=(_,_)=>{_closing=true;_calculation?.Cancel();};
        void Add(string label,UIElement control){var row=new Grid{Margin=new Thickness(0,4,0,4)};row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(250)});row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});row.Children.Add(new TextBlock{Text=L(label),TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,10,0)});Grid.SetColumn(control,1);row.Children.Add(control);body.Children.Add(row);}
    }
    private void Invalidate(){_calculation?.Cancel();_estimate.Text="";}
    private (Target target,PreparedTransfer prepared) Read(bool queue)
    {
        var t=(Target?)_target.SelectedItem??throw new InvalidOperationException(L("Select a destination."));
        string path=_path.Text.Trim();
        if(t.Provider.IsLocal){if(!Path.IsPathFullyQualified(path))throw new ArgumentException(L("Enter an absolute path."));path=Path.GetFullPath(path);}
        else{if(!path.StartsWith('/')||CloudPath.IsTraversalName(path)||path.Any(char.IsControl))throw new ArgumentException(L("Enter an absolute path."));path=CloudPath.Normalize(path);}
        if(t.DeviceId is not null && path == "/") throw new ArgumentException(L("Choose a storage folder on the portable device."));
        long? Num(TextBox b){if(string.IsNullOrWhiteSpace(b.Text))return null;if(!long.TryParse(b.Text,out long n)||n<0)throw new ArgumentException(L("Invalid number."));return n;}
        var filter=new TransferFilter(_include.Text,_exclude.Text,Num(_min),Num(_max),_after.SelectedDate is {} a?new DateTimeOffset(a):null,_before.SelectedDate is {} z?new DateTimeOffset(z.Date.AddTicks(TimeSpan.TicksPerDay-1)):null);
        _=filter.Compile();
        var move=_move.IsChecked==true;
        if(move&&filter.IsActive)throw new InvalidOperationException(L("Filtered jobs are copy-only; sources are retained."));
        if((move||_verify.IsChecked==true)&&!t.Provider.CanVerifyArrivals)throw new InvalidOperationException(L("The destination does not support verified arrivals."));
        long rate=Num(_rate)??0;if(rate>10L*1024*1024)throw new ArgumentException(L("Invalid number."));
        var opt=new TransferOptions(filter,_verify.IsChecked==true,(int)(_parallel.SelectedItem??4),rate*1024,
            (TransferConflictPolicy)((ComboBoxItem)_policy.SelectedItem).Tag,queue);
        return (t,new(t.DeviceId is {} deviceId?PanelLocation.PortableDevice(deviceId,path):t.Id is {} id?PanelLocation.Cloud(id,path):PanelLocation.Local(path),move,_preserve.IsChecked==true,opt));
    }
    private async Task CalculateAsync()
    {
        if(_calculation is not null){_calculation.Cancel();return;}
        try{
            var (target,p)=Read(false);using var cts=new CancellationTokenSource(TimeSpan.FromMinutes(5));_calculation=cts;_calculate.Content=L("Cancel calculation");_start.IsEnabled=_queue.IsEnabled=false;
            _estimate.Text=L("Calculating…");
            var r=await Task.Run(()=>TransferPreparation.EstimateAsync(_source,_items,target.Provider,p.Destination.Path,p.Options.Filter,cts.Token),cts.Token);
            if(!cts.IsCancellationRequested&&!_closing)_estimate.Text=$"{L("Files")}: {r.Files:N0} · {L("Folders")}: {r.Folders:N0} · {ByteFormatter.Format(r.Bytes)}\n{L("Available")}: {(r.Available is {} b?ByteFormatter.Format(b):L("Unknown"))}\n{L("Excluded")}: {r.Excluded:N0}"+(r.Complete?"":" · "+L("Estimate incomplete"))+(r.Available is {} f&&r.Bytes>f?"\n"+L("Estimated data exceeds available space. (Gross estimate)"):"");
        }catch(OperationCanceledException){if(!_closing)_estimate.Text=L("Cancelled");}
        catch(Exception e){if(!_closing)_estimate.Text=e.Message;}
        finally{_calculation=null;_calculate.Content=L("Calculate size and free space");_start.IsEnabled=_queue.IsEnabled=true;}
    }
    private void Accept(bool queue){try{Result=Read(queue).prepared;DialogResult=true;}catch(Exception e){_estimate.Text=e.Message;}}
}
