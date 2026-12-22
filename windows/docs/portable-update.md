# FileFluss RC8 portable maintenance and OTA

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

A managed portable copy checks the selected stable or RC channel through a
fixed HTTPS feed. The envelope contains base64 payload and signature. The
signature is RSA PKCS#1 SHA-256 verified against the public SPKI embedded in
the app. Payload identifies product FileFluss.Windows.Portable, format 1,
channel, architecture, version (null for an empty channel), exact archive
filename, size, SHA-256, source commit, qualifiedRun and notes. Stable rejects
prereleases. The installed edition's existing Authenticode validation is
unchanged. No release private key is in the build or CI.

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

The client implementation uses the planned server path
https://gptadmin.vigilante.website/filefluss-updates/v1/.
Production feed deployment was blocked by the tool security boundary;
availability and actual end-to-end network installation remain unqualified.
Do not promote unaccepted packages or sign synthetic test packages using the
release key. CI exercises updater code with a separate ephemeral test key.

Native picker preparation retains the existing admission, protected lease,
handoff ordering, and native result validation. RC8 separates passive
read-back from writes and records cold/warm timing stages. Prewarm remains
opt-in. A seamless transition is not guaranteed by this architecture.
