// FileFluss Windows fork - GPL-3.0-or-later.
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using Windows.Management.Deployment;
using Windows.ApplicationModel;
using FileFluss.Native;

namespace FileFluss.App.Services;

/// <summary>Google's installed, signed Quick Share client and its registered Windows shell
/// extension. The package identity and CLSID were verified against the actual Google MSI
/// 1.0.2757.0 (see docs/FILEFLUSS-QUICK-SHARE.md), not guessed from a command line.</summary>
internal static class QuickShareIntegration
{
    internal const string PackageName="NearbyShare";
    internal const string GooglePublisher="CN=Google LLC, O=Google LLC, L=Mountain View, S=California, C=US, SERIALNUMBER=3582691, OID.2.5.4.15=Private Organization, OID.1.3.6.1.4.1.311.60.2.1.2=Delaware, OID.1.3.6.1.4.1.311.60.2.1.3=US";
    internal static readonly Guid CommandClass=new("AD54D7CA-052D-4730-B0F2-2BA34D3438DC");
    internal sealed record Installation(string Executable,bool RegisteredCommand);

    internal static bool IsGooglePackage(string name,string publisher)
        =>name.Equals(PackageName,StringComparison.Ordinal)&&publisher.Equals(GooglePublisher,StringComparison.OrdinalIgnoreCase);

    internal static bool IsGoogleSigner(X509Certificate2 certificate)
        =>certificate.GetNameInfo(X509NameType.SimpleName,false).Equals("Google LLC",StringComparison.OrdinalIgnoreCase);

    private static bool IsSignedGoogleFile(string path)
    {
        if(!Path.IsPathFullyQualified(path)||!File.Exists(path))return false;
        try{
            using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            return VerifyGoogleFile(path,file);
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or COMException){
            Core.Diagnostics.SupportLogger.Shared.Log($"Quick Share signature check: {e.GetType().Name}","Share");
            return false;
        }
    }

    private static bool VerifyGoogleFile(string path,FileStream file)
    {
        var failure=AuthenticodeVerifier.Verify(path,file.SafeFileHandle,out var signer);
        using(signer)return failure is null&&signer is not null&&IsGoogleSigner(signer);
    }

    /// <summary>Read the current user's registration only. No package install, repair,
    /// registry modifications, elevation, or unregistered DLL activation.</summary>
    internal static Installation? Discover()
    {
        Installation? fallback=null;
        try{
            var manager=new PackageManager();
            foreach(var package in manager.FindPackagesForUser("",PackageName,GooglePublisher))
            {
                if(!IsGooglePackage(package.Id.Name,package.Id.Publisher)||package.SignatureKind==PackageSignatureKind.None||
                    !package.Status.VerifyIsOK())continue;
                var directory=package.EffectiveExternalPath;
                if(string.IsNullOrEmpty(directory)||!Path.IsPathFullyQualified(directory))continue;
                var exe=Path.Combine(directory,"nearby_share.exe");
                if(!IsSignedGoogleFile(exe))continue;
                if(IsSignedGoogleFile(Path.Combine(directory,"nearby_share_context_menu.dll")))
                    return new(exe,true);
                fallback??=new(exe,false);
            }
        }catch(Exception e)when(e is COMException or UnauthorizedAccessException or IOException or InvalidOperationException or NotSupportedException){
            Core.Diagnostics.SupportLogger.Shared.Log($"Quick Share package query: {e.GetType().Name}","Share");
        }
        // An MSI installation can exist even if its sparse MSIX is not registered.
        if(fallback is not null)return fallback;
        var path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Google","NearbyShare","nearby_share.exe");
        return IsSignedGoogleFile(path)?new(path,false):null;
    }

    internal static bool TryOpen(Installation? install)
    {
        if(install is null)return false;
        try{
            // Keep the signature-checked file held against replacement during launch.
            using var file=new FileStream(install.Executable,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(!VerifyGoogleFile(install.Executable,file))return false;
            using var process=Process.Start(new ProcessStartInfo(install.Executable){
                UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(install.Executable)!
            });
            return process is not null;
        }catch(Exception e)when(e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or COMException){
            Core.Diagnostics.SupportLogger.Shared.Log($"Quick Share launch: {e.GetType().Name}","Share");
            return false;
        }
    }
}
