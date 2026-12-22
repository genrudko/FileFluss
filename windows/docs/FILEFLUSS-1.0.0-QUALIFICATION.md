# FileFluss 1.0.0-rc.4 — qualification scope

This is a Windows x64 portable release candidate, not an accepted production release.
The owner-approved baseline is the complete R1–R14 plan in FILEFLUSS-1.0.0-PLAN.md.
The previous qualified RC3 and RC2 packages and 0.2.0-beta.1 remain rollback artifacts.

| Requirement | Implementation / test evidence |
|---|---|
| R1 | Expanded column model, Windows Shell metadata and provider metadata; per-tab column layouts, width and order. |
| R2 | Detailed and gallery layouts, group/sort settings, view and New/context menus; shell integration is conditional on registered handlers. |
| R3 | Responsive grouped ribbon with pinned Microsoft Fluent System Icons 1.1.348 (MIT), unchanged RC3 command dimensions, one persistent expanded/collapsed/compact selector and quick access; portable smoke covers mode round trip and restart in both Windows themes. |
| R4 | Share links, clipboard path, Windows sharing, email and installed Google Quick Share handoff. Remote staging is explicit and bounded. Google Quick Share uses its verified installed package modern Explorer COM command first, then the classic verb, then the system Share picker or official-client drag fallback. See FILEFLUSS-QUICK-SHARE.md for exact installer evidence and limitations. No private CLI or automatic delivery is assumed. |
| R5 | Resizable preview/details pane with safe built-in previews, available registered handlers, cancellation and bounded preview cache. |
| R6 | Name/mask/regex, type, size, date field, metadata/tags and supported text search; provider/native/index/offline/live source scopes, presets and result operations. |
| R7 | Unified lazy bounded resource tree replaces flat drives/accounts when enabled, preserves branches on ordinary refresh, and synchronizes selection. Favorites, vaults, capacity bars enabled by default (one-time correction of RC3 persisted false; explicit later opt-out persists), flat and icon-only modes remain available. |
| R8 | Named workspaces, pane ratio and sidebar/preview geometry, both tab sets, view profiles and credential-free interchange. |
| R9 | Prepared copy/move with filter/estimate/rate/conflict/verification options; real speed/progress graph, per-file status and errors, queue/pause/cancel, retry/history/reports. |
| R10 | Batch rename preview, regex bounds, templates, numbering, collisions, swaps and per-item outcomes. |
| R11 | Explicit properties, folder inspection and checksums; unknown data remains unknown. |
| R12 | Operation journal and identity-checked reversible operations with safe recovery. |
| R13 | Path suggestions, breadcrumbs, status, opt-in Explorer entry, preference interchange and custom tags. |
| R14 | Generated seven-language catalogues, full Windows test suites and unpacked portable UI smoke, isolated protocol fixtures, exact artifact hash verification. |

## Capability and safety boundaries

- Real owner credentials and remote data are not used in qualification. Windows sharing, email,
  Google Quick Share and installed third-party preview handlers require the corresponding real
  Windows environment and are not represented as independently field-tested integrations.
- Native provider operations and byte progress depend on actual protocol support. Server-side
  operations may have no measured transfer rate. Pause/rate control applies to reported stream
  bytes; a server-side operation is not falsely described as controllable. There is no generic
  persistent partial-byte resume API across all providers.
- Prepared filtered transfers are copy-only. A move requires verified arrivals and unchanged
  source identities. Prepared regular-file replacement stages and validates the new file,
  preserves the previous version until publication, and reports recovery paths after ambiguous
  failures. File/folder type conflicts and unavailable verification fail closed; use Keep Both
  or Skip. This is not a distributed atomic compare-and-swap against concurrent writers.
- Undo/redo is conditional on identity checks and supported reversible local operations in the
  session. Reversal uses same-volume, no-overwrite rename only; cross-volume moves are not
  advertised as reversible. The journal does not claim that permanent or remote deletion can be undone.
