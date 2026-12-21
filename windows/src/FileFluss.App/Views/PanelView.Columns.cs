// Copyright (C) 2026 Rana GmbH — GPLv3. See LICENSE at the repository root.
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using FileFluss.App.Services;
using FileFluss.App.ViewModels;
using FileFluss.Core.Models;
using static FileFluss.Core.Localization;

namespace FileFluss.App.Views;

public partial class PanelView
{
    private bool _applyingColumns;
    private bool _settingsHooked;
    private readonly Dictionary<FileListColumn,GridViewColumn> _extraColumns=[];

    private bool ColumnsForCloud=>Vm is {IsLocal:false};

    private IEnumerable<(FileListColumn Id,GridViewColumn Column)> AllColumns
    {
        get
        {
            yield return (FileListColumn.Name,NameColumn);
            yield return (FileListColumn.DateModified,DateColumn);
            yield return (FileListColumn.DateCreated,CreatedColumn);
            yield return (FileListColumn.Size,SizeColumn);
            yield return (FileListColumn.Kind,KindColumn);
            foreach(var pair in _extraColumns) yield return (pair.Key,pair.Value);
        }
    }

    private GridViewColumn ColumnFor(FileListColumn id)=>AllColumns.First(c=>c.Id==id).Column;
    private FileListColumn IdOf(GridViewColumn column)=>AllColumns.First(c=>c.Column==column).Id;

