// FileFluss Windows fork — GPL-3.0-or-later.
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FileFluss.App.ViewModels;
using FileFluss.Core.Formatting;
using FileFluss.Core.Models;
using FileFluss.Core.Services;
using static FileFluss.Core.Localization;

namespace FileFluss.App.Views.Preview;

public sealed class FilePreviewControl:UserControl,IDisposable
{
    public const long MaxRemoteBytes=32L*1024*1024;
    private readonly ContentControl _content=new();
    private readonly TextBlock _caption=new(){Margin=new Thickness(8),TextWrapping=TextWrapping.Wrap};
    private readonly Button _fetch=new(){Content=L("Load preview"),Margin=new Thickness(8),Visibility=Visibility.Collapsed};
    private PanelViewModel? _panel;
    private Core.Providers.FileProvider? _provider;
    private MediaElement? _media;
    private bool _local,_offline;
    private FileRowViewModel? _row;
    private CancellationTokenSource? _loading;
    private PreviewHandlerHost? _handler;
    private string? _staging;
    private bool _disposed;
    // Cache only inert rendered results, never a downloaded file or a live handler.
    // Key by provider instance as well as exact item identity and version.
    private sealed record CacheKey(Core.Providers.FileProvider Provider,string Path,string Id,long Size,DateTimeOffset Modified);
    private sealed record CacheEntry(CacheKey Key,QuickLookWindow.Preview Preview,long Cost);
    private readonly LinkedList<CacheEntry> _cache=[];
    private const long CacheBudget=24L*1024*1024;
    private long _cacheBytes;
    private QuickLookWindow.Preview? Cached(CacheKey? key)
    {
        if(key is null)return null;
        for(var node=_cache.First;node is not null;node=node.Next)
            if(ReferenceEquals(node.Value.Key.Provider,key.Provider)&&node.Value.Key==key)
            {
                var value=node.Value;_cache.Remove(node);_cache.AddFirst(value);
                return value.Preview;
            }
        return null;
    }
    private void Remember(CacheKey? key,QuickLookWindow.Preview preview)
    {
        if(key is null||Cached(key) is not null)return;
        long cost=preview switch{
            QuickLookWindow.ImagePreview image=>(long)image.Bitmap.PixelWidth*image.Bitmap.PixelHeight*Math.Max(4,(image.Bitmap.Format.BitsPerPixel+7)/8),
            QuickLookWindow.TextPreview text=>text.Text.Length*2L,
            _=>0};
        if(cost<=0||cost>CacheBudget)return;
        while(_cache.Last is {} last&&(_cacheBytes+cost>CacheBudget||_cache.Count>=12))
        {_cacheBytes-=last.Value.Cost;_cache.RemoveLast();}
        _cache.AddFirst(new CacheEntry(key,preview,cost));_cacheBytes+=cost;
    }

    public FilePreviewControl()
    {
        var root=new DockPanel();
        DockPanel.SetDock(_caption,Dock.Top);root.Children.Add(_caption);
        DockPanel.SetDock(_fetch,Dock.Top);root.Children.Add(_fetch);
        root.Children.Add(_content);Content=root;
        _fetch.Click+=(_,_)=>_=LoadAsync(true);
        Unloaded+=(_,_)=>{Clear();_cache.Clear();_cacheBytes=0;};
    }

    public void ShowItem(PanelViewModel panel,FileRowViewModel? row)
    {
        if(_disposed)return;
        if(ReferenceEquals(panel,_panel)&&ReferenceEquals(row,_row))return;
        ShowItem(panel.Provider,panel.IsLocal,panel.IsOffline,row);
        _panel=panel;
    }
    public void ShowItem(Core.Providers.FileProvider? provider,bool local,bool offline,FileRowViewModel? row)
    {
        if(_disposed)return;
        Clear();_provider=provider;_local=local;_offline=offline;_row=row;
        _caption.Text=row is null?L("No selection"):$"{row.Name}\n{row.KindText} · {row.SizeText}";
        if(row is null||row.IsDirectory||row.Item.IsSymlink||row.Item.Role!=CloudItemRole.Normal||offline){Facts();return;}
        if(!local||!FileFluss.Native.ShellMetadata.CanRead(row.Item))
        {
            Facts();
            _fetch.Visibility=!local&&provider is not null&&!offline&&row.Item.Size>=0&&row.Item.Size<=MaxRemoteBytes&&row.Item.DownloadStatus==CloudDownloadStatus.Local?Visibility.Visible:Visibility.Collapsed;
            return;
        }
        _=LoadAsync(false);
    }

