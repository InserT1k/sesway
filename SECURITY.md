# Security policy

**English** · [Українська](#українська)

Sesway handles SSH keys, passwords and remote sessions, so security reports are very welcome.

## Supported versions

Sesway is a preview. Only the latest version on the `main` branch gets security fixes. Older builds and artifacts are not patched.

## Reporting a vulnerability

**Please do not open a public issue, pull request or discussion for a vulnerability.**

Report it privately through GitHub:

1. Open the [Security tab](https://github.com/InserT1k/sesway/security) of this repository.
2. Choose **Report a vulnerability** ([direct link](https://github.com/InserT1k/sesway/security/advisories/new)).
3. Describe the issue. Only you and the maintainer can see the report.

Please include:

- the Sesway version or commit, and the system and its version (Windows, Linux or macOS);
- what an attacker can do and what they need for it (for example a malicious SSH server, a crafted profile file, or local access as the same system user);
- steps to reproduce on test data, or a minimal proof of concept.

Remove real passwords, keys, host names, IP addresses and user names from logs, screenshots and diagnostics archives before you attach them.

## What to expect

This is a project maintained in free time, so these are goals, not guarantees:

- an acknowledgement within 7 days;
- a first assessment within 14 days;
- a fix or mitigation as soon as practical, coordinated with you before anything is made public.

You will be credited in the advisory and the changelog unless you prefer to stay anonymous.

## Scope

The threat model, trust boundaries and where data is stored are described in [docs/SECURITY.md](docs/SECURITY.md) (in Ukrainian). In short, these are in scope:

- a malicious or spoofed SSH, SFTP, RDP or WinRM server attacking the client;
- hostile terminal output, file names or server responses;
- crafted profile, backup (`.hdb`) or policy files;
- leaks of passwords, keys or vault contents to disk, logs or diagnostics archives;
- weaknesses in the password vault, host key pinning or RDP certificate pinning;
- escapes from the WebView2 user interface to the host.

These are out of scope:

- attacks that need control of the same user account, its profile folders or the Sesway install folder, as described in the threat model;
- missing code signing and the resulting SmartScreen warnings (known, the app is a preview);
- vulnerabilities in Windows, Linux, macOS, WebView2, WebKit, .NET or OpenSSH themselves, which should go to their vendors, unless Sesway uses them in an unsafe way;
- reports from automated scanners without a demonstrated impact.

---

## Українська

Будь ласка, не відкривайте публічну задачу чи pull request про вразливість. Повідомте приватно через GitHub: вкладка [Security](https://github.com/InserT1k/sesway/security), кнопка **Report a vulnerability** ([пряме посилання](https://github.com/InserT1k/sesway/security/advisories/new)). Звіт бачите лише ви та розробник.

Додайте версію Sesway і системи (Windows, Linux або macOS), опис впливу, умови атаки та кроки відтворення на тестових даних. Перед додаванням журналів, знімків екрана чи архіву діагностики вилучіть справжні паролі, ключі, адреси та імена користувачів.

Виправлення отримує лише остання версія з гілки `main`. Мета: підтвердити отримання протягом 7 днів, дати першу оцінку протягом 14 днів і узгодити з вами розкриття перед публікацією. Модель загроз описано в [docs/SECURITY.md](docs/SECURITY.md).
