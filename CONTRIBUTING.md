# Contributing to Sesway

**English** · [Українська](#українська)

Thank you for your interest in Sesway. Bug reports, ideas, documentation fixes and code are all welcome. Issues and pull requests can be written in English or Ukrainian.

## Before you start

- **Security issues** go through private reporting, never a public issue. See [SECURITY.md](SECURITY.md).
- **Bugs.** Search the [existing issues](https://github.com/InserT1k/sesway/issues) first. Include the Sesway version (shown in **About**), the Windows version, the session type (SSH, WSL, PowerShell, WinRM, RDP) and steps to reproduce.
- **Larger changes.** Open an issue to discuss the idea before writing a lot of code. Sesway is a preview and some areas are still moving, so this saves you time.
- **Never post secrets.** Replace real host names, IP addresses, user names, passwords and keys in logs and screenshots with test values.

## Development setup

You need Windows x64 to run the app. Large parts of the code and tests also build and run on Linux.

- [.NET SDK 10.0.405](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) (pinned in `global.json`)
- [Node.js 24 LTS with npm](https://nodejs.org/en/download)
- On Linux, `openssh-sftp-server` for the SSH integration tests

On Windows, the quickest way is:

```powershell
.\scripts\build.ps1 -Run
```

The step-by-step commands are in the [README](README.md#build-from-source).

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

On Windows without the test SSH server, add `--filter "FullyQualifiedName!~ConnectionTests"` to `dotnet test`. GitHub Actions runs the full Linux and Windows pipeline, including packaging and installer tests, on every pull request.

## Pull request guidelines

- Keep each pull request focused on one change. Separate refactoring from behaviour changes.
- Add or update tests for the behaviour you change, especially around host trust, the password vault, file names and anything that parses server output.
- Dependencies are pinned with lock files (`package-lock.json`, `packages.lock.json`). Add a new dependency only when it is really needed, explain why in the pull request, and make sure its license is compatible with GPL-3.0 and listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
- Do not weaken security defaults (fingerprint checks, CSP, navigation blocking, DPAPI protection) without discussing it in an issue first.
- Update the documentation and [CHANGELOG.md](CHANGELOG.md) when the change is visible to users.
- Screenshots of UI changes help a lot. Use test data only.

## License of contributions

Sesway is licensed under [GPL-3.0-or-later](LICENSE) with an additional permission for the Microsoft Edge WebView2 Runtime (see the [README](README.md#license)). By submitting a contribution you agree that it is licensed under the same terms, including that additional permission, and that you have the right to submit it.

---

## Українська

Дякуємо за інтерес до Sesway. Задачі та pull request можна писати українською або англійською.

- Про вразливості повідомляйте лише приватно, як описано в [SECURITY.md](SECURITY.md).
- У звіті про помилку вкажіть версію Sesway (вікно «Про програму»), версію Windows, тип сесії та кроки відтворення. Замініть справжні адреси, імена користувачів, паролі й ключі на тестові.
- Великі зміни спершу обговоріть у задачі.
- Збірка та перевірки описані вище та в [README.uk.md](README.uk.md#збірка-з-коду). Перед pull request запустіть тести, що стосуються зміни.
- Один pull request містить одну зміну. Додайте тести, оновіть документацію й CHANGELOG для помітних користувачу змін. Не послаблюйте захисні налаштування без обговорення.
- Надсилаючи внесок, ви погоджуєтеся поширювати його на умовах [GPL-3.0-or-later](LICENSE) разом із додатковим дозволом для WebView2.
