# Yandex Disk (Windows fork)

The Yandex Disk provider uses Yandex Disk REST API technology directly over HTTPS. It does not use WebDAV, a mounted drive, a local OAuth listener, or a separately installed sync client.

## Connecting

Use **Settings → Cloud Accounts → Add Cloud Account → Yandex Disk**.

- **Browser Login**: register your own Yandex OAuth application with Disk read, write and information permissions. Configure `https://oauth.yandex.ru/verification_code` as the redirect URI. Enter the application ID and secret, sign in with Yandex in the system browser, and paste the displayed confirmation code into FileFluss. The code exchange uses PKCE. Refresh tokens, when returned, are retained in the existing credential store.
- **Access Token**: use an OAuth access token obtained through Yandex's supported authorization flow with the same permissions. If it expires or is revoked, reconnect the account.

The provider checks account and root metadata before saving credentials. It supports listings, metadata, streamed uploads and downloads, folder creation, rename, copy, move, deletion to Trash, quota and public links. It does not advertise password-protected or expiring public links.

## Verification and release notes

See the provider's scripted HTTP tests in `FileFluss.Core.Tests/Providers/YandexDiskProviderTests.cs`. Tests use synthetic tokens and never touch a real account. The Linux-hosted Windows-targeted build is not a Windows runtime test. Live OAuth, transfers, and UI operation must still be checked in a disposable account on Windows before delivery.

Official API: <https://yandex.ru/dev/disk/rest/>. OAuth: <https://yandex.ru/dev/id/>. API terms: <https://yandex.ru/legal/disk_api/ru/>. Before distributing this fork, verify the Yandex Disk logo/attribution requirements against the official branding materials at <https://360.yandex.ru/brand/>. No third-party logo has been copied into this development candidate.
