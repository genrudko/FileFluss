// FileFluss Windows fork - GPL-3.0-or-later.
// Reconcile the actual selection's Shell menu with the operations FileFluss
// really offers. Labels are only used for a bounded set of known aliases.
// Unknown equal captions are grouped, never mistaken for proof of identity.
using System.Text;
using System.Windows.Controls;

namespace FileFluss.App.Services;

public enum ShellOperation
{
    None,Open,OpenWith,Cut,Copy,Paste,Delete,Rename,CopyPath,WindowsProperties,
    Share,QuickShare,NewFolder,ExtractAll,ExplorerFavorites,SendTo,CreateLink,
    RestorePrevious,GiveAccess,PowerRename
}

internal static class ShellMenuPolicy
{
    internal static MenuItem Mark(MenuItem item,ShellOperation operation)
    {
        item.Tag=operation;return item;
    }

    internal static HashSet<ShellOperation> Coverage(IEnumerable<object> items)
    {
        var result=new HashSet<ShellOperation>();
        void Visit(IEnumerable<object> children)
        {
            foreach(var item in children.OfType<MenuItem>())
            {
                if(item.IsEnabled&&item.Tag is ShellOperation op&&op!=ShellOperation.None)result.Add(op);
                if(item.IsEnabled)Visit(item.Items.Cast<object>());
            }
        }
        Visit(items);return result;
    }

