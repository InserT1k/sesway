# Privacy policy

**English** · [Українська](#політика-конфіденційності)

This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

Sesway has no telemetry, no analytics and no accounts. It makes network connections only in these cases:

- **Servers you open.** SSH, SFTP, WinRM, RDP and database tunnel connections go only to the addresses in your profiles, and through the bastion hosts you chose.
- **New version check (optional).** On first start Sesway asks whether to check for new versions. Only if you agree, at each start it sends one request to `api.github.com` to read the latest public Sesway release. The request carries no personal data, only the `Sesway` user agent; GitHub sees your IP address as with any web request. You can turn it off in Settings, and administrators can disable it with the `DisableUpdates` policy.
- **CIS Controls catalogue (on request).** When you press the download button in the Linux audit view, Sesway downloads the catalogue file from `raw.githubusercontent.com`.
- **Links you click.** Links to documentation or a release page open in your web browser.

Profiles, the password vault, keys, trusted hosts, logs and settings are stored only on your computer: in `%APPDATA%\Sesway` and `%LOCALAPPDATA%\Sesway` on Windows, `~/.config/sesway` and `~/.local/share/sesway` on Linux, and `~/Library/Application Support/Sesway` on macOS. The diagnostics archive is created locally and is never uploaded.

## Third-party components

- **Microsoft Edge WebView2 Runtime** draws the Sesway window. Sesway loads only its own local files in it. The runtime is covered by the [Microsoft Privacy Statement](https://www.microsoft.com/privacy/privacystatement) and follows your Windows diagnostic data settings.
- **Windows Remote Desktop client** (part of Windows) is used for embedded RDP sessions and is covered by the same Microsoft statement.
- **On Linux and macOS** the window is drawn by the system's WebKitGTK or WKWebView, and RDP opens in a separate client you install yourself (FreeRDP, Remmina or Microsoft's Windows App), covered by its own policy.
- GitHub's handling of requests is described in the [GitHub Privacy Statement](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement).

---

# Політика конфіденційності

Програма не передає жодної інформації в інші мережеві системи, якщо цього прямо не запросив користувач або людина, яка її встановлює чи керує нею.

У Sesway немає телеметрії, аналітики й облікових записів. Мережеві з’єднання бувають лише в таких випадках:

- **Сервери, які ви відкриваєте.** З’єднання SSH, SFTP, WinRM, RDP і тунелі БД ідуть лише на адреси з ваших профілів і через вибрані вами bastion.
- **Перевірка нових версій (за бажанням).** Під час першого запуску Sesway питає, чи перевіряти нові версії. Лише якщо ви погодитеся, під час кожного запуску програма надсилає один запит на `api.github.com`, щоб прочитати останній відкритий реліз Sesway. Запит не містить особистих даних, лише user agent `Sesway`; GitHub бачить вашу IP-адресу, як і за будь-якого вебзапиту. Перевірку можна вимкнути в налаштуваннях, а адміністратор може вимкнути її політикою `DisableUpdates`.
- **Каталог CIS Controls (на запит).** Коли ви натискаєте кнопку завантаження в аудиті Linux, Sesway завантажує файл каталогу з `raw.githubusercontent.com`.
- **Посилання, які ви відкриваєте.** Посилання на документацію чи сторінку релізу відкриваються у вашому браузері.

Профілі, сейф паролів, ключі, довірені сервери, журнали й налаштування зберігаються лише на вашому комп’ютері: у `%APPDATA%\Sesway` і `%LOCALAPPDATA%\Sesway` на Windows, `~/.config/sesway` і `~/.local/share/sesway` на Linux та `~/Library/Application Support/Sesway` на macOS. Архів діагностики створюється локально й нікуди не надсилається.

## Сторонні компоненти

- **Microsoft Edge WebView2 Runtime** малює вікно Sesway. Sesway завантажує в нього лише власні локальні файли. На runtime поширюється [Заява Microsoft про конфіденційність](https://www.microsoft.com/privacy/privacystatement), і він дотримується ваших налаштувань діагностичних даних Windows.
- **Клієнт віддаленого робочого стола Windows** (частина Windows) використовується для вбудованого RDP, на нього поширюється та сама заява Microsoft.
- **На Linux і macOS** вікно малює системний WebKitGTK або WKWebView, а RDP відкривається в окремому клієнті, який ви встановлюєте самі (FreeRDP, Remmina або Windows App від Microsoft), з його власною політикою.
- Як GitHub обробляє запити, описано в [Заяві GitHub про конфіденційність](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement).
