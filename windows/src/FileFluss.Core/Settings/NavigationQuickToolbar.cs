// FileFluss Windows fork - GPL-3.0-or-later.
using FileFluss.Core.Commands;
namespace FileFluss.Core.Settings;

/// <summary>Stable allowlisted IDs, never executable strings. Null means use the
/// mode-dependent original defaults; an empty list means no pinned commands.</summary>
public static class NavigationQuickToolbar
{
    public const int MaxCommands=48;
    public const string Transfers="Transfers",SinglePane="SinglePane",CopyMode="CopyMode",MoveMode="MoveMode",Cloud="CloudAccounts";
    public static IReadOnlyList<string> Catalog {get;}=Array.AsReadOnly(
        Enum.GetNames<KeyboardCommand>().Concat(new[]{Transfers,SinglePane,CopyMode,MoveMode,Cloud}).ToArray());
    public static List<string> Defaults(bool compact)=>compact?
        [nameof(KeyboardCommand.RefreshAll),nameof(KeyboardCommand.OpenSearch),Transfers,SinglePane,
        nameof(KeyboardCommand.SyncPanels),nameof(KeyboardCommand.CompareFolders),Cloud,nameof(KeyboardCommand.ToggleHiddenFiles),CopyMode,MoveMode]:
        [nameof(KeyboardCommand.RefreshAll),nameof(KeyboardCommand.OpenSearch),Transfers,SinglePane,CopyMode,MoveMode];
    public static List<string>? Normalize(IEnumerable<string>? commands)=>commands is null?null:
        commands.Where(c=>c is not null&&Catalog.Contains(c,StringComparer.Ordinal)).Distinct(StringComparer.Ordinal).Take(MaxCommands).ToList();
}