    internal static string Label(string title)
    {
        var clean=title.Trim().TrimEnd('.','…').Trim().Normalize(NormalizationForm.FormKC);
        return string.Join(" ",clean.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
    }

    private static readonly Dictionary<string,ShellOperation> Verbs=new(StringComparer.OrdinalIgnoreCase)
    {
        ["open"]=ShellOperation.Open,["openas"]=ShellOperation.OpenWith,["openwith"]=ShellOperation.OpenWith,
        ["cut"]=ShellOperation.Cut,["copy"]=ShellOperation.Copy,["paste"]=ShellOperation.Paste,
        ["delete"]=ShellOperation.Delete,["rename"]=ShellOperation.Rename,["properties"]=ShellOperation.WindowsProperties,
        ["copypath"]=ShellOperation.CopyPath,["copyaspath"]=ShellOperation.CopyPath,
        ["newfolder"]=ShellOperation.NewFolder,["sendto"]=ShellOperation.SendTo,["link"]=ShellOperation.CreateLink,
        ["restorepreviousversions"]=ShellOperation.RestorePrevious
    };

    private static readonly Dictionary<string,ShellOperation> Aliases=BuildAliases();
    private static Dictionary<string,ShellOperation> BuildAliases()
    {
        var result=new Dictionary<string,ShellOperation>(StringComparer.Ordinal);
        void Add(ShellOperation op,params string[] names){foreach(var name in names)result[Label(name)]=op;}
        Add(ShellOperation.Open,"Open","Открыть","Öffnen","Ouvrir","Abrir","打开","開啟");
        Add(ShellOperation.OpenWith,"Open with","Открыть с помощью","Öffnen mit","Ouvrir avec","Abrir con","打开方式","開啟方式");
        Add(ShellOperation.Cut,"Cut","Вырезать","Ausschneiden","Couper","Cortar","剪切","剪下");
        Add(ShellOperation.Copy,"Copy","Копировать","Kopieren","Copier","Copiar","复制","複製");
        Add(ShellOperation.Paste,"Paste","Вставить","Einfügen","Coller","Pegar","粘贴","貼上");
        Add(ShellOperation.Delete,"Delete","Удалить","Move to Recycle Bin","Переместить в корзину","Löschen","Supprimer","Eliminar","删除","刪除");
        Add(ShellOperation.Rename,"Rename","Переименовать","Umbenennen","Renommer","Cambiar nombre","重命名","重新命名");
        Add(ShellOperation.CopyPath,"Copy as path","Copy path","Копировать как путь","Скопировать путь","Als Pfad kopieren","Copier en tant que chemin","Copiar como ruta","复制为路径","複製為路徑");
        Add(ShellOperation.WindowsProperties,"Properties","Свойства","Eigenschaften","Propriétés","Propiedades","属性","內容");
        Add(ShellOperation.Share,"Share","Поделиться","Teilen","Partager","Compartir","共享","分享");
        Add(ShellOperation.QuickShare,"Быстрая отправка","Quick Share","Nearby Share","Send with Quick Share","Send using Quick Share","Send with Nearby Share",
            "Отправить с помощью Quick Share","Отправить через Quick Share","Отправить с Quick Share");
        Add(ShellOperation.NewFolder,"New folder","Новая папка","Neuer Ordner","Nouveau dossier","Nueva carpeta","新建文件夹","新增資料夾");
        Add(ShellOperation.ExtractAll,"Extract all","Извлечь все","Извлечь всё","Alle extrahieren","Extraire tout","Extraer todo","全部解压缩","解壓縮全部");
        Add(ShellOperation.ExplorerFavorites,"Add to favorites","Добавить в избранное","Zu Favoriten hinzufügen","Ajouter aux favoris","Agregar a favoritos");
        Add(ShellOperation.SendTo,"Send to","Отправить","Senden an","Envoyer vers","Enviar a","发送到","傳送到");
        Add(ShellOperation.CreateLink,"Create shortcut","Создать ярлык","Verknüpfung erstellen","Créer un raccourci","Crear acceso directo");
        Add(ShellOperation.RestorePrevious,"Restore previous versions","Восстановить прежнюю версию","Восстановить предыдущие версии","Vorgängerversionen wiederherstellen","Restaurer les versions précédentes","Restaurar versiones anteriores");
        Add(ShellOperation.GiveAccess,"Give access to","Предоставить доступ к","Zugriff gewähren auf","Accorder l’accès à","Conceder acceso a");
        Add(ShellOperation.PowerRename,"Rename with PowerRename","Переименовать с помощью PowerRename","Mit PowerRename umbenennen","Renommer avec PowerRename","Cambiar nombre con PowerRename","使用 PowerRename 重命名","使用 PowerRename 重新命名");
        return result;
    }

    internal static ShellOperation Operation(NativeContextMenu.InlineItem item)
    {
        if(item.Separator)return ShellOperation.None;
        if(NativeContextMenu.IsQuickShareVerb(item.Title)&&item.Submenu==0)return ShellOperation.QuickShare;
        if(Aliases.TryGetValue(Label(item.Title),out var named)&&named==ShellOperation.PowerRename&&item.Submenu==0)return named;
        if(!string.IsNullOrEmpty(item.Verb)&&Verbs.TryGetValue(item.Verb,out var verb))return verb;
        if(Aliases.TryGetValue(Label(item.Title),out var alias))
        {
            // A non-standard named verb is not evidence that a same-caption
            // command implements the corresponding Windows built-in.
            if(!string.IsNullOrWhiteSpace(item.Verb)&&alias is not
                (ShellOperation.QuickShare or ShellOperation.PowerRename or ShellOperation.CopyPath or
                 ShellOperation.Share or ShellOperation.ExtractAll or ShellOperation.ExplorerFavorites or
                 ShellOperation.SendTo or ShellOperation.GiveAccess or ShellOperation.RestorePrevious))return ShellOperation.None;
            return alias;
        }
        return ShellOperation.None;
    }
    internal static bool IsArchiveAction(NativeContextMenu.InlineItem item)
        =>Operation(item)==ShellOperation.ExtractAll||Label(item.Title) is "EXTRACT HERE WITH AEROFTP" or "EXTRACT TO FOLDER WITH AEROFTP";

    internal static bool IsSecondary(NativeContextMenu.InlineItem item)=>Operation(item) is
        ShellOperation.Open or ShellOperation.OpenWith or ShellOperation.Cut or ShellOperation.Copy or ShellOperation.Paste or
        ShellOperation.Delete or ShellOperation.Rename or ShellOperation.CopyPath or ShellOperation.WindowsProperties or
        ShellOperation.Share or ShellOperation.QuickShare or ShellOperation.NewFolder or ShellOperation.ExtractAll or
        ShellOperation.ExplorerFavorites or ShellOperation.SendTo or ShellOperation.CreateLink or ShellOperation.RestorePrevious or ShellOperation.GiveAccess
        ||new[]{"PLACE HERE","ПОМЕСТИТЬ ЗДЕСЬ","PASTE HERE"}.Contains(Label(item.Title));

    // The following two brands expose the same tool through classic and
    // packaged registrations. Merge their cascades by operation name, keeping
    // different targets and different option labels. No generic vendor guessing.
    internal static bool IsKnownArchiveMenu(string label)=>Label(label) is "WINRAR" or "7-ZIP";

    private static bool IsKnownArchiveOperation(string label)
    {
        var title=Label(label);
        return title is "EXTRACT HERE" or "EXTRACT FILES" or "ADD TO ARCHIVE" or "OPEN ARCHIVE" or "TEST ARCHIVE"
            or "ИЗВЛЕЧЬ СЮДА" or "ИЗВЛЕЧЬ В ТЕКУЩУЮ ПАПКУ" or "ИЗВЛЕЧЬ ФАЙЛЫ" or "ДОБАВИТЬ В АРХИВ"
            or "ОТКРЫТЬ АРХИВ" or "ПРОВЕРИТЬ АРХИВ"
            ||title.StartsWith("EXTRACT TO \"",StringComparison.Ordinal)
            ||title.StartsWith("ИЗВЛЕЧЬ В \"",StringComparison.Ordinal)
            ||title.StartsWith("ADD TO \"",StringComparison.Ordinal)
            ||title.StartsWith("ДОБАВИТЬ В АРХИВ \"",StringComparison.Ordinal);
    }

    internal sealed record Node(string Title,NativeContextMenu.InlineItem[] Entries,bool IsGroup)
    {
        internal NativeContextMenu.InlineItem Preferred=>Entries.OrderByDescending(x=>x.Enabled).ThenByDescending(x=>x.Icon is not null).First();
    }

    internal static IReadOnlyList<Node> Reconcile(IEnumerable<NativeContextMenu.InlineItem> input,
        IReadOnlySet<ShellOperation> covered,bool root,string? parentTitle=null)
    {
        var candidates=input.Where(x=>!x.Separator&&(!root||Operation(x)==ShellOperation.None||!covered.Contains(Operation(x))));
        var groups=new List<List<NativeContextMenu.InlineItem>>();
        var index=new Dictionary<string,int>(StringComparer.Ordinal);
        foreach(var item in candidates)
        {
            var op=Operation(item);
            // Recognised semantic aliases share one operation; otherwise
            // group only equal visible labels, without losing distinct leaves.
            var key=op!=ShellOperation.None?"op:"+op:"label:"+Label(item.Title);
            if(!index.TryGetValue(key,out int at)){index[key]=at=groups.Count;groups.Add([]);}
            groups[at].Add(item);
        }
        var result=new List<Node>();
        foreach(var group in groups)
        {
            var first=group[0];var op=Operation(first);
            bool cascades=group.Any(x=>x.Submenu!=0);
            if(cascades)
            {
                // Both cascades are expanded only on demand; never drop one
                // just because its caption matches the other.
                var entries=group.DistinctBy(x=>(x.ParentMenu,x.Position,x.Id)).ToArray();
                var title=entries.OrderByDescending(x=>x.Icon is not null).First().Title;
                result.Add(new(title,entries,true));continue;
            }
            // Same known operation, for this same selection, is a genuine
            // overlap. Archive leaves within the same known vendor menu have
            // an identical visible operation and target (including folder name).
            if(op!=ShellOperation.None||IsKnownArchiveMenu(parentTitle??""))
            {
                if(op!=ShellOperation.None||
                   group.Select(x=>(x.Checked,Label(x.Title))).Distinct().Count()==1&&
                   (IsKnownArchiveOperation(first.Title)||
                    group.Where(x=>!string.IsNullOrWhiteSpace(x.Verb)).Select(x=>x.Verb).Distinct(StringComparer.OrdinalIgnoreCase).Count()<=1))
                {
                    var best=group.OrderByDescending(x=>x.Enabled).ThenByDescending(x=>x.Icon is not null).First();
                    result.Add(new(best.Title,[best],false));continue;
                }
            }
            // The aggregator does not expose a handler CLSID for every leaf.
            // Nonempty canonical verb + exact caption is our strongest
            // generic identity. Distinct or unknown variants stay selectable.
            var distinct=group.GroupBy(x=>x.Id).Select(g=>g.OrderByDescending(x=>x.Enabled).ThenByDescending(x=>x.Icon is not null).First())
                .GroupBy(x=>string.IsNullOrWhiteSpace(x.Verb)
                ?$"anonymous:{x.ParentMenu}:{x.Position}:{x.Id}"
                :$"verb:{x.Verb.ToUpperInvariant()}:{Label(x.Title)}:{x.Checked}")
                .Select(g=>g.OrderByDescending(x=>x.Enabled).ThenByDescending(x=>x.Icon is not null).First()).ToArray();
            result.Add(new(first.Title,distinct,distinct.Length>1));
        }
        return result;
    }
}
