// FileFluss Windows fork - GPL-3.0-or-later.
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using FileFluss.App.ViewModels;
using FileFluss.App.Views;
using FileFluss.Core.Models;
using static FileFluss.Core.Localization;

namespace FileFluss.App;

public partial class MainWindow
{
    private bool _navigationBarReady,_updatingFolderQuery;
    private PanelViewModel? _addressPanel;
    private int _addressRevision;
    private PanelViewModel? _shownNavigationPanel;
    private int _shownNavigationRevision=-1;
    private string? _shownBreadcrumbSignature;
    private void InitializeNavigationBar()
    {
        AddressEditButton.Click+=(_,_)=>BeginGlobalAddressEdit();
        AddressCrumbScroller.PreviewMouseLeftButtonDown+=(_,e)=>{
            if(e.OriginalSource is FrameworkElement source&&FindParent<Button>(source) is null)
                BeginGlobalAddressEdit();
        };
        AddressCrumbScroller.PreviewMouseWheel+=(_,e)=>{
            if(AddressCrumbScroller.ScrollableWidth<=0)return;
            AddressCrumbScroller.ScrollToHorizontalOffset(AddressCrumbScroller.HorizontalOffset-e.Delta);
            e.Handled=true;
        };
        GlobalAddressEditor.KeyDown+=async (_,e)=>{
            if(e.Key==Key.Escape){e.Handled=true;EndGlobalAddressEdit();View(_vm.ActiveSide).FocusList();return;}
            if(e.Key!=Key.Enter)return;
            e.Handled=true;
            var panel=_addressPanel;int revision=_addressRevision;
            var text=GlobalAddressEditor.Text.Trim();
            EndGlobalAddressEdit();
            if(panel is null||panel!=_vm.ActivePanel||panel.NavigationRevision!=revision)return;
            if(text==L("This PC"))await panel.NavigateAsync(PanelLocation.Local(""));
            else await View(panel.Side).GoToTypedPathAsync(panel,text);
        };
        GlobalAddressEditor.LostKeyboardFocus+=(_,_)=>EndGlobalAddressEdit();
        FolderSearchText.TextChanged+=(_,_)=>{
            if(!_updatingFolderQuery)View(_vm.ActiveSide).SetFolderQuery(FolderSearchText.Text);
            UpdateFolderSearchHint();
        };
        FolderSearchText.KeyDown+=async (_,e)=>{
            if(e.Key==Key.Enter){e.Handled=true;await StartFolderSearchAsync();}
            if(e.Key==Key.Escape){e.Handled=true;ClearFolderSearch();}
        };
        FolderSearchStart.Click+=async (_,_)=>await StartFolderSearchAsync();
        FolderSearchClear.Click+=(_,_)=>ClearFolderSearch();
        LeftPanel.FolderSearchChanged+=(_,_)=>UpdateFolderSearchField();
        RightPanel.FolderSearchChanged+=(_,_)=>UpdateFolderSearchField();
        InitializeQuickToolbar();
        _navigationBarReady=true;
        UpdateNavigationBar();
        Closed+=(_,_)=>{LeftPanel.CloseFolderSearch();RightPanel.CloseFolderSearch();};
    }

    private bool HandleNavigationBarShortcut(KeyEventArgs e)
    {
        if(!_navigationBarReady||System.Windows.Interop.ComponentDispatcher.IsThreadModal)return false;
        // Do not steal shortcuts from a rename, password entry or another editor.
        if((Keyboard.FocusedElement is TextBoxBase or PasswordBox) &&
            !GlobalAddressEditor.IsKeyboardFocusWithin&&!FolderSearchText.IsKeyboardFocusWithin)return false;
        if(Keyboard.Modifiers==ModifierKeys.Alt&&(e.Key==Key.D||e.SystemKey==Key.D))
        {e.Handled=true;BeginGlobalAddressEdit();return true;}
        if(Keyboard.Modifiers==ModifierKeys.Control&&e.Key==Key.E)
        {e.Handled=true;FolderSearchText.Focus();FolderSearchText.SelectAll();return true;}
        // Ctrl+F remains the existing universal search and F3 retains its preset binding.
        return false;
    }

