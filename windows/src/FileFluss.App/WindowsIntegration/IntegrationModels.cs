using System.IO;
// FileFluss adapter for MIT UltraExplorer picker contracts.
namespace FileFluss.WindowsIntegration.Models
{
    public readonly record struct SelectionItem(string Path,bool IsDirectory,long Size);
    public interface IEntryNameFilter { bool Matches(string fileName); }
    internal static class ViewAllPath
    {
        public static bool Equals(string? left,string? right)
        {
            if(string.Equals(left,right,StringComparison.OrdinalIgnoreCase))return true;
            if(string.IsNullOrEmpty(left)||string.IsNullOrEmpty(right))return false;
            try{return string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),StringComparison.OrdinalIgnoreCase);}
            catch(ArgumentException){return false;}
        }
    }
}
namespace FileFluss.WindowsIntegration.Infrastructure
{
    internal static class AppPaths
    {
        // Test state is explicitly isolated. Production never falls back into
        // the ordinary manager's settings or account stores.
        public const string StateDirectoryVariable="FILEFLUSS_INTEGRATION_TEST_STATE";
        public static bool IsTest=>Environment.GetEnvironmentVariable(StateDirectoryVariable) is not null;
        public static string StateDirectory{get;}=Resolve();
        public static string State(string fileName)=>Path.Combine(StateDirectory,fileName);
        private static string Resolve()
        {
            if(Environment.GetEnvironmentVariable(StateDirectoryVariable) is {} path)
            {
                if(Path.IsPathFullyQualified(path)&&path.Length>3)return Path.GetFullPath(path);
                throw new ArgumentException("An absolute isolated integration state directory is required.");
            }
            return Path.Combine(FileFluss.Core.Settings.SettingsStore.DataDirectory,"WindowsIntegration");
        }
    }
}