    private void Clear()
    {
        _loading?.Cancel();_loading=null;
        _media?.Close();_media=null;
        _handler?.Dispose();_handler=null;_content.Content=null;
        var directory=_staging;_staging=null;
        if(directory is not null)Cleanup(directory);
        _fetch.Visibility=Visibility.Collapsed;
        _row=null;_panel=null;_provider=null;
    }
    private static void Cleanup(string directory)
    {try{if(Directory.Exists(directory))Directory.Delete(directory,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    private void Facts(string? note=null)
    {
        _media?.Close();_media=null;
        _handler?.Dispose();_handler=null;
        var stack=new StackPanel{Margin=new Thickness(8),VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
        if(_row is {} row)
            stack.Children.Add(new Image{Source=row.Icon,Width=64,Height=64});
        stack.Children.Add(new TextBlock{Text=note??L("No preview available"),TextWrapping=TextWrapping.Wrap,TextAlignment=TextAlignment.Center,Margin=new Thickness(0,8,0,0)});
        _content.Content=stack;
    }

    private async Task LoadAsync(bool explicitFetch)
    {
        if(_disposed||_offline||_row is not {} row||_provider is not {} provider)return;
        bool local=_local;
        _loading?.Cancel();
        using var cts=new CancellationTokenSource();
        _loading=cts;
        string? staging=null;
        _fetch.Visibility=Visibility.Collapsed;
        Facts(L("Loading preview…"));
        try
        {
            string path=row.Path;
            CacheKey? key=null;
            // Do not trust an old listing as proof of the current content version.
            // Re-stat only on explicit remote preview, or an already admitted local file.
            if(local&&!FileFluss.Native.ShellMetadata.CanRead(row.Item))
            {Facts();return;}
            if(!local&&(!explicitFetch||row.Item.Size>MaxRemoteBytes||row.Item.Size<0))return;
            var fresh=await Task.Run(()=>provider.GetFileMetadataAsync(row.Path,cts.Token),cts.Token);
            if(!ReferenceEquals(_loading,cts)||cts.IsCancellationRequested)return;
            if(fresh.IsDirectory||fresh.IsSymlink||fresh.Role!=CloudItemRole.Normal||
               (!local&&(fresh.Size<0||fresh.Size>MaxRemoteBytes))||
               (local&&!FileFluss.Native.ShellMetadata.CanRead(fresh))){Facts();return;}
            if(fresh.HasKnownModificationDate&&fresh.Size>=0)
                key=new CacheKey(provider,fresh.Path,fresh.Id,fresh.Size,fresh.ModificationDate);
            var preview=Cached(key);
            if(preview is null)
            {
            if(!local)
            {
                if(!explicitFetch||row.Item.Size>MaxRemoteBytes||row.Item.Size<0)return;
                staging=Path.Combine(Path.GetTempPath(),"FileFluss-preview-"+Guid.NewGuid().ToString("N"));
                path=await Task.Run(()=>FileInspection.DownloadBoundedAsync(provider,fresh,staging,MaxRemoteBytes,null,cts.Token),cts.Token);
            }
            else if(!FileFluss.Native.ShellMetadata.CanRead(row.Item))
            {Facts(L("No preview available"));return;}
            if(staging is not null)FileFluss.Core.IO.MarkOfTheWeb.Apply(path);
            preview=await Task.Run(()=>{
                var prepared=QuickLookWindow.Prepare(path,new Size(1200,1600));
                if(prepared is QuickLookWindow.ImagePreview or QuickLookWindow.MediaPreview or QuickLookWindow.HandlerPreview)return prepared;
                string? archive=null;try{archive=SafeArchivePreview.Read(path);}catch(Exception e)when(e is IOException or InvalidDataException or System.Xml.XmlException){}
                return archive is not null?new QuickLookWindow.TextPreview(archive):prepared;
            },cts.Token);
            if(cts.IsCancellationRequested||!ReferenceEquals(_loading,cts)||_disposed)return;
            // Never cache results if the file changed during decoding.
            if(key is not null&&preview is QuickLookWindow.ImagePreview or QuickLookWindow.TextPreview)
            {
                var after=await Task.Run(()=>provider.GetFileMetadataAsync(row.Path,cts.Token),cts.Token);
                if(!FileInspection.SameFile(fresh,after))key=null;
            }
            if(cts.IsCancellationRequested||!ReferenceEquals(_loading,cts)||_disposed)return;
            Remember(key,preview);
            }
            switch(preview)
            {
                case QuickLookWindow.ImagePreview image:
                    _content.Content=new Image{Source=image.Bitmap,Stretch=Stretch.Uniform,Margin=new Thickness(6)};
                    break;
                case QuickLookWindow.TextPreview text:
                    var editor=new TextBox{Text=text.Text,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,
                        FontFamily=new FontFamily("Consolas"),VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto};
                    System.Windows.Automation.AutomationProperties.SetAutomationId(editor,"EmbeddedTextPreview");_content.Content=editor;
                    break;
                case QuickLookWindow.MediaPreview:
                    var media=new MediaElement{Source=new Uri(path),LoadedBehavior=MediaState.Manual,UnloadedBehavior=MediaState.Close,Stretch=Stretch.Uniform};
                    _media=media;
                    var play=new Button{Content=L("Play"),Margin=new Thickness(4)};
                    var pause=new Button{Content=L("Pause"),Margin=new Thickness(4)};
                    var controls=new StackPanel{Orientation=Orientation.Horizontal};controls.Children.Add(play);controls.Children.Add(pause);
                    var view=new DockPanel();DockPanel.SetDock(controls,Dock.Bottom);view.Children.Add(controls);view.Children.Add(media);
                    play.Click+=(_,_)=>media.Play();pause.Click+=(_,_)=>media.Pause();
                    media.MediaFailed+=(_,_)=>{if(ReferenceEquals(_media,media))Facts(L("No preview available"));};
                    _content.Content=view;break;
                case QuickLookWindow.HandlerPreview:
                    _handler=new PreviewHandlerHost();
                    var handler=_handler;
                    _handler.PreviewFailed+=(_,_)=>Dispatcher.BeginInvoke(()=>{if(ReferenceEquals(_handler,handler))Facts();});
                    _content.Content=_handler;_handler.Show(path);break;
                default:Facts();break;
            }
            _staging=staging;staging=null;
        }
        catch(OperationCanceledException){}
        catch(Exception e){if(ReferenceEquals(_loading,cts)&&!_disposed)Facts(e.Message);}
        finally
        {
            if(staging is not null)Cleanup(staging);
            if(ReferenceEquals(_loading,cts))_loading=null;
        }
    }

    public void Dispose(){_disposed=true;Clear();_cache.Clear();_cacheBytes=0;}
}
