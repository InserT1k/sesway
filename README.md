# HostDesk

Windows-консоль адміністратора з профілями, вкладками SSH і PowerShell, RDP, SFTP, менеджером ключів та локальною діагностикою. Попередня збірка для Windows x64. Стан етапів та обмеження наведено в [журналі розробки](docs/PROGRESS.md).

## Збірка й запуск

Потрібні .NET SDK 10.0.405, Node.js 24 та npm. З кореня репозиторію виконайте

```powershell
npm ci --ignore-scripts
npm run assets
dotnet restore --locked-mode
dotnet build -c Release --no-restore
dotnet publish src/HostDesk.App -c Release --no-build --no-restore -o artifacts/app
.\artifacts\app\HostDesk.App.exe
```

Для запуску потрібні Windows, .NET Desktop Runtime 10 x64 та Microsoft Edge WebView2 Runtime. Переносьте всю теку публікації. [Розгортання в закритій мережі](docs/ADMIN.md).

Створіть SSH-профіль, двічі клацніть його або натисніть Enter. Звірте SHA-256 ключа через незалежний канал. Ctrl+Shift+S відкриває SFTP. Кнопка «Відвантажити» пропонує вибрати локальний файл, натискання назви віддаленого файла відкриває діалог збереження. Вимкнення активної вкладки потребує підтвердження.

Ctrl+Shift+P відкриває палітру команд. З двома вкладками Ctrl+Shift+D або Ctrl+Shift+E показує дві панелі. Ctrl+Shift+L перемикає тему. Для налаштувань поза терміналом натисніть Ctrl+кому. Обмін профілями доступний біля заголовка списку. Майстер ZIP відкривається у розділі «Утиліти».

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
