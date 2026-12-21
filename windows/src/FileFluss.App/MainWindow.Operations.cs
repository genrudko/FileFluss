// FileFluss Windows fork — GPL-3.0-or-later.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using FileFluss.App.Views;
using FileFluss.App.Views.Dialogs;
using FileFluss.Core.Models;
using static FileFluss.Core.Localization;

namespace FileFluss.App;
public partial class MainWindow
{
    private bool CanBatchRename()=>_vm.ActivePanel.Provider?.CanRenameWithoutOverwrite==true&&!_vm.ActivePanel.IsReadOnly&&
        _vm.ActivePanel.Selection.Count>0&&_vm.ActivePanel.Selection.All(r=>r.Item.IsModifiable&&!r.Item.IsSymlink);
    private void ShowBatchRename()
    {
        if(CanBatchRename())new BatchRenameWindow(_vm,_vm.ActivePanel).ShowDialog();
    }
    private async Task UndoOperationAsync(bool redo)
    {
        if(redo?!_vm.Journal.CanRedo:!_vm.Journal.CanUndo)return;
        if(!MessageDialog.Confirm(this,L(redo?"Redo":"Undo"),L("Only unchanged local files can be reversed. Copied files are kept under recovery names.")+"\n"+L("Undo and redo can only rename files within the same volume."),L(redo?"Redo":"Undo")))return;
        try{await _vm.Journal.ReverseAsync(redo,_services.Tags);await _vm.Left.RefreshAsync();await _vm.Right.RefreshAsync();}
        catch(Exception e){MessageDialog.Error(this,L("Operation history"),e.Message);}
    }
    private sealed class JournalLabelConverter:IValueConverter
    {
        public object Convert(object value,Type type,object parameter,System.Globalization.CultureInfo culture)=>value is string key?L(key):value;
        public object ConvertBack(object value,Type type,object parameter,System.Globalization.CultureInfo culture)=>throw new NotSupportedException();
    }
    private void ShowOperationHistory()
    {
        var grid=new DataGrid{ItemsSource=_vm.Journal.Entries,AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,EnableRowVirtualization=true};
        foreach(var (title,property,width) in new[]{("Date","Date",140),("Operation","Operation",130),("Source","Source",220),("Destination","Destination",220),("Status","Status",100)})
            grid.Columns.Add(new DataGridTextColumn{Header=L(title),Binding=property is "Operation" or "Status"?new Binding(property){Converter=new JournalLabelConverter()}:new Binding(property),Width=width});
        Button undo=new Button{Content=L("Undo"),Margin=new Thickness(4)},redo=new Button{Content=L("Redo"),Margin=new Thickness(4)};
        var export=new Button{Content=L("Export"),Margin=new Thickness(4)};
        var window=new Window{Owner=this,Title=L("Operation history"),Width=930,Height=510,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        void Refresh(){undo.IsEnabled=_vm.Journal.CanUndo;redo.IsEnabled=_vm.Journal.CanRedo;}
        EventHandler changed=(_,_)=>Refresh();
        _vm.Journal.Changed+=changed;window.Closed+=(_,_)=>_vm.Journal.Changed-=changed;
        undo.Click+=async (_,_)=>await UndoOperationAsync(false);redo.Click+=async (_,_)=>await UndoOperationAsync(true);
        export.Click+=(_,_)=>{
            var dialog=new Microsoft.Win32.SaveFileDialog{Filter="JSON (*.json)|*.json",FileName="operations.json"};
            if(dialog.ShowDialog(window)==true)try{System.IO.File.WriteAllText(dialog.FileName,System.Text.Json.JsonSerializer.Serialize(_vm.Journal.Entries.Select(e=>e with{Files=null})));}catch(Exception e){MessageDialog.Error(window,L("Export"),e.Message);}
        };
        var root=new DockPanel{Margin=new Thickness(12)};var bar=new WrapPanel();bar.Children.Add(undo);bar.Children.Add(redo);bar.Children.Add(export);DockPanel.SetDock(bar,Dock.Top);root.Children.Add(bar);root.Children.Add(grid);window.Content=root;Refresh();window.Show();
    }
}
