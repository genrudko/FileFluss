# FileFluss portable maintenance and update sources

RC8 adds a separate self-contained updater and complete per-package inventory.
Use a dedicated local NTFS/ReFS folder. RC7 does not contain this inventory
or maintenance command: restore ordinary Windows integration using RC7's
existing settings/recovery action, close RC7, and extract RC8 into a clean
dedicated folder. Keep RC7 as rollback. App data is stored separately.

From RC8 onward, Help -> Prepare for update is an explicit action. It refuses
active transfers and protected open dialogs, temporarily restores Windows
integration with the existing recovery API, waits for resident components to
exit, and retains the integration preferences for the next launch from the
same folder. It does not force process termination.

From RC9, a managed portable copy checks published releases of the existing
public genrudko/FileFluss repository. Stable excludes prereleases; Beta / RC
also accepts newer prereleases and final versions. The release tag, exact
architecture and archive name must match. Drafts and older versions are not
offered. Missing signed metadata permits a release-page notification only.
The signed JSON envelope contains base64 payload and signature. The
signature is RSA PKCS#1 SHA-256 verified against the public SPKI embedded in
the app. Payload identifies product FileFluss.Windows.Portable, format 1,
channel, architecture, version, exact archive filename, size, SHA-256,
source commit, qualifiedRun and notes. Stable rejects prereleases; a final
release uses a stable-channel manifest and an alpha, beta or RC release an
rc-channel manifest. The installed edition's Authenticode validation and
release discovery are unchanged. No release private key is in the build or CI.
GitHub metadata alone is never sufficient to authorize installation.

Help -> Install update from file lets the user select an existing portable
ZIP and its matching signed JSON manifest in the same folder (the archive
basename with .json instead of .zip). Both files may be on a network share;
the archive is copied to the private local transaction, not modified in
place. The installed version, architecture, channel, signature, length and
hash are checked, and installation still requires confirmation. No network
access is needed for local import. GitHub asset retrieval permits only
known HTTPS release-CDN redirects and checks the signed hash while copying.

The helper waits for normal shutdown and explicit close authorization, then
replaces a verified directory by same-volume renames. It keeps the old
package inside the sibling .FileFluss-update-<id> transaction's previous
directory. It refuses unknown files, modified package files, reparse points,
unsafe archive paths, and incorrect signatures/hashes. A new process that
exits before confirming startup triggers rollback; a still-running but
unresponsive process is not force-terminated. After closing all FileFluss
components, the retained transaction updater supports interactive --restore
with explicit confirmation. No settings migration or deletion is performed
by the updater. Retain the previous package until satisfied; interrupted
transactions and retained packages consume disk space and are not silently
pruned.

There is no FileFluss OTA service on the VPS and no new publication
mechanism in this client change. Network installation requires an already
published, qualified, independently signed package in the repository.
The client tests use in-memory HTTP fixtures and disposable test keys;
they do not publish release assets or use the production signing key.
Do not promote unaccepted packages. Actual installation from a live signed
release is a separate qualification step; a passing fixture is not proof
of a live update channel.

Native picker preparation retains the existing admission, protected lease,
handoff ordering, and native result validation. RC8 separates passive
read-back from writes and records cold/warm timing stages. Prewarm remains
opt-in. A seamless transition is not guaranteed by this architecture.
