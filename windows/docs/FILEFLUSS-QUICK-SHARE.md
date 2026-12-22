# Google Quick Share integration (RC4)

Sources: Google Android Help, https://support.google.com/android/answer/13801258;
Microsoft IExplorerCommand documentation,
https://learn.microsoft.com/windows/win32/api/shobjidl_core/nn-shobjidl_core-iexplorercommand;
Windows package external-path documentation,
https://learn.microsoft.com/uwp/api/windows.applicationmodel.package.effectiveexternalpath.

Static vendor evidence, checked 2026-12-22: the Google.QuickShare 1.0.2757.0
WinGet manifest links to Google's MSI on dl.google.com. Downloaded bytes matched
SHA-256 9b1c6f99fa9e317622a969f5a25e4187263be26891ad849daa58e254279574b1.
Extracted without running the installer. The embedded nearby_share_package.msix
contains AppxSignature.p7x and AppxManifest.xml, identity NearbyShare, publisher
Google LLC (exact distinguished name in QuickShareIntegration), version
1.0.2757.0, an external-content package. The fileExplorerContextMenus extension
registers Verb Id=Share for Directory and *, CLSID
AD54D7CA-052D-4730-B0F2-2BA34D3438DC, and a COM SurrogateServer with
nearby_share_context_menu.dll, STA. The same manifest registers a Windows
shareTarget supporting any file type. Both external PE files contain embedded
certificate tables. At runtime the actual installed executable and DLL must
pass Authenticode validation and the expected Google signer check.

The Windows Shell may expose modern commands only outside the classic
IContextMenu. FileFluss first tries the verified current-user package's
registered, out-of-process IExplorerCommand with the real IShellItemArray
and enabled state. No private CLI, registry writes, DLL injection, elevation,
or automatic receiver acceptance. If unavailable before invocation, try the
classic context-menu verb. The fallback can open a verified installed Google
client, use the Windows Share picker (where the vendor registers its target),
or manually drag the exact selected files. Do not retry automatically after a
handler invocation begins. A successful HRESULT means handoff, not delivery.

A laboratory machine without the vendor package validates selection creation
and fallback UI, not installed-client compatibility or wireless delivery.
The specific client version and device pairing still need field verification.
No Google executable or installer is redistributed.
