// Copyright (C) 2026 Rana GmbH — GPLv3. See LICENSE at the repository root.

using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Shell;
using System.Windows.Threading;
using FileFluss.App.Services;
using FileFluss.App.ViewModels;
using FileFluss.App.Views;
using FileFluss.App.Views.Accounts;
using FileFluss.App.Views.Dialogs;
using FileFluss.Core.Commands;
using FileFluss.Core.Formatting;
using FileFluss.Core.Models;
using FileFluss.Core.Settings;
using FileFluss.Native;
using static FileFluss.Core.Localization;

using Localization = FileFluss.Core.Localization;

namespace FileFluss.App;

public partial class MainWindow : Window, IShell
{
    /// <summary>The privacy policy the macOS Help menu opens (PRIVACY.md in the repository).</summary>
    public const string PrivacyPolicyUrl = "https://github.com/rana-gmbh/filefluss/blob/main/PRIVACY.md";

    private readonly MainViewModel _vm;
    private readonly AppServices _services;
    private Popup? _transfersPopup;

    public MainWindow(MainViewModel vm, AppServices services)
    {
        InitializeComponent();
        _vm = vm;
        _services = services;
        vm.Shell = this;
        DataContext = vm;

        LeftPanel.DataContext = vm.Left;
        RightPanel.DataContext = vm.Right;
        LeftPanel.Main = vm;
        RightPanel.Main = vm;
        LeftSidebar.DataContext = vm.LeftSidebar;
        RightSidebar.DataContext = vm.RightSidebar;
        LeftSidebar.Attach(vm);
        RightSidebar.Attach(vm);

        vm.PropertyChanged += OnViewModelChanged;
        vm.Left.PropertyChanged += OnPanelChanged;
        vm.Right.PropertyChanged += OnPanelChanged;
        vm.SelectRequested += (_, request) => View(request.Side).SelectByName(request.Name);
        services.Transfers.PropertyChanged += (_, _) => UpdateTransfersButton();
        services.SettingsStore.Changed += (_, name) =>
        {
            if (name is null or nameof(AppSettings.CustomBindings) or nameof(AppSettings.KeyboardPreset) or nameof(AppSettings.UseRibbon))
            {
                BuildMenu();
            }

            if (name is null or nameof(AppSettings.SinglePaneMode))
            {
                ApplyPaneMode();
            }

            if (name is null or nameof(AppSettings.RowSize))
            {
                ApplyRowSize();
            }

            if (name is null or nameof(AppSettings.ShowStatusBar))
            {
                ApplyStatusBar();
            }
        };
        Localization.LanguageChanged += (_, _) =>
        {
            BuildMenu();
            vm.NotifyLanguageChanged();
            UpdateToolbar();
        };

        PreviewKeyDown += OnPreviewKeyDown;
        PreviewMouseDown += OnNavigationMouseDown;
        PreviewMouseUp += (_, e) => { if (MouseHistoryCommand(e.ChangedButton) is not null) e.Handled = true; };
        Loaded += (_, _) =>
        {
            ApplyActivePanel();
            View(_vm.ActiveSide).FocusList();
            _ = services.PortableDevices.RefreshAsync();
        };
        var storageTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
        storageTimer.Tick += (_, _) =>
        {
            if (!IsVisible || WindowState == WindowState.Minimized) return;
            _ = services.PortableDevices.RefreshAsync();
            foreach (var sidebar in new[] { vm.LeftSidebar, vm.RightSidebar })
            {
                if (sidebar.IsCompact) continue;
                if (sidebar.IsSectionExpanded("drives") || sidebar.IsSectionExpanded("network")) _ = sidebar.RefreshDriveCapacitiesAsync();
                if (sidebar.IsSectionExpanded("cloud") || sidebar.IsSectionExpanded("network")) sidebar.RefreshQuotas();
            }
        };
        Loaded += (_, _) => storageTimer.Start();
        Closed += (_, _) => storageTimer.Stop();
        Closing += OnClosing;
        SourceInitialized += (_, _) => DeviceNotifications.Register(this, () =>
        {
            _ = services.PortableDevices.RefreshAsync();
            vm.LeftSidebar.RebuildDrives();
            vm.RightSidebar.RebuildDrives();

            // Learn which indexed drives came or went; the registry's change event rebuilds again.
            services.Search.RefreshDrivesAsync().Forget("drive survey");
        });

        WireStatusOverlays();
        RestorePlacement();
        ApplySidebarWidths();
        BuildMenu();
        ApplyPaneMode();
        ApplyRowSize();
        ApplyStatusBar();
        UpdateToolbar();
        InitializeNavigationBar();
        InitializeRibbon();
        InitializeInspector();
        MiddleSplitter.DragCompleted+=(_,_)=>{
            if(_vm.SinglePaneMode)return;
            var total=LeftPanelColumn.ActualWidth+RightPanelColumn.ActualWidth;
            if(total>0)_services.Settings.LeftPaneRatio=LeftPanelColumn.ActualWidth/total;
        };
        InspectorSplitter.DragCompleted+=(_,_)=>_services.Settings.PreviewPaneWidth=InspectorColumn.ActualWidth;
    }

    public Window Window => this;

    private PanelView View(PanelSide side) => side == PanelSide.Left ? LeftPanel : RightPanel;

    // MARK: - Keyboard

    /// <summary>
    /// Every bound shortcut is dispatched here, before controls see the key — except while a
    /// text field has focus, where typing must win (renaming, the path bar, the filter).
    /// </summary>
    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if(HandleNavigationBarShortcut(e))return;
        if (Keyboard.FocusedElement is TextBoxBase or PasswordBox || e.OriginalSource is TextBoxBase)
        {
            return;
        }

        // A modal dialog owns the keyboard; a shortcut reaching the main window then (focus
        // forced onto it) must not start a second operation underneath the dialog.
        if (System.Windows.Interop.ComponentDispatcher.IsThreadModal)
        {
            return;
        }