    private void BeginGlobalAddressEdit()
    {
        if(!_navigationBarReady)return;
        _addressPanel=_vm.ActivePanel;_addressRevision=_addressPanel.NavigationRevision;
        GlobalAddressEditor.Text=_addressPanel.Location.IsLocal&&_addressPanel.CurrentPath.Length==0?L("This PC"):_addressPanel.CurrentPath;
        AddressCrumbScroller.Visibility=Visibility.Hidden;
        GlobalAddressEditor.Visibility=Visibility.Visible;
        GlobalAddressEditor.Focus();GlobalAddressEditor.SelectAll();
    }
    private void EndGlobalAddressEdit()
    {
        if(_addressPanel is null)return;
        _addressPanel=null;
        GlobalAddressEditor.Visibility=Visibility.Collapsed;
        AddressCrumbScroller.Visibility=Visibility.Visible;
    }
    private void UpdateNavigationBar()
    {
        if(!_navigationBarReady)return;
        var panel=_vm.ActivePanel;
        bool contextChanged=panel!=_shownNavigationPanel||panel.NavigationRevision!=_shownNavigationRevision;
        if(_addressPanel is not null&&contextChanged)EndGlobalAddressEdit();
        var segments=panel.Breadcrumbs;
        var signature=string.Join("\u001f",segments.Select(c=>c.Title+"\u001e"+c.Location.Path));
        if(contextChanged||signature!=_shownBreadcrumbSignature)
        {
            _shownNavigationPanel=panel;_shownNavigationRevision=panel.NavigationRevision;_shownBreadcrumbSignature=signature;
            AddressCrumbs.Children.Clear();
            foreach(var segment in segments)
            {
                var label=new TextBlock{Text=segment.Title,TextTrimming=TextTrimming.CharacterEllipsis,MaxWidth=240,
                    FontWeight=segment.IsLast?FontWeights.SemiBold:FontWeights.Normal};
                var button=new Button{Content=label,Style=(Style)FindResource("CrumbButton"),Height=30,
                    ToolTip=segment.Location.Path.Length==0?segment.Title:segment.Location.Path,AllowDrop=false};
                AutomationProperties.SetName(button,segment.Title);
                button.Click+=async (_,_)=>{
                    if(panel!=_vm.ActivePanel)return;
                    if(segment.IsLast){BeginGlobalAddressEdit();return;}
                    await panel.NavigateAsync(segment.Location);
                    View(panel.Side).FocusList();
                };
                AddressCrumbs.Children.Add(button);
                if(!segment.IsLast)AddressCrumbs.Children.Add(new TextBlock{Text="›",VerticalAlignment=VerticalAlignment.Center,Opacity=.65,Margin=new Thickness(1,0,1,0)});
            }
            AddressFrame.ToolTip=panel.CurrentPath.Length==0?panel.Title:panel.CurrentPath;
            Dispatcher.BeginInvoke(()=>AddressCrumbScroller.ScrollToRightEnd(),DispatcherPriority.Loaded);
        }
        UpdateFolderSearchField();
    }
    private void UpdateFolderSearchField()
    {
        if(!_navigationBarReady)return;
        _updatingFolderQuery=true;
        try{
            var panel=_vm.ActivePanel;var view=View(panel.Side);
            var query=view.FolderQuery;
            if(FolderSearchText.Text!=query)FolderSearchText.Text=query;
            FolderSearchHint.Text=L("Search in {0}",panel.Title);
            AutomationProperties.SetName(FolderSearchText,FolderSearchHint.Text);
            FolderSearchText.ToolTip=FolderSearchHint.Text;
            FolderSearchStart.IsEnabled=panel.Provider is not null&&!panel.IsVaultLocked&&!(panel.IsLocal&&panel.CurrentPath.Length==0);
            if(!FolderSearchStart.IsEnabled)FolderSearchHint.Text=L("Choose a folder to search");
            UpdateFolderSearchHint();
        }finally{_updatingFolderQuery=false;}
    }
    private void UpdateFolderSearchHint()
    {
        FolderSearchHint.Visibility=FolderSearchText.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        FolderSearchClear.Visibility=FolderSearchText.Text.Length>0||View(_vm.ActiveSide).HasFolderSearch?Visibility.Visible:Visibility.Collapsed;
    }
    private async Task StartFolderSearchAsync()
    {
        var panel=_vm.ActivePanel;
        await View(panel.Side).StartFolderSearchAsync(FolderSearchText.Text);
    }
    private void ClearFolderSearch()
    {
        var view=View(_vm.ActiveSide);
        view.CloseFolderSearch();
        UpdateFolderSearchField();
        view.FocusList();
    }
}
