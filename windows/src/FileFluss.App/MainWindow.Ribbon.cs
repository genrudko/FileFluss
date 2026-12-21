// FileFluss Windows fork — GPL-3.0-or-later.
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using FileFluss.App.ViewModels;
using FileFluss.Core.Commands;
using FileFluss.Core.Models;
using FileFluss.Core.Providers;
using static FileFluss.Core.Localization;

namespace FileFluss.App;

public partial class MainWindow
{
    private readonly List<(ButtonBase Button,Func<bool> Enabled)> _ribbonActions=[];
    private string _ribbonPage="Home";
    private bool _ribbonRefreshPending;

    private PanelViewModel RibbonPanel=>_vm.ActivePanel;
    private static readonly string[] RibbonPages=["Home","View","Network and cloud","Share","Tools","Context"];
    private static readonly KeyboardCommand[] QuickCommands=[
        KeyboardCommand.NewFolder,KeyboardCommand.CopyFiles,KeyboardCommand.CutFiles,
        KeyboardCommand.PasteFiles,KeyboardCommand.Rename,KeyboardCommand.GetInfo,
        KeyboardCommand.RefreshActive,KeyboardCommand.OpenSearch,KeyboardCommand.NewTab,
        KeyboardCommand.QuickLook,KeyboardCommand.CopyPath];

    private void InitializeRibbon()
    {
        _vm.PropertyChanged+=(_,_)=>ScheduleRibbonState();
        _vm.Left.PropertyChanged+=RibbonPanelChanged;
        _vm.Right.PropertyChanged+=RibbonPanelChanged;
        _services.SettingsStore.Changed+=(_,name)=>{
            if(name is null or nameof(Core.Settings.AppSettings.UseRibbon) or nameof(Core.Settings.AppSettings.RibbonCollapsed)
                or nameof(Core.Settings.AppSettings.QuickAccessCommands))BuildRibbon();
        };
        Core.Localization.LanguageChanged+=(_,_)=>BuildRibbon();
        BuildRibbon();
    }

    private void RibbonPanelChanged(object? sender,System.ComponentModel.PropertyChangedEventArgs e)
    {
        if(e.PropertyName is nameof(PanelViewModel.Selection) or nameof(PanelViewModel.Location) or nameof(PanelViewModel.IsReadOnly)
            or nameof(PanelViewModel.IsOffline) or nameof(PanelViewModel.IsLoading) or nameof(PanelViewModel.IsReadingProperties)
            or nameof(PanelViewModel.ShowHiddenFiles) or nameof(PanelViewModel.Provider) or nameof(PanelViewModel.CanAddTab)
            or nameof(PanelViewModel.CanCloseTab))ScheduleRibbonState();
    }

    private void ScheduleRibbonState()
    {
        if(_ribbonRefreshPending)return;
        _ribbonRefreshPending=true;
        Dispatcher.BeginInvoke(()=>{
            _ribbonRefreshPending=false;
            UpdateRibbonState();
        },DispatcherPriority.Background);
    }

    private void UpdateRibbonState()
    {
        foreach(var (button,enabled) in _ribbonActions)button.IsEnabled=enabled();
    }

    private bool CanRibbon(KeyboardCommand command)
    {
        if(!_vm.IsCommandEnabled(command))return false;
        var panel=RibbonPanel;
        bool selected=panel.Selection.Count>0;
        bool writable=selected && panel.Selection.All(r=>r.Item.IsModifiable) && !panel.IsReadOnly;
        return command switch {
            KeyboardCommand.Rename or KeyboardCommand.CutFiles or KeyboardCommand.MoveToOtherPanel
                or KeyboardCommand.Duplicate or KeyboardCommand.DeleteToTrash=>writable,
            KeyboardCommand.CopyFiles or KeyboardCommand.CopyToOtherPanel=>selected && panel.Provider is not null && !panel.IsOffline,
            KeyboardCommand.PasteFiles=>panel.Provider is not null && !panel.IsReadOnly && (!panel.IsLocal || panel.CurrentPath.Length>0),
            KeyboardCommand.QuickLook=>selected && !panel.IsOffline,
            KeyboardCommand.OpenInTerminal=>panel.IsLocal && panel.CurrentPath.Length>0,
            KeyboardCommand.OpenDirectory=>selected,
            _=>true
        };
    }

    private Button RibbonButton(string title,Action execute,Func<bool>? enabled=null,string? id=null)
    {
        var button=new Button {Content=L(title),Margin=new Thickness(2),Padding=new Thickness(10,4,10,4),
            VerticalAlignment=VerticalAlignment.Center,MinHeight=28};
        button.Tag=new RibbonVisual(L(title),title);
        button.Style=(Style)FindResource("RibbonActionButton");
        AutomationProperties.SetName(button,L(title));
        if(id is not null)AutomationProperties.SetAutomationId(button,id);
        Func<bool> test=enabled??(()=>true);
        button.Click+=(_,_)=>{if(test())execute();};
        _ribbonActions.Add((button,test));
        return button;
    }