- Remote content/preview/checksum retrieval is explicit or bounded by its selected operation.
  Unknown metadata, unavailable providers, partial search/scan results and unsupported handlers
  remain visible as such. Advanced cached results are snapshots, not proof of current existence.
- Advanced search results use the selected date field; incomplete content reads are identified. Temporary remote text is stored in a private bounded staging directory.
- Update lookup and release URLs are scoped to genrudko/FileFluss, not upstream release assets. Existing verification requirements remain unchanged.
- Final acceptance, installation on the owner's PC, merge to main and stable release are separate.

Exact final CI, protocol fixture results, archive SHA-256/CRC, screenshots and acceptance state
are recorded against the candidate commit in the project qualification evidence.

## RC5 navigation review

- Ribbon groups use their natural measured widths and tab headers use reduced
  horizontal padding; the existing horizontal scroll path remains available.
- One active-pane address control reuses the established typed-path resolver
  and breadcrumb locations (local, UNC, active remote account, archive/offline).
  The independent pane breadcrumbs remain for tab context and drag destinations.
- Inline name/mask search explicitly traverses the active folder and its
  descendants only, without content downloads or following symlinks. It uses
  the existing bounded walker, 50,000 entries / 5,000 displayed hits / two-minute
  cancellation. Incomplete results are marked; a provider that cannot promptly
  cancel is limited to one outstanding search per pane. The read-only result
  view reveals the actual folder/file for ordinary file operations. Ctrl+E
  focuses this field; Alt+D and the existing path shortcut edit the address.
  Universal and advanced search remain separate.
- Navigation toolbar stores ordered allowlisted command IDs separately from
  ribbon quick access. Null is the original mode-dependent default; explicit
  empty is allowed. Add/remove/reorder/labels/reset are available through the
  editor; the native WPF toolbar provides overflow with readable labels.
- Quick Share's proven handoff is unchanged. User-initiated modern COM calls
  delegate foreground privilege through documented CoAllowSetForegroundWindow
  when FileFluss owns foreground; a denied grant is not a handoff failure.
  Actual window activation remains dependent on the Google client.

## RC6 Windows integration and owner feedback

The optional per-user integration adapts pinned MIT UltraExplorer
d78bb1495783fd5bdae0d23a780b9326664a1016. Provenance and notices are under
ThirdParty/UltraExplorer. Existing main-manager startup and account access are
not used by picker/agent/recovery helpers. No system binaries or desktop shell
are replaced. Folder/disks and context-menu registration use transactional
receipts; the resident Win+E option is independent. All integration is opt-in.
Before moving an enabled portable installation, restore Windows integration.

The picker returns local/mapped/UNC filesystem paths through the original
dialog, preserving caller validation and overwrite prompts. Unsupported,
higher-integrity, foreign-user, protected and incompatible dialogs stay native.
Native-window recovery must be armed before hiding; retain a recovery receipt
until the original is restored. Cloud provider paths are not OS filesystem
paths. Warm worker is optional and does not pre-hide a picker.

RC6 owner corrections:
- XButton1/XButton2 use the existing independent navigation history. The pane
  under the pointer becomes active; shared controls use the active pane.
- Active pane uses a two-DIP perimeter, three-DIP top marker, tinted header and
  accent selected tab, independent of file selection and the OS accent color.
- Local selection context menus project the actual IContextMenu with a live
  selection, command identifiers, lazy submenus, enabled state and available
  bitmap icons. Canonical duplicates of FileFluss built-ins are removed. A
  native full menu remains for owner-drawn or incompatible entries.
  Explorer-only modern packaged commands are not promised by the legacy COM
  menu binding. No registry command text is parsed or executed by FileFluss.
  This may load third-party Shell handlers just like a native classic menu;
  a misbehaving extension can still affect menu responsiveness.

