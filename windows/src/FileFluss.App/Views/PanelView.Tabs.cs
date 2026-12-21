// FileFluss Windows fork — GPL-3.0-or-later.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FileFluss.App.Services;
using FileFluss.App.ViewModels;

namespace FileFluss.App.Views;

public partial class PanelView
{
    private const string TabFormat = "FileFluss.NavigationTab";
    private NavigationTab? _tabDrag;
    private Point _tabDragStart;

    private async void OnNewTab(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        e.Handled = true;
        Main.ActiveSide = vm.Side;
        await vm.NewTabAsync();
        FocusList();
    }

    private async void OnActivateTab(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || (sender as FrameworkElement)?.DataContext is not NavigationTab tab) return;
        e.Handled = true;
        Main.ActiveSide = vm.Side;
        await vm.ActivateTabAsync(tab);
        FocusList();
    }

    private async void OnCloseTab(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || (sender as FrameworkElement)?.DataContext is not NavigationTab tab) return;
        e.Handled = true;
        Main.ActiveSide = vm.Side;
        await vm.CloseTabAsync(tab);
        FocusList();
    }

    private async void OnTabMouseDown(object sender, MouseButtonEventArgs e)
    {
        _tabDrag = null;
        if (Vm is not { } vm || sender is not FrameworkElement { DataContext: NavigationTab tab }) return;
        if (e.ChangedButton == MouseButton.Middle)
        {
            e.Handled = true;
            Main.ActiveSide = vm.Side;
            await vm.CloseTabAsync(tab);
            FocusList();
        }
        else if (e.ChangedButton == MouseButton.Left)
        {
            // The close button must not initiate reordering.
            var source = e.OriginalSource as DependencyObject;
            while (source is not null && source != sender)
            {
                if (source is Button button && Equals(button.Tag,"close")) return;
                source = VisualTreeHelper.GetParent(source);
            }
            _tabDrag = tab;
            _tabDragStart = e.GetPosition(TabScroller);
        }
    }

    private void OnTabMouseMove(object sender, MouseEventArgs e)
    {
        if (_tabDrag is not { } tab || Vm is not { } vm || e.LeftButton != MouseButtonState.Pressed)
        {
            _tabDrag = null;
            return;
        }
        var p = e.GetPosition(TabScroller);
        if (Math.Abs(p.X-_tabDragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(p.Y-_tabDragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _tabDrag = null;
        var data = new DataObject(TabFormat,tab);
        e.Handled = true;
        DragDrop.DoDragDrop((DependencyObject)sender,data,DragDropEffects.Move);
    }

    private void OnTabDragOver(object sender, DragEventArgs e)
    {
        // Tabs are navigation objects, not a file transfer target.
        e.Handled = true;
        e.Effects = e.Data.GetDataPresent(TabFormat)
            && e.Data.GetData(TabFormat) is NavigationTab tab
            && Vm?.Tabs.Contains(tab) == true
            ? e.AllowedEffects & DragDropEffects.Move : DragDropEffects.None;
    }

    private void OnTabDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (Vm is not { } vm || sender is not FrameworkElement { DataContext: NavigationTab target } element
            || !e.Data.GetDataPresent(TabFormat) || e.Data.GetData(TabFormat) is not NavigationTab source
            || !vm.Tabs.Contains(source) || (e.AllowedEffects & DragDropEffects.Move) == 0) return;
        vm.MoveTab(source,target,e.GetPosition(element).X >= element.ActualWidth/2);
        e.Effects = DragDropEffects.Move;
    }

    private void OnTabStripDragOver(object sender, DragEventArgs e)
    {
        if (!e.Handled) { e.Handled = true; e.Effects = DragDropEffects.None; }
    }

    private void OnTabStripMouseWheel(object sender, MouseWheelEventArgs e)
    {
        TabScroller.ScrollToHorizontalOffset(TabScroller.HorizontalOffset-e.Delta);
        e.Handled = true;
    }

    private void RevealActiveTab()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (Vm?.ActiveTab is { } tab && TabItems.ItemContainerGenerator.ContainerFromItem(tab) is FrameworkElement element)
                element.BringIntoView();
        },DispatcherPriority.Loaded);
    }

    private async void OnFolderMiddleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || Vm is not { } vm
            || RowAt(e.GetPosition(Shown)) is not { IsDirectory: true } row) return;
        e.Handled = true;
        Main.ActiveSide = vm.Side;
        await vm.NewTabAsync(vm.Location with { Path = row.Path });
        FocusList();
    }
}
