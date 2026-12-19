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

Take the portable ZIP or the MSI from the [Releases](https://github.com/InserT1k/sesway/releases) page. Both include .NET and the Microsoft Edge WebView2 Runtime, so nothing else has to be installed.

- **Portable ZIP.** Unpack into a new folder and run `Sesway.App.exe`.
- **`-system-webview2.zip`.** A smaller ZIP that uses the WebView2 Runtime already installed on the PC.
- **MSI.** Installs Sesway for all users. Needs administrator rights.

Requirements: Windows 10 or 11 x64, build 19041 or later.

**Linux (preview).** Every build in [Actions](https://github.com/InserT1k/sesway/actions) produces a `.deb` and a portable `.tar.gz` for x86-64 and ARM64 (`amd64` and `arm64`). Install with `sudo apt install ./sesway_VERSION_amd64.deb`, or unpack the archive and run `./sesway`. Needs GTK 4.10+ and WebKitGTK 6 (Ubuntu 24.04+, Debian 13+, Fedora 39+). RDP opens in FreeRDP or Remmina. The .deb adds an AppArmor profile so the WebKitGTK sandbox works on Ubuntu 24.04; the portable archive needs the same profile there (`packaging/linux/apparmor-sesway` with your path).

**macOS (preview).** Every build in [Actions](https://github.com/InserT1k/sesway/actions) produces `Sesway-VERSION-macos.dmg`, one app for Apple Silicon and Intel, macOS 13 or later. Drag Sesway into Applications. It is not notarised by Apple, so the first start is blocked: open System Settings > Privacy & Security and click **Open Anyway**. The data key is kept in your login Keychain. RDP opens in Microsoft's Windows App or FreeRDP. See [the cross-platform plan](docs/CROSS-PLATFORM.md).

Starting with the first release that includes Linux, Sesway can also be installed from its apt repository (Debian, Ubuntu and derivatives) and then updates with the rest of the system:

```sh
sudo curl -fsSLo /usr/share/keyrings/sesway-archive-keyring.gpg https://sesway.com/apt/sesway-archive-keyring.gpg
sudo curl -fsSLo /etc/apt/sources.list.d/sesway.sources https://sesway.com/apt/sesway.sources
sudo apt update && sudo apt install sesway
```

A `.deb` installed by hand adds the same repository, so it updates through apt too. Key fingerprint: `5179 C9D8 5997 F2A3 2A0E  AB73 F692 E54B 1BC2 C0C5`.

Sesway was called HostDesk before version 0.11. On first start it moves the HostDesk folders in `%APPDATA%` and `%LOCALAPPDATA%` to Sesway, so profiles, the vault, keys and trusted hosts are kept. Close the old version and back up those folders first.

## Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/). Releases are not signed yet: SignPath Foundation asked us to reapply once Sesway is more widely known. Who builds, reviews and approves signed releases is described in the [code signing policy](CODE_SIGNING.md). Sesway does not send data anywhere you did not ask for, see the [privacy policy](PRIVACY.md).

## Documentation

Most documents are in Ukrainian.

- [User guide](docs/GUIDE.md): first steps, server tools, WSL and SFTP
- [Administrator guide](docs/ADMIN-10.md), [closed network deployment](docs/ADMIN.md) and [Linux audit](docs/LINUX.md)
- [Linux and macOS plan](docs/CROSS-PLATFORM.md)
- [Changelog](CHANGELOG.md)

## Security

Please do not report vulnerabilities in public issues. See [SECURITY.md](SECURITY.md) for how to report one privately.

## Contributing

Bug reports, ideas and pull requests are welcome. Read [CONTRIBUTING.md](CONTRIBUTING.md) first, it also explains how to build Sesway from source and run the tests. Issues and pull requests can be written in English or Ukrainian.

## License

Sesway is free software under the [GNU General Public License v3.0 or later](LICENSE) (SPDX: `GPL-3.0-or-later`). Third-party components and their licenses are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

The Windows packages include the Microsoft Edge WebView2 Runtime, which is not free software, so the license has this exception:

> Additional permission under GNU GPL version 3 section 7: If you modify this Program, or any covered work, by linking or combining it with the Microsoft Edge WebView2 Runtime (or a modified version of that library), containing parts covered by the terms of the Microsoft Edge WebView2 Runtime license, the licensors of this Program grant you additional permission to convey the resulting work. Corresponding Source for a non-source form of such a combination shall not include the source code for the parts of the Microsoft Edge WebView2 Runtime used as well as that of the covered work.
