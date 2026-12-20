# Contributing to Sesway

**English** · [Українська](#українська)

Thank you for your interest in Sesway. Bug reports, ideas, documentation fixes and code are all welcome. Issues and pull requests can be written in English or Ukrainian.

## Before you start

- **Security issues** go through private reporting, never a public issue. See [SECURITY.md](SECURITY.md).
- **Bugs.** Search the [existing issues](https://github.com/InserT1k/sesway/issues) first. Include the Sesway version (shown in **About**), the system and its version (Windows, Linux distribution and desktop, or macOS), the session type (SSH, WSL, PowerShell, WinRM, RDP) and steps to reproduce.
- **Larger changes.** Open an issue to discuss the idea before writing a lot of code. Sesway is a preview and some areas are still moving, so this saves you time.
- **Never post secrets.** Replace real host names, IP addresses, user names, passwords and keys in logs and screenshots with test values.

## Development setup

Sesway has one shared core and web UI, and a small shell for each system: `Sesway.App` (Windows, WPF and WebView2), `Sesway.Linux` (GTK 4 and WebKitGTK) and `Sesway.Mac` (AppKit and WKWebView). The shared code and most tests build and run on any system. Each shell builds on its own system.

- [.NET SDK 10.0.405](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) (pinned in `global.json`)
- [Node.js 24 LTS with npm](https://nodejs.org/en/download)
- On Linux, `openssh-sftp-server` for the SSH integration tests

On Windows, the quickest way is:

```powershell
.\scripts\build.ps1 -Run
```

The script restores dependencies from the lock files, builds the web assets, runs the tests, publishes the app and starts it. The build downloads the pinned WebView2 Fixed Version from Microsoft and checks its SHA-256. Key generation needs the Windows **OpenSSH Client** optional feature. If local scripts are blocked by policy, run the same steps by hand:

```powershell
npm.cmd ci --ignore-scripts
npm.cmd run assets
npm.cmd test
dotnet restore --locked-mode
dotnet build -c Release --no-restore
dotnet test tests/Sesway.Tests -c Release --no-build --filter "FullyQualifiedName!~ConnectionTests"
dotnet publish src/Sesway.App -c Release --no-build --no-restore -o artifacts/app
.\scripts\bundle-webview2.ps1 -PublishDirectory artifacts/app
.\artifacts\app\Sesway.App.exe
```

On Linux (Ubuntu 24.04 or later; needs `libgtk-4-1`, `libwebkitgtk-6.0-4` and `libsecret-1-0`):

```sh
npm ci --ignore-scripts && npm run assets
dotnet publish src/Sesway.Linux -c Release -o artifacts/linux
./artifacts/linux/sesway
```

`scripts/package-linux.sh VERSION artifacts/linux artifacts/linux-packages` makes the `.deb`, `.rpm` and `.tar.gz` (needs `dpkg-deb` and `rpmbuild`; on Ubuntu `sudo apt install rpm`).

On macOS (Xcode 26.0 and the .NET `macos` workload; `Sesway.Mac` is not part of `Sesway.slnx`):

```sh
npm ci --ignore-scripts && npm run assets
dotnet workload install macos
dotnet build src/Sesway.Mac -c Release
```

`scripts/package-macos.sh VERSION PATH/TO/Sesway.app artifacts/macos` makes the `.dmg`. [.github/workflows/build.yml](.github/workflows/build.yml) has the exact steps CI uses on every system.

### Project layout

| Path | What it is |
| --- | --- |
| `src/Sesway.Core` | Profiles, workspace store, host trust, journal |
| `src/Sesway.Ssh` | SSH and SFTP sessions (SSH.NET) |
| `src/Sesway.App` | Shared controller and web UI (`web/`), plus the Windows shell: WPF window, WebView2, embedded RDP |
| `src/Sesway.Linux` | Linux shell: GTK 4 window, WebKitGTK, Secret Service, pseudo-terminal |
| `src/Sesway.Mac` | macOS shell: AppKit window, WKWebView, Keychain, pseudo-terminal |
| `src/Sesway.Tools` | Network and system checks |
| `src/Sesway.Diagnostics` | Redaction and the local diagnostics archive |
| `src/Sesway.Installer` | WiX MSI for Windows |
| `admin` | ADMX policy templates for Windows |
| `packaging` | Linux desktop file, AppArmor profile and apt source; macOS icon and entitlements |
| `scripts` | Build, packaging, apt repository and screenshot scripts |
| `site` | The [sesway.com](https://sesway.com) website, see [site/README.md](site/README.md) |
| `tests` | .NET, Node, Python, Chromium and Windows tests |

Design documents (mostly in Ukrainian): [architecture](docs/ARCHITECTURE.md), [design decisions](docs/DECISIONS.md), [UI design](docs/DESIGN.md), [threat model](docs/SECURITY.md), [release process](docs/RELEASE.md) and [Linux and macOS](docs/CROSS-PLATFORM.md). Reports and the development log of versions before 0.11 are in the Git history (`docs/archive`).

## Checks before a pull request

Run what applies to your change:

```sh
npm ci --ignore-scripts
npm run assets
npm test
dotnet restore --locked-mode
dotnet build -c Release --no-restore
dotnet test tests/Sesway.Tests -c Release --no-build
node tests/ui.mjs
```

The full integration run on Linux starts a throwaway SSH server on a random loopback port with one-time credentials. `tests/ui.mjs` drives the real web UI in Chromium through a test host (`npx playwright install chromium` first, or set `CHROMIUM_PATH` to a system Chromium). On Windows without the test SSH server, add `--filter "FullyQualifiedName!~ConnectionTests"` to `dotnet test`. GitHub Actions runs the full Linux and Windows pipeline, including packaging and installer tests, on every pull request.

## Pull request guidelines

- Keep each pull request focused on one change. Separate refactoring from behaviour changes.
- Add or update tests for the behaviour you change, especially around host trust, the password vault, file names and anything that parses server output.
- Dependencies are pinned with lock files (`package-lock.json`, `packages.lock.json`). Add a new dependency only when it is really needed, explain why in the pull request, and make sure its license is compatible with GPL-3.0 and listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
- Do not weaken security defaults (fingerprint checks, CSP, navigation blocking, DPAPI protection) without discussing it in an issue first.
- Update the documentation and [CHANGELOG.md](CHANGELOG.md) when the change is visible to users.
- Screenshots of UI changes help a lot. Use test data only.

## License of contributions

Sesway is licensed under [GPL-3.0-or-later](LICENSE) with an additional permission for the Microsoft Edge WebView2 Runtime (see [License](README.md#license) in the README). By submitting a contribution you agree that it is licensed under the same terms, including that additional permission, and that you have the right to submit it.

---

## Українська

Дякуємо за інтерес до Sesway. Задачі та pull request можна писати українською або англійською.

- Про вразливості повідомляйте лише приватно, як описано в [SECURITY.md](SECURITY.md).
- У звіті про помилку вкажіть версію Sesway (вікно «Про програму»), систему та її версію (Windows, дистрибутив Linux або macOS), тип сесії та кроки відтворення. Замініть справжні адреси, імена користувачів, паролі й ключі на тестові.
- Великі зміни спершу обговоріть у задачі.
- Збірка з коду, структура проєкту й перевірки описані вище, в англійській частині. Найшвидше зібрати й запустити застосунок на Windows командою `.\scripts\build.ps1 -Run`, команди для Linux і macOS наведено там само. Перед pull request запустіть тести, що стосуються зміни.
- Один pull request містить одну зміну. Додайте тести, оновіть документацію й CHANGELOG для помітних користувачу змін. Не послаблюйте захисні налаштування без обговорення.
- Надсилаючи внесок, ви погоджуєтеся поширювати його на умовах [GPL-3.0-or-later](LICENSE) разом із додатковим дозволом для WebView2.
