// FileFluss Windows fork - GPL-3.0-or-later.
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using FileFluss.Core.Settings;
using static FileFluss.Core.Localization;

namespace FileFluss.App.Views;

internal sealed class NavigationToolbarEditor:Window
{
    private sealed record Entry(string Id,string Title);
    private readonly ObservableCollection<Entry> _chosen=[];
    private readonly List<Entry> _catalog;
    private readonly ListBox _available=new(){DisplayMemberPath="Title"},_selected=new(){DisplayMemberPath="Title",AllowDrop=true};
    private readonly CheckBox _labels=new(){Content=L("Show command labels")};
    private readonly IReadOnlyList<string> _defaults;
    private Point _dragStart;
    private Entry? _dragItem;
    public bool UseDefaults {get;private set;}
    public IReadOnlyList<string> Commands=>_chosen.Select(x=>x.Id).ToArray();
    public bool ShowLabels=>_labels.IsChecked==true;

    public NavigationToolbarEditor(Window owner,IReadOnlyList<string> selected,IReadOnlyList<string> defaults,bool labels,bool useDefaults)
    {
        Owner=owner;Title=L("Customize quick toolbar");Width=650;Height=485;MinWidth=520;MinHeight=365;
        ShowInTaskbar=false;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        _defaults=defaults;UseDefaults=useDefaults;
        _catalog=NavigationQuickToolbar.Catalog.Select(id=>new Entry(id,MainWindow.NavigationCommandTitle(id)))
            .OrderBy(x=>x.Title,StringComparer.CurrentCultureIgnoreCase).ToList();
        _selected.ItemsSource=_chosen;
        foreach(var list in new[]{_available,_selected})
        {
            var style=new Style(typeof(ListBoxItem));
            style.Setters.Add(new Setter(AutomationProperties.NameProperty,new System.Windows.Data.Binding("Title")));
            style.Setters.Add(new Setter(AutomationProperties.AutomationIdProperty,new System.Windows.Data.Binding("Id")));
            list.ItemContainerStyle=style;
            // At most a few dozen entries. Keep the full command catalog accessible
            // to assistive technology even when an item is outside the viewport.
            VirtualizingPanel.SetIsVirtualizing(list,false);
        }
        AutomationProperties.SetAutomationId(_available,"QuickToolbarAvailable");
        AutomationProperties.SetAutomationId(_selected,"QuickToolbarSelected");
        AutomationProperties.SetAutomationId(_labels,"QuickToolbarLabels");
        _labels.IsChecked=labels;
        var root=new DockPanel{Margin=new Thickness(14)};
        var footerArea=new StackPanel{Margin=new Thickness(0,12,0,0)};
        DockPanel.SetDock(footerArea,Dock.Bottom);root.Children.Add(footerArea);
        _labels.Margin=new Thickness(4,0,4,8);footerArea.Children.Add(_labels);
        var footer=new DockPanel();footerArea.Children.Add(footer);
        var save=new Button{Content=L("Save"),IsDefault=true,MinWidth=92,Margin=new Thickness(4)};
        AutomationProperties.SetAutomationId(save,"QuickToolbarSave");
        var cancel=new Button{Content=L("Cancel"),IsCancel=true,MinWidth=92,Margin=new Thickness(4)};
        DockPanel.SetDock(cancel,Dock.Right);footer.Children.Add(cancel);
        DockPanel.SetDock(save,Dock.Right);footer.Children.Add(save);
        var reset=new Button{Content=L("Restore defaults"),Margin=new Thickness(4)};
        AutomationProperties.SetAutomationId(reset,"QuickToolbarReset");
        DockPanel.SetDock(reset,Dock.Left);footer.Children.Add(reset);
        save.Click+=(_,_)=>DialogResult=true;
        reset.Click+=(_,_)=>{Fill(_defaults);_labels.IsChecked=false;UseDefaults=true;};
        var grid=new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        void Pane(string title,ListBox list,int col)
        {
            var pane=new DockPanel{Margin=new Thickness(4)};
            var label=new TextBlock{Text=L(title),FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,6)};
            DockPanel.SetDock(label,Dock.Top);pane.Children.Add(label);pane.Children.Add(list);
            Grid.SetColumn(pane,col);grid.Children.Add(pane);
        }
        Pane("Available commands",_available,0);Pane("Selected commands",_selected,2);
        var actions=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(6)};
        void AddAction(string title,string id,Action callback)
        {
            var b=new Button{Content=L(title),Margin=new Thickness(2),MinWidth=95};
            AutomationProperties.SetAutomationId(b,id);b.Click+=(_,_)=>callback();actions.Children.Add(b);
        }
        AddAction("Add","QuickToolbarAdd",Add);
        AddAction("Remove","QuickToolbarRemove",Remove);
        AddAction("Move up","QuickToolbarUp",()=>Move(-1));
        AddAction("Move down","QuickToolbarDown",()=>Move(1));
        Grid.SetColumn(actions,1);grid.Children.Add(actions);
        root.Children.Add(grid);Content=root;
        _available.MouseDoubleClick+=(_,_)=>Add();
        _selected.PreviewMouseLeftButtonDown+=(_,e)=>{
            _dragStart=e.GetPosition(_selected);
            _dragItem=ItemsControl.ContainerFromElement(_selected,e.OriginalSource as DependencyObject) is ListBoxItem {Content:Entry entry}?entry:null;
        };
        _selected.PreviewMouseMove+=(_,e)=>{
            if(e.LeftButton!=MouseButtonState.Pressed||_dragItem is null)return;
            var point=e.GetPosition(_selected);
            if(Math.Abs(point.X-_dragStart.X)<SystemParameters.MinimumHorizontalDragDistance&&Math.Abs(point.Y-_dragStart.Y)<SystemParameters.MinimumVerticalDragDistance)return;
            var item=_dragItem;_dragItem=null;
            DragDrop.DoDragDrop(_selected,new DataObject("FileFluss.QuickToolbarOrder",item.Id),DragDropEffects.Move);
        };
        _selected.DragOver+=(_,e)=>{e.Effects=e.Data.GetDataPresent("FileFluss.QuickToolbarOrder")?DragDropEffects.Move:DragDropEffects.None;e.Handled=true;};
        _selected.Drop+=(_,e)=>{
            e.Handled=true;
            if(e.Data.GetData("FileFluss.QuickToolbarOrder") is not string id)return;
            var item=_chosen.FirstOrDefault(x=>x.Id==id);if(item is null)return;
            int destination=ItemsControl.ContainerFromElement(_selected,e.OriginalSource as DependencyObject) is ListBoxItem {Content:Entry target}?_chosen.IndexOf(target):_chosen.Count-1;
            if(destination>=0){_chosen.Move(_chosen.IndexOf(item),destination);_selected.SelectedItem=item;UseDefaults=false;}
        };
        Fill(selected);
    }
    private void Fill(IReadOnlyList<string> ids)
    {
        _chosen.Clear();
        foreach(var id in ids)
            if(_catalog.FirstOrDefault(x=>x.Id==id) is {} item&&!_chosen.Contains(item))_chosen.Add(item);
        UpdateAvailable();
    }
    private void UpdateAvailable()=>_available.ItemsSource=_catalog.Where(x=>!_chosen.Contains(x)).ToList();
    private void Add()
    {
        if(_available.SelectedItem is not Entry item||_chosen.Count>=NavigationQuickToolbar.MaxCommands)return;
        _chosen.Add(item);_selected.SelectedItem=item;_selected.ScrollIntoView(item);UseDefaults=false;UpdateAvailable();
    }
    private void Remove()
    {
        if(_selected.SelectedItem is not Entry item)return;
        int index=_chosen.IndexOf(item);_chosen.Remove(item);UseDefaults=false;UpdateAvailable();
        if(_chosen.Count>0)_selected.SelectedIndex=Math.Min(index,_chosen.Count-1);
    }
    private void Move(int delta)
    {
        int from=_selected.SelectedIndex,to=from+delta;
        if(from<0||to<0||to>=_chosen.Count)return;
        _chosen.Move(from,to);_selected.SelectedIndex=to;UseDefaults=false;
    }
}