Qualification: disposable Windows fixtures exercise actual caller results,
recovery, independent modes, physical side buttons, pane visuals and a unique
per-user test file type with a real Shell cascade. Registry transaction tests
use isolated roots. No real user profile or installed user application has
been modified or tested. Vendor-specific compatibility and actual Win+E
ownership remain field checks unless separately qualified.

### RC6 qualification evidence (2026-12-22)

The delivered production archive is from commit
`6790bf23fa75cbf63b2714f83c3d327b809e3870`, Windows CI run
[51147168760](https://github.com/genrudko/FileFluss/actions/runs/51147168760),
artifact 17585926743. The inner portable ZIP is 97,797,930 bytes; SHA256:
`d2a372c8690f32dbab20bd39da389acd7f57117b6ec38443b640aa1fef080040`.
The original CI's test suites (2,937 Core, 70 Native, 160 App; 15 skipped,
0 failed), Windows NFS transport test and packaging passed. Its UI fixture
incorrectly sent F5 (copy), and the combined job was therefore not green.
The corrected test harness exercised the exact same ZIP, with a matching
archive SHA256 receipt, in [51149326923](https://github.com/genrudko/FileFluss/actions/runs/51149326923)
(job 157965365773, evidence 17584163935): complete UI smoke PASS, including
physical side buttons, active pane pixels, real registered two-command Shell
cascade, exact selected file receipt, existing navigation and transfer tests.
The named SubCommands fixture uses unique registry entries on a disposable
hosted Windows runner and removes them in finally.

[51148610137](https://github.com/genrudko/FileFluss/actions/runs/51148610137)
(job 157962831898, evidence 17585741218) tested that same production archive
against independent Windows open/multi/save/folder/cancel/native/recover/
disabled dialogs: 8/8 PASS. The ordinary fixture reduces only its own
privileges and verifies medium integrity; production admission is unchanged.
The earlier elevated-runner setup failure was not counted as a pass.
[51147508358](https://github.com/genrudko/FileFluss/actions/runs/51147508358)
qualified real installed WinRAR 7.30 and 7-Zip 26.06, with actual Shell
commands extracting the exact expected bytes. Those jobs built the same
inline Shell implementation. The harness changes following the production
commit do not change shipping application sources. All checks here concern
Windows Server 2022 disposable hosted CI, not every Windows 11 Shell handler
or the owner's desktop. Actual Win+E ownership and Google Quick Share client
activation remain field checks. No global installation has been performed.

## RC7 owner feedback: menu reconciliation and selection

The file context menu now reconciles the operations actually offered for the
current selection, rather than filtering only a fixed set of canonical verbs.
Canonical verbs (Unicode and ANSI) and bounded multilingual semantic aliases
identify overlaps, including the Russian Quick Share display label and
PowerRename. Same-caption cascades are merged lazily; each retained command
keeps its original Shell session, command ID and parent menu. Equal captions
alone are not proof that unknown leaf commands are equivalent: ambiguous
variants remain separately selectable and the full native menu is available.
Known WinRAR/7-Zip duplicate archive actions are reconciled without dropping
distinct extraction destinations. Secondary Windows commands, archive actions,
organizing actions and the two distinct properties inspectors are grouped.
Only seven third-party commands appear directly before the overflow submenu.
Local, remote, read-only and selection-specific applicability remains distinct.

File rows, gallery tiles and selected tabs use explicit opaque active/inactive
palettes with contrast and selected-state automation metadata. The native
picker has matching row and tab styling in all its views. Refresh preserves
visible selection; explicitly clearing a previous choice removes its hidden
exact-path provenance while preserving an editable Save filename. The RC6
native-dialog admission, lease, handoff and recovery implementation is
unchanged: optimization of the initial native-window flash is not included
in this candidate. The existing optional prepared worker remains available;
zero visible native frames are not promised by the asynchronous architecture.

Qualification must exercise the actual merged registered cascades, selected
row/tab surfaces in light/dark modes, picker selection/tab changes and the
existing native dialog acceptance/recovery scenarios on disposable Windows.
