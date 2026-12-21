# Direct SMB and NFS accounts (Windows fork)

Add a cloud account under Other Protocols: SMB or NFS. Both run in-process,
using the existing panel, transfers and credential store; neither mounts a
drive or needs an external client. No new service, elevation or background
daemon is installed.

## SMB

Enter a server name/IP, exact share name, optional domain, user and password.
The client connects over direct TCP/445 using SMB2 or SMB3 and NTLMv2.
Signing is mandatory. Choose Require SMB encryption to refuse shares which
do not negotiate SMB encryption. This requires SMB3 and server/share
encryption configuration. SMB2 signing does not encrypt file contents.
Guest sessions, SMB1, DFS namespace/referral stores and Kerberos are not
supported. Configure the server to require signing for SMB2. Do not expose
SMB directly on the Internet.

SMBLibrary 1.5.8.1 is pinned because its public API does not expose negotiated
signing/encryption state. Read-only inspection of the exact reviewed
private fields fails closed on an ABI/version change. Re-audit on upgrades.

## NFS

Enter a host, absolute export path, NFSv3 or NFSv4.0, numeric UID/GID and
explicit confirmation that the network is trusted. The bundled libnfs
6.0.2 uses AUTH_SYS and IPv4. AUTH_SYS trusts client UID/GID and offers no
authentication or encryption. Use a private trusted network/VPN. The server
must permit the selected IDs and export access. NFSv3 needs rpcbind/mountd
and NFS service connectivity. No Kerberos, NFSv4.1/4.2, or IPv6 is claimed.

## Operations and boundaries

List, metadata, download, upload, create directory, rename, move, recursive
delete, available space. Copy uses the existing streaming transfer engine.
Uploads use an exclusively created sibling temporary file and publish by
rename only after transfer and length validation. Downloads stage locally.
Cancellation is checked between requests/chunks; an in-progress synchronous
network request can delay it. A disconnected server can prevent remote
temporary-file cleanup. Root mutations, traversal, special files/symlinks
and reparse points are rejected. The share/export and server permissions
are the authority boundary: a concurrent server-side writer can race
pathname checks. NFS RENAME does not offer atomic no-replace semantics;
the destination check cannot exclude a competing writer. Recursive delete
is preflighted but is not a transaction.

## Build and verification

Windows release publishing invokes build-network-libraries.ps1 to build
and stage both native DLLs, corresponding source archives and licences.
Requires CMake and Visual Studio 2022 C++ tools for x64/ARM64 respectively.
The .NET-only build still works without native DLLs; an NFS connection then
reports that the library is missing. For a development run, execute
build-network-libraries.ps1 with the app output directory as Destination.
The DLLs and sources are staged beside the application, not installed
system-wide.

Linux protocol qualification uses windows/tools/NetworkFixtures/run-linux.sh,
with a separately built and installed NfsShim/libnfs shared library pair
(FILEFLUSS_NFS_NATIVE_DIR). Use the pinned libnfs archive and CMakeLists.txt.
The fixture creates a private Docker network with disposable Samba 4.22 and
Ganesha 6.5 containers, no published ports or host mounts. It tests SMB2.1,
SMB3.1.1 with encryption, NFSv3 and NFSv4.0, including Unicode names,
round-trip byte comparisons, progress, replacement, move and delete.
The Ganesha MEM fixture reserves 2 MiB per file (default MEM stores no data)
and closes cached descriptors immediately for stateless NFSv3 replacement.
Windows-targeted cross-build and Linux protocol tests do not establish
Windows UI/runtime qualification; validate the actual portable/installed
app on Windows before acceptance.

### Windows NFS transport fix (0.1.0-beta.2)

The bundled libnfs 6.0.2 includes the upstream #592 backport for
WSAENOTCONN (10057) during RPC service transitions. The patch is applied
only to the exact pinned source, checked by SHA-256. Windows CI exercises
both automatic portmapper discovery and explicit mount/NFS ports using a
loopback-only simulated RPC peer, with no external storage access.
The connect wrapper now retains the original native error before teardown.

The upstream soft-timeout correction (74822b4) additionally prevents
retrans=0 from shortening a valid request deadline. Regression tests
require a delayed GETATTR to succeed within the configured timeout and
an unanswered GETATTR to fail at the actual deadline without retransmission.

### Sidebar storage capacity (0.1.0-beta.3)

SMB filesystem size information, NFS statvfs and optional SFTP statvfs report available and total space. The sidebar reuses the account quota cache, displays free/total and used-space bar when known, and never invents an upper limit. Unknown limits show used bytes only when available; unsupported providers have no bar. Mapped Windows drives use the existing asynchronous local drive probe. A red bar indicates 90% or more used. Compact icon-only mode hides capacity details.
