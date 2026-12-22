// FileFluss Windows fork - GPL-3.0-or-later.
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using FileFluss.Core.Models;
using FileFluss.Core.Formatting;
using static FileFluss.Core.Localization;

namespace FileFluss.App.Views;

/// <summary>Dedicated, read-only search results within the originating file panel.
/// Opening a hit reveals its real folder; ordinary file operations resume there.</summary>
internal sealed class FolderSearchResults:DockPanel
{
    private readonly DataGrid _rows=new(){AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,
        EnableRowVirtualization=true,EnableColumnVirtualization=true,SelectionMode=DataGridSelectionMode.Single,
        SelectionUnit=DataGridSelectionUnit.FullRow};
    private readonly TextBlock _status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(5,3,5,3)};
    private readonly Button _open=new(){Content=L("Open location"),Margin=new Thickness(2),IsEnabled=false};
    private readonly Button _cancel=new(){Content=L("Cancel"),Margin=new Thickness(2)};
    public event Action? CloseRequested,CancelRequested;
    public event Action<CloudFileItem>? OpenRequested;
    private sealed record Row(CloudFileItem Item){
        public string Name=>Item.Name;
        public string Path=>Item.Path;
        public string Size=>Item.IsDirectory?"—":ByteFormatter.Format(Item.Size);
    }
    public FolderSearchResults()
    {
        SetResourceReference(BackgroundProperty,"SolidBackgroundFillColorBaseBrush");
        AutomationProperties.SetAutomationId(this,"FolderSearchResults");
        AutomationProperties.SetAutomationId(_rows,"FolderSearchGrid");
        AutomationProperties.SetAutomationId(_status,"FolderSearchStatus");
        AutomationProperties.SetAutomationId(_open,"FolderSearchOpen");
        AutomationProperties.SetAutomationId(_cancel,"FolderSearchCancel");
        var close=new Button{Content=L("Close search"),Margin=new Thickness(2)};
        AutomationProperties.SetAutomationId(close,"FolderSearchClose");
        var tools=new WrapPanel{Margin=new Thickness(5,4,5,0)};
        tools.Children.Add(_open);tools.Children.Add(_cancel);tools.Children.Add(close);
        SetDock(tools,Dock.Top);Children.Add(tools);
        SetDock(_status,Dock.Bottom);Children.Add(_status);
        foreach(var (title,property,width) in new[]{("Name","Name",170),("Full path","Path",260),("Size","Size",80)})
            _rows.Columns.Add(new DataGridTextColumn{Header=L(title),Binding=new Binding(property),Width=new DataGridLength(width)});
        Children.Add(_rows);
        _rows.SelectionChanged+=(_,_)=>_open.IsEnabled=_rows.SelectedItem is Row;
        _rows.MouseDoubleClick+=(_,e)=>{if(e.OriginalSource is DependencyObject source&&ItemsControl.ContainerFromElement(_rows,source) is DataGridRow)OpenSelected();};
        _rows.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;OpenSelected();}else if(e.Key==Key.Escape){e.Handled=true;CloseRequested?.Invoke();}};
        _open.Click+=(_,_)=>OpenSelected();
        _cancel.Click+=(_,_)=>CancelRequested?.Invoke();
        close.Click+=(_,_)=>CloseRequested?.Invoke();
        // Never forward file drops through the search result view to a hidden directory.
        PreviewDragOver+=(_,e)=>{e.Effects=DragDropEffects.None;e.Handled=true;};
        PreviewDrop+=(_,e)=>{e.Effects=DragDropEffects.None;e.Handled=true;};
    }
    private void OpenSelected(){if(_rows.SelectedItem is Row row)OpenRequested?.Invoke(row.Item);}
    public void Begin(string scope)
    {
        _rows.ItemsSource=null;_cancel.IsEnabled=true;_status.Text=L("Searching in {0}…",scope);
    }
    public void ShowResult(IReadOnlyList<CloudFileItem> items,string status)
    {
        _rows.ItemsSource=items.Select(i=>new Row(i)).ToArray();_cancel.IsEnabled=false;_status.Text=status;
    }
    public void Finish(string status){_cancel.IsEnabled=false;_status.Text=status;}
    public void FocusResults()=>_rows.Focus();
}
