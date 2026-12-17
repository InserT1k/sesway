# HostDesk

Windows-консоль адміністратора з профілями, вкладками SSH і PowerShell, RDP, SFTP, менеджером ключів та локальною діагностикою. Попередня збірка для Windows x64. Стан етапів та обмеження наведено в [журналі розробки](docs/PROGRESS.md).

## Запуск готової збірки на Windows

Потрібна підтримувана версія Windows x64, [Microsoft .NET Desktop Runtime 10 x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) і [Microsoft Edge WebView2 Evergreen Runtime x64](https://developer.microsoft.com/microsoft-edge/webview2/). Якщо WebView2 уже встановлено, використовуйте наявний Runtime.

1. Увійдіть у GitHub під обліковим записом із доступом до репозиторію. Відкрийте [GitHub Actions](https://github.com/InserT1k/hostdesk/actions/workflows/build.yml?query=branch%3Amain) і виберіть останній успішний запуск **Build HostDesk for Windows**. Збірка стартує автоматично після оновлення гілки. Для повторної збірки натисніть **Run workflow**, виберіть **main** і запустіть її.
2. На вкладці **Summary** натисніть **Download portable ZIP** або завантажте файл із розділу **Artifacts**. Переносний ZIP розпакуйте один раз. Окремий файл MSI доступний за посиланням **Download MSI installer**.
3. Запустіть **HostDesk.App.exe** з розпакованої теки. Тримайте поруч із ним решту файлів пакета. Попередня збірка без цифрового підпису може викликати попередження SmartScreen.

MSI встановлює застосунок для всієї машини. Для встановлення потрібні права адміністратора. Варіанти розгортання описано в окремому посібнику. [Розгортання в закритій мережі](docs/ADMIN.md).

## Збірка з коду

1. Встановіть [.NET SDK 10.0.405 x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0), [Node.js 24 LTS x64 з npm](https://nodejs.org/en/download) і WebView2 Evergreen Runtime x64. SDK містить Desktop Runtime для збірки й запуску на цій машині. Для генерації ключів потрібен **OpenSSH Client** у додаткових компонентах Windows.
2. Завантажте й розпакуйте [ZIP вихідного коду](https://github.com/InserT1k/hostdesk/archive/refs/heads/main.zip) або клонуйте гілку `main` за допомогою Git.
3. Відкрийте PowerShell у теці з `HostDesk.slnx`. Виконайте команду нижче. Скрипт відновить залежності за lock-файлами, створить локальні ресурси, запустить тести, опублікує збірку та відкриє застосунок.

```powershell
.\scripts\build.ps1 -Run
```

Якщо політика машин забороняє запуск локальних скриптів, ті самі кроки можна виконати в PowerShell вручну.

```powershell
npm.cmd ci --ignore-scripts
npm.cmd run assets
npm.cmd test
dotnet restore --locked-mode
dotnet build -c Release --no-restore
dotnet test tests/HostDesk.Tests -c Release --no-build --filter "FullyQualifiedName!~ConnectionTests"
dotnet publish src/HostDesk.App -c Release --no-build --no-restore -o artifacts/app
.\artifacts\app\HostDesk.App.exe
```

## Що перевірити на своєму Windows

- Створіть локальний профіль PowerShell і відкрийте його клавішею Enter. Виконайте `Get-Date`, перевірте прокручування, виділення та зміну розміру вікна.
- Якщо маєте дозволений тестовий SSH-сервер, створіть профіль, відкрийте його й звірте відбиток SHA-256 ключа через незалежний канал. Відкрийте SFTP через Ctrl+Shift+S та передайте пробний файл у двох напрямках.
- Ctrl+Shift+P відкриває палітру команд. З двома вкладками Ctrl+Shift+D або Ctrl+Shift+E показує дві панелі. Ctrl+Shift+L перемикає тему.
- Для візуальної перевірки зробіть знімки широкого й вузького вікна в обох темах. Найкорисніші кадри — профілі, PowerShell, SSH з панеллю SFTP та несподівані діалоги. Використовуйте тестові імена. Приховайте реальні адреси, імена користувачів та секрети.

## Перевірки

Після збірки запустіть наведені команди. Для повного інтеграційного прогону на Linux потрібен пакет openssh-sftp-server. У Windows для тестів без сервера додайте до dotnet test параметр `--filter "FullyQualifiedName!~ConnectionTests"`.

```sh
npm test
dotnet test tests/HostDesk.Tests -c Release --no-build
npx playwright install chromium
node tests/ui.mjs
```

Для системного Chromium можна задати CHROMIUM_PATH. Тест піднімає SSH на випадковому порту loopback, генерує одноразові облікові дані й запускає OpenSSH sftp-server. Тестова оболонка відлунює ввід та повідомляє розміри PTY. Перевірка редакторів і мультиплексорів потребує окремого стенда.

## Знімки інтерфейсу

Локальний інтерфейс у Chromium на Linux, тестова сесія з C#-контролером.

[Темна тема](docs/screenshots/dark.png) · [Світла тема](docs/screenshots/light.png)

[Архітектура](docs/ARCHITECTURE.md) · [Рішення](docs/DECISIONS.md) · [Дизайн](docs/DESIGN.md) · [Безпека](docs/SECURITY.md) · [Реліз](docs/RELEASE.md)
