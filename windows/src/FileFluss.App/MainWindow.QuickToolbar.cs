// FileFluss Windows fork - GPL-3.0-or-later.
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using FileFluss.Core.Commands;
using FileFluss.Core.Settings;
using FileFluss.App.Views;
using static FileFluss.Core.Localization;

namespace FileFluss.App;

public partial class MainWindow
{
    private readonly Dictionary<string,ButtonBase> _quickButtons=new(StringComparer.Ordinal);
    private bool _quickToolbarReady;
    private string? _lastQuickTransferCaption;
    private void InitializeQuickToolbar()
    {
        void Register(string id,ButtonBase button)
        {
            button.DataContext=_vm;
            _quickButtons[id]=button;
        }
        Register(nameof(KeyboardCommand.RefreshAll),RefreshButton);
        Register(nameof(KeyboardCommand.OpenSearch),SearchButton);
        Register(NavigationQuickToolbar.Transfers,TransfersButton);
        Register(NavigationQuickToolbar.SinglePane,PanesButton);
        Register(nameof(KeyboardCommand.SyncPanels),SyncButton);
        Register(nameof(KeyboardCommand.CompareFolders),CompareButton);
        Register(NavigationQuickToolbar.Cloud,CloudButton);
        Register(nameof(KeyboardCommand.ToggleHiddenFiles),HiddenButton);
        Register(NavigationQuickToolbar.CopyMode,CopyModeButton);
        Register(NavigationQuickToolbar.MoveMode,MoveModeButton);
        foreach(var command in Enum.GetValues<KeyboardCommand>())
        {
            if(_quickButtons.ContainsKey(command.ToString()))continue;
            var button=new Button();
            button.Click+=async (_,_)=>{if(CanRibbon(command))await _vm.ExecuteAsync(command);};
            Register(command.ToString(),button);
        }
        QuickToolbarEdit.Click+=(_,_)=>EditNavigationQuickToolbar();
        QuickToolbarItems.Loaded+=(_,_)=>{
            QuickToolbarItems.ApplyTemplate();
            if(QuickToolbarItems.Template.FindName("OverflowButton",QuickToolbarItems) is ToggleButton overflow)
            {
                AutomationProperties.SetAutomationId(overflow,"QuickToolbarOverflow");
                AutomationProperties.SetName(overflow,L("More commands"));
                overflow.ToolTip=L("More commands");
            }
        };
        NavigationRow.SizeChanged+=(_,_)=>FitQuickToolbar();
        _services.SettingsStore.Changed+=(_,name)=>{
            if(name is null or nameof(AppSettings.NavigationQuickCommands) or nameof(AppSettings.NavigationQuickLabels))
                UpdateQuickToolbarForMode();
        };
        _quickToolbarReady=true;
        UpdateQuickToolbarForMode();
    }
    private List<string> QuickToolbarCommands()=>NavigationQuickToolbar.Normalize(_services.Settings.NavigationQuickCommands)
        ?? NavigationQuickToolbar.Defaults(!_services.Settings.UseRibbon);
    internal static string NavigationCommandTitle(string id)=>L(id switch{
        NavigationQuickToolbar.Transfers=>"Transfers",
        NavigationQuickToolbar.SinglePane=>"Single Pane",
        NavigationQuickToolbar.CopyMode=>"Copy Mode",
        NavigationQuickToolbar.MoveMode=>"Move Mode",
        NavigationQuickToolbar.Cloud=>"Cloud",
        nameof(KeyboardCommand.RefreshAll)=>"Refresh",
        nameof(KeyboardCommand.SyncPanels)=>"Sync",
        nameof(KeyboardCommand.CompareFolders)=>"Compare",
        nameof(KeyboardCommand.ToggleHiddenFiles)=>"Hidden Files",
        _=>Enum.TryParse<KeyboardCommand>(id,out var command)?command.DisplayName():id
    });
    private void FitQuickToolbar()
    {
        if(NavigationRow.ActualWidth<=0)return;
        // The native WPF toolbar owns overflow; reserve the majority of the row for
        // navigation and search, independent of the number of selected commands.
        QuickToolbarItems.MaxWidth=Math.Max(36,Math.Min(NavigationRow.ActualWidth*.37,
            NavigationRow.ActualWidth-96-150-132-64));
    }
    private void UpdateQuickToolbarForMode()
    {
        if(!_quickToolbarReady)return;
        if(_transfersPopup?.IsOpen==true)_transfersPopup.IsOpen=false;
        QuickToolbarItems.Items.Clear();
        QuickToolbarDefaults.Children.Clear();
        foreach(var id in QuickToolbarCommands())
        {
            var button=_quickButtons[id];
            string title=NavigationCommandTitle(id);
            button.Style=(Style)FindResource("NavigationQuickButton");
            button.Padding=new Thickness(5,3,5,3);
            button.MinWidth=30;
            button.Height=32;
            button.Visibility=Visibility.Visible;
            SetQuickToolbarContent(id,button,title);
            AutomationProperties.SetName(button,title);
            AutomationProperties.SetAutomationId(button,id==NavigationQuickToolbar.SinglePane?"NavigationPaneMode":"QuickCommand"+id);
            button.ToolTip=title;
            ToolBar.SetOverflowMode(button,OverflowMode.AsNeeded);
            QuickToolbarItems.Items.Add(button);
        }
        // Keep the original toggle bindings and popup anchor valid, even if unpinned.
        foreach(var button in _quickButtons.Values)
            if(!QuickToolbarItems.Items.Contains(button))QuickToolbarDefaults.Children.Add(button);
        FitQuickToolbar();
        UpdateQuickCommandState();
        _lastQuickTransferCaption=null;
        UpdateQuickTransferCaption();
    }
    private void SetQuickToolbarContent(string id,ButtonBase button,string title,bool forceLabel=false)
    {
        var artKey=id switch{
            NavigationQuickToolbar.Transfers=>"Transfer center",NavigationQuickToolbar.SinglePane=>"Single Pane",
            NavigationQuickToolbar.CopyMode=>"CopyToOtherPanel",NavigationQuickToolbar.MoveMode=>"MoveToOtherPanel",
            NavigationQuickToolbar.Cloud=>"Cloud Accounts",
            nameof(KeyboardCommand.ToggleSelection)=>"SelectAll",
            nameof(KeyboardCommand.SortByName) or nameof(KeyboardCommand.SortByDate) or nameof(KeyboardCommand.SortBySize) or nameof(KeyboardCommand.SortByKind)=>"Sort By",
            nameof(KeyboardCommand.ViewAsList)=>"Choose columns…",
            nameof(KeyboardCommand.ViewAsGallery)=>"View",
            nameof(KeyboardCommand.ToggleActivePanel)=>"SwapPanels",
            nameof(KeyboardCommand.OpenInOtherPanel)=>"TargetToSource",
            nameof(KeyboardCommand.FocusPathBar)=>"CopyPath",
            nameof(KeyboardCommand.JumpToRoot)=>"OpenDirectory",
            _=>id
        };
        var body=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        if(Services.RibbonIconCatalog.Keys.Contains(artKey))body.Children.Add(RibbonIcon(artKey,18));
        else
        {
            var glyph=new TextBlock{Text=id switch{
                nameof(KeyboardCommand.HistoryBack)=>"\uE72B",nameof(KeyboardCommand.HistoryForward)=>"\uE72A",
                nameof(KeyboardCommand.ParentDirectory)=>"\uE74A",nameof(KeyboardCommand.CloseTab)=>"\uE8BB",
                nameof(KeyboardCommand.NextTab)=>"\uE76C",nameof(KeyboardCommand.PreviousTab)=>"\uE76B",
                _=>"\uE713"
            },FontSize=16,VerticalAlignment=VerticalAlignment.Center};
            glyph.SetResourceReference(TextBlock.FontFamilyProperty,"IconFont");body.Children.Add(glyph);
        }
        var label=new TextBlock{Text=title,FontSize=12,Margin=new Thickness(5,0,0,0),VerticalAlignment=VerticalAlignment.Center};
        if(!forceLabel&&!_services.Settings.NavigationQuickLabels)
        {
            // The compact strip is icon-only; native overflow always has readable names.
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Collapsed));
            var trigger=new System.Windows.DataTrigger{Binding=new System.Windows.Data.Binding{Source=button,Path=new PropertyPath("(0)",ToolBar.IsOverflowItemProperty)},Value=true};
            trigger.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Visible));
            style.Triggers.Add(trigger);label.Style=style;
        }
        body.Children.Add(label);button.Content=body;
    }
    private void UpdateQuickCommandState()
    {
        if(!_quickToolbarReady)return;
        foreach(var (id,button) in _quickButtons)
            if(Enum.TryParse<KeyboardCommand>(id,out var command))
                button.IsEnabled=CanRibbon(command)&&(command!=KeyboardCommand.SyncPanels||!_vm.Left.IsReadOnly||!_vm.Right.IsReadOnly);
    }
    private void UpdateQuickTransferCaption()
    {
        if(!_quickToolbarReady)return;
        var fraction=_services.Transfers.RunningFraction;
        var title=fraction is {} running?$"{(int)Math.Round(running*100)}%":L("Transfers");
        if(title==_lastQuickTransferCaption)return;
        _lastQuickTransferCaption=title;
        SetQuickToolbarContent(NavigationQuickToolbar.Transfers,TransfersButton,title,fraction is not null);
    }
    private void EditNavigationQuickToolbar()
    {
        var settings=_services.Settings;
        var editor=new NavigationToolbarEditor(this,QuickToolbarCommands(),NavigationQuickToolbar.Defaults(!settings.UseRibbon),settings.NavigationQuickLabels,settings.NavigationQuickCommands is null);
        if(editor.ShowDialog()!=true)return;
        _services.SettingsStore.Batch(s=>{
            s.NavigationQuickCommands=editor.UseDefaults?null:editor.Commands.ToList();
            s.NavigationQuickLabels=editor.ShowLabels;
        });
    }
}
