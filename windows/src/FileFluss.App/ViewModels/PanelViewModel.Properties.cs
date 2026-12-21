// FileFluss Windows fork — GPL-3.0-or-later.
using FileFluss.Core.Models;
using FileFluss.Core.Diagnostics;
using FileFluss.Native;

namespace FileFluss.App.ViewModels;

public sealed partial class PanelViewModel
{
    private FileColumnProfile? _localColumns, _remoteColumns;
    private SortField? _groupField;
    private bool _groupAscending=true;
    private CancellationTokenSource? _metadataRead;
    private bool _isReadingProperties;

    public FileColumnProfile ColumnProfile => GetColumnProfile(IsLocal);
    public FileColumnProfile GetColumnProfile(bool local)
    {
        var settings=_services.Settings;
        var widths=settings.ColumnWidths??[];
        return (local?_localColumns:_remoteColumns) ?? new FileColumnProfile {
            VisibleColumns=FileListColumns.Visible(local?settings.LocalColumns:settings.CloudColumns,!local),
            Widths=FileListColumns.Catalog.Where(c=>widths.ContainsKey(FileListColumns.WidthKey(!local,c.Id)))
                .ToDictionary(c=>c.Id.ToString(),c=>widths[FileListColumns.WidthKey(!local,c.Id)]),
            AutoSizeName=settings.NameAutoResize
        }.Normalize();
    }

    public void SetColumnProfile(FileColumnProfile profile)
    {
        if(IsLocal) _localColumns=profile.Normalize();
        else _remoteColumns=profile.Normalize();
        OnPropertyChanged(nameof(ColumnProfile));
    }

    public void InheritColumns(bool local)
    {
        if(local) _localColumns=null; else _remoteColumns=null;
        foreach(var tab in Tabs.Where(t=>!ReferenceEquals(t,ActiveTab)))
            tab.State=local?tab.State with { LocalColumnProfile=null }:tab.State with { RemoteColumnProfile=null };
        OnPropertyChanged(nameof(ColumnProfile));
    }

    public SortField? GroupField
    {
        get=>_groupField;
        set
        {
            if(value is {} group && !Enum.IsDefined(group)) return;
            Set(ref _groupField,value);
        }
    }

    public bool GroupAscending { get=>_groupAscending; set=>Set(ref _groupAscending,value); }

    public bool IsReadingProperties { get=>_isReadingProperties; private set=>Set(ref _isReadingProperties,value); }

    public void CancelMetadataRead() => _metadataRead?.Cancel();

    /// <summary>Explicit, cancelable local property extraction. No remote metadata download;
    /// only the requested columns, on the selected rows (or displayed folder), in one worker.
    /// The caller can cancel, and an obsolete navigation generation cannot publish results.</summary>
    public async Task ReadExtendedPropertiesAsync(bool selectionOnly)
    {
        if(!IsLocal || IsReadingProperties || IsLoading) return;
        var columns=ColumnProfile.VisibleColumns.Where(c=>FileListColumns.Definition(c).ShellProperty is not null).ToArray();
        if(columns.Length==0) return;
        var rows=(selectionOnly?Selection:Rows).Where(r=>r.Item.Role==CloudItemRole.Normal).ToArray();
        if(rows.Length==0) return;
        var navigation=NavigationRevision;
        using var cts=new CancellationTokenSource();
        _metadataRead=cts;
        IsReadingProperties=true;
        try
        {
            const int batchSize=32;
            for(int start=0;start<rows.Length;start+=batchSize)
            {
                cts.Token.ThrowIfCancellationRequested();
                var batch=rows.Skip(start).Take(batchSize).ToArray();
                var values=await Task.Run(()=>batch.Select(row=>{
                    cts.Token.ThrowIfCancellationRequested();
                    return (row,metadata:ShellMetadata.Read(row.Item,columns,cts.Token));
                }).ToArray(),cts.Token);
                if(navigation!=NavigationRevision || cts.IsCancellationRequested) return;
                foreach(var (row,metadata) in values) row.MergeExtendedProperties(metadata);
            }
        }
        catch(OperationCanceledException) when(cts.IsCancellationRequested) { }
        catch(Exception e)
        {
            SupportLogger.Shared.Log($"Extended properties: {e.GetType().Name}", "Properties", LogLevel.Error);
        }
        finally
        {
            if(ReferenceEquals(_metadataRead,cts))
            {
                _metadataRead=null;
                IsReadingProperties=false;
            }
            if(navigation==NavigationRevision)
            {
                _sortedField=null;
                ApplyView();
                OnPropertyChanged(nameof(GroupField));
            }
        }
    }
}
