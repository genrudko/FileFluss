// FileFluss Windows fork — GPL-3.0-or-later.
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using FileFluss.App.Mvvm;
using FileFluss.Core.Models;
using static FileFluss.Core.Localization;

namespace FileFluss.App.Views;

public sealed class ColumnChooserWindow : Window
{
    private sealed class Choice : Observable
    {
        private bool _visible;
        private double _width;
        public Choice(FileColumnDefinition d,bool visible,double width){Definition=d;_visible=visible;_width=width;}
        public FileColumnDefinition Definition {get;}
        public string Name=>L(Definition.TitleKey);
        public string Category=>L(Definition.CategoryKey);
        public bool CanHide=>Definition.Id!=FileListColumn.Name;
        public bool Visible {get=>_visible;set=>Set(ref _visible,value||!CanHide);}
        public double Width {get=>_width;set=>Set(ref _width,value);}
    }

    private readonly ObservableCollection<Choice> _choices=[];
    private readonly DataGrid _grid;
    private readonly CheckBox _auto=new(){Content=L("Auto Resize"),Margin=new Thickness(0,8,0,0)};
    private readonly CheckBox _all=new(){Content=L("Apply to all folders"),Margin=new Thickness(0,6,0,0)};
    public FileColumnProfile? Profile{get;private set;}
    public bool ApplyToAll=>_all.IsChecked==true;

    public ColumnChooserWindow(FileColumnProfile source)
    {
        Title=L("Choose columns…"); Width=660;Height=620;MinWidth=480;MinHeight=420;
        ShowInTaskbar=false;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var profile=source.Normalize();
        foreach(var id in profile.VisibleColumns.Concat(FileListColumns.Catalog.Select(c=>c.Id)).Distinct())
            _choices.Add(new Choice(FileListColumns.Definition(id),profile.VisibleColumns.Contains(id),profile.Width(id)));
        _auto.IsChecked=profile.AutoSizeName;
        _grid=new DataGrid{ItemsSource=_choices,AutoGenerateColumns=false,CanUserAddRows=false,
            CanUserDeleteRows=false,CanUserSortColumns=false,CanUserReorderColumns=false,
            SelectionMode=DataGridSelectionMode.Single,HeadersVisibility=DataGridHeadersVisibility.Column,
            Margin=new Thickness(0,10,0,8),EnableRowVirtualization=true};
        System.Windows.Automation.AutomationProperties.SetAutomationId(_grid,"FileColumnChooserGrid");
        var check=new FrameworkElementFactory(typeof(CheckBox));
        check.SetBinding(CheckBox.IsCheckedProperty,new Binding(nameof(Choice.Visible)){Mode=BindingMode.TwoWay,UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged});
        check.SetBinding(UIElement.IsEnabledProperty,new Binding(nameof(Choice.CanHide)));
        check.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);
        _grid.Columns.Add(new DataGridTemplateColumn{Header=L("Show"),Width=68,CellTemplate=new DataTemplate{VisualTree=check}});
        _grid.Columns.Add(new DataGridTextColumn{Header=L("Name"),Binding=new Binding(nameof(Choice.Name)),IsReadOnly=true,Width=new DataGridLength(1,DataGridLengthUnitType.Star)});
        _grid.Columns.Add(new DataGridTextColumn{Header=L("Category"),Binding=new Binding(nameof(Choice.Category)),IsReadOnly=true,Width=125});
        _grid.Columns.Add(new DataGridTextColumn{Header=L("Width"),Binding=new Binding(nameof(Choice.Width)){Mode=BindingMode.TwoWay,ValidatesOnExceptions=true},Width=90});

        var root=new DockPanel{Margin=new Thickness(20),LastChildFill=true};
        var heading=new TextBlock{Text=L("Choose which properties appear in Details view."),TextWrapping=TextWrapping.Wrap,FontSize=14};
        DockPanel.SetDock(heading,Dock.Top);root.Children.Add(heading);
        var footer=new StackPanel();
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        var order=new WrapPanel();
        Button Button(string label,Action action)
        {
            var b=new Button{Content=L(label),Margin=new Thickness(0,0,8,0),Padding=new Thickness(12,5,12,5)};
            b.Click+=(_,_)=>action();return b;
        }
        order.Children.Add(Button("Move Up",()=>Move(-1)));
        order.Children.Add(Button("Move Down",()=>Move(1)));
        order.Children.Add(Button("Reset to defaults",()=>{
            _choices.Clear();
            foreach(var d in FileListColumns.Catalog)_choices.Add(new Choice(d,FileListColumns.Defaults.Contains(d.Id),d.DefaultWidth));
            _auto.IsChecked=true;
        }));
        footer.Children.Add(order);
        footer.Children.Add(_auto);footer.Children.Add(_all);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,14,0,0)};
        var ok=Button("OK",()=>{
            if(!_grid.CommitEdit(DataGridEditingUnit.Cell,true) || !_grid.CommitEdit(DataGridEditingUnit.Row,true))return;
            Profile=new FileColumnProfile{
                VisibleColumns=_choices.Where(c=>c.Visible).Select(c=>c.Definition.Id).ToList(),
                Widths=_choices.ToDictionary(c=>c.Definition.Id.ToString(),c=>c.Width),AutoSizeName=_auto.IsChecked==true
            }.Normalize();
            DialogResult=true;
        });
        ok.IsDefault=true;actions.Children.Add(ok);
        var cancel=Button("Cancel",()=>DialogResult=false);cancel.IsCancel=true;actions.Children.Add(cancel);
        footer.Children.Add(actions);
        root.Children.Add(_grid);Content=root;
    }

    private void Move(int delta)
    {
        if(_grid.SelectedItem is not Choice choice)return;
        if(!_grid.CommitEdit(DataGridEditingUnit.Cell,true) || !_grid.CommitEdit(DataGridEditingUnit.Row,true))return;
        int from=_choices.IndexOf(choice),to=Math.Clamp(from+delta,0,_choices.Count-1);
        if(from!=to){_choices.Move(from,to);_grid.SelectedItem=choice;_grid.ScrollIntoView(choice);}
    }
}
