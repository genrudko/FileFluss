// FileFluss Windows fork — GPL-3.0-or-later.
using System.IO;
using System.Windows;
using System.Windows.Controls;
using FileFluss.App.ViewModels;
using FileFluss.Core.Formatting;
using FileFluss.Core.Models;
using FileFluss.Core.Services;
using FileFluss.Native;
using static FileFluss.Core.Localization;

namespace FileFluss.App.Views.Preview;

public sealed class FileInspectorControl:UserControl,IDisposable
{
    private readonly StackPanel _facts=new(){Margin=new Thickness(10)};
    private readonly TextBlock _status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(8,4,8,4)};
    private readonly Button _read=new(){Content=L("Read extended properties"),Margin=new Thickness(2)};
    private readonly Button _calculate=new(){Content=L("Calculate"),Margin=new Thickness(2)};
    private readonly Button _cancel=new(){Content=L("Cancel"),Margin=new Thickness(2),IsEnabled=false};
    private PanelViewModel? _panel;
    private FileRowViewModel? _row;
    private CancellationTokenSource? _work;
    private bool _disposed;

    public FileInspectorControl()
    {
        var root=new DockPanel();
        var buttons=new WrapPanel{Margin=new Thickness(6)};
        buttons.Children.Add(_read);buttons.Children.Add(_calculate);buttons.Children.Add(_cancel);
        DockPanel.SetDock(buttons,Dock.Bottom);root.Children.Add(buttons);
        DockPanel.SetDock(_status,Dock.Bottom);root.Children.Add(_status);
        root.Children.Add(new ScrollViewer{Content=_facts,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        Content=root;
        _read.Click+=async (_,_)=>await InspectAsync(false);
        _calculate.Click+=async (_,_)=>await InspectAsync(true);
        _cancel.Click+=(_,_)=>_work?.Cancel();
        Unloaded+=(_,_)=>_work?.Cancel();
    }

    public void ShowItem(PanelViewModel panel,FileRowViewModel? row)
    {
        if(_disposed)return;
        if(ReferenceEquals(panel,_panel)&&ReferenceEquals(row,_row))return;
        _work?.Cancel();_work=null;
        _panel=panel;_row=row;_status.Text=string.Empty;
        Render(row?.Item);
        UpdateButtons();
    }
    private void UpdateButtons()
    {
        _read.IsEnabled=!_disposed&&_work is null&&_panel?.Provider is not null&&_row is not null;
        _calculate.IsEnabled=_read.IsEnabled&&_row?.Item is {IsSymlink:false,Role:CloudItemRole.Normal};
        _calculate.Content=L(_row?.IsDirectory==true?"Calculate Folder Size":"Calculate SHA-256");
        _cancel.IsEnabled=_work is not null;
    }
    private void Render(CloudFileItem? item,IReadOnlyDictionary<FileListColumn,FilePropertyValue>? extra=null)
    {
        _facts.Children.Clear();
        if(item is null){_facts.Children.Add(new TextBlock{Text=L("No selection")});return;}
        _facts.Children.Add(new TextBlock{Text=item.Name,FontSize=17,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10)});
        foreach(var group in FileListColumns.Catalog.GroupBy(c=>c.CategoryKey))
        {
            var values=group.Select(c=>(c,Value:extra is not null&&extra.TryGetValue(c.Id,out var value)&&value.IsKnown?value:FileProperties.FromItem(item,c.Id,_row?.FolderSize,_row?.KindText,
                _row is null?null:string.Join(", ",_row.Tags.Select(t=>t.Name))))).Where(x=>x.c.CategoryKey=="General"||x.Value.IsKnown).ToList();
            if(values.Count==0)continue;
            _facts.Children.Add(new TextBlock{Text=L(group.Key),FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,8,0,4)});
            foreach(var (definition,value) in values)
            {
                var cell=new TextBox{Text=value.IsKnown?value.Text:"--",IsReadOnly=true,BorderThickness=new Thickness(0),TextWrapping=TextWrapping.Wrap,Padding=new Thickness(0),Margin=new Thickness(0,0,0,5)};
                cell.SetResourceReference(TextBox.BackgroundProperty,"LayerFillColorDefaultBrush");
                _facts.Children.Add(new TextBlock{Text=L(definition.TitleKey),Opacity=.7,FontSize=11});
                _facts.Children.Add(cell);
            }
        }
    }
    private async Task InspectAsync(bool calculate)
    {
        if(_work is not null||_row is not {} row||_panel?.Provider is not {} provider)return;
        using var cts=new CancellationTokenSource();
        _work=cts;UpdateButtons();_status.Text=L("Loading…");
        var directory=Path.Combine(Path.GetTempPath(),"FileFluss-inspect-"+Guid.NewGuid().ToString("N"));
        try
        {
            if(calculate)
            {
                if(row.IsDirectory)
                {
                    var result=await Task.Run(()=>FileInspection.InspectFolderAsync(provider,row.Item,p=>Dispatcher.BeginInvoke(()=>{
                        if(ReferenceEquals(_work,cts))_status.Text=$"{p.Files:N0} / {p.Folders:N0} — {ByteFormatter.Format(p.Bytes)}";
                    }),cts.Token),cts.Token);
                    if(!ReferenceEquals(_work,cts))return;
                    _status.Text=$"{L("Files")}: {result.Files:N0} · {L("Folders")}: {result.Folders:N0}\n{ByteFormatter.Format(result.Bytes)}"+(result.Complete?"":" · "+L("Incomplete result"));
                }
                else
                {
                    var hash=await Task.Run(()=>FileInspection.Sha256Async(provider,row.Item,directory,n=>Dispatcher.BeginInvoke(()=>{
                        if(ReferenceEquals(_work,cts))_status.Text=ByteFormatter.Format(n);
                    }),cts.Token),cts.Token);
                    if(!ReferenceEquals(_work,cts))return;
                    _status.Text="SHA-256: "+hash;
                    _facts.Children.Add(new TextBox{Text=hash,IsReadOnly=true,TextWrapping=TextWrapping.Wrap});
                }
            }
            else
            {
                var result=await Task.Run(async ()=>{
                    var item=await provider.GetFileMetadataAsync(row.Path,cts.Token);
                    var extra=provider.IsLocal?ShellMetadata.Read(item,FileListColumns.Catalog.Select(c=>c.Id),cts.Token):new Dictionary<FileListColumn,FilePropertyValue>();
                    return (item,extra);
                },cts.Token);
                if(!ReferenceEquals(_work,cts))return;
                Render(result.item,result.extra);_status.Text=L("Properties");
            }
        }
        catch(OperationCanceledException){if(ReferenceEquals(_work,cts))_status.Text=L("Canceled");}
        catch(Exception e){if(ReferenceEquals(_work,cts))_status.Text=e.Message;}
        finally
        {
            try{if(Directory.Exists(directory))Directory.Delete(directory,true);}catch(IOException){}
            if(ReferenceEquals(_work,cts)){_work=null;UpdateButtons();}
        }
    }
    public void Dispose(){_disposed=true;_work?.Cancel();_work=null;UpdateButtons();}
}
