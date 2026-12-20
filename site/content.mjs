// Page text for sesway.com. Keep both languages in step: every key in en exists in uk.
const repo = 'https://github.com/InserT1k/sesway';
export const links = {
  repo,
  releases: `${repo}/releases`,
  latest: `${repo}/releases/latest`,
  changelog: `${repo}/blob/main/CHANGELOG.md`,
  security: `${repo}/blob/main/SECURITY.md`,
  signing: `${repo}/blob/main/CODE_SIGNING.md`,
  privacy: `${repo}/blob/main/PRIVACY.md`,
  license: `${repo}/blob/main/LICENSE`,
  issues: `${repo}/issues`,
  guide: `${repo}/blob/main/docs/GUIDE.md`,
};

export const en = {
  lang: 'en', path: '/', other: { lang: 'uk', path: '/uk/', label: 'Українська' },
  title: 'Sesway: SSH, RDP and SFTP client for Windows, Linux and macOS',
  description: 'Free, open-source admin console for Windows, Linux and macOS. Keep your server profiles in one place and open SSH, RDP, WSL and PowerShell sessions as tabs, with SFTP, a password vault and server tools.',
  ogAlt: 'Sesway admin console with an SSH session and the SFTP panel open',
  skip: 'Skip to content',
  nav: { features: 'Features', security: 'Security', download: 'Download', faq: 'Questions', github: 'GitHub' },
  hero: {
    h1: 'SSH, RDP and SFTP in one window',
    lede: 'Sesway is a free admin console for Windows, Linux and macOS. Keep server profiles in one place and open SSH, RDP, WSL and PowerShell sessions as tabs, with file transfer, a password vault and server tools right next to the terminal.',
    download: { windows: 'Download for Windows', linux: 'Download for Linux', macos: 'Download for macOS' },
    source: 'Source code on GitHub',
    facts: ['Free and open source, GPL-3.0', 'Windows, Linux and macOS', 'Preview build'],
    route: { pc: 'Your computer', bastion: 'Bastion', local: 'Shell', tabs: 'Opened as tabs in Sesway' },
  },
  tour: {
    h2: 'Inside a session',
    lede: 'Connect to a server and the tools you need for it are one click away. These screens are from the current build.',
    tabs: [
      { id: 'sftp', label: 'Files', text: 'SFTP panel beside the terminal, with a transfer queue, conflict handling and a built-in editor for remote text files.' },
      { id: 'monitor', label: 'Monitor', text: 'CPU, memory, disks and signed-in users, refreshed on the interval you choose. Thresholds turn the status bar amber or red.' },
      { id: 'docker', label: 'Docker', text: 'Containers with their CPU and memory, logs, a shell inside, restart and stop, Compose projects and cleanup.' },
      { id: 'audit', label: 'Linux audit', text: 'Twenty-two read-only checks mapped to CIS Controls 8.0 topics. Results export to JSON.' },
      { id: 'hostkey', label: 'Host key check', text: 'The first connection shows the SHA-256 fingerprint and waits for you. A changed key needs a second confirmation.' },
      { id: 'sftp-light', label: 'Light theme', text: 'Light and dark themes, switched with Ctrl+Shift+L or following the system.' },
    ],
  },
  features: {
    h2: 'What it does',
    items: [
      ['Sessions in tabs', 'SSH with an xterm-256color terminal, a local shell, PowerShell, and RDP and VNC right inside the tab. On Windows also WSL distributions and remote PowerShell over WinRM. Put two tabs side by side or arrange several terminals in a grid.'],
      ['Windows, Linux and macOS', 'The same interface and the same profiles on every system. On Linux and macOS RDP opens in the tab too, as a preview, or in FreeRDP, Remmina or Microsoft\u2019s Windows App if you prefer, and the local terminal starts your own shell.'],
      ['Bastion hosts on their own', 'A profile can go through an SSH bastion. If the bastion is not open yet, Sesway connects to it first and closes it with the tab.'],
      ['Bring your servers', 'Import from PuTTY, mRemoteNG, Remote Desktop Connection Manager, .rdp files, OpenSSH config with ProxyJump, and known_hosts. Passwords are never imported.'],
      ['Server tools', 'Resource monitor, systemd and file logs, processes, services, Nginx, Docker and Kubernetes views, database tunnels, saved commands and diagnostics across a group of servers at once.'],
      ['For administrators', 'MSI and ADMX policy templates for Windows fleets, apt and dnf repositories for Debian, Ubuntu and Fedora, and a guide for networks without internet access.'],
    ],
  },
  security: {
    h2: 'Your access stays on your computer',
    lede: 'Sesway has no account, no cloud sync and no server of its own. It connects only to the machines you open.',
    items: [
      ['Pinned host keys', 'Keys are remembered per address and port. RDP server certificates can be pinned the same way.'],
      ['Encrypted vault', 'Saved passwords use AES-256-GCM under a master password (PBKDF2-HMAC-SHA256, 600,000 iterations), on top of the system key store: Windows DPAPI, the macOS Keychain or the Linux Secret Service. The window locks with the screen or after idle time.'],
      ['No telemetry', 'Nothing is sent about you or your servers. The new version check is off until you agree to it, and then it is one anonymous request to GitHub.'],
      ['Open code', 'Every line is on GitHub under GPL-3.0. Vulnerabilities can be reported privately.'],
    ],
    fingerprintLabel: 'Presented key',
    report: 'How to report a vulnerability',
  },
  download: {
    h2: 'Download',
    lede: 'Pick your system. The one you are browsing from is already selected.',
    platforms: {
      windows: {
        label: 'Windows',
        rows: [
          ['Portable ZIP', 'Unpack into a new folder and run Sesway.App.exe. No installation and no administrator rights.'],
          ['Smaller ZIP', 'The file ending in -system-webview2.zip uses the WebView2 Runtime that Windows already has.'],
          ['MSI installer', 'Installs Sesway for all users of the PC and lets you pick the interface language. Needs administrator rights.'],
        ],
        button: 'Download from Releases', href: 'latest',
        req: 'Windows 10 or 11, x64, build 19041 or later. .NET and the Microsoft Edge WebView2 Runtime are included.',
        note: 'The builds are not code signed, so Windows SmartScreen may warn you before the first start. Click More info, then Run anyway.',
        extra: 'Used HostDesk before? Sesway is its new name. On first start it moves your profiles, vault, keys and trusted hosts over.',
      },
      linux: {
        label: 'Linux',
        rows: [
          ['apt and dnf repositories', 'apt for Debian, Ubuntu and their derivatives, dnf for Fedora. Sesway then updates together with the rest of the system.'],
          ['.deb and .rpm packages', 'For x86-64 and ARM64. Installing one by hand also adds the repository, so updates still come.'],
          ['Portable .tar.gz', 'Unpack and run ./sesway. On Ubuntu 24.04 it needs the AppArmor profile that the .deb installs.'],
        ],
        shells: [
          ['Debian, Ubuntu: install from the apt repository', 'sudo curl -fsSLo /usr/share/keyrings/sesway-archive-keyring.gpg https://sesway.com/apt/sesway-archive-keyring.gpg\nsudo curl -fsSLo /etc/apt/sources.list.d/sesway.sources https://sesway.com/apt/sesway.sources\nsudo apt update && sudo apt install sesway'],
          ['Fedora: install from the dnf repository', 'sudo curl -fsSLo /etc/yum.repos.d/sesway.repo https://sesway.com/rpm/sesway.repo\nsudo dnf install sesway'],
        ],
        copy: 'Copy', copied: 'Copied',
        fingerprint: 'Key fingerprint for both repositories: 5179 C9D8 5997 F2A3 2A0E AB73 F692 E54B 1BC2 C0C5. dnf shows it once and asks to import the key.',
        req: 'GTK 4.10 or later and WebKitGTK 6: Ubuntu 24.04+, Debian 13+, Fedora 39+, Arch, openSUSE Tumbleweed.',
        note: 'Linux is a preview. The .deb, .rpm and .tar.gz files for x86-64 and ARM64 are on the Releases page, with SHA-256 checksums.',
        button: 'Download from Releases', href: 'latest',
      },
      macos: {
        label: 'macOS',
        rows: [
          ['Disk image (.dmg)', 'One app for Apple Silicon and Intel. Drag Sesway into Applications.'],
        ],
        req: 'macOS 13 or later.',
        note: 'macOS is a preview and the app is not notarised by Apple, so the first start is blocked. Open System Settings, then Privacy & Security, and click Open Anyway. The disk image is on the Releases page.',
        button: 'Download from Releases', href: 'latest',
      },
    },
    signing: 'Code signing policy',
    privacy: 'Privacy',
  },
  faq: {
    h2: 'Questions',
    items: [
      ['Is Sesway free?', 'Yes. Sesway is free software under the GNU GPL v3.0 or later. There is no paid edition, no account and no trial.'],
      ['How is it different from PuTTY or mRemoteNG?', 'PuTTY opens one SSH connection per window. mRemoteNG keeps your connections but leaves file transfer and server tools to other programs. Sesway keeps SSH, RDP, WSL and PowerShell sessions as tabs in one window and adds SFTP, monitoring, logs, Docker and Kubernetes views next to them. You can import your PuTTY and mRemoteNG connections in a few clicks.'],
      ['Where are my passwords stored?', 'Only on your computer, if you choose to save them. They are encrypted with AES-256-GCM under your master password and protected by the system key store. You can also leave a password unsaved and type it at every sign-in.'],
      ['Does it work without internet access?', 'Yes. The editor, highlighting and icons are bundled, and Sesway needs nothing beyond the servers you connect to.'],
      ['Why do Windows and macOS warn about it?', 'Sesway is not code signed or notarised yet, so the system does not recognise the publisher. Download Sesway only from sesway.com or the GitHub Releases page.'],
      ['Does it run on Linux and macOS?', 'Yes, as a preview: Linux on x86-64 and ARM64, macOS 13 or later on Apple Silicon and Intel. WSL and WinRM are Windows only. RDP and VNC open inside the tab on every system; on Linux and macOS RDP in the tab is new and a separate client can still be chosen.'],
      ['Which languages does it speak?', 'English and Ukrainian. Sesway picks the language of the system on first start, and you can switch it in Settings.'],
    ],
  },
  footer: {
    about: 'Sesway is free software under the GNU General Public License v3.0 or later.',
    links: [['Source code', 'repo'], ['Releases', 'releases'], ['Changelog', 'changelog'], ['User guide', 'guide'], ['Report a problem', 'issues'], ['Security', 'security'], ['Code signing policy', 'signing'], ['Privacy', 'privacy']],
  },
  notFound: { title: 'Page not found', text: 'There is no page at this address.', back: 'Go to the home page' },
};