    private void InitializeColumns()
    {
        foreach(var definition in FileListColumns.Catalog.Skip(5))
        {
            var header=new GridViewColumnHeader {Tag=definition.SortField.ToString(),Content=L(definition.TitleKey)};
            header.Click+=OnHeaderClick;
            var text=new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty,new Binding($"[{definition.Id}]"));
            text.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);
            text.SetBinding(FrameworkElement.ToolTipProperty,new Binding($"[{definition.Id}]"));
            text.SetResourceReference(TextBlock.ForegroundProperty,"TextFillColorSecondaryBrush");
            text.SetBinding(UIElement.OpacityProperty,new Binding(nameof(FileRowViewModel.Opacity)));
            _extraColumns[definition.Id]=new GridViewColumn {
                Header=header, Width=definition.DefaultWidth,
                CellTemplate=new DataTemplate(typeof(FileRowViewModel)){VisualTree=text}
            };
        }
        var widthProperty=DependencyPropertyDescriptor.FromProperty(GridViewColumn.WidthProperty,typeof(GridViewColumn));
        foreach(var (id,column) in AllColumns)
        {
            if(id!=FileListColumn.Name) widthProperty.AddValueChanged(column,(_,_)=>FitNameColumn());
        }
        Grid.Columns.CollectionChanged+=OnColumnsReordered;
        List.AddHandler(Thumb.DragCompletedEvent,new DragCompletedEventHandler(OnColumnResized),handledEventsToo:true);
        DataContextChanged+=(_,e)=>{
            if(e.OldValue is PanelViewModel old) old.PropertyChanged-=OnPanelKindChanged;
            if(e.NewValue is PanelViewModel vm) vm.PropertyChanged+=OnPanelKindChanged;
            ApplyColumns();
        };
        Loaded+=(_,_)=>{
            if(!_settingsHooked && Main is not null)
            {
                _settingsHooked=true;
                Main.Services.Settings.PropertyChanged+=OnColumnSettingsChanged;
            }
            var dpi=VisualTreeHelper.GetDpi(this);
            ThumbnailCache.PixelSize=Math.Max(32,(int)Math.Ceiling(16*Math.Max(dpi.DpiScaleX,dpi.DpiScaleY)));
            ThumbnailCache.GalleryPixelSize=GalleryPixels(dpi);
            ApplyColumns();
        };
    }

    private static int GalleryPixels(DpiScale dpi)
        => (int)Math.Ceiling(256.0*Math.Max(dpi.DpiScaleX,dpi.DpiScaleY));

    private void OnPanelKindChanged(object? sender,PropertyChangedEventArgs e)
    {
        if(e.PropertyName is nameof(PanelViewModel.IsLocal) or nameof(PanelViewModel.ColumnProfile) or nameof(PanelViewModel.ViewMode))
            ApplyColumns();
    }

    private void OnColumnSettingsChanged(object? sender,PropertyChangedEventArgs e)
    {
        if(e.PropertyName is nameof(Core.Settings.AppSettings.LocalColumns) or nameof(Core.Settings.AppSettings.CloudColumns)
            or nameof(Core.Settings.AppSettings.ColumnWidths) or nameof(Core.Settings.AppSettings.NameAutoResize))
            Dispatcher.BeginInvoke(ApplyColumns);
    }

    private void ApplyColumns()
    {
        if(Main is null || Vm is null || _applyingColumns) return;
        var profile=Vm.ColumnProfile;
        var wanted=Vm.ViewMode is FileListViewMode.CompactList or FileListViewMode.Content
            ? new List<FileListColumn>{FileListColumn.Name}
            : FileListColumns.Visible(profile.VisibleColumns,ColumnsForCloud);
        _applyingColumns=true;
        try
        {
            foreach(var column in Grid.Columns.Where(c=>!wanted.Contains(IdOf(c))).ToList()) Grid.Columns.Remove(column);
            for(int i=0;i<wanted.Count;i++)
            {
                var column=ColumnFor(wanted[i]);
                int index=Grid.Columns.IndexOf(column);
                if(index<0) Grid.Columns.Insert(i,column);
                else if(index!=i) Grid.Columns.Move(index,i);
                column.Width=profile.Width(wanted[i]);
            }
        }
        finally{_applyingColumns=false;}
        // Many selected columns may not fit. Never clip them by disabling the scrollbar.
        ScrollViewer.SetHorizontalScrollBarVisibility(List,ScrollBarVisibility.Auto);
        FitNameColumn();
        UpdateHeaders();
    }

    private void FitNameColumn()
    {
        if(_applyingColumns || Vm is null || List.ActualWidth<=0 ||
            (!Vm.ColumnProfile.AutoSizeName && Vm.ViewMode is not (FileListViewMode.CompactList or FileListViewMode.Content))) return;
        var others=Grid.Columns.Where(c=>c!=NameColumn).Sum(c=>double.IsNaN(c.Width)?c.ActualWidth:c.Width);
        NameColumn.Width=Math.Max(140,List.ActualWidth-others-SystemParameters.VerticalScrollBarWidth-26);
    }

    private void BuildHeaderMenu(GridViewColumnHeader header)
    {
        HeaderMenu.Items.Clear();
        if(Main is null || Vm is not {} vm) return;
        if(header.Column is {} clicked)
            HeaderMenu.Items.Add(ContextMenus.Item(L("Size column to fit"),null,null,()=>AutoFitColumns([IdOf(clicked)])));
        HeaderMenu.Items.Add(ContextMenus.Item(L("Size all columns to fit"),null,null,()=>AutoFitColumns(Grid.Columns.Select(IdOf).ToArray())));
        HeaderMenu.Items.Add(new Separator());
        var visible=vm.ColumnProfile.VisibleColumns;
        foreach(var id in FileListColumns.Toggleable(ColumnsForCloud).Take(12))
        {
            var item=new MenuItem{Header=FileListColumns.Title(id),IsCheckable=true,IsChecked=visible.Contains(id)};
            item.Click+=(_,_)=>ToggleColumn(id);
            HeaderMenu.Items.Add(item);
        }
        HeaderMenu.Items.Add(new Separator());
        HeaderMenu.Items.Add(ContextMenus.Item(L("Choose columns…"),null,null,ChooseColumns));
        HeaderMenu.Items.Add(ContextMenus.Check(L("Auto Resize"),vm.ColumnProfile.AutoSizeName,()=>{
            var profile=vm.ColumnProfile;
            vm.SetColumnProfile(profile with {AutoSizeName=!profile.AutoSizeName});
        }));
        var read=ContextMenus.Item(L("Read extended properties"),null,null,()=>_=vm.ReadExtendedPropertiesAsync(false));
        read.IsEnabled=vm.IsLocal && !vm.IsReadingProperties && vm.ColumnProfile.VisibleColumns.Any(c=>FileListColumns.Definition(c).ShellProperty is not null);
        HeaderMenu.Items.Add(read);
        if(vm.IsReadingProperties)
            HeaderMenu.Items.Add(ContextMenus.Item(L("Cancel"),null,null,vm.CancelMetadataRead));
    }

    public void ChooseColumns()
    {
        if(Main is null || Vm is not {} vm) return;
        var dialog=new ColumnChooserWindow(vm.ColumnProfile){Owner=Window.GetWindow(this)};
        if(dialog.ShowDialog()!=true || dialog.Profile is not {} profile) return;
        vm.SetColumnProfile(profile);
        if(dialog.ApplyToAll)
        {
            var settings=Main.Services.Settings;
            bool cloud=ColumnsForCloud;
            var widths=new Dictionary<string,double>(settings.ColumnWidths);
            foreach(var pair in profile.Widths) widths[FileListColumns.WidthKey(cloud,Enum.Parse<FileListColumn>(pair.Key))]=pair.Value;
            Main.Services.SettingsStore.Batch(s=>{
                if(cloud)s.CloudColumns=profile.VisibleColumns;
                else s.LocalColumns=profile.VisibleColumns;
                s.ColumnWidths=widths;
                s.NameAutoResize=profile.AutoSizeName;
            });
            Main.Left.InheritColumns(!cloud);
            Main.Right.InheritColumns(!cloud);
        }
    }

    private void ToggleColumn(FileListColumn id)
    {
        if(Vm is not {} vm)return;
        var profile=vm.ColumnProfile;
        vm.SetColumnProfile(profile with {VisibleColumns=FileListColumns.Toggle(profile.VisibleColumns,id,ColumnsForCloud)});
    }

    private void AutoFitColumns(IEnumerable<FileListColumn> ids)
    {
        if(Vm is not {} vm)return;
        var columns=ids.Distinct().ToArray();
        var profile=vm.ColumnProfile;
        var widths=new Dictionary<string,double>(profile.Widths);
        // As with GridView's auto-size, measure the on-screen working set rather than
        // eagerly materializing every row/property in a million-entry remote folder.
        var candidates=vm.Rows.Take(256).Concat(vm.Selection).Distinct().Take(512).ToArray();
        var font=new Typeface(List.FontFamily,List.FontStyle,List.FontWeight,List.FontStretch);
        double dpi=VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double Measure(string value)=>new FormattedText(value,Culture,
            FlowDirection.LeftToRight,font,List.FontSize,Brushes.Black,dpi).WidthIncludingTrailingWhitespace;
        foreach(var id in columns)
        {
            double width=Measure(FileListColumns.Title(id))+36;
            foreach(var row in candidates)
                width=Math.Max(width,Measure(id==FileListColumn.Name?row.DisplayName:row[id.ToString()])+(id==FileListColumn.Name?64:24));
            widths[id.ToString()]=Math.Clamp(Math.Ceiling(width),55,1600);
        }
        vm.SetColumnProfile(profile with {Widths=widths,AutoSizeName=profile.AutoSizeName && !columns.Contains(FileListColumn.Name)});
    }

    private void OnColumnResized(object sender,DragCompletedEventArgs e)
    {
        if(_applyingColumns || Vm is not {} vm || vm.ViewMode!=FileListViewMode.List ||
            e.OriginalSource is not Thumb{TemplatedParent:GridViewColumnHeader{Column:{} column}})return;
        var profile=vm.ColumnProfile;
        var widths=new Dictionary<string,double>(profile.Widths);
        var id=IdOf(column);
        widths[id.ToString()]=Math.Round(double.IsNaN(column.Width)?column.ActualWidth:column.Width);
        vm.SetColumnProfile(profile with {Widths=widths,AutoSizeName=profile.AutoSizeName && id!=FileListColumn.Name});
    }

    private void OnColumnsReordered(object? sender,NotifyCollectionChangedEventArgs e)
    {
        if(_applyingColumns || e.Action!=NotifyCollectionChangedAction.Move || Vm is not {} vm || vm.ViewMode!=FileListViewMode.List)return;
        vm.SetColumnProfile(vm.ColumnProfile with {VisibleColumns=Grid.Columns.Select(IdOf).ToList()});
    }

    private void OnClearFilter(object sender,RoutedEventArgs e)
    {
        if(Vm is {} vm){vm.FilterText=string.Empty;FilterBox.Focus();}
    }

    private void OnCloseFilter(object sender,RoutedEventArgs e)
    {
        if(Vm is {} vm){vm.IsFilterVisible=false;FocusList();}
    }
}
