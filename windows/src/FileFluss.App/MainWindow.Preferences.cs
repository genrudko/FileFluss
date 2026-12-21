using System.IO;
using System.Windows;
using System.Windows.Controls;
using FileFluss.App.Views.Dialogs;
using FileFluss.Core.Models;
using FileFluss.Core.Settings;
using FileFluss.Native;
using static FileFluss.Core.Localization;
namespace FileFluss.App;

public partial class MainWindow
{
    private void ExportPreferences()
    {
        var d=new Microsoft.Win32.SaveFileDialog{Filter="FileFluss preferences (*.json)|*.json",FileName="filefluss-preferences.json"};
        if(d.ShowDialog(this)!=true)return;
        try{File.WriteAllText(d.FileName,PortablePreferences.Capture(_services.Settings).Export());}
        catch(Exception e){MessageDialog.Error(this,L("Export preferences"),e.Message);}
    }
    private void ImportPreferences()
    {
        var d=new Microsoft.Win32.OpenFileDialog{Filter="FileFluss preferences (*.json)|*.json",CheckFileExists=true};
        if(d.ShowDialog(this)!=true)return;
        try{
            if(new FileInfo(d.FileName).Length>1024*1024)throw new IOException(L("Preferences file is too large."));
            var preferences=PortablePreferences.Import(File.ReadAllText(d.FileName));
            if(!MessageDialog.Confirm(this,L("Import preferences"),L("Replace appearance and layout preferences? Accounts and credentials are not affected."),L("Import")))return;
            string backup=Path.Combine(_services.DataDirectory,"preferences-before-import.json");
            File.WriteAllText(backup,PortablePreferences.Capture(_services.Settings).Export());
            _services.SettingsStore.Batch(preferences.Apply);
        }catch(Exception e){MessageDialog.Error(this,L("Import preferences"),e.Message);}
    }
    private void SetExplorerIntegration()
    {
        try{
            bool enable=!ExplorerIntegration.Enabled;
            if(!MessageDialog.Confirm(this,L("Explorer integration"),L(enable?"Add the Open in FileFluss command for folders in Explorer?":"Remove the FileFluss command from Explorer?"),L(enable?"Enable":"Remove")))return;
            ExplorerIntegration.SetEnabled(enable,Environment.ProcessPath??throw new IOException("Executable unavailable."),L("Open in FileFluss"));
            MessageDialog.Info(this,L("Explorer integration"),L(enable?"Explorer command added for the current user.":"Explorer command removed."));
        }catch(Exception e){MessageDialog.Error(this,L("Explorer integration"),e.Message);}
    }
    private void ManageCustomTags()
    {
        var window=new Window{Owner=this,Title=L("Manage custom tags"),Width=480,Height=380,WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false};
        var tags=new System.Collections.ObjectModel.ObservableCollection<FileTag>(_services.Settings.CustomTags);
        var list=new ListBox{ItemsSource=tags,DisplayMemberPath="Name",Margin=new Thickness(0,0,0,10)};
        var name=new TextBox{MinWidth=170};var color=new ComboBox{MinWidth=110};
        foreach(var c in FileTags.MenuOrder)color.Items.Add(new ComboBoxItem{Content=L(c.EnglishName()),Tag=c});color.SelectedIndex=0;
        var root=new DockPanel{Margin=new Thickness(12)};var footer=new StackPanel();
        var fields=new WrapPanel();fields.Children.Add(name);fields.Children.Add(color);
        var add=new Button{Content=L("Add"),Margin=new Thickness(4)};fields.Children.Add(add);
        var remove=new Button{Content=L("Remove"),Margin=new Thickness(4)};fields.Children.Add(remove);footer.Children.Add(fields);
        var note=new TextBlock{Text=L("Removing a tag from this menu does not remove it from files."),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,6)};footer.Children.Add(note);
        var ok=new Button{Content=L("Save"),IsDefault=true,HorizontalAlignment=HorizontalAlignment.Right};footer.Children.Add(ok);
        add.Click+=(_,_)=>{
            if(color.SelectedItem is not ComboBoxItem{Tag:TagColor c})return;
            var next=PortablePreferences.NormalizeTags(tags.Append(new(name.Text,c)));
            if(next.Count<=tags.Count){note.Text=L("Enter a new tag name (up to 64 characters).");return;}
            tags.Clear();foreach(var t in next)tags.Add(t);name.Clear();
        };
        remove.Click+=(_,_)=>{if(list.SelectedItem is FileTag t)tags.Remove(t);};
        ok.Click+=(_,_)=>{_services.Settings.CustomTags=tags.ToList();window.DialogResult=true;};
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);root.Children.Add(list);window.Content=root;window.ShowDialog();
    }
}
