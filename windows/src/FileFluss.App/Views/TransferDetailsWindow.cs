// Copyright (C) 2026 Rana GmbH — GPLv3. See LICENSE at the repository root.

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using FileFluss.App.Services;
using FileFluss.App.Views.Dialogs;
using FileFluss.Core.Formatting;
using FileFluss.Core.Transfers;
using static FileFluss.Core.Localization;

namespace FileFluss.App.Views;

/// <summary>
/// Transfer Details: the file moving right now with its own progress bar and phase, live
/// speed, how much of how much, time left, and every item finished so far — figures shown
/// only when they are genuinely measured.
/// </summary>
public sealed class TransferDetailsWindow : Window
{
    private static readonly Dictionary<Guid, TransferDetailsWindow> Open = [];
    private readonly TransferProgress _transfer;
    private readonly TextBlock _headline = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _notes = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Opacity = 0.8 };
    private readonly TextBlock _phase = new() { FontSize = 11, Padding = new Thickness(6, 1, 6, 2) };
    private readonly TextBlock _currentName = new() { TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 6, 0, 4) };
    private readonly ProgressBar _fileBar = new() { Height = 5, Maximum = 1 };
    private readonly TextBlock _fileBytes = new();
    private readonly ProgressBar _totalBar = new() { Height = 6, Maximum = 1, Margin = new Thickness(0, 4, 0, 0) };
    private readonly StackPanel _currentPanel = new();
    private readonly Grid _figures = new();
    private readonly ListBox _items = new() { MaxHeight = 220, BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    private readonly ObservableCollection<ResultRow> _rows = [];
    private readonly ObservableCollection<FileRow> _fileRows=[];
    private readonly DataGrid _activeFiles=NewFileGrid();
    private readonly DataGrid _finishedFiles=NewFileGrid();
    private readonly TabControl _resultTabs=new();
    private readonly TabItem _fileTab=new(){Header=L("Files")};
    private readonly TextBlock _fileOmitted=new(){Opacity=.8,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4)};
    private int _fileOffset;
    private sealed record FileRow(string Path,string Size,string Bytes,string Status,string? Error);
    private static FileRow FileRowFor(FileTransferDetail f)=>new(f.SourcePath,
        f.Size>=0?ByteFormatter.Format(f.Size):"--",ByteFormatter.Format(f.Bytes),
        L(f.State switch{FileTransferState.Active=>"In progress",FileTransferState.Copied=>"Data copied",FileTransferState.Cancelled=>"Canceled",_=>"Failed"}),f.Error);
    private static DataGrid NewFileGrid()
    {
        var grid=new DataGrid{AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,EnableRowVirtualization=true,EnableColumnVirtualization=true};
        grid.Columns.Add(new DataGridTextColumn{Header=L("Full path"),Binding=new Binding(nameof(FileRow.Path)),Width=new DataGridLength(1,DataGridLengthUnitType.Star),MinWidth=180});
        foreach(var (label,property,width) in new[]{("Size","Size",90),("Transferred","Bytes",100),("Status","Status",135),("Error","Error",220)})
            grid.Columns.Add(new DataGridTextColumn{Header=L(label),Binding=new Binding(property),Width=width});
        return grid;
    }
    private bool _refreshPending;
    private readonly TextBlock _itemsHeader;
    private readonly Button _cancel;
    private readonly Button _pause=new(){Content=L("Pause"),Margin=new Thickness(3)};
    private readonly Button _retry=new(){Content=L("Retry failed files"),Margin=new Thickness(3)};
    private readonly Button _expand=new(){Content=L("Compact view"),Margin=new Thickness(3)};
    private readonly TextBlock _paths=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,6)};
    private readonly TextBlock _counts=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,6)};
    private readonly TextBlock _percent=new(){FontSize=30,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center};
    private readonly TextBlock _speed=new(){FontSize=22,FontWeight=FontWeights.SemiBold,TextAlignment=TextAlignment.Right};
    private readonly TextBlock _remaining=new(){FontSize=11,TextAlignment=TextAlignment.Right,Opacity=.8};
    private readonly TextBlock _transferred=new(){FontSize=12,Opacity=.85,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,0)};

    private readonly TransferSpeedGraph _graph;
    private readonly StackPanel _extended=new();
    private readonly TextBox _limit=new(){Width=75,Margin=new Thickness(4)};
    private bool _compact;
    private bool _retryInProgress;


    private TransferDetailsWindow(TransferProgress transfer)
    {
        _transfer = transfer;
        Title = L("Transfer Details");
        Width=880;Height=720;MinWidth=520;MinHeight=300;
        ResizeMode=ResizeMode.CanResize;
        _graph=new TransferSpeedGraph(transfer){Height=142,Margin=new Thickness(0,10,0,6)};
        _limit.Text=(transfer.RateLimit/1024).ToString();

        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var badge = new Border { CornerRadius = new CornerRadius(4), Child = _phase, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        badge.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
        _currentPanel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { new TextBlock { Text = L("Current file"), Opacity = 0.7 }, badge },
        });
        _currentPanel.Children.Add(_currentName);
        _currentPanel.Children.Add(_fileBar);
        _fileBytes.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        _fileBytes.FontSize = 11.5;
        _currentPanel.Children.Add(_fileBytes);

        _figures.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _figures.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _figures.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _figures.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _itemsHeader = new TextBlock { Opacity = 0.7, Margin = new Thickness(0, 12, 0, 4) };

        // One row per finished item, appended as they finish and drawn only while on screen:
        // a copy of 20,000 files rebuilt the whole list every 150 ms.
        _items.ItemTemplate = CreateResultTemplate();
        _items.ItemsSource = _rows;
        ScrollViewer.SetHorizontalScrollBarVisibility(_items, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(_items, true);
        VirtualizingPanel.SetVirtualizationMode(_items, VirtualizationMode.Recycling);

        _cancel = new Button { Content = L("Cancel Transfer"), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        _cancel.Click += (_, _) =>
        {
            if (MessageDialog.Confirm(this, L("Cancel Transfer"), L("Files already transferred will remain. Any partial file currently in flight will be discarded."), L("Cancel Transfer"), destructive: true))
            {
                _transfer.Cancel();
            }
        };

        var footer=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};
        _pause.Click+=(_,_)=>{if(_transfer.IsPaused)_transfer.Resume();else _transfer.Pause();};
        _retry.Click+=async (_,_)=>{if(!_retryInProgress&&_transfer.RetryFailed is {} run){_retryInProgress=true;_retry.IsEnabled=false;try{await run();}catch(Exception e){MessageDialog.Error(this,L("Retry failed files"),e.Message);}finally{_retryInProgress=false;Refresh();}}};
        _expand.Click+=(_,_)=>{_compact=!_compact;_extended.Visibility=_compact?Visibility.Collapsed:Visibility.Visible;_resultTabs.Visibility=_compact?Visibility.Collapsed:Visibility.Visible;_itemsHeader.Visibility=_compact?Visibility.Collapsed:Visibility.Visible;Height=_compact?390:720;_expand.Content=L(_compact?"Expanded view":"Compact view");};
        var export=new Button{Content=L("Export report"),Margin=new Thickness(3)};
        export.Click+=(_,_)=>{
            var d=new Microsoft.Win32.SaveFileDialog{Filter="JSON (*.json)|*.json",FileName="filefluss-transfer.json"};
            if(d.ShowDialog(this)!=true)return;
            try{System.IO.File.WriteAllText(d.FileName,System.Text.Json.JsonSerializer.Serialize(new{_transfer.Id,_transfer.Operation,_transfer.SourceDescription,_transfer.DestinationDescription,_transfer.StartTime,_transfer.EndTime,_transfer.StatusText,_transfer.Results,_transfer.Arrivals,FileDetails=_transfer.FileDetails(),_transfer.ReportedBytes,_transfer.ExpectedBytes}));}
            catch(Exception e){MessageDialog.Error(this,L("Export report"),e.Message);}
        };
        var background=new Button{Content=L("Continue in background"),Margin=new Thickness(3)};background.Click+=(_,_)=>Close();
        _cancel.Margin=new Thickness(3);foreach(var b in new[]{_expand,export,_retry,_pause,_cancel,background})footer.Children.Add(b);
        var rate=new WrapPanel();rate.Children.Add(new TextBlock{Text=L("Rate limit (KiB/s; 0 = unlimited)"),VerticalAlignment=VerticalAlignment.Center});rate.Children.Add(_limit);
        var applyRate=new Button{Content=L("Apply"),Margin=new Thickness(3)};
        applyRate.Click+=(_,_)=>{if(long.TryParse(_limit.Text,out long n)&&n>=0&&n<=10L*1024*1024)_transfer.SetRateLimit(n*1024);};rate.Children.Add(applyRate);
        _extended.Children.Add(_graph);_extended.Children.Add(rate);_extended.Children.Add(_figures);
        var root=new DockPanel{Margin=new Thickness(18)};
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        _percent.SetResourceReference(TextBlock.ForegroundProperty,"StorageCapacityFillBrush");
        System.Windows.Automation.AutomationProperties.SetAutomationId(_speed,"TransferMeasuredSpeed");
        System.Windows.Automation.AutomationProperties.SetAutomationId(_percent,"TransferMeasuredPercent");
        System.Windows.Automation.AutomationProperties.SetAutomationId(_transferred,"TransferByteSummary");
        _totalBar.Height=10;_totalBar.SetResourceReference(ProgressBar.ForegroundProperty,"StorageCapacityFillBrush");
        var metrics=new DockPanel{Margin=new Thickness(0,10,0,2)};
        var rightMetrics=new StackPanel{Children={_speed,_remaining},HorizontalAlignment=HorizontalAlignment.Right};
        DockPanel.SetDock(rightMetrics,Dock.Right);metrics.Children.Add(rightMetrics);metrics.Children.Add(_percent);
        var summary=new StackPanel{Children={_headline,_paths,_notes,metrics,_totalBar,_transferred,_counts,Divider(),_currentPanel,_extended,_itemsHeader}};
        DockPanel.SetDock(summary,Dock.Top);root.Children.Add(summary);
        var fileLists=new DockPanel();
        _activeFiles.MaxHeight=116;
        DockPanel.SetDock(_activeFiles,Dock.Top);fileLists.Children.Add(_activeFiles);
        DockPanel.SetDock(_fileOmitted,Dock.Bottom);fileLists.Children.Add(_fileOmitted);
        _finishedFiles.ItemsSource=_fileRows;fileLists.Children.Add(_finishedFiles);
        _fileTab.Content=fileLists;_resultTabs.Items.Add(_fileTab);
        _resultTabs.Items.Add(new TabItem{Header=L("Results"),Content=_items});
        root.Children.Add(_resultTabs);
        _items.MaxHeight=double.PositiveInfinity;
        Content=root;

        transfer.PropertyChanged += OnTransferChanged;
        Closed += (_, _) =>
        {
            transfer.PropertyChanged -= OnTransferChanged;
            Open.Remove(transfer.Id);
        };
        Refresh();
    }

    public static void Show(Window? owner, TransferProgress transfer)
    {
        if (Open.TryGetValue(transfer.Id, out var existing))
        {
            existing.Activate();
            return;
        }

        var window = new TransferDetailsWindow(transfer) { Owner = owner };
        Open[transfer.Id] = window;
        window.Show();
    }

    private static Border Divider()
    {
        var line = new Border { Height = 1, Margin = new Thickness(0, 12, 0, 10) };
        line.SetResourceReference(Border.BackgroundProperty, "DividerStrokeColorDefaultBrush");
        return line;
    }

    /// <summary>
    /// A transfer reports several changes per pump tick; one refresh follows them all instead
    /// of one each.
    /// </summary>
    private void OnTransferChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_refreshPending)
        {
            return;
        }

        _refreshPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _refreshPending = false;
            Refresh();
        });
    }

    /// <summary>A finished item as the list shows it.</summary>
    public sealed record ResultRow(string Text, bool IsFailed);

    internal static ResultRow RowFor(TransferItemResult result) => new(
        result.Status switch
        {
            TransferItemStatus.Failed => $"✕  {result.Name} — {result.ErrorMessage}",
            TransferItemStatus.Partial => $"⚠  {result.Name} — {result.ErrorMessage}",
            TransferItemStatus.Skipped => $"↷  {result.Name}",
            _ => $"✓  {result.Name}",
        },
        result.Status is TransferItemStatus.Failed or TransferItemStatus.Partial);

    /// <summary>
    /// Appends the results not yet shown. Results only ever grow, so the rows already there
    /// stay as they are; a shorter list (never expected) starts over.
    /// </summary>
    internal static void AppendNew(ObservableCollection<ResultRow> rows, IReadOnlyList<TransferItemResult> results)
    {
        if (results.Count < rows.Count)
        {
            rows.Clear();
        }

        for (var i = rows.Count; i < results.Count; i++)
        {
            rows.Add(RowFor(results[i]));
        }
    }

    internal static DataTemplate CreateResultTemplate() => (DataTemplate)XamlReader.Parse(
        """
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
            <TextBlock Text="{Binding Text}" TextWrapping="Wrap">
                <TextBlock.Style>
                    <Style TargetType="TextBlock">
                        <Setter Property="Foreground" Value="{DynamicResource TextFillColorPrimaryBrush}" />
                        <Style.Triggers>
                            <DataTrigger Binding="{Binding IsFailed}" Value="True">
                                <Setter Property="Foreground" Value="{DynamicResource DangerBrush}" />
                            </DataTrigger>
                        </Style.Triggers>
                    </Style>
                </TextBlock.Style>
            </TextBlock>
        </DataTemplate>
        """);

    private void Refresh()
    {
        var t = _transfer;
        _headline.Text=t.StatusText;
        _paths.Text=(t.SourceDescription.Length>0?L("Source")+": "+t.SourceDescription+"\n":"")+(t.DestinationDescription.Length>0?L("Destination")+": "+t.DestinationDescription:"");
        _counts.Text=$"{t.CompletedFiles:N0}/{t.TotalFiles:N0} {L("Files")} · {L("Transferred")}: {ByteFormatter.Format(t.ReportedBytes)} · {L("Failed")}: {t.FailureCount+t.PartialCount} · {L("Skipped")}: {t.SkippedCount}";
        _graph.InvalidateVisual();
        _pause.IsEnabled=t.IsRunning&&t.CanPause&&!t.IsQueued;_pause.Content=L(t.IsPaused?"Resume":"Pause");
        _retry.IsEnabled=!_retryInProgress&&t.IsComplete&&t.RetryFailed is not null&&t.FailureCount+t.PartialCount>0;
        _limit.IsEnabled=t.IsRunning&&t.CanPause;

        var notes = t.Notes;
        _notes.Text = string.Join("\n", notes.Select(n => "ℹ  " + n));
        _notes.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        // The original Fraction measures job completion, including failed items.
        // Show a byte percentage only for a known plan, never "100%" on a failed job.
        double? fraction=t.ExpectedBytes>0?Math.Clamp((double)t.MovedBytes/t.ExpectedBytes,0,1):
            t.IsComplete&&t.CompletedCleanly?1:null;
        if(t.IsComplete&&!t.CompletedCleanly&&fraction>=1)fraction=null;
        if(t.IsComplete&&t.CompletedCleanly)fraction=1;
        _percent.Text=fraction is {} f?f.ToString("P0",Culture):"—";
        _speed.Text=t.LiveSpeedText??(t.IsComplete?t.AverageSpeedText:"—");
        _remaining.Text=t.IsPaused?L("Paused"):t.IsQueued?L("Queued"):t.EtaText??(t.IsComplete?L("Finished"):L("Avg. Speed")+": "+t.AverageSpeedText);
        _transferred.Text=t.MovedOfExpectedText??(t.ReportedBytes>0?ByteFormatter.Format(t.ReportedBytes):"—");
        _totalBar.Value=fraction??0;
        _totalBar.IsIndeterminate=!t.IsComplete&&fraction is null&&!t.IsPaused&&!t.IsQueued;
        _totalBar.Visibility=t.IsComplete&&fraction is null?Visibility.Collapsed:Visibility.Visible;

        var showCurrent = !t.IsComplete && t.CurrentFileName.Length > 0;
        _currentPanel.Visibility = showCurrent ? Visibility.Visible : Visibility.Collapsed;
        if (showCurrent)
        {
            _phase.Text = t.Phase switch
            {
                TransferPhase.Uploading => L("Uploading"),
                TransferPhase.Downloading => L("Downloading"),
                TransferPhase.Preparing => L("Preparing…"),
                TransferPhase.Verifying => L("Verifying SHA-256"),
                _ => TransferProgress.OperationLabel(t.Operation),
            };
            _currentName.Text = t.CurrentFileName;
            var fileFraction = t.CurrentFileFraction;
            _fileBar.Visibility = fileFraction is null ? Visibility.Collapsed : Visibility.Visible;
            _fileBar.Value = fileFraction ?? 0;
            _fileBytes.Text = t.CurrentFileSize > 0 && t.CurrentFileBytes > 0
                ? L("{0} of {1}", ByteFormatter.Format(Math.Min(t.CurrentFileBytes, t.CurrentFileSize)), ByteFormatter.Format(t.CurrentFileSize))
                : string.Empty;
        }

        _figures.Children.Clear();
        _figures.RowDefinitions.Clear();
        var rows = new List<(string, string)>();
        if (!t.IsComplete)
        {
            rows.Add((L("Avg. Speed"), t.AverageSpeedText));
            if (t.LiveSpeedText is { } speed)
            {
                rows.Add((L("Speed"), speed));
            }

            if (t.MovedOfExpectedText is { } moved)
            {
                rows.Add((L("Transferred"), moved));
            }

            if (t.TimeRemaining is { } eta)
            {
                rows.Add((L("Time Left"), ByteFormatter.FormatDuration(eta)));
            }
        }
        else
        {
            if (t.EndTime is { } end)
            {
                rows.Add((L("Finished"), end.ToString("T", Culture)));
            }

            if (t.MovedBytes > 0)
            {
                rows.Add((L("Total Size"), ByteFormatter.Format(t.IsCloudToCloud ? t.MovedBytes / 2 : t.MovedBytes)));
                rows.Add((L("Avg. Speed"), t.AverageSpeedText));
            }
        }

        rows.Add((L("Operation"), TransferProgress.OperationLabel(t.Operation)));
        rows.Add((L("Elapsed"), ByteFormatter.FormatDuration(t.Duration)));
        for (var i = 0; i < rows.Count; i++)
        {
            int row=i/2,col=(i%2)*2;
            if(i%2==0)_figures.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = rows[i].Item1, Opacity = 0.7, Margin = new Thickness(0, 3, 10, 3) };
            var value = new TextBlock { Text = rows[i].Item2, Margin = new Thickness(0, 3, 8, 3) };
            Grid.SetRow(label, row);Grid.SetColumn(label,col);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, col+1);
            _figures.Children.Add(label);
            _figures.Children.Add(value);
        }

        var results = t.Results;
        _itemsHeader.Text = t.IsComplete ? L("Items ({0})", results.Count) : L("Finished so far ({0})", results.Count);
        _itemsHeader.Visibility = !_compact&&results.Count>0?Visibility.Visible:Visibility.Collapsed;
        AppendNew(_rows, results);
        if(!_compact)
        {
            var batch=t.FileDetails(_fileOffset);
            _activeFiles.ItemsSource=batch.Active.Select(FileRowFor).ToList();
            _activeFiles.Visibility=batch.Active.Count>0?Visibility.Visible:Visibility.Collapsed;
            foreach(var file in batch.Finished)_fileRows.Add(FileRowFor(file));
            _fileOffset=batch.Retained;
            _fileOmitted.Text=batch.Omitted>0?L("{0} additional file records omitted",batch.Omitted):string.Empty;
            _fileOmitted.Visibility=batch.Omitted>0?Visibility.Visible:Visibility.Collapsed;
            _fileTab.Header=L("Files")+" ("+(batch.Retained+batch.Active.Count).ToString("N0",Culture)+")";
        }

        _cancel.Visibility = t.IsComplete ? Visibility.Collapsed : Visibility.Visible;
    }
}
