// FileFluss Windows fork — GPL-3.0-or-later.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using FileFluss.App.ViewModels;
using FileFluss.App.Views.Dialogs;
using FileFluss.Core.Models;
using FileFluss.Core.Providers;
using FileFluss.Core.Services;
using static FileFluss.Core.Localization;

namespace FileFluss.App.Views;

public sealed class BatchRenameWindow:Window
{
    private readonly MainViewModel _main;
    private readonly PanelViewModel _panel;
    private readonly FileProvider _provider;
    private readonly PanelLocation _location;
    private readonly IReadOnlyList<CloudFileItem> _items;
    private readonly TextBox _find=new(),_replace=new(),_template=new(){Text="{name}"},_extension=new();
    private readonly TextBox _start=new(){Text="1"},_digits=new(){Text="3"};
    private readonly CheckBox _regex=new(){Content=L("Regular expression")},_ignoreCase=new(){Content=L("Ignore case")},_changeExtension=new(){Content=L("Change extension")};
    private readonly ComboBox _case=new();
    private readonly DataGrid _grid=new(){AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,EnableRowVirtualization=true};
    private readonly TextBlock _status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)};
    private readonly Button _apply=new(){Content=L("Apply"),MinWidth=100,Margin=new Thickness(4)};
    private readonly Button _cancel=new(){Content=L("Cancel"),MinWidth=100,Margin=new Thickness(4)};
    private IReadOnlyList<RenameProposal> _plan=[];
    private CancellationTokenSource? _work;
    private CancellationTokenSource? _preview;
    private readonly StackPanel _fields=new();
    public BatchRenameWindow(MainViewModel main,PanelViewModel panel)
    {
        _main=main;_panel=panel;_provider=panel.Provider!;_location=panel.Location;
        _items=panel.SelectedItems;
        System.Windows.Automation.AutomationProperties.SetAutomationId(_find,"BatchFind");
        System.Windows.Automation.AutomationProperties.SetAutomationId(_replace,"BatchReplace");
        System.Windows.Automation.AutomationProperties.SetAutomationId(_template,"BatchTemplate");
        System.Windows.Automation.AutomationProperties.SetAutomationId(_apply,"BatchApply");
        System.Windows.Automation.AutomationProperties.SetAutomationId(_grid,"BatchResults");
        Owner=main.Shell.Window;Title=L("Batch rename");Width=850;Height=630;MinWidth=620;MinHeight=450;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;ShowInTaskbar=false;
        var root=new DockPanel{Margin=new Thickness(16)};
        void Field(string title,FrameworkElement control)
        {
            var line=new DockPanel{Margin=new Thickness(0,3,0,3)};
            var label=new TextBlock{Text=L(title),Width=160,VerticalAlignment=VerticalAlignment.Center};
            DockPanel.SetDock(label,Dock.Left);line.Children.Add(label);line.Children.Add(control);_fields.Children.Add(line);
        }
        Field("Find",_find);Field("Replace",_replace);
        var switches=new WrapPanel{Margin=new Thickness(160,2,0,2)};switches.Children.Add(_regex);switches.Children.Add(_ignoreCase);_fields.Children.Add(switches);
        Field("Name template",_template);
        _fields.Children.Add(new TextBlock{Text="{name} · {n} · {date} · {owner} · {size}",Margin=new Thickness(160,0,0,4)});
        var numeric=new StackPanel{Orientation=Orientation.Horizontal};
        _start.Width=64;_digits.Width=64;numeric.Children.Add(_start);numeric.Children.Add(new TextBlock{Text=L("Digits"),Margin=new Thickness(8,0,8,0),VerticalAlignment=VerticalAlignment.Center});numeric.Children.Add(_digits);
        Field("Start number",numeric);
        foreach(var value in Enum.GetValues<RenameLetterCase>())_case.Items.Add(new ComboBoxItem{Content=L(value switch{
            RenameLetterCase.Lower=>"Lowercase",RenameLetterCase.Upper=>"Uppercase",RenameLetterCase.Title=>"Title case",_=>"Unchanged"}),Tag=value});
        _case.SelectedIndex=0;Field("Letter case",_case);
        var extPanel=new DockPanel();DockPanel.SetDock(_changeExtension,Dock.Left);extPanel.Children.Add(_changeExtension);extPanel.Children.Add(_extension);Field("File extension",extPanel);
        DockPanel.SetDock(_fields,Dock.Top);root.Children.Add(_fields);
        var footer=new StackPanel();DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        footer.Children.Add(_status);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        buttons.Children.Add(_cancel);buttons.Children.Add(_apply);footer.Children.Add(buttons);
        _grid.Columns.Add(new DataGridTextColumn{Header=L("Name"),Binding=new Binding("Item.Name"),Width=new DataGridLength(1,DataGridLengthUnitType.Star)});
        _grid.Columns.Add(new DataGridTextColumn{Header=L("New name"),Binding=new Binding("Name"),Width=new DataGridLength(1,DataGridLengthUnitType.Star)});
        _grid.Columns.Add(new DataGridTextColumn{Header=L("Status"),Binding=new Binding("Problem"),Width=new DataGridLength(1,DataGridLengthUnitType.Star)});
        root.Children.Add(_grid);Content=root;
        foreach(var text in new[]{_find,_replace,_template,_extension,_start,_digits})text.TextChanged+=(_,_)=>Preview();
        foreach(var check in new[]{_regex,_ignoreCase,_changeExtension}){check.Checked+=(_,_)=>Preview();check.Unchecked+=(_,_)=>Preview();}
        _case.SelectionChanged+=(_,_)=>Preview();
        _apply.Click+=async (_,_)=>await ApplyAsync();
        _cancel.Click+=(_,_)=>{if(_work is not null)_work.Cancel();else Close();};
        Closing+=(_,e)=>{if(_work is not null){e.Cancel=true;_work.Cancel();}};
        Closed+=(_,_)=>_preview?.Cancel();
        Preview();
    }
    private async void Preview()
    {
        if(_work is not null)return;
        _preview?.Cancel();_apply.IsEnabled=false;
        using var cts=new CancellationTokenSource();_preview=cts;
        try
        {
            await Task.Delay(180,cts.Token);
            if(!int.TryParse(_start.Text,out int start)||!int.TryParse(_digits.Text,out int digits)||digits is <1 or >9)
                throw new ArgumentException(L("Invalid number."));
            var options=new BatchRenameOptions(_find.Text,_replace.Text,_regex.IsChecked==true,_ignoreCase.IsChecked==true,_template.Text,
                _changeExtension.IsChecked==true?_extension.Text:null,(RenameLetterCase)((ComboBoxItem)_case.SelectedItem).Tag,start,digits);
            var names=_panel.AllRows.Select(r=>r.Name).ToArray();
            var proposals=await Task.Run(()=>BatchRenaming.Preview(_items,names,_provider,options,cts.Token),cts.Token);
            if(cts.IsCancellationRequested||!ReferenceEquals(_preview,cts))return;
            _plan=proposals;_grid.ItemsSource=_plan;
            int problems=_plan.Count(x=>x.Problem is not null);
            _status.Text=problems==0?L("{0} items",_plan.Count):L("Resolve invalid names before applying.");
            _apply.IsEnabled=problems==0&&_plan.Any(p=>p.Item.Name!=p.Name);
        }
        catch(OperationCanceledException){}
        catch(Exception e){if(ReferenceEquals(_preview,cts)){_status.Text=e.Message;_apply.IsEnabled=false;}}
        finally{if(ReferenceEquals(_preview,cts))_preview=null;}
    }
    private async Task ApplyAsync()
    {
        if(_work is not null||_preview is not null||!_apply.IsEnabled||_panel.Location!=_location||!ReferenceEquals(_panel.Provider,_provider))return;
        if(!MessageDialog.Confirm(this,L("Batch rename"),L("Apply these names?"),L("Apply")))return;
        using var cts=new CancellationTokenSource();
        _work=cts;_fields.IsEnabled=false;_apply.IsEnabled=false;
        try
        {
            var before=await MainViewModel.CaptureRenameIdentityAsync(_provider,_plan);
            var result=await Task.Run(()=>BatchRenaming.ExecuteAsync(_provider,_location.Path,_plan,(done,total)=>Dispatcher.BeginInvoke(()=>_status.Text=$"{done}/{total}"),cts.Token),cts.Token);
            if(result.Complete)
            {
                if(_panel.TagScope is {} scope)
                {
                    // Temporary tag keys also handle swaps of names without replacing a record.
                    var moves=_plan.Where(p=>p.Name!=p.Item.Name).Select(p=>(p,Temporary:_provider.CombinePath(_location.Path,".ff-tag-"+Guid.NewGuid().ToString("N")))).ToList();
                    foreach(var (p,temporary) in moves)_main.Services.Tags.MoveSubtree(scope,p.Item.Path,temporary);
                    foreach(var (p,temporary) in moves)_main.Services.Tags.MoveSubtree(scope,temporary,_provider.CombinePath(_location.Path,p.Name));
                }
                await _main.RecordBatchRenameAsync(_provider,_location,_plan,before);
            }
            else _main.Journal.AddRange(result.Outcomes.Select(o=>new FileFluss.App.Services.JournalEntry(DateTimeOffset.Now,"Batch rename",_provider.CombinePath(_location.Path,o.OriginalName),_provider.CombinePath(_location.Path,o.CurrentName),o.Error is null?"Succeeded":"Failed")));
            _status.Text=string.Join(Environment.NewLine,result.Outcomes.Select(r=>$"{r.OriginalName} → {r.CurrentName}"+(r.Error is null?"":" — "+r.Error)).Take(100));
            _grid.ItemsSource=result.Outcomes.Select(o=>new {Item=new{Name=o.OriginalName},Name=o.CurrentName,Problem=o.Error}).ToList();
            if(_panel.Location==_location)await _panel.RefreshAsync();
            var other=_main.Panel(_panel.Side.Other());if(other.Location==_location)await other.RefreshAsync();
            _cancel.Content=L("Close");
        }
        catch(Exception e){_status.Text=e.Message;}
        finally{_work=null;_fields.IsEnabled=false;}
    }
}
