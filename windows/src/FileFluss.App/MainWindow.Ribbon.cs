// FileFluss Windows fork — GPL-3.0-or-later.
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using System.Windows.Media;
using FileFluss.App.Views;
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
    private bool _updatingCommandMode;

    private PanelViewModel RibbonPanel=>_vm.ActivePanel;
    private static readonly string[] RibbonPages=["Home","View","Network and cloud","Share","Tools","Context"];
    private static readonly KeyboardCommand[] QuickCommands=[
        KeyboardCommand.NewFolder,KeyboardCommand.CopyFiles,KeyboardCommand.CutFiles,
        KeyboardCommand.PasteFiles,KeyboardCommand.Rename,KeyboardCommand.GetInfo,
        KeyboardCommand.RefreshActive,KeyboardCommand.OpenSearch,KeyboardCommand.NewTab,
        KeyboardCommand.QuickLook,KeyboardCommand.CopyPath];

    private void InitializeRibbon()
    {
        CommandModeSelector.SelectionChanged+=(_,_)=>{
            if(_updatingCommandMode||CommandModeSelector.SelectedIndex<0)return;
            var mode=CommandModeSelector.SelectedIndex;
            // Each setting change can synchronously rebuild the ribbon; keep the intended mode local.
            _services.Settings.RibbonCollapsed=mode==1;
            _services.Settings.UseRibbon=mode!=2;
        };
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
            or nameof(PanelViewModel.ShowHiddenFiles) or nameof(PanelViewModel.FolderSearchActive) or nameof(PanelViewModel.Provider) or nameof(PanelViewModel.CanAddTab)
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
        UpdateQuickCommandState();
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
        button.ToolTip=L(title);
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
        _updatingCommandMode=true;
        try{
            CommandModeSelector.ItemsSource=new[]{L("Expanded ribbon"),L("Collapsed ribbon"),L("Compact toolbar")};
            CommandModeSelector.SelectedIndex=!settings.UseRibbon?2:settings.RibbonCollapsed?1:0;
            CommandModeSelector.ToolTip=L("Command panel mode");
            AutomationProperties.SetName(CommandModeSelector,L("Command panel mode"));
        }finally{_updatingCommandMode=false;}
        RibbonTabsHost.Content=null;
        RibbonBorder.Visibility=settings.UseRibbon&&!settings.RibbonCollapsed?Visibility.Visible:Visibility.Collapsed;
        // The traditional menu and navigation controls always remain accessible.
        UpdateQuickToolbarForMode();
        if(!settings.UseRibbon)return;

        var bar=new DockPanel{Margin=new Thickness(4,0,4,0)};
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
        DecorateRibbonAction(customize,false);
        customize.Height=28;
        customize.MinHeight=0;
        customize.Padding=new Thickness(5,0,5,0);
        AutomationProperties.SetAutomationId(customize,"RibbonQuickAccessHeader");
        DockPanel.SetDock(customize,Dock.Right);bar.Children.Add(customize);
        var headers=new StackPanel{Orientation=Orientation.Horizontal};
        foreach(var page in RibbonPages)
        {
            var title=page=="Home"?L("Ribbon home"):L(page);
            var tab=new Button{Content=title,FontSize=13.5,FontWeight=page==_ribbonPage?FontWeights.SemiBold:FontWeights.Normal,
                Margin=new Thickness(0),Height=28,Padding=new Thickness(7,1,7,1),Style=(Style)FindResource("RibbonTabButton")};
            AutomationProperties.SetName(tab,title);
            if(page==_ribbonPage){
                tab.BorderThickness=new Thickness(0,0,0,2);
                tab.SetResourceReference(Button.BorderBrushProperty,"AccentTextBrush");
                tab.SetResourceReference(Button.BackgroundProperty,"LayerFillColorDefaultBrush");
            }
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
        AutomationProperties.SetAutomationId(headers,"RibbonTabStrip");
        bar.Children.Add(new ScrollViewer{Content=headers,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility=ScrollBarVisibility.Disabled});
        RibbonTabsHost.Content=bar;
        var pins=PinnedCommands();
        if(pins.Length>0){
            var quick=new WrapPanel{Margin=new Thickness(8,0,8,2)};
            foreach(var c in pins){var b=RibbonCommand(c);DecorateRibbonAction(b,false);quick.Children.Add(b);}
            if(settings.RibbonCollapsed){
                DockPanel.SetDock(quick,Dock.Bottom);bar.Children.Insert(0,quick);
            }else RibbonHost.Children.Add(quick);
        }
        if(settings.RibbonCollapsed){UpdateRibbonState();return;}

        var groups=new RibbonGroupStrip{Margin=new Thickness(0,0,0,3)};
        void Group(string title,params ButtonBase[] actions)
        {
            var panel=new DockPanel{LastChildFill=true,Margin=new Thickness(7,3,7,1)};
            var caption=new TextBlock{Text=L(title),FontSize=12,HorizontalAlignment=HorizontalAlignment.Center,
                Margin=new Thickness(0,3,0,1)};
            caption.SetResourceReference(TextBlock.ForegroundProperty,"TextFillColorSecondaryBrush");
            DockPanel.SetDock(caption,Dock.Bottom);panel.Children.Add(caption);
            var buttons=new Grid{VerticalAlignment=VerticalAlignment.Center};
            buttons.RowDefinitions.Add(new RowDefinition{Height=new GridLength(35)});
            buttons.RowDefinitions.Add(new RowDefinition{Height=new GridLength(35)});
            var primary=actions.Length>0 && title is not ("Selection" or "Show" or "Panels" or "Preferences");
            int col=0,n=0;
            if(primary){
                buttons.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star),MinWidth=104});
                DecorateRibbonAction(actions[0],true);
                Grid.SetRowSpan(actions[0],2);buttons.Children.Add(actions[0]);col++;
            }
            foreach(var action in actions.Skip(primary?1:0))
            {
                if(n%2==0)buttons.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
                DecorateRibbonAction(action,false);
                Grid.SetColumn(action,col+n/2);Grid.SetRow(action,n%2);buttons.Children.Add(action);n++;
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
                    RibbonButton("File extensions",()=>{settings.HideFileExtensions=!settings.HideFileExtensions;_=_vm.Left.RefreshAsync(true);_=_vm.Right.RefreshAsync(true);}));
                Group("Panels",RibbonButton("Single Pane",()=>_vm.SinglePaneMode=!_vm.SinglePaneMode),
                    RibbonButton("Folder tree",()=>settings.ShowFolderTree=!settings.ShowFolderTree,id:"RibbonFolderTree"),RibbonMenuButton("Workspaces",WorkspaceMenu),RibbonButton("Storage capacity",()=>settings.ShowTreeCapacity=!settings.ShowTreeCapacity,id:"RibbonStorageCapacity"),
                    C(KeyboardCommand.SwapPanels),C(KeyboardCommand.RefreshActive));
                break;
            case "Network and cloud":
                Group("Cloud Accounts",RibbonButton("Add Cloud Account…",ShowAddAccount),RibbonButton("Cloud Accounts",()=>ShowSettings("cloud")));
                Group("Synchronization",C(KeyboardCommand.SyncPanels),C(KeyboardCommand.CompareFolders),C(KeyboardCommand.TargetToSource));
                Group("Navigation",C(KeyboardCommand.IndexCurrentSource),C(KeyboardCommand.RefreshAll));
                break;
            case "Share":
                Group("Send",RibbonButton("Windows sharing",()=>_=FileFluss.App.Services.WindowsShare.SendAsync(_vm,RibbonPanel,"windows"),()=>FileFluss.App.Services.WindowsShare.CanShare(RibbonPanel)),
                    RibbonButton("Quick Share",()=>_=FileFluss.App.Services.WindowsShare.SendAsync(_vm,RibbonPanel,"quick"),()=>FileFluss.App.Services.WindowsShare.CanShare(RibbonPanel),id:"RibbonQuickShare"),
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
                Group("Tools",RibbonButton("Advanced search",()=>new Views.Search.AdvancedSearchWindow(_vm).Show()),
                    RibbonButton("Operation history",ShowOperationHistory),C(KeyboardCommand.OpenDirectory));
                break;
        }
        RibbonHost.Children.Add(new ScrollViewer{Content=groups,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,HorizontalContentAlignment=HorizontalAlignment.Stretch,Margin=new Thickness(4,0,4,1)});
        UpdateRibbonState();
    }
}