    private Button RibbonCommand(KeyboardCommand command,string? title=null)
    {
        var b=RibbonButton(title??command.DisplayName(),()=>_= _vm.ExecuteAsync(command),()=>CanRibbon(command),"Ribbon"+command);
        b.Tag=new RibbonVisual(L(title??command.DisplayName()),command.ToString());
        var shortcut=_services.Keyboard.BindingFor(command)?.DisplayString;
        b.ToolTip=string.IsNullOrEmpty(shortcut)?L(command.DisplayName()):L(command.DisplayName())+" ("+shortcut+")";
        if(QuickCommands.Contains(command))
        {
            var menu=new ContextMenu();
            var pin=new MenuItem{Header=L("Add to quick access")};
            pin.Click+=(_,_)=>SetQuickCommand(command,!PinnedCommands().Contains(command));
            menu.Opened+=(_,_)=>pin.Header=L(PinnedCommands().Contains(command)?"Remove from quick access":"Add to quick access");
            menu.Items.Add(pin);b.ContextMenu=menu;
        }
        return b;
    }

    private KeyboardCommand[] PinnedCommands()=>(_services.Settings.QuickAccessCommands??[])
        .Where(c=>QuickCommands.Contains(c)).Distinct().Take(8).ToArray();

    private void SetQuickCommand(KeyboardCommand command,bool add)
    {
        var current=PinnedCommands().ToList();
        if(add && current.Count<8 && !current.Contains(command))current.Add(command);
        else if(!add)current.Remove(command);
        _services.Settings.QuickAccessCommands=current;
    }

    private Button RibbonMenuButton(string title,Func<MenuItem> create)
    {
        var b=RibbonButton(title,()=>{},id:"RibbonMenu"+title.Replace(" ",""));
        b.Tag=new RibbonVisual(L(title),title,true);
        b.Click+=(_,_)=>{
            var source=create();
            var menu=new ContextMenu{PlacementTarget=b,Placement=PlacementMode.Bottom};
            if(!source.IsEnabled)return;
            if(title=="New"){menu.Items.Add(source);}
            else while(source.Items.Count>0){var item=source.Items[0];source.Items.RemoveAt(0);menu.Items.Add(item);}
            b.ContextMenu=menu;menu.IsOpen=true;
        };
        return b;
    }

