// FileFluss Windows fork — GPL-3.0-or-later.
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using FileFluss.App.Views.Dialogs;
using static FileFluss.Core.Localization;

namespace FileFluss.App.Services;

/// <summary>Supported client handoff when no classic shell verb is exposed. Windows AppsFolder
/// opens an installed client, and a standard CF_HDROP drag carries the exact selection.
/// No undocumented Quick Share arguments, synthetic clicks, or automatic sending.</summary>
internal static class QuickShareHandoff
{
    internal static bool IsClientName(string? name)=>new[]{"Quick Share","Quick Share from Google","Nearby Share","Nearby Share from Google"}
        .Contains(name?.Trim(),StringComparer.OrdinalIgnoreCase);

    internal static bool TryOpenInstalledClient()
    {
        object? shell=null,folder=null,items=null;
        try{
            var type=Type.GetTypeFromProgID("Shell.Application");
            if(type is null)return false;
            shell=Activator.CreateInstance(type);
            if(shell is null)return false;
            folder=((dynamic)shell).NameSpace("shell:AppsFolder");
            if(folder is null)return false;
            items=((dynamic)folder).Items();
            if(items is null)return false;
            int count=(int)((dynamic)items).Count;
            for(int i=0;i<count;i++){
                object? item=null;
                try{
                    item=((dynamic)items).Item(i);
                    if(item is not null&&IsClientName((string)((dynamic)item).Name)){
                        ((dynamic)item).InvokeVerb("open");return true;
                    }
                }finally{Release(item);}
            }
        }catch(Exception e)when(e is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException){
            Core.Diagnostics.SupportLogger.Shared.Log($"Quick Share launch: {e.Message}","Share");
        }finally{Release(items);Release(folder);Release(shell);}
        return false;
    }

    private static void Release(object? obj)
    {if(obj is not null&&Marshal.IsComObject(obj))Marshal.ReleaseComObject(obj);}

    internal static DataObject FileDrop(IReadOnlyList<string> paths)
        =>new(DataFormats.FileDrop,paths.ToArray());

    public static void Show(Window owner,IReadOnlyList<string> paths,QuickShareIntegration.Installation? install,Func<Task> windowsShare)
    {
        var selection=paths.ToArray();
        var window=new Window{Owner=owner,Title=L("Quick Share"),Width=470,Height=365,MinWidth=380,MinHeight=300,
            WindowStartupLocation=WindowStartupLocation.Manual,ShowInTaskbar=false,Topmost=true};
        // Keep the drag source small and beside the client rather than hiding behind it.
        window.Left=Math.Clamp(owner.Left+24,SystemParameters.WorkArea.Left,Math.Max(SystemParameters.WorkArea.Left,SystemParameters.WorkArea.Right-window.Width));
        window.Top=Math.Clamp(owner.Top+85,SystemParameters.WorkArea.Top,Math.Max(SystemParameters.WorkArea.Top,SystemParameters.WorkArea.Bottom-window.Height));
        var root=new DockPanel{Margin=new Thickness(14)};
        var header=new StackPanel();
        header.Children.Add(new TextBlock{Text=L("Drag the files below into Quick Share."),FontSize=17,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap});
        var status=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,9)};
        header.Children.Add(status);DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        async Task Launch(){
            var opened=await Task.Run(()=>QuickShareIntegration.TryOpen(install));
            if(!opened)opened=TryOpenInstalledClient();
            status.Text=L(opened?"Drag the files below into Quick Share.":"Open the installed Quick Share app manually, then drag the files into its window.");
        }
        var footer=new WrapPanel{Margin=new Thickness(0,8,0,0),HorizontalAlignment=HorizontalAlignment.Right};
        var open=new Button{Content=L("Open Quick Share"),Margin=new Thickness(2)};
        var copy=new Button{Content=L("Copy paths"),Margin=new Thickness(2)};
        var close=new Button{Content=L("Close"),Margin=new Thickness(2)};
        var system=new Button{Content=L("Windows sharing"),Margin=new Thickness(2)};
        system.Click+=async (_,_)=>{
            try{
                await windowsShare();
                window.Close();
            }catch(Exception e){MessageDialog.Error(window,L("Share"),e.Message);}
        };
        open.Click+=async (_,_)=>await Launch();
        copy.Click+=(_,_)=>{try{Clipboard.SetText(string.Join(Environment.NewLine,selection));status.Text=L("Paths copied.");}
            catch(Exception e)when(e is ExternalException){MessageDialog.Error(window,L("Quick Share"),e.Message);}};
        close.Click+=(_,_)=>window.Close();
        footer.Children.Add(open);footer.Children.Add(system);footer.Children.Add(copy);footer.Children.Add(close);
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        var list=new ListBox{ItemsSource=selection.Select(p=>new ListBoxItem{Content=Path.GetFileName(p.TrimEnd('\\','/')) is {Length:>0} name?name:p,
            ToolTip=p,Padding=new Thickness(5)}).ToArray(),Cursor=Cursors.Hand};
        AutomationProperties.SetAutomationId(list,"QuickShareDragSelection");
        AutomationProperties.SetName(list,L("Drag the files below into Quick Share."));
        Point? start=null;
        list.PreviewMouseLeftButtonDown+=(_,e)=>start=e.GetPosition(list);
        list.PreviewMouseLeftButtonUp+=(_,_)=>start=null;
        list.PreviewMouseMove+=(_,e)=>{
            if(e.LeftButton!=MouseButtonState.Pressed||start is not {} p)return;
            var at=e.GetPosition(list);
            if(Math.Abs(p.X-at.X)<SystemParameters.MinimumHorizontalDragDistance&&Math.Abs(p.Y-at.Y)<SystemParameters.MinimumVerticalDragDistance)return;
            start=null;
            // Copy-only: the external target cannot remove the user's source files.
            DragDrop.DoDragDrop(list,FileDrop(selection),DragDropEffects.Copy);
        };
        root.Children.Add(list);window.Content=root;
        AutomationProperties.SetAutomationId(window,"QuickShareHandoff");
        status.Text=L("Open the installed Quick Share app manually, then drag the files into its window.");
        window.Show();_=Launch();
    }
}