        if (Keyboard.FocusedElement is DependencyObject focused)
        {
            if(FindParent<FolderSearchResults>(focused) is not null)return;
            if(FindParent<ButtonBase>(focused) is not null&&(e.Key is Key.Enter or Key.Space)&&Keyboard.Modifiers==ModifierKeys.None)return;
            if (FindParent<MenuBase>(focused) is not null) return;
            // The navigation tree and sidebar lists own their local keyboard input.
            // A plain Enter/Delete/F2 while focus is here must not operate on a file
            // that happened to remain selected in the other, content control.
            var mods=Keyboard.Modifiers;
            if (FindParent<SidebarView>(focused) is not null &&
                (FindParent<TreeView>(focused) is not null || FindParent<ListBox>(focused) is not null) &&
                (mods & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) == 0)
                return;
            // A mode selector must be keyboard-operable even with file-list shortcuts.
            if (FindParent<ComboBox>(focused) is { } combo &&
                (combo.IsDropDownOpen || mods == ModifierKeys.None &&
                 e.Key is Key.Enter or Key.Space or Key.Up or Key.Down or Key.Left or Key.Right
                     or Key.Home or Key.End or Key.PageUp or Key.PageDown or Key.Escape or Key.F4 ||
                 mods == ModifierKeys.Alt && (e.Key == Key.System ? e.SystemKey : e.Key) is Key.Down or Key.Up))
                return;
        }

        // Esc closes an open preview from the file list too, as on the Mac, before it does
        // anything else here. (Renaming, the path bar and open menus keep their own Esc.)
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None && QuickLookWindow.CloseIfOpen())
        {
            e.Handled = true;
            return;
        }

#if DEBUG
        if (ShortcutFromKey(e) is { Modifiers: not ShortcutModifiers.None } debugPressed)
        {
            Core.Diagnostics.SupportLogger.Shared.Log($"Key {debugPressed} → {_services.Keyboard.CommandFor(debugPressed)?.ToString() ?? "none"} (focus: {Keyboard.FocusedElement?.GetType().Name})", "Keys");
        }
