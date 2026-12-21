// FileFluss Windows fork — GPL-3.0-or-later.
using System.Collections;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using FileFluss.App.ViewModels;
using FileFluss.Core.Models;
using static FileFluss.Core.Localization;

namespace FileFluss.App.Views;

public partial class PanelView
{
    public MenuItem CreateViewMenu()
    {
        var menu=new MenuItem{Header=L("View")};
        if(Vm is not {} vm)return menu;
        foreach(var mode in FileViewLayouts.Modes)
            menu.Items.Add(ContextMenus.Check(L(FileViewLayouts.TitleKey(mode)),vm.ViewMode==mode,()=>vm.ViewMode=mode));
        menu.Items.Add(new Separator());
        menu.Items.Add(ContextMenus.Item(L("Choose columns…"),null,null,()=>{
            vm.ViewMode=FileListViewMode.List;ChooseColumns();
        }));
        return menu;
    }

    public MenuItem CreateSortMenu()
    {
        var menu=new MenuItem{Header=L("Sort By")};
        if(Vm is not {} vm)return menu;
        AddFields(menu,vm.SortField,field=>vm.SortField=field);
        menu.Items.Add(new Separator());
        menu.Items.Add(ContextMenus.Check(L("Ascending"),vm.SortAscending,()=>vm.SortAscending=true));
        menu.Items.Add(ContextMenus.Check(L("Descending"),!vm.SortAscending,()=>vm.SortAscending=false));
        return menu;
    }

    public MenuItem CreateGroupMenu()
    {
        var menu=new MenuItem{Header=L("Group by")};
        if(Vm is not {} vm)return menu;
        menu.Items.Add(ContextMenus.Check(L("None"),vm.GroupField is null,()=>vm.GroupField=null));
        AddFields(menu,vm.GroupField,field=>vm.GroupField=field);
        menu.Items.Add(new Separator());
        menu.Items.Add(ContextMenus.Check(L("Ascending"),vm.GroupAscending,()=>vm.GroupAscending=true));
        menu.Items.Add(ContextMenus.Check(L("Descending"),!vm.GroupAscending,()=>vm.GroupAscending=false));
        return menu;
    }

    private static void AddFields(MenuItem menu,SortField? chosen,Action<SortField> action)
    {
        foreach(var d in FileListColumns.Catalog.Take(13))
            menu.Items.Add(ContextMenus.Check(L(d.TitleKey),chosen==d.SortField,()=>action(d.SortField)));
        var extra=new MenuItem{Header=L("More properties…")};
        foreach(var group in FileListColumns.Catalog.Skip(13).GroupBy(c=>c.CategoryKey))
        {
            var category=new MenuItem{Header=L(group.Key)};
            foreach(var d in group)
                category.Items.Add(ContextMenus.Check(L(d.TitleKey),chosen==d.SortField,()=>action(d.SortField)));
            extra.Items.Add(category);
        }
        menu.Items.Add(extra);
    }

    private void ApplyLayoutResources()
    {
        var mode=Vm?.ViewMode??FileListViewMode.List;
        foreach(var key in new[]{"GalleryImageSize","GalleryTileWidth","GalleryTileHeight","FileRowHeight"})
            Resources.Remove(key);
        if(FileViewLayouts.TileMetrics(mode) is {} tiles)
        {
            Resources["GalleryImageSize"]=tiles.ImageSize;
            Resources["GalleryTileWidth"]=tiles.TileWidth;
            Resources["GalleryTileHeight"]=tiles.TileHeight;
        }
        if(mode==FileListViewMode.CompactList) Resources["FileRowHeight"]=24.0;
        if(mode==FileListViewMode.Content) Resources["FileRowHeight"]=72.0;
        // A non-details list still uses the original row presenter and rename control.
        if(mode is FileListViewMode.CompactList or FileListViewMode.Content)
        {
            var style=new Style(typeof(GridViewColumnHeader),(Style)FindResource("FileHeaderStyle"));
            style.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Collapsed));
            Grid.ColumnHeaderContainerStyle=style;
        }
        else Grid.ColumnHeaderContainerStyle=(Style)FindResource("FileHeaderStyle");
    }

    private bool _groupsScheduled;
    private void ScheduleGroups()
    {
        if(_groupsScheduled)return;
        _groupsScheduled=true;
        Dispatcher.BeginInvoke(()=>{
            _groupsScheduled=false;
            ApplyGroups();
        },DispatcherPriority.DataBind);
    }

    private void ApplyGroups()
    {
        if(Vm is not {} vm || List.ItemsSource is null)return;
        var view=CollectionViewSource.GetDefaultView(List.ItemsSource);
        if(!view.CanGroup)return;
        var field=vm.GroupField;
        var selection=vm.Selection.ToList();
        _regrouping=true;
        try
        {
            if(view.GroupDescriptions.Count>0||field is not null)
            {
                using(view.DeferRefresh())
                {
                    view.GroupDescriptions.Clear();
                    if(field is {} f)view.GroupDescriptions.Add(new PropertyGrouping(FileListColumns.Definition(f).Id,vm.GroupAscending));
                }
            }
            var ordered=vm.Rows.ToList();
            Gallery.Tag=null;
            if(field is {} groupField)
            {
                var column=FileListColumns.Definition(groupField).Id;
                var groups=ordered.GroupBy(row=>FileGrouping.Key(row.Item,column,row.Property(column))).ToList();
                groups.Sort((a,b)=>(vm.GroupAscending?1:-1)*Math.Sign(FilePropertyValue.Compare(a.Key.Order,b.Key.Order)));
                Gallery.Tag=groups.Select(g=>new GalleryGroup(g.Key.Label,g.Count())).ToList();
                ordered=groups.SelectMany(g=>g).ToList();
            }
            Gallery.ItemsSource=ordered;
            SelectRows(selection.Where(vm.Rows.Contains).ToList());
        }
        finally{_regrouping=false;}
        vm.Selection=Shown.SelectedItems.Cast<FileRowViewModel>().ToList();
    }

    private bool _regrouping;

    private sealed class PropertyGrouping : GroupDescription
    {
        private readonly FileListColumn _column;
        public PropertyGrouping(FileListColumn column,bool ascending)
        {
            _column=column;CustomSort=new GroupComparer(ascending);
        }
        public override object GroupNameFromItem(object item,int level,CultureInfo culture)
            => item is FileRowViewModel row ? FileGrouping.Key(row.Item,_column,row.Property(_column))
                : new FileGroupKey(L("Unknown"),FilePropertyValue.Missing);
    }

    private sealed class GroupComparer(bool ascending) : IComparer
    {
        public int Compare(object? x,object? y)
        {
            if(x is not CollectionViewGroup{ Name:FileGroupKey a } || y is not CollectionViewGroup{ Name:FileGroupKey b })return 0;
            return (ascending?1:-1)*Math.Sign(FilePropertyValue.Compare(a.Order,b.Order));
        }
    }
}