    private void BuildRibbon()
    {
        _ribbonActions.Clear();
        RibbonHost.Children.Clear();
        var settings=_services.Settings;
        RibbonHost.Visibility=settings.UseRibbon?Visibility.Visible:Visibility.Collapsed;
        // The traditional menu and navigation controls always remain accessible.
        var compact=settings.UseRibbon?Visibility.Collapsed:Visibility.Visible;
        SyncButton.Visibility=compact;
        CompareButton.Visibility=compact;
        CloudButton.Visibility=compact;
        HiddenButton.Visibility=compact;
        if(!settings.UseRibbon)return;

        var bar=new DockPanel{Margin=new Thickness(8,0,8,2)};
        var right=new StackPanel{Orientation=Orientation.Horizontal};
        DockPanel.SetDock(right,Dock.Right);bar.Children.Add(right);
        var toggle=RibbonButton(settings.RibbonCollapsed?"Expand ribbon":"Collapse ribbon",
            ()=>settings.RibbonCollapsed=!settings.RibbonCollapsed,id:"RibbonCollapse");
        right.Children.Add(toggle);
        right.Children.Add(RibbonButton("Compact toolbar",()=>settings.UseRibbon=false,id:"RibbonCompact"));

        var headers=new StackPanel{Orientation=Orientation.Horizontal};
        foreach(var page in RibbonPages)
        {
            var title=page=="Home"?L("Ribbon home"):L(page);
            var tab=new Button{Content=title,FontWeight=page==_ribbonPage?FontWeights.SemiBold:FontWeights.Normal,
                Margin=new Thickness(0),Padding=new Thickness(12,5,12,5),Style=(Style)FindResource("RibbonTabButton")};
            AutomationProperties.SetName(tab,title);
            if(page==_ribbonPage){tab.BorderThickness=new Thickness(0,0,0,2);tab.SetResourceReference(Button.BorderBrushProperty,"AccentTextBrush");}
            tab.PreviewMouseLeftButtonDown+=(_,e)=>{if(e.ClickCount==2&&page==_ribbonPage){e.Handled=true;settings.RibbonCollapsed=!settings.RibbonCollapsed;}};
            AutomationProperties.SetAutomationId(tab,"RibbonTab"+page.Replace(" ",""));
            tab.Click+=(_,_)=>{
                bool changed=_ribbonPage!=page;
                _ribbonPage=page;
                if(settings.RibbonCollapsed)settings.RibbonCollapsed=false;
                else if(changed)BuildRibbon();
            };
            headers.Children.Add(tab);
        }
        bar.Children.Add(new ScrollViewer{Content=headers,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility=ScrollBarVisibility.Disabled});
        RibbonHost.Children.Add(bar);

        var quick=new WrapPanel{Margin=new Thickness(8,0,8,2)};
        foreach(var c in PinnedCommands()){var b=RibbonCommand(c);DecorateRibbonAction(b,false);quick.Children.Add(b);}
        var customize=RibbonMenuButton("Quick access",()=>{
            var menu=new MenuItem();
            var pins=PinnedCommands();
            foreach(var command in QuickCommands)
            {
                var item=new MenuItem{Header=L(command.DisplayName()),IsCheckable=true,IsChecked=pins.Contains(command),
                    IsEnabled=pins.Contains(command)||pins.Length<8};
                item.Click+=(_,_)=>SetQuickCommand(command,item.IsChecked);
                menu.Items.Add(item);
            }
            return menu;
        });
        quick.Children.Add(customize);
        DecorateRibbonAction(customize,false);
        RibbonHost.Children.Add(quick);
        if(settings.RibbonCollapsed){UpdateRibbonState();return;}

        var groups=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,0,0,12)};
        void Group(string title,params ButtonBase[] actions)
        {
            var panel=new DockPanel{LastChildFill=true,Margin=new Thickness(8,1,8,1),Height=120};
            var caption=new TextBlock{Text=L(title),FontSize=11,HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,4,0,2)};
            caption.SetResourceReference(TextBlock.ForegroundProperty,"TextFillColorSecondaryBrush");
            DockPanel.SetDock(caption,Dock.Bottom);panel.Children.Add(caption);
            var buttons=new StackPanel{Orientation=Orientation.Horizontal};
            var primary=actions.Length>0 && title is not ("Selection" or "Show" or "Panels" or "Preferences");
            if(primary){DecorateRibbonAction(actions[0],true);buttons.Children.Add(actions[0]);}
            var secondary=new StackPanel{Orientation=Orientation.Vertical};
            int n=0;
            foreach(var action in actions.Skip(primary?1:0))
            {
                if(n%3==0){secondary=new StackPanel{Orientation=Orientation.Vertical};buttons.Children.Add(secondary);}
                DecorateRibbonAction(action,false);secondary.Children.Add(action);n++;
            }
            panel.Children.Add(buttons);
            var boundary=new Border{BorderThickness=new Thickness(0,0,1,0),Child=panel};
            boundary.SetResourceReference(Border.BorderBrushProperty,"DividerStrokeColorDefaultBrush");
            groups.Children.Add(boundary);
        }

        Button C(KeyboardCommand c,string? label=null)=>RibbonCommand(c,label);
        switch(_ribbonPage)
        {
            case "View":
                Group("Layout",RibbonMenuButton("View",()=>View(_vm.ActiveSide).CreateViewMenu()),
                    RibbonButton("Choose columns…",()=>{RibbonPanel.ViewMode=FileListViewMode.List;View(_vm.ActiveSide).ChooseColumns();},id:"RibbonChooseColumns"));
                Group("Arrange",RibbonMenuButton("Sort By",()=>View(_vm.ActiveSide).CreateSortMenu()),
                    RibbonMenuButton("Group by",()=>View(_vm.ActiveSide).CreateGroupMenu()));
                Group("Show",C(KeyboardCommand.ToggleHiddenFiles),C(KeyboardCommand.QuickLook),
                    RibbonButton("Preview pane",TogglePreview,id:"RibbonPreviewPane"),RibbonButton("Details pane",ToggleDetails,id:"RibbonDetailsPane"),
                    RibbonButton("File extensions",()=>settings.HideFileExtensions=!settings.HideFileExtensions));
                Group("Panels",RibbonButton("Single Pane",()=>_vm.SinglePaneMode=!_vm.SinglePaneMode),
                    RibbonButton("Folder tree",()=>settings.ShowFolderTree=!settings.ShowFolderTree,id:"RibbonFolderTree"),RibbonMenuButton("Workspaces",WorkspaceMenu),
                    C(KeyboardCommand.SwapPanels),C(KeyboardCommand.RefreshActive));
                break;
            case "Network and cloud":
                Group("Cloud Accounts",RibbonButton("Add Cloud Account…",ShowAddAccount),RibbonButton("Cloud Accounts",()=>ShowSettings("cloud")));
                Group("Synchronization",C(KeyboardCommand.SyncPanels),C(KeyboardCommand.CompareFolders),C(KeyboardCommand.TargetToSource));
                Group("Navigation",C(KeyboardCommand.IndexCurrentSource),C(KeyboardCommand.RefreshAll));
                break;
            case "Share":
                Group("Send",RibbonButton("Windows sharing",()=>_=FileFluss.App.Services.WindowsShare.SendAsync(_vm,RibbonPanel,"windows"),()=>FileFluss.App.Services.WindowsShare.CanShare(RibbonPanel)),
                    RibbonButton("Quick Share",()=>_=FileFluss.App.Services.WindowsShare.SendAsync(_vm,RibbonPanel,"quick"),()=>FileFluss.App.Services.WindowsShare.CanShare(RibbonPanel)),
                    RibbonButton("Email",()=>_=FileFluss.App.Services.WindowsShare.SendAsync(_vm,RibbonPanel,"mail"),()=>FileFluss.App.Services.WindowsShare.CanShare(RibbonPanel)&&RibbonPanel.Selection.All(r=>!r.IsDirectory)),RibbonButton("Windows commands",()=>Views.ShellMenus.ShowNative(_vm,RibbonPanel),()=>RibbonPanel.IsLocal&&RibbonPanel.Selection.Count>0));
                Group("Share",RibbonButton("Share Link…",()=>{
                    var row=RibbonPanel.Selection.SingleOrDefault();if(row is not null)ShowShareLink(RibbonPanel,row.Item);
                },()=>RibbonPanel.Selection.Count==1 && !RibbonPanel.Selection[0].IsDirectory &&
                    RibbonPanel.Selection[0].Item.Role==CloudItemRole.Normal && RibbonPanel.Provider is CloudProvider cloud &&
                    cloud.ShareLinkCapabilities.CanCreate && !RibbonPanel.IsOffline),C(KeyboardCommand.CopyPath));
                break;
            case "Tools":
                Group("Transfers",RibbonButton("Transfer center",()=>FileFluss.App.Views.TransferCenterWindow.Show(this,_services.Transfers)));
                Group("Search",C(KeyboardCommand.OpenSearch),C(KeyboardCommand.QuickFilter),
                    RibbonButton("Advanced search",()=>new Views.Search.AdvancedSearchWindow(_vm).Show(),id:"RibbonAdvancedSearch"),
                    RibbonButton("Find Duplicates…",()=>WindowsRegistry.Duplicates?.Invoke(this,_vm),()=>WindowsRegistry.Duplicates is not null));
                Group("Storage",RibbonButton("Storage Analysis…",()=>ShowStorageAnalysis(RibbonPanel.Location)),C(KeyboardCommand.IndexCurrentSource));
                Group("Tools",C(KeyboardCommand.OpenInTerminal),C(KeyboardCommand.OpenSettings),RibbonButton("Operation history",ShowOperationHistory));
                Group("Preferences",RibbonButton("Export preferences",ExportPreferences),RibbonButton("Import preferences",ImportPreferences),
                    RibbonButton("Explorer integration",SetExplorerIntegration),RibbonButton("Manage custom tags",ManageCustomTags));
                break;
            case "Context":
                Group("Properties",C(KeyboardCommand.GetInfo),C(KeyboardCommand.QuickLook),
                    RibbonButton("Read extended properties",()=>_=RibbonPanel.ReadExtendedPropertiesAsync(true),
                        ()=>RibbonPanel.IsLocal&&!RibbonPanel.IsLoading&&!RibbonPanel.IsReadingProperties&&RibbonPanel.Selection.Count>0));
                Group("File",C(KeyboardCommand.OpenDirectory),C(KeyboardCommand.Rename),C(KeyboardCommand.Duplicate));
                break;
            default:
                Group("Clipboard",C(KeyboardCommand.CopyFiles),C(KeyboardCommand.CutFiles),C(KeyboardCommand.PasteFiles),C(KeyboardCommand.CopyPath));
                Group("Organize",C(KeyboardCommand.CopyToOtherPanel),C(KeyboardCommand.MoveToOtherPanel),
                    C(KeyboardCommand.Rename),C(KeyboardCommand.DeleteToTrash));
                Group("New",RibbonMenuButton("New",()=>Views.ShellMenus.New(_vm,RibbonPanel)),C(KeyboardCommand.NewTab),RibbonButton("Batch rename",ShowBatchRename,CanBatchRename,id:"RibbonBatchRename"));
                Group("Selection",C(KeyboardCommand.SelectAll),C(KeyboardCommand.DeselectAll),C(KeyboardCommand.InvertSelection),C(KeyboardCommand.GetInfo));
                break;
        }
        RibbonHost.Children.Add(new ScrollViewer{Content=groups,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,Margin=new Thickness(8,0,8,4)});
        UpdateRibbonState();
    }
}