#endif

        if(Keyboard.Modifiers==ModifierKeys.Alt && (e.Key==Key.P||e.SystemKey==Key.P))
        {e.Handled=true;TogglePreview();return;}
        if (ShortcutFromKey(e) is not { } pressed)
        {
            return;
        }

        if (_services.Keyboard.CommandFor(pressed) is not { } command)
        {
            e.Handled = HandleFixedShortcut(pressed);
            return;
        }

        e.Handled = true;

        // A held key repeats: walking up folders may, but a held F5 must not start the same
        // copy ten times, nor a held Enter open a file ten times.
        if (e.IsRepeat && !command.RepeatsWhenHeld())
        {
            return;
        }

        try
        {
            await _vm.ExecuteAsync(command);
        }
        catch (Exception failure)
        {
            TaskFailures.ShowFailure(failure, L(command.DisplayName()), this);
        }
    }

    public static ShortcutBinding? ShortcutFromKey(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = ShortcutModifiers.None;
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            modifiers |= ShortcutModifiers.Control;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            modifiers |= ShortcutModifiers.Shift;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0)
        {
            modifiers |= ShortcutModifiers.Alt;
        }

        var token = KeyToken(key);
        return token is null ? null : new ShortcutBinding(token, modifiers);
    }

    public static string? KeyToken(Key key) => key switch
    {
        >= Key.A and <= Key.Z => ((char)('a' + (key - Key.A))).ToString(),
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => ((char)('0' + (key - Key.NumPad0))).ToString(),
        >= Key.F1 and <= Key.F12 => "f" + (key - Key.F1 + 1),
        Key.Enter => "enter",
        Key.Tab => "tab",
        Key.Space => "space",
        Key.Back => "backspace",
        Key.Delete => "delete",
        Key.Up => "up",
        Key.Down => "down",
        Key.Left => "left",
        Key.Right => "right",
        Key.Home => "home",
        Key.End => "end",
        Key.PageUp => "pageup",
        Key.PageDown => "pagedown",
        Key.Insert => "insert",
        Key.Add => "plus",
        Key.Subtract => "minus",
        Key.Multiply => "multiply",
        Key.Decimal => "period",
        Key.Divide => "slash",

        // Punctuation keys sit in different places on every layout: name them by what they
        // type here, so Ctrl+= is the key labelled "=" (VK_OEM_PLUS on US, Shift+0 on German).
        _ when IsOemKey(key) => KeyboardLayout.CharFor(KeyInterop.VirtualKeyFromKey(key)) switch
        {
            '=' => "equals",
            '+' => "plus",
            '-' => "minus",
            ',' => "comma",
            '.' => "period",
            '/' => "slash",
            '\\' => "backslash",
            _ => null,
        },
        _ => null,
    };

    private static bool IsOemKey(Key key) => key is >= Key.Oem1 and <= Key.Oem102;

    /// <summary>Keys that are not keyboard-map commands: F1 for Help, Ctrl +/− for the row size (macOS ⌘? and ⌘+/⌘−).</summary>
    private bool HandleFixedShortcut(ShortcutBinding pressed)
    {
        switch (pressed)
        {
            case {Key:"z",Modifiers:ShortcutModifiers.Control}:_=UndoOperationAsync(false);return true;
            case {Key:"y",Modifiers:ShortcutModifiers.Control}:_=UndoOperationAsync(true);return true;
            case { Key: "f1", Modifiers: ShortcutModifiers.None }:
                ShowHelp();
                return true;
            case { Key: "plus", Modifiers: ShortcutModifiers.Control }:
            case { Key: "equals", Modifiers: ShortcutModifiers.Control | ShortcutModifiers.Shift }:
                StepRowSize(1);
                return true;
            case { Key: "minus", Modifiers: ShortcutModifiers.Control }:
                StepRowSize(-1);
                return true;
            default:
                return false;
        }
    }

    private static T? FindParent<T>(DependencyObject start)
        where T : DependencyObject
    {
        for (var current = start; current is not null; current = LogicalTreeHelper.GetParent(current) ?? System.Windows.Media.VisualTreeHelper.GetParent(current))
        {
            if (current is T match)
            {
                return match;
            }
        }

        return null;
    }

    // MARK: - Menu

    private void BuildMenu()
    {
        MainMenu.Items.Clear();
        string S(KeyboardCommand c) => _services.Keyboard.BindingFor(c)?.DisplayString ?? string.Empty;
        MenuItem Cmd(KeyboardCommand command, string? title = null)
        {
            var item = ContextMenus.Item(L(title ?? command.DisplayName()), null, S(command), () => _ = _vm.ExecuteAsync(command));
            item.Tag = command;
            return item;
        }

        var file = new MenuItem { Header = "_" + L("File") };

        file.Items.Add(Cmd(KeyboardCommand.NewFolder));
        file.Items.Add(new Separator());
        file.Items.Add(Cmd(KeyboardCommand.Rename));
        file.Items.Add(Cmd(KeyboardCommand.Duplicate));
        file.Items.Add(Cmd(KeyboardCommand.GetInfo));
        file.Items.Add(new Separator());
        file.Items.Add(Cmd(KeyboardCommand.CopyToOtherPanel));
        file.Items.Add(Cmd(KeyboardCommand.MoveToOtherPanel));
        file.Items.Add(Cmd(KeyboardCommand.CopyPath));
        file.Items.Add(Cmd(KeyboardCommand.OpenInTerminal));
        file.Items.Add(new Separator());
        file.Items.Add(Cmd(KeyboardCommand.DeleteToTrash));
        file.Items.Add(new Separator());
        file.Items.Add(ContextMenus.Item(L("Add Cloud Account…"), null, null, () => ShowAddAccount()));
        file.Items.Add(ContextMenus.Item(L("Settings…"), null, S(KeyboardCommand.OpenSettings), () => ShowSettings()));
        file.Items.Add(new Separator());
        file.Items.Add(ContextMenus.Item(L("Exit"), null, "Alt+F4", Close));
        var workspaces=new MenuItem{Header=L("Workspaces")};
        workspaces.SubmenuOpened+=(_,_)=>{
            workspaces.Items.Clear();
            var source=WorkspaceMenu();
            while(source.Items.Count>0){var item=source.Items[0];source.Items.RemoveAt(0);workspaces.Items.Add(item);}
        };
        workspaces.Items.Add(new MenuItem{Header=L("Workspaces")});
        file.Items.Add(workspaces);
        MainMenu.Items.Add(file);

        var edit = new MenuItem { Header = "_" + L("Edit") };
        edit.Items.Add(ContextMenus.Item(L("Undo"),null,"Ctrl+Z",()=>_=UndoOperationAsync(false)));
        edit.Items.Add(ContextMenus.Item(L("Redo"),null,"Ctrl+Y",()=>_=UndoOperationAsync(true)));
        edit.Items.Add(ContextMenus.Item(L("Batch rename"),null,null,ShowBatchRename));
        edit.Items.Add(Cmd(KeyboardCommand.CutFiles));
        edit.Items.Add(Cmd(KeyboardCommand.CopyFiles));
        edit.Items.Add(Cmd(KeyboardCommand.PasteFiles));
        edit.Items.Add(new Separator());
        edit.Items.Add(Cmd(KeyboardCommand.SelectAll));
        edit.Items.Add(Cmd(KeyboardCommand.DeselectAll));
        edit.Items.Add(Cmd(KeyboardCommand.InvertSelection));
        edit.Items.Add(Cmd(KeyboardCommand.ToggleSelection));
        edit.Items.Add(new Separator());
        edit.Items.Add(Cmd(KeyboardCommand.OpenSearch, "Search…"));
        edit.Items.Add(ContextMenus.Item(L("Advanced search"),null,null,()=>new Views.Search.AdvancedSearchWindow(_vm).Show()));
        edit.Items.Add(Cmd(KeyboardCommand.QuickFilter, "Quick Filter…"));
        edit.Items.Add(ContextMenus.Item(L("Customize quick toolbar"),null,null,EditNavigationQuickToolbar));
        MainMenu.Items.Add(edit);

        var view = new MenuItem { Header = "_" + L("View") };
        view.Items.Add(Cmd(KeyboardCommand.RefreshAll));
        view.Items.Add(Cmd(KeyboardCommand.RefreshActive));
        view.Items.Add(new Separator());

        // For the active panel; each panel keeps its own choice (macOS View → as List / as Gallery).
        view.Items.Add(Cmd(KeyboardCommand.ViewAsList, "as List"));
        view.Items.Add(Cmd(KeyboardCommand.ViewAsGallery, "as Gallery"));
        view.Items.Add(new Separator());
        view.Items.Add(Cmd(KeyboardCommand.SortByName));
        view.Items.Add(Cmd(KeyboardCommand.SortByDate));
        view.Items.Add(Cmd(KeyboardCommand.SortBySize));
        view.Items.Add(Cmd(KeyboardCommand.SortByKind));
        view.Items.Add(new Separator());
        view.Items.Add(Cmd(KeyboardCommand.ToggleHiddenFiles, "Toggle Hidden Files"));
        view.Items.Add(ContextMenus.Check(L("Show Status Bar"), _services.Settings.ShowStatusBar, () => _services.Settings.ShowStatusBar = !_services.Settings.ShowStatusBar));
        view.Items.Add(ContextMenus.Check(L("Hide File Extensions"), _services.Settings.HideFileExtensions, () =>
        {
            _services.Settings.HideFileExtensions = !_services.Settings.HideFileExtensions;
            _ = _vm.Left.RefreshAsync(true);
            _ = _vm.Right.RefreshAsync(true);
        }));
        view.Items.Add(ContextMenus.Check(L("Single Pane"), _vm.SinglePaneMode, () => _vm.SinglePaneMode = !_vm.SinglePaneMode));
        view.Items.Add(new Separator());
        var bigger = ContextMenus.Item(L("Increase Row Size"), null, "Ctrl++", () => StepRowSize(1));
        bigger.Tag = "row+";
        view.Items.Add(bigger);
        var smaller = ContextMenus.Item(L("Decrease Row Size"), null, "Ctrl+-", () => StepRowSize(-1));
        smaller.Tag = "row-";
        view.Items.Add(smaller);
        MainMenu.Items.Add(view);

        var go = new MenuItem { Header = "_" + L("Go") };
        go.Items.Add(Cmd(KeyboardCommand.NewTab));
        go.Items.Add(Cmd(KeyboardCommand.CloseTab));
        go.Items.Add(Cmd(KeyboardCommand.NextTab));
        go.Items.Add(Cmd(KeyboardCommand.PreviousTab));
        go.Items.Add(new Separator());
        go.Items.Add(Cmd(KeyboardCommand.OpenDirectory));
        go.Items.Add(Cmd(KeyboardCommand.ParentDirectory));
        go.Items.Add(Cmd(KeyboardCommand.HistoryBack));
        go.Items.Add(Cmd(KeyboardCommand.HistoryForward));
        go.Items.Add(Cmd(KeyboardCommand.OpenInOtherPanel));
        go.Items.Add(Cmd(KeyboardCommand.TargetToSource));
        go.Items.Add(Cmd(KeyboardCommand.FocusPathBar));
        go.Items.Add(Cmd(KeyboardCommand.JumpToRoot));
        go.Items.Add(new Separator());
        go.Items.Add(Cmd(KeyboardCommand.ToggleActivePanel));
        MainMenu.Items.Add(go);

        var tools = new MenuItem { Header = "_" + L("Tools") };
        tools.Items.Add(Cmd(KeyboardCommand.SyncPanels, "Sync Left and Right Panels…"));
        tools.Items.Add(Cmd(KeyboardCommand.CompareFolders));
        tools.Items.Add(ContextMenus.Item(L("Storage Analysis…"), null, null, () => ShowStorageAnalysis(_vm.ActivePanel.Location)));
        tools.Items.Add(ContextMenus.Item(L("Find Duplicates…"), null, null, () => WindowsRegistry.Duplicates?.Invoke(this, _vm)));
        tools.Items.Add(Cmd(KeyboardCommand.SwapPanels));
        tools.Items.Add(new Separator());
        tools.Items.Add(Cmd(KeyboardCommand.IndexCurrentSource));
        tools.Items.Add(ContextMenus.Item(L("Operation history"),null,null,ShowOperationHistory));
        tools.Items.Add(ContextMenus.Item(L("Preview pane"),null,"Alt+P",TogglePreview));
        tools.Items.Add(ContextMenus.Item(L("Details pane"),null,null,ToggleDetails));
        tools.Items.Add(ContextMenus.Item(L("Folder tree"),null,null,()=>_services.Settings.ShowFolderTree=!_services.Settings.ShowFolderTree));
        tools.Items.Add(ContextMenus.Item(L("Storage capacity"),null,null,()=>_services.Settings.ShowTreeCapacity=!_services.Settings.ShowTreeCapacity));
        MainMenu.Items.Add(tools);

        var help = new MenuItem { Header = "_" + L("Help") };
        help.Items.Add(ContextMenus.Item(L("FileFluss Help"), null, "F1", ShowHelp));
        help.Items.Add(ContextMenus.Item(L("FileFluss Homepage"), null, null, () => Core.Net.BrowserLauncher.Open("https://www.filefluss.de")));
        help.Items.Add(new Separator());
        help.Items.Add(ContextMenus.Item(L("Check for Updates…"), null, null, () => RequestUpdateCheck(null)));
        var prepare=ContextMenus.Item(L("Prepare for update"),null,null,()=>_ = PortableUpdateCoordinator.PrepareAndExitAsync(this,_services));
        System.Windows.Automation.AutomationProperties.SetAutomationId(prepare,"PrepareForUpdate");
        help.Items.Add(prepare);
        if(PortableUpdateCoordinator.IsManaged)
        {
            var import=ContextMenus.Item(L("Install update from file…"),null,null,()=>LocalUpdateRequested?.Invoke(this,this));
            System.Windows.Automation.AutomationProperties.SetAutomationId(import,"InstallUpdateFromFile");
            help.Items.Add(import);
        }
        help.Items.Add(ContextMenus.Item(L("GitHub Repository"), null, null, () => Core.Net.BrowserLauncher.Open("https://github.com/genrudko/FileFluss")));

        // macOS 1.5.2: the repository copy, because that one exists at every moment the app ships.
        help.Items.Add(ContextMenus.Item(L("Privacy Policy"), null, null, () => Core.Net.BrowserLauncher.Open(PrivacyPolicyUrl)));
        help.Items.Add(ContextMenus.Item(L("Support the FileFluss Project"), null, null, () => Core.Net.BrowserLauncher.Open("https://buymeacoffee.com/robertrudolph")));
        _supportLogItem = ContextMenus.Item(L("Support Log"), null, null, SupportLogService.Shared.Start);
        UpdateSupportLogItem();
        help.Items.Add(_supportLogItem);
#if DEBUG
        // macOS: right after "Support Log", debug builds only — never shipped to users.
        help.Items.Add(ContextMenus.Item(L("Run Version Test…"), null, null, () => VersionTestRunner.Run(this)));

        // Dev-only and English-only, like the version test itself (macOS 1.6).
        help.Items.Add(ContextMenus.Item("Save Test Accounts…", null, null, () => TestAccountsMenu.Save(this)));
        help.Items.Add(ContextMenus.Item("Restore Test Accounts…", null, null, () => TestAccountsMenu.Restore(this)));
#endif
        help.Items.Add(new Separator());
        help.Items.Add(ContextMenus.Item(L("About FileFluss"), null, null, ShowAbout));
        MainMenu.Items.Add(help);

        foreach (var top in MainMenu.Items.OfType<MenuItem>())
        {
            top.SubmenuOpened += (_, _) => UpdateMenuState(top);
        }
        // Keep every traditional command available without a second full menu bar.
        if (_services.Settings.UseRibbon)
        {
            var root = new MenuItem { Header = L("Menu"), Height=28, MinHeight=0, FontSize=13.5, Padding=new Thickness(7,1,7,1) };
            System.Windows.Automation.AutomationProperties.SetAutomationId(root,"RibbonMainMenu");
            while (MainMenu.Items.Count > 0)
            {
                var item = MainMenu.Items[0];
                MainMenu.Items.RemoveAt(0);
                root.Items.Add(item);
            }
            MainMenu.Items.Add(root);
        }
    }

    /// <summary>Greys out what can't apply right now, as the macOS menus do (no selection, read-only, single pane).</summary>
    private void UpdateMenuState(MenuItem menu)
    {
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            item.IsEnabled = item.Tag switch
            {
                KeyboardCommand command => _vm.IsCommandEnabled(command),
                "row+" => _services.Settings.RowSize < FileListRowSize.Large,
                "row-" => _services.Settings.RowSize > FileListRowSize.Small,
                _ => true,
            };

            if (item.Tag is KeyboardCommand.ViewAsList or KeyboardCommand.ViewAsGallery)
            {
                var shown = _vm.ActivePanel.IsGallery ? KeyboardCommand.ViewAsGallery : KeyboardCommand.ViewAsList;
                item.IsChecked = Equals(item.Tag, shown);
            }
        }
    }

    /// <summary>
    /// Help → Check for Updates, and the About window's button; wired by the app. The argument
    /// is the window the answer should appear over, or null for this one.
    /// </summary>
    public event EventHandler<Window?>? UpdateRequested;
    public event EventHandler<Window>? LocalUpdateRequested;

    public void RequestUpdateCheck(Window? owner) => UpdateRequested?.Invoke(this, owner);

    // MARK: - Layout

    private void ApplyPaneMode()
    {
        var single = _vm.SinglePaneMode;
        var showLeft = !single || _vm.ActiveSide == PanelSide.Left;
        var showRight = !single || _vm.ActiveSide == PanelSide.Right;
        LeftSidebarColumn.Width = showLeft ? new GridLength(_services.Settings.LeftSidebarWidth) : new GridLength(0);
        LeftSidebarColumn.MinWidth = showLeft ? 44 : 0;
        LeftPanelColumn.Width = showLeft ? new GridLength(single?1:_services.Settings.LeftPaneRatio, GridUnitType.Star) : new GridLength(0);
        LeftPanelColumn.MinWidth = showLeft ? 200 : 0;
        RightPanelColumn.Width = showRight ? new GridLength(single?1:1-_services.Settings.LeftPaneRatio, GridUnitType.Star) : new GridLength(0);
        RightPanelColumn.MinWidth = showRight ? 200 : 0;
        RightSidebarColumn.Width = showRight ? new GridLength(_services.Settings.RightSidebarWidth) : new GridLength(0);
        RightSidebarColumn.MinWidth = showRight ? 44 : 0;
        LeftSidebar.Visibility = LeftCard.Visibility = showLeft ? Visibility.Visible : Visibility.Collapsed;
        RightSidebar.Visibility = RightCard.Visibility = showRight ? Visibility.Visible : Visibility.Collapsed;
        MiddleSplitter.Visibility = single ? Visibility.Collapsed : Visibility.Visible;
        PanesButton.SetCurrentValue(ToggleButton.IsCheckedProperty,single);
        ApplyActivePanel();
    }

    /// <summary>Stored widths, snapped to the icon-only / narrowest detents; icon-only mode follows the width.</summary>
    private void ApplySidebarWidths()
    {
        var s = _services.Settings;
        s.LeftSidebarWidth = SidebarLayout.Snap(s.LeftSidebarWidth);
        s.RightSidebarWidth = SidebarLayout.Snap(s.RightSidebarWidth);
        s.LeftSidebarCompact = SidebarLayout.IsCompact(s.LeftSidebarWidth);
        s.RightSidebarCompact = SidebarLayout.IsCompact(s.RightSidebarWidth);
        LeftSidebarColumn.Width = new GridLength(s.LeftSidebarWidth);
        RightSidebarColumn.Width = new GridLength(s.RightSidebarWidth);
    }

    /// <summary>A sidebar drag (or double-click, which restores the default) ended: keep where it settled.</summary>
    private void OnSplitterMoved(object sender, DragCompletedEventArgs e)
    {
        if (sender is not GridSplitter splitter || SidebarSplitter.Settle(splitter) is not { } width)
        {
            return;
        }

        var s = _services.Settings;
        if (SidebarSplitter.IsLeftSidebar(splitter))
        {
            s.LeftSidebarWidth = width;
            s.LeftSidebarCompact = SidebarLayout.IsCompact(width);
        }
        else
        {
            s.RightSidebarWidth = width;
            s.RightSidebarCompact = SidebarLayout.IsCompact(width);
        }
    }

    private void ApplyRowSize()
    {
        Application.Current.Resources["FileRowHeight"] = _services.Settings.RowSize switch
        {
            FileListRowSize.Small => 24.0,
            FileListRowSize.Large => 34.0,
            _ => 28.0,
        };

        // The gallery's tiles follow the same three steps (macOS: ⌘+ / ⌘- size both).
        var tiles = GalleryTileMetrics.For(_services.Settings.RowSize);
        Application.Current.Resources["GalleryImageSize"] = tiles.ImageSize;
        Application.Current.Resources["GalleryTileWidth"] = tiles.TileWidth;
        Application.Current.Resources["GalleryTileHeight"] = tiles.TileHeight;
    }

    private void StepRowSize(int delta)
    {
        var next = (int)_services.Settings.RowSize + delta;
        _services.Settings.RowSize = (FileListRowSize)Math.Clamp(next, 0, 2);
    }

    private void ApplyStatusBar()
    {
        var visible = _services.Settings.ShowStatusBar ? Visibility.Visible : Visibility.Collapsed;
        LeftPanel.StatusBar.Visibility = visible;
        RightPanel.StatusBar.Visibility = visible;
    }

    // MARK: - Active panel and toolbar state

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.ActiveSide) or "")
        {
            if (_vm.SinglePaneMode) ApplyPaneMode();
            else ApplyActivePanel();
        }
    }

    private void OnPanelChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Only what the toolbar shows: selection and status-line changes fire many times a second.
        if (sender == _vm.ActivePanel && e.PropertyName is null or "" or nameof(PanelViewModel.Title) or nameof(PanelViewModel.Location)
                or nameof(PanelViewModel.Provider) or nameof(PanelViewModel.CanGoBack) or nameof(PanelViewModel.CanGoForward)
                or nameof(PanelViewModel.CanGoUp) or nameof(PanelViewModel.ShowHiddenFiles) or nameof(PanelViewModel.IsReadOnly)
                or nameof(PanelViewModel.Account) or nameof(PanelViewModel.IsOffline) or nameof(PanelViewModel.Breadcrumbs) or nameof(PanelViewModel.ActiveTab) or nameof(PanelViewModel.NavigationRevision) or nameof(PanelViewModel.IsVaultLocked) or nameof(PanelViewModel.FolderSearchActive))
        {
            UpdateToolbar();
        }
    }

    private bool _mouseHistoryPending;
    internal static KeyboardCommand? MouseHistoryCommand(MouseButton button) => button switch
    {
        MouseButton.XButton1 => KeyboardCommand.HistoryBack,
        MouseButton.XButton2 => KeyboardCommand.HistoryForward,
        _ => null
    };

    private async void OnNavigationMouseDown(object sender, MouseButtonEventArgs e)
    {
        // Buttons, tabs, whitespace and the file list all belong to the pane
        // under the pointer. The shared toolbar uses the already active pane.
        if (LeftPanel.IsVisible && LeftPanel.IsMouseOver) _vm.ActiveSide=PanelSide.Left;
        else if (RightPanel.IsVisible && RightPanel.IsMouseOver) _vm.ActiveSide=PanelSide.Right;
        if (MouseHistoryCommand(e.ChangedButton) is not {} command) return;
        e.Handled=true;
        if (_mouseHistoryPending || !_vm.IsCommandEnabled(command)) return;
        try
        {
            _mouseHistoryPending=true;
            await _vm.ExecuteAsync(command);
        }
        finally { _mouseHistoryPending=false; }
    }

    private void ApplyActivePanel()
    {
        bool left=_vm.ActiveSide == PanelSide.Left;
        LeftPanel.SetActive(left);
        RightPanel.SetActive(!left);
        LeftCard.SetResourceReference(Border.BorderBrushProperty,left?"ActivePanelBrush":"CardStrokeColorDefaultBrush");
        RightCard.SetResourceReference(Border.BorderBrushProperty,!left?"ActivePanelBrush":"CardStrokeColorDefaultBrush");
        UpdateToolbar();
    }

    private void UpdateToolbar()
    {
        var panel = _vm.ActivePanel;
        UpdateNavigationBar();
        Title = string.IsNullOrEmpty(panel.Title) ? "FileFluss" : $"{panel.Title} — FileFluss";
        BackButton.IsEnabled = panel.CanGoBack;
        ForwardButton.IsEnabled = panel.CanGoForward;
        UpButton.IsEnabled = panel.CanGoUp;
        HiddenButton.SetCurrentValue(ToggleButton.IsCheckedProperty,panel.ShowHiddenFiles);
        var dual = !_vm.SinglePaneMode;
        SyncButton.IsEnabled = dual && !_vm.Left.IsReadOnly || dual && !_vm.Right.IsReadOnly;
        CompareButton.IsEnabled = dual;
        UpdateTransfersButton();
        UpdateQuickCommandState();
    }

    private void UpdateTransfersButton()
    {
        var transfers = _services.Transfers;
        TransfersButton.ToolTip = transfers.ToolbarText;
        UpdateQuickTransferCaption();
    }

    // MARK: - Toolbar handlers

    private async void OnBack(object sender, RoutedEventArgs e) => await _vm.ExecuteAsync(KeyboardCommand.HistoryBack);

    private async void OnForward(object sender, RoutedEventArgs e) => await _vm.ExecuteAsync(KeyboardCommand.HistoryForward);

    private async void OnUp(object sender, RoutedEventArgs e) => await _vm.ExecuteAsync(KeyboardCommand.ParentDirectory);

    private async void OnRefresh(object sender, RoutedEventArgs e) => await _vm.ExecuteAsync(KeyboardCommand.RefreshAll);

    private void OnSearch(object sender, RoutedEventArgs e) => ShowSearch();

    private void OnSync(object sender, RoutedEventArgs e) => ShowSync();

    private void OnCompare(object sender, RoutedEventArgs e) => ShowCompare();

    private void OnCloudAccounts(object sender, RoutedEventArgs e) => ShowSettings("cloud");

    // Checked/Unchecked rather than Click: a screen reader (UI Automation's Toggle) flips
    // IsChecked without a click, which left the button showing a state nothing had acted on.
    // UpdateToolbar also sets IsChecked from the panel; that echo finds nothing to change.
    private void OnToggleHidden(object sender, RoutedEventArgs e)
    {
        var panel = _vm.ActivePanel;
        var show = HiddenButton.IsChecked == true;
        if (panel.ShowHiddenFiles == show)
        {
            return;
        }

        panel.ShowHiddenFiles = show;
        if (!_vm.SinglePaneMode)
        {
            _vm.OtherPanel.ShowHiddenFiles = show;
        }
    }

    private void OnTransfers(object sender, RoutedEventArgs e)
    {
        var open = TransfersButton.IsChecked == true;
        if (_transfersPopup is null && !open)
        {
            return;
        }

        _transfersPopup ??= TransfersPopup.Create(this, _services.Transfers, TransfersButton);
        _transfersPopup.PlacementTarget=ToolBar.GetIsOverflowItem(TransfersButton)?QuickToolbarItems:TransfersButton;
        if (_transfersPopup.IsOpen != open)
        {
            _transfersPopup.IsOpen = open;
        }
    }

    // MARK: - IShell

    public void FocusPanel(PanelSide side)
    {
        _vm.ActiveSide = side;
        Dispatcher.BeginInvoke(() => View(side).FocusList(), System.Windows.Threading.DispatcherPriority.Input);
    }

    public void BeginRename(PanelSide side) => View(side).BeginRename();

    public void ApplySelection(PanelSide side, SelectionAction action) => View(side).ApplySelection(action);

    public void ShowGoToFolder() => BeginGlobalAddressEdit();

    public void ShowSettings(string? page = null) => Views.Settings.SettingsWindow.ShowPage(this, _services, page);

    public void ShowAddAccount() => AccountDialog.Add(this, _services);

    public void ShowSearch() => WindowsRegistry.Search?.Invoke(this, _vm);

    public void ShowCompare()
    {
        if (!_vm.SinglePaneMode)
        {
            WindowsRegistry.Compare?.Invoke(this, _vm);
        }
    }

    public void ShowSync()
    {
        if (!_vm.SinglePaneMode)
        {
            WindowsRegistry.Sync?.Invoke(this, _vm);
        }
    }

    public void ShowStorageAnalysis(PanelLocation location) => WindowsRegistry.StorageAnalysis?.Invoke(this, _vm, location);

    public void ShowQuickLook(PanelViewModel panel) => QuickLookWindow.Toggle(this, _vm, panel);

    public void ShowShareLink(PanelViewModel panel, CloudFileItem item) => ShareLinkDialog.Show(this, panel, item);

    public void ShowProperties(PanelViewModel panel, CloudFileItem item)
        => ShowInspectorProperties(panel,item);

    private void ShowHelp() => WindowsRegistry.Help?.Invoke(this);

    private void ShowAbout() => WindowsRegistry.About?.Invoke(this);

    // MARK: - Support log banner, space-check HUD, taskbar progress

    private MenuItem? _supportLogItem;
    private OverlayAdorner? _supportLogBanner;
    private TextBlock? _supportLogSeconds;
    private OverlayAdorner? _spaceCheckHud;
    private DispatcherTimer? _spaceCheckDelay;
    private DispatcherTimer? _taskbarErrorTimer;

    private void WireStatusOverlays()
    {
        SupportLogService.Shared.Owner = this;
        SupportLogService.Shared.Changed += (_, _) =>
        {
            UpdateSupportLogItem();
            UpdateSupportLogBanner();
        };

        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.IsCheckingSpace))
            {
                UpdateSpaceCheckHud();
            }
        };

        TaskbarItemInfo = new TaskbarItemInfo();
        _services.Transfers.PropertyChanged += (_, _) => UpdateTaskbarProgress();
        _services.Transfers.TransferCompleted += (_, transfer) =>
        {
            if (transfer.HasErrors && !transfer.IsCancelled)
            {
                FlashTaskbarError();
            }
        };
    }

    /// <summary>macOS: "Support Log", or "Support Log (Recording…)" and disabled while it runs.</summary>
    private void UpdateSupportLogItem()
    {
        if (_supportLogItem is null)
        {
            return;
        }

        var recording = SupportLogService.Shared.IsRecording;
        _supportLogItem.Header = recording ? L("Support Log (Recording…)") : L("Support Log");
        _supportLogItem.IsEnabled = !recording;
    }

    /// <summary>The capsule at the top of the window while a support log records, with the seconds left.</summary>
    private void UpdateSupportLogBanner()
    {
        var log = SupportLogService.Shared;
        if (!log.IsRecording)
        {
            _supportLogBanner?.Remove();
            _supportLogBanner = null;
            _supportLogSeconds = null;
            return;
        }

        if (_supportLogBanner is null)
        {
            var dot = new TextBlock
            {
                Text = "",
                FontFamily = new System.Windows.Media.FontFamily(Glyphs.FontFamily),
                Foreground = System.Windows.Media.Brushes.Red,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
            };
            dot.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(1, 0.35, TimeSpan.FromSeconds(0.8))
            {
                AutoReverse = true,
                RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
            });
            var text = new TextBlock { Text = L("Recording support log — reproduce the issue now"), VerticalAlignment = VerticalAlignment.Center };
            _supportLogSeconds = new TextBlock { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Documents.Typography.SetNumeralAlignment(_supportLogSeconds, System.Windows.FontNumeralAlignment.Tabular);
            _supportLogSeconds.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { dot, text, _supportLogSeconds } };
            var capsule = OverlayAdorner.Card(new Border { Padding = new Thickness(14, 8, 14, 8), Child = row }, cornerRadius: 18);
            capsule.HorizontalAlignment = HorizontalAlignment.Center;
            capsule.VerticalAlignment = VerticalAlignment.Top;
            capsule.Margin = new Thickness(16, 8, 16, 0);
            capsule.IsHitTestVisible = false;
            System.Windows.Automation.AutomationProperties.SetName(capsule, text.Text);
            _supportLogBanner = OverlayAdorner.Show(PanelsGrid, capsule);
        }

        if (_supportLogSeconds is not null)
        {
            _supportLogSeconds.Text = $"{log.SecondsRemaining}s";
        }
    }

    /// <summary>
    /// macOS <c>spaceCheckHUD</c>, plus a Cancel: shown while a transfer's size is summed, after a
    /// short delay so a quick check doesn't flash it.
    /// </summary>
    private void UpdateSpaceCheckHud()
    {
        if (!_vm.IsCheckingSpace)
        {
            _spaceCheckDelay?.Stop();
            _spaceCheckHud?.Remove();
            _spaceCheckHud = null;
            return;
        }

        if (_spaceCheckHud is not null || _spaceCheckDelay is { IsEnabled: true })
        {
            return;
        }

        _spaceCheckDelay ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _spaceCheckDelay.Tick -= OnSpaceCheckDelay;
        _spaceCheckDelay.Tick += OnSpaceCheckDelay;
        _spaceCheckDelay.Start();
    }

    private void OnSpaceCheckDelay(object? sender, EventArgs e)
    {
        _spaceCheckDelay?.Stop();
        if (!_vm.IsCheckingSpace || _spaceCheckHud is not null)
        {
            return;
        }

        var stack = new StackPanel { Width = 232 };
        stack.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 4, Margin = new Thickness(0, 0, 0, 14) });
        stack.Children.Add(new TextBlock { Text = L("Checking available space…"), TextAlignment = TextAlignment.Center, FontWeight = FontWeights.SemiBold });
        var detail = new TextBlock
        {
            Text = L("Calculating the size of the items and the destination."),
            Style = (Style)FindResource("Caption"),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.None,
            Margin = new Thickness(0, 6, 0, 14),
        };
        stack.Children.Add(detail);
        var cancel = new Button { Content = L("Cancel"), MinWidth = 96, HorizontalAlignment = HorizontalAlignment.Center };
        cancel.Click += (_, _) => _vm.CancelSpaceChecks();
        stack.Children.Add(cancel);
        var card = OverlayAdorner.Card(new Border { Padding = new Thickness(24), Child = stack }, cornerRadius: 14);
        card.HorizontalAlignment = HorizontalAlignment.Center;
        card.VerticalAlignment = VerticalAlignment.Center;
        System.Windows.Automation.AutomationProperties.SetName(card, L("Checking available space…"));
        System.Windows.Automation.AutomationProperties.SetLiveSetting(card, System.Windows.Automation.AutomationLiveSetting.Polite);
        _spaceCheckHud = OverlayAdorner.Show(PanelsGrid, card);
    }

    /// <summary>The taskbar button's progress: the transfers' overall fraction while they run, nothing when idle.</summary>
    private void UpdateTaskbarProgress()
    {
        if (TaskbarItemInfo is not { } taskbar || _taskbarErrorTimer is { IsEnabled: true })
        {
            return;
        }

        if (_services.Transfers.RunningFraction is { } fraction)
        {
            taskbar.ProgressState = fraction > 0 ? TaskbarItemProgressState.Normal : TaskbarItemProgressState.Indeterminate;
            taskbar.ProgressValue = fraction;
        }
        else
        {
            taskbar.ProgressState = TaskbarItemProgressState.None;
        }
    }

    /// <summary>A failed transfer turns the taskbar button red for a few seconds.</summary>
    private void FlashTaskbarError()
    {
        if (TaskbarItemInfo is not { } taskbar)
        {
            return;
        }

        taskbar.ProgressState = TaskbarItemProgressState.Error;
        taskbar.ProgressValue = 1;
        if (_taskbarErrorTimer is null)
        {
            _taskbarErrorTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _taskbarErrorTimer.Tick += (_, _) =>
            {
                _taskbarErrorTimer.Stop();
                UpdateTaskbarProgress();
            };
        }

        _taskbarErrorTimer.Stop();
        _taskbarErrorTimer.Start();
    }

    // MARK: - Window placement

    private void RestorePlacement()
    {
        if (_services.Settings.MainWindow is not { } placement)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }

        var visible = SystemParameters.VirtualScreenLeft <= placement.Left + 100 &&
                      placement.Left + 100 <= SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth &&
                      SystemParameters.VirtualScreenTop <= placement.Top + 20 &&
                      placement.Top + 20 <= SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight;
        if (!visible)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }

        Left = placement.Left;
        Top = placement.Top;
        Width = Math.Max(MinWidth, placement.Width);
        Height = Math.Max(MinHeight, placement.Height);
        if (placement.Maximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        // Another app's paste or drop is waiting inside this window for a listing: close once
        // that call has returned, not from inside it.
        if (CloudFileExport.IsHandingOver)
        {
            e.Cancel = true;
            CloudFileExport.AfterHandOver(Close);
            return;
        }

        if (_services.Transfers.HasRunning &&
            !MessageDialog.Confirm(this, L("Transfers are still running"), L("Quitting cancels them. Files already transferred will remain."), L("Quit Anyway"), destructive: true))
        {
            e.Cancel = true;
            return;
        }

        Lifecycle.LogClosing("Main window");
        foreach (var transfer in _services.Transfers.Running.ToList())
        {
            transfer.Cancel();
        }

        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        _services.Settings.MainWindow = new WindowPlacement(bounds.Left, bounds.Top, bounds.Width, bounds.Height, WindowState == WindowState.Maximized);
        _vm.RecordSessionLocations();

        // Unpacked archive entries go with the session; what is still open elsewhere is left
        // for the cache's age-based clean-up.
        _services.Archives.ReleaseAll();
    }
}

/// <summary>
/// Late-bound openers for windows built in their own files, so MainWindow doesn't need
/// every window type at compile time of this file and features can be registered at startup.
/// </summary>
public static class WindowsRegistry
{
    public static Action<Window, MainViewModel>? Search { get; set; }

    public static Action<Window, MainViewModel>? Compare { get; set; }

    public static Action<Window, MainViewModel>? Sync { get; set; }

    public static Action<Window, MainViewModel, PanelLocation>? StorageAnalysis { get; set; }

    public static Action<Window, MainViewModel>? Duplicates { get; set; }

    public static Action<Window>? Help { get; set; }

    public static Action<Window>? About { get; set; }
}
