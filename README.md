<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/brand/sesway-logo-dark.svg">
    <img src="docs/brand/sesway-logo-light.svg" alt="Sesway" width="360">
  </picture>
</p>

# Sesway

**English** · [Українська](README.uk.md)

Sesway is an admin console for Windows. It keeps your server profiles in one window and opens SSH, WSL, PowerShell, WinRM and RDP sessions as tabs, with SFTP, a key manager, a password vault and local diagnostics built in.

> **Status: preview.** Sesway is a test build for Windows x64 and is not code signed yet, so Windows SmartScreen may warn you. The interface is available in English and Ukrainian: the installer or the Windows display language picks one, and you can switch it in Settings. Most of the documentation is in Ukrainian for now.

![Sesway home screen](docs/screenshots/home-en.png)

## Features

- **Sessions in tabs.** SSH with an xterm-256color terminal, WSL distributions, local PowerShell, remote PowerShell over WinRM and embedded RDP. Split two tabs side by side or arrange several terminals in a grid. A profile can go through an SSH bastion, and Sesway opens the bastion on its own when it is not already open in a tab.
- **Bring your servers.** Import from PuTTY, mRemoteNG (`confCons.xml`), Remote Desktop Connection Manager (`.rdg`), `.rdp` files, OpenSSH config (including `ProxyJump`) and `known_hosts`. Passwords are never imported, and drive and clipboard redirection stays off.
- **Server trust.** Host keys are pinned per address and port. A first connection asks you to confirm the SHA-256 fingerprint, and a changed key needs a double confirmation. RDP server certificates can be pinned the same way.
- **Password vault.** Saved passwords are encrypted with AES-256-GCM under a master password (PBKDF2-HMAC-SHA256, 600,000 iterations) and wrapped with Windows DPAPI. The window can lock manually, on Windows lock or after idle time.
- **Files.** SFTP browser with a transfer queue, conflict handling and a built-in CodeMirror editor for remote text files.
- **Server tools.** Resource monitor, systemd and file logs, processes, services, Nginx, Docker and Kubernetes views, database tunnels and a session overview with group diagnostics.
- **Linux audit.** 22 technical checks mapped to CIS Controls 8.0 topics (not a certification), OSCAL XML import and JSON export. Optional SSH and UFW hardening with a rollback timer, meant for test machines first.
- **Offline by design.** The editor, highlighting and icons work without internet access. There is no telemetry. Sesway connects only to the servers you open, plus the CIS catalogue download when you ask for it and, if you agree on first start, one anonymous request to the GitHub releases API to see whether a newer version exists. The diagnostics archive is created locally and never uploaded.
- **For administrators.** MSI for per-machine installs, ADMX policy templates and a guide for closed networks.

## Download

The Windows packages are built by GitHub Actions and include .NET and the Microsoft Edge WebView2 Runtime, so nothing else has to be installed.

- **Releases.** When a release is published, take the ZIP or MSI from the [Releases](https://github.com/InserT1k/sesway/releases) page.
- **Latest build.** Sign in to GitHub with any account, open [Build Sesway for Windows](https://github.com/InserT1k/sesway/actions/workflows/build.yml?query=branch%3Amain), pick the latest successful run and download the portable ZIP or MSI from **Artifacts**.

There are three packages:

| Package | Contents |
| --- | --- |
| Portable ZIP | .NET and WebView2 included. Unpack into a new folder and run `Sesway.App.exe`. The folder holds the executable, a few Windows libraries it needs beside it, and the `web`, `licenses` and `WebView2Runtime` folders. |
| `-system-webview2.zip` | Smaller ZIP that uses the WebView2 Runtime already installed on the PC. |
| MSI | Per-machine install into Program Files. Needs administrator rights. |

Requirements: Windows 10 or 11 x64, build 19041 or later. You can check a download with `Get-FileHash` in PowerShell against the SHA-256 list in the build summary.

Sesway was called HostDesk before version 0.11. On first start it moves the HostDesk folders in `%APPDATA%` and `%LOCALAPPDATA%` to Sesway, so profiles, the vault, keys and trusted hosts are kept. Close the old version and back up those folders first.

## Build from source

You need the [.NET SDK 10.0.405 x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) (see `global.json`), [Node.js 24 LTS with npm](https://nodejs.org/en/download) and, for key generation, the Windows **OpenSSH Client** optional feature. The build script downloads the pinned WebView2 Fixed Version from Microsoft and checks its SHA-256.

Open PowerShell in the folder that contains `Sesway.slnx` and run:

```powershell
.\scripts\build.ps1 -Run
```

The script restores dependencies from the lock files, builds the web assets, runs the tests, publishes the app and starts it. If local scripts are blocked by policy, run the same steps by hand:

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

## Tests

```sh
npm test
dotnet test tests/Sesway.Tests -c Release --no-build
npx playwright install chromium
node tests/ui.mjs
```

The full integration run on Linux needs the `openssh-sftp-server` package. It starts a throwaway SSH server on a random loopback port with one-time credentials. On Windows, add `--filter "FullyQualifiedName!~ConnectionTests"` to `dotnet test` to skip the tests that need that server. `tests/ui.mjs` drives the real web UI in Chromium through a test host; set `CHROMIUM_PATH` to use a system Chromium.

## Project layout

| Path | What it is |
| --- | --- |
| `src/Sesway.Core` | Profiles, workspace store, host trust, journal |
| `src/Sesway.Ssh` | SSH and SFTP sessions (SSH.NET) |
| `src/Sesway.App` | WPF window, WebView2 host, controller and the web UI |
| `src/Sesway.Tools` | Network and system checks |
| `src/Sesway.Diagnostics` | Redaction and the local diagnostics archive |
| `src/Sesway.Installer` | WiX MSI |
| `admin` | ADMX policy templates |
| `tests` | .NET, Node, Python, Chromium and Windows tests |

## Documentation

Most documents are in Ukrainian.

- [Architecture](docs/ARCHITECTURE.md), [design decisions](docs/DECISIONS.md) and [threat model](docs/SECURITY.md)
- [Administrator guide](docs/ADMIN-10.md), [closed network deployment](docs/ADMIN.md) and [Linux audit](docs/LINUX.md)
- [Release process](docs/RELEASE.md), [changelog](CHANGELOG.md) and [archive of earlier reports and the development log](docs/archive/README.md)

## Security

Please do not report vulnerabilities in public issues. See [SECURITY.md](SECURITY.md) for how to report one privately.

## Contributing

Bug reports, ideas and pull requests are welcome. Read [CONTRIBUTING.md](CONTRIBUTING.md) first. Issues and pull requests can be written in English or Ukrainian.

## License

Sesway is free software under the [GNU General Public License v3.0 or later](LICENSE) (SPDX: `GPL-3.0-or-later`). Third-party components and their licenses are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

The Windows packages include the Microsoft Edge WebView2 Runtime, which is not free software, so the license has this exception:

> Additional permission under GNU GPL version 3 section 7: If you modify this Program, or any covered work, by linking or combining it with the Microsoft Edge WebView2 Runtime (or a modified version of that library), containing parts covered by the terms of the Microsoft Edge WebView2 Runtime license, the licensors of this Program grant you additional permission to convey the resulting work. Corresponding Source for a non-source form of such a combination shall not include the source code for the parts of the Microsoft Edge WebView2 Runtime used as well as that of the covered work.