export const uk = {
  lang: 'uk', path: '/uk/', other: { lang: 'en', path: '/', label: 'English' },
  title: 'Sesway: клієнт SSH, RDP і SFTP для Windows, Linux і macOS',
  description: 'Безкоштовна консоль адміністратора з відкритим кодом для Windows, Linux і macOS. Профілі серверів в одному місці, сесії SSH, RDP, WSL і PowerShell у вкладках, SFTP, сейф паролів та інструменти сервера.',
  ogAlt: 'Консоль Sesway з відкритою сесією SSH і панеллю SFTP',
  skip: 'Перейти до вмісту',
  nav: { features: 'Можливості', security: 'Безпека', download: 'Завантажити', faq: 'Питання', github: 'GitHub' },
  hero: {
    h1: 'SSH, RDP і SFTP в одному вікні',
    lede: 'Sesway — безкоштовна консоль адміністратора для Windows, Linux і macOS. Профілі серверів зберігаються в одному місці, а сесії SSH, RDP, WSL і PowerShell відкриваються у вкладках. Поруч із терміналом є передача файлів, сейф паролів та інструменти сервера.',
    download: { windows: 'Завантажити для Windows', linux: 'Завантажити для Linux', macos: 'Завантажити для macOS' },
    source: 'Код на GitHub',
    facts: ['Безкоштовно, відкритий код, GPL-3.0', 'Windows, Linux і macOS', 'Попередня версія'],
    route: { pc: 'Ваш комп’ютер', bastion: 'Bastion', local: 'Shell', tabs: 'Відкриваються вкладками в Sesway' },
  },
  tour: {
    h2: 'Як виглядає сесія',
    lede: 'Підключіться до сервера, і потрібні для нього інструменти будуть за один клік. Це екрани з поточної збірки.',
    tabs: [
      { id: 'sftp', label: 'Файли', text: 'Панель SFTP поруч із терміналом: черга передач, вирішення конфліктів і вбудований редактор віддалених текстових файлів.' },
      { id: 'monitor', label: 'Монітор', text: 'Процесор, пам’ять, диски й активні користувачі з оновленням через вибраний інтервал. Пороги фарбують рядок стану в жовтий або червоний.' },
      { id: 'docker', label: 'Docker', text: 'Контейнери з навантаженням на процесор і пам’ять, логи, оболонка всередині, перезапуск і зупинка, проєкти Compose та очищення.' },
      { id: 'audit', label: 'Аудит Linux', text: 'Двадцять дві перевірки лише на читання за темами CIS Controls 8.0. Результат експортується в JSON.' },
      { id: 'hostkey', label: 'Ключ сервера', text: 'Перше підключення показує відбиток SHA-256 і чекає на вас. Змінений ключ потребує повторного підтвердження.' },
      { id: 'sftp-light', label: 'Світла тема', text: 'Світла й темна теми: перемикаються Ctrl+Shift+L або слідують за системою.' },
    ],
  },
  features: {
    h2: 'Що вміє',
    items: [
      ['Сесії у вкладках', 'SSH із терміналом xterm-256color, локальна оболонка, PowerShell, а також RDP і VNC просто у вкладці. На Windows ще дистрибутиви WSL і віддалений PowerShell через WinRM. Дві вкладки можна поставити поруч або розкласти кілька терміналів сіткою.'],
      ['Windows, Linux і macOS', 'Той самий інтерфейс і ті самі профілі на кожній системі. На Linux і macOS RDP теж відкривається у вкладці (попередня версія) або, якщо зручніше, у FreeRDP, Remmina чи Windows App від Microsoft, а локальний термінал запускає вашу оболонку.'],
      ['Bastion без зайвих кроків', 'Профіль може підключатися через SSH bastion. Якщо bastion ще не відкритий, Sesway підключиться до нього сам і закриє разом із вкладкою.'],
      ['Перенесення серверів', 'Імпорт із PuTTY, mRemoteNG, Remote Desktop Connection Manager, файлів .rdp, OpenSSH config разом із ProxyJump і known_hosts. Паролі ніколи не імпортуються.'],
      ['Інструменти сервера', 'Монітор ресурсів, логи systemd і файлів, процеси, служби, Nginx, Docker, Kubernetes, тунелі до баз даних, збережені команди й діагностика одразу для групи серверів.'],
      ['Для адміністраторів', 'MSI і шаблони політик ADMX для парку Windows, репозиторії apt і dnf для Debian, Ubuntu і Fedora та посібник для мереж без доступу до інтернету.'],
    ],
  },
  security: {
    h2: 'Доступи лишаються на вашому комп’ютері',
    lede: 'У Sesway немає облікового запису, хмарної синхронізації чи власного сервера. Застосунок підключається лише до машин, які відкриваєте ви.',
    items: [
      ['Закріплені ключі', 'Ключі серверів запам’ятовуються за адресою й портом. Сертифікати серверів RDP можна закріпити так само.'],
      ['Зашифрований сейф', 'Збережені паролі шифруються AES-256-GCM під майстер-паролем (PBKDF2-HMAC-SHA256, 600 000 ітерацій) поверх системного сховища ключів: Windows DPAPI, Keychain у macOS або Secret Service у Linux. Вікно блокується разом з екраном або після простою.'],
      ['Без телеметрії', 'Про вас і ваші сервери нічого не надсилається. Перевірка нових версій вимкнена, доки ви її не дозволите, і тоді це один анонімний запит до GitHub.'],
      ['Відкритий код', 'Увесь код на GitHub під ліцензією GPL-3.0. Про вразливості можна повідомити приватно.'],
    ],
    fingerprintLabel: 'Ключ сервера',
    report: 'Як повідомити про вразливість',
  },
  download: {
    h2: 'Завантажити',
    lede: 'Виберіть систему. Ту, з якої ви відкрили сайт, уже вибрано.',
    platforms: {
      windows: {
        label: 'Windows',
        rows: [
          ['Переносний ZIP', 'Розпакуйте в нову теку й запустіть Sesway.App.exe. Без встановлення і без прав адміністратора.'],
          ['Менший ZIP', 'Файл із закінченням -system-webview2.zip використовує WebView2 Runtime, який уже є у Windows.'],
          ['Інсталятор MSI', 'Встановлює Sesway для всіх користувачів ПК і дає вибрати мову інтерфейсу. Потрібні права адміністратора.'],
        ],
        button: 'Завантажити з Releases', href: 'latest',
        req: 'Windows 10 або 11, x64, збірка 19041 або новіша. .NET і Microsoft Edge WebView2 Runtime уже всередині.',
        note: 'Збірки не підписані сертифікатом, тому Windows SmartScreen може попередити вас перед першим запуском. Натисніть «Докладніше», а потім «Виконати в будь-якому разі».',
        extra: 'Користувалися HostDesk? Sesway — його нова назва. Під час першого запуску профілі, сейф, ключі та довірені сервери перенесуться самі.',
      },
      linux: {
        label: 'Linux',
        rows: [
          ['Репозиторії apt і dnf', 'apt для Debian, Ubuntu та похідних, dnf для Fedora. Sesway оновлюватиметься разом з рештою системи.'],
          ['Пакети .deb і .rpm', 'Для x86-64 і ARM64. Якщо встановити пакет вручну, він сам додасть репозиторій, і оновлення однаково приходитимуть.'],
          ['Переносний .tar.gz', 'Розпакуйте й запустіть ./sesway. На Ubuntu 24.04 потрібен профіль AppArmor, який ставить .deb.'],
        ],
        shells: [
          ['Debian, Ubuntu: встановлення з репозиторію apt', 'sudo curl -fsSLo /usr/share/keyrings/sesway-archive-keyring.gpg https://sesway.com/apt/sesway-archive-keyring.gpg\nsudo curl -fsSLo /etc/apt/sources.list.d/sesway.sources https://sesway.com/apt/sesway.sources\nsudo apt update && sudo apt install sesway'],
          ['Fedora: встановлення з репозиторію dnf', 'sudo curl -fsSLo /etc/yum.repos.d/sesway.repo https://sesway.com/rpm/sesway.repo\nsudo dnf install sesway'],
        ],
        copy: 'Копіювати', copied: 'Скопійовано',
        fingerprint: 'Відбиток ключа обох репозиторіїв: 5179 C9D8 5997 F2A3 2A0E AB73 F692 E54B 1BC2 C0C5. dnf покаже його один раз і спитає, чи імпортувати ключ.',
        req: 'GTK 4.10 або новіша і WebKitGTK 6: Ubuntu 24.04+, Debian 13+, Fedora 39+, Arch, openSUSE Tumbleweed.',
        note: 'Версія для Linux попередня. Файли .deb, .rpm і .tar.gz для x86-64 і ARM64 лежать на сторінці Releases разом із контрольними сумами SHA-256.',
        button: 'Завантажити з Releases', href: 'latest',
      },
      macos: {
        label: 'macOS',
        rows: [
          ['Образ диска (.dmg)', 'Одна програма для Apple Silicon та Intel. Перетягніть Sesway у «Програми».'],
        ],
        req: 'macOS 13 або новіша.',
        note: 'Версія для macOS попередня, і Apple її не нотаризувала, тому перший запуск буде заблоковано. Відкрийте «Системні параметри», далі «Приватність і безпека», і натисніть «Усе одно відкрити». Образ диска лежить на сторінці Releases.',
        button: 'Завантажити з Releases', href: 'latest',
      },
    },
    signing: 'Політика підпису коду (Code signing policy)',
    privacy: 'Конфіденційність',
  },
  faq: {
    h2: 'Питання',
    items: [
      ['Sesway безкоштовний?', 'Так. Sesway — вільне програмне забезпечення під ліцензією GNU GPL v3.0 або новішою. Платної версії, облікового запису чи пробного періоду немає.'],
      ['Чим він відрізняється від PuTTY чи mRemoteNG?', 'PuTTY відкриває одне SSH-підключення в окремому вікні. mRemoteNG зберігає підключення, але передачу файлів та інструменти сервера лишає іншим програмам. Sesway тримає сесії SSH, RDP, WSL і PowerShell вкладками в одному вікні й додає поруч SFTP, моніторинг, логи, Docker і Kubernetes. Підключення з PuTTY і mRemoteNG імпортуються за кілька кліків.'],
      ['Де зберігаються мої паролі?', 'Лише на вашому комп’ютері, і тільки якщо ви вирішите їх зберегти. Вони шифруються AES-256-GCM під вашим майстер-паролем і захищаються системним сховищем ключів. Пароль можна й не зберігати, а вводити під час кожного входу.'],
      ['Чи працює він без інтернету?', 'Так. Редактор, підсвітка й піктограми вбудовані, і Sesway не потребує нічого, крім серверів, до яких ви підключаєтеся.'],
      ['Чому Windows і macOS попереджають про нього?', 'Sesway ще не підписаний сертифікатом і не нотаризований, тому система не впізнає видавця. Завантажуйте Sesway лише з sesway.com або зі сторінки Releases на GitHub.'],
      ['Чи працює він на Linux і macOS?', 'Так, як попередня версія: Linux на x86-64 і ARM64, macOS 13 і новіші на Apple Silicon та Intel. WSL і WinRM є тільки на Windows. RDP і VNC відкриваються у вкладці на кожній системі; на Linux і macOS RDP у вкладці новий, і окремий клієнт теж можна вибрати.'],
      ['Якими мовами він розмовляє?', 'Українською та англійською. Під час першого запуску Sesway бере мову системи, а змінити її можна в налаштуваннях.'],
    ],
  },
  footer: {
    about: 'Sesway — вільне програмне забезпечення під ліцензією GNU General Public License v3.0 або новішою.',
    links: [['Код', 'repo'], ['Релізи', 'releases'], ['Зміни', 'changelog'], ['Посібник', 'guide'], ['Повідомити про проблему', 'issues'], ['Безпека', 'security'], ['Політика підпису коду (Code signing policy)', 'signing'], ['Конфіденційність', 'privacy']],
  },
  notFound: { title: 'Сторінку не знайдено', text: 'За цією адресою нічого немає.', back: 'На головну' },
};
