<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/brand/sesway-logo-dark.svg">
    <img src="docs/brand/sesway-logo-light.svg" alt="Sesway" width="360">
  </picture>
</p>

# Sesway

**English** · [Українська](README.uk.md)

Sesway is an admin console for Windows, Linux and macOS. It keeps your server profiles in one window and opens SSH, RDP and local terminal sessions as tabs, with SFTP, a key manager, a password vault and server tools built in.

**Website:** [sesway.com](https://sesway.com) · **Download:** [Releases](https://github.com/InserT1k/sesway/releases)

> **Status: preview.** The Windows version is the most complete. Linux and macOS are previews with the same interface and the same SSH, SFTP and server tools. Packages are not code signed yet, so Windows SmartScreen and macOS Gatekeeper may warn you. The interface is in English and Ukrainian, and you can switch it in Settings. Most of the documentation is in Ukrainian for now.

![Sesway home screen](docs/screenshots/home-en.png)

## Features

- **Sessions in tabs.** SSH with an xterm-256color terminal, a local terminal, RDP and VNC desktops on every system (RDP in the tab on Linux and macOS is a preview). On Windows also WSL distributions, PowerShell and remote PowerShell over WinRM. Split two tabs side by side or arrange several terminals in a grid. A profile can go through an SSH bastion, and Sesway opens the bastion on its own when it is not already open in a tab.
- **VNC.** The screen of a VNC server (Linux desktops, macOS Screen Sharing, TigerVNC, x11vnc) opens in a tab, directly or through an SSH profile, which keeps the unencrypted VNC traffic inside SSH. The tab fits the remote screen to its size or resizes the remote desktop, and has Ctrl+Alt+Del and clipboard sending. The VNC password is entered on every connection and never saved.
- **Bring your servers.** Import from MobaXterm (`.mobaconf`, `.mxtsessions`, `MobaXterm.ini`), PuTTY, mRemoteNG (`confCons.xml`), Remote Desktop Connection Manager (`.rdg`), `.rdp` files, OpenSSH config (including `ProxyJump`) and `known_hosts`. Passwords are never imported, and drive and clipboard redirection stays off.
- **Server trust.** Host keys are pinned per address and port. A first connection asks you to confirm the SHA-256 fingerprint, and a changed key needs a double confirmation. RDP server certificates can be pinned the same way.
- **Password vault.** Saved passwords are encrypted with AES-256-GCM under a master password (PBKDF2-HMAC-SHA256, 600,000 iterations). The data key is protected by Windows DPAPI, the Secret Service keyring on Linux or the Keychain on macOS. The window locks manually, together with the system or after idle time.
- **Files.** SFTP browser with multiple selection, whole folder downloads, a transfer queue, drag and drop from the file manager (Windows and Linux), conflict handling and a built-in CodeMirror editor for remote text files.
- **Server tools.** Resource monitor, systemd and file logs, processes, services, Nginx, Docker and Kubernetes views, database tunnels and a session overview with group diagnostics.
- **Linux audit.** 22 technical checks mapped to CIS Controls 8.0 topics (not a certification), OSCAL XML import and JSON export. Optional SSH and UFW hardening with a rollback timer, meant for test machines first.
- **Offline by design.** The editor, highlighting and icons work without internet access. There is no telemetry. Sesway connects only to the servers you open, plus the CIS catalogue download when you ask for it and, if you agree on first start, one anonymous request to the GitHub releases API to see whether a newer version exists. The diagnostics archive is created locally and never uploaded.
- **For administrators.** MSI for per-machine installs, ADMX policy templates and a guide for closed networks on Windows; a `policy.json` file on Linux and macOS.

## Download

Everything is on the [Releases](https://github.com/InserT1k/sesway/releases) page. Linux and macOS packages are there starting with 0.12.0, as previews.

| System | Package | Requirements |
| --- | --- | --- |
| Windows | MSI, portable ZIP | Windows 10 or 11 x64, build 19041 or later |
| Linux | apt and dnf repositories, `.deb`, `.rpm`, portable `.tar.gz` (x86-64 and ARM64) | GTK 4.10+ and WebKitGTK 6: Ubuntu 24.04+, Debian 13+, Fedora 39+ |
| macOS | `.dmg`, one app for Apple Silicon and Intel | macOS 13 or later |

### Windows

- **MSI.** Installs Sesway for all users. Needs administrator rights.
- **Portable ZIP.** Unpack into a new folder and run `Sesway.App.exe`.
- **`-system-webview2.zip`.** A smaller ZIP that uses the WebView2 Runtime already installed on the PC.

The MSI and the ZIP include .NET and the Microsoft Edge WebView2 Runtime, so nothing else has to be installed.

Sesway was called HostDesk before version 0.11. On first start it moves the HostDesk folders in `%APPDATA%` and `%LOCALAPPDATA%` to Sesway, so profiles, the vault, keys and trusted hosts are kept. Close the old version and back up those folders first.

### Linux

On Debian, Ubuntu and derivatives, install from the apt repository and Sesway updates with the rest of the system:

```sh
sudo curl -fsSLo /usr/share/keyrings/sesway-archive-keyring.gpg https://sesway.com/apt/sesway-archive-keyring.gpg
sudo curl -fsSLo /etc/apt/sources.list.d/sesway.sources https://sesway.com/apt/sesway.sources
sudo apt update && sudo apt install sesway
```

On Fedora, install from the dnf repository; `sudo dnf upgrade` then updates Sesway too:

```sh
sudo curl -fsSLo /etc/yum.repos.d/sesway.repo https://sesway.com/rpm/sesway.repo
sudo dnf install sesway
```

Both repositories are signed with the same key, fingerprint `5179 C9D8 5997 F2A3 2A0E  AB73 F692 E54B 1BC2 C0C5`; dnf shows it once and asks to import it. A `.deb` or `.rpm` installed by hand (`sudo apt install ./sesway_VERSION_amd64.deb`, `sudo dnf install ./sesway-VERSION-1.x86_64.rpm`) adds the same repository. On other distributions unpack the `.tar.gz` and run `./sesway`.

RDP opens right in the Sesway tab; FreeRDP or Remmina can still be chosen per profile ("Open in a separate RDP client"). The .deb adds an AppArmor profile so the WebKitGTK sandbox works on Ubuntu 24.04; the portable archive needs the same profile there (`packaging/linux/apparmor-sesway` with your path).

### macOS

Open the `.dmg` and drag Sesway into Applications. It is not notarised by Apple, so the first start is blocked: open System Settings > Privacy & Security and click **Open Anyway**. RDP opens right in the Sesway tab (not yet tried on a real Mac); Microsoft's Windows App or FreeRDP can still be chosen per profile.

## Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/). Releases are not signed yet: SignPath Foundation asked us to reapply once Sesway is more widely known. Who builds, reviews and approves signed releases is described in the [code signing policy](CODE_SIGNING.md). Sesway does not send data anywhere you did not ask for, see the [privacy policy](PRIVACY.md).

## Documentation

Most documents are in Ukrainian.

- [User guide](docs/GUIDE.md): first steps, server tools, WSL and SFTP
- [Administrator guide](docs/ADMIN-10.md), [closed network deployment](docs/ADMIN.md) and [Linux audit](docs/LINUX.md)
- [Linux and macOS: how they differ from Windows and what comes next](docs/CROSS-PLATFORM.md)
- [Changelog](CHANGELOG.md)

## Security

Please do not report vulnerabilities in public issues. See [SECURITY.md](SECURITY.md) for how to report one privately.

## Contributing

Bug reports, ideas and pull requests are welcome. Read [CONTRIBUTING.md](CONTRIBUTING.md) first, it also explains how to build Sesway from source and run the tests. Issues and pull requests can be written in English or Ukrainian.

## License

Sesway is free software under the [GNU General Public License v3.0 or later](LICENSE) (SPDX: `GPL-3.0-or-later`). Third-party components and their licenses are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

The Windows packages include the Microsoft Edge WebView2 Runtime, which is not free software, so the license has this exception:

> Additional permission under GNU GPL version 3 section 7: If you modify this Program, or any covered work, by linking or combining it with the Microsoft Edge WebView2 Runtime (or a modified version of that library), containing parts covered by the terms of the Microsoft Edge WebView2 Runtime license, the licensors of this Program grant you additional permission to convey the resulting work. Corresponding Source for a non-source form of such a combination shall not include the source code for the parts of the Microsoft Edge WebView2 Runtime used as well as that of the covered work.
