# Sesway для Linux і macOS: план

Стан на грудень 2026. Мета: та сама програма на Windows, Linux і macOS з одним інтерфейсом і однією логікою, без окремої гілки коду для кожної системи.

## Підхід

Sesway вже поділено на дві частини:

- **Спільна частина (~5 000 рядків C# і весь інтерфейс).** Sesway.Core, Sesway.Ssh, Sesway.Tools, Sesway.Diagnostics, `Controller.cs`, `Transfers.cs`, `SessionCapture.cs` і папка `web/` (xterm.js, CodeMirror). Вона не залежить від Windows: CI давно запускає контролер на Linux і проходить інтерфейс у Chromium (`tests/UiHost`, `tests/ui.mjs`).
- **Оболонка системи (~1 700 рядків у `Sesway.App`).** Вікно, вебпереглядач, локальний термінал, шифрування, діалоги, RDP. Контролер бачить її лише через інтерфейс `IDesktop`.

Тому для кожної системи пишеться лише своя оболонка (`IDesktop` + вікно з вебпереглядачем), а все інше компілюється без змін. Переписування на Rust/Tauri або Electron не потрібне: воно не прискорить інтерфейс (той самий системний рушій сторінок), а проблему RDP не вирішує.

| | Windows | Linux | macOS |
|---|---|---|---|
| Вікно | WPF | GTK 4 (Gir.Core) | AppKit (.NET for macOS) |
| Сторінки | WebView2 (Chromium) | WebKitGTK 6 | WKWebView |
| Міст до інтерфейсу | `chrome.webview` | той самий API через скрипт-міст | той самий API через скрипт-міст |
| Локальний термінал | ConPTY | pseudo-terminal, `posix_spawn` | pseudo-terminal + помічник для керуючого терміналу |
| Захист даних | DPAPI | ключ у Secret Service (GNOME Keyring, KWallet) + AES-GCM | ключ у Keychain + AES-GCM |
| Біометрія | Windows Hello | — | Touch ID (LocalAuthentication) |
| RDP | вбудований клієнт Windows | FreeRDP або Remmina окремим вікном | Windows App (Microsoft) або FreeRDP окремим вікном |
| Політики | реєстр і `%ProgramData%` | `/etc/sesway/policy.json` | профіль конфігурації (MDM) або `/Library/Application Support/Sesway` |
| Пакет | MSI, ZIP | .deb, .tar.gz, apt (x64 і arm64; далі Flatpak) | .dmg з .app (x64 + arm64) |

Інтерфейс питає оболонку, що вона вміє (`platform`), і ховає те, чого немає: WSL, Windows Hello, захист від захоплення екрана, запуск PowerShell від адміністратора, оновлення MSI, вбудований RDP.

## Етап 1. Linux: основа (зроблено в цьому PR)

- Проєкт `src/Sesway.Linux`: вікно GTK 4 з WebKitGTK, власна схема `sesway://app/`, той самий список заборон, що й на Windows: жодної навігації за межі інтерфейсу, завантажень, дозволів, інструментів розробника, контекстного меню; повідомлення приймаються лише від головної сторінки; перевірка хешів файлів інтерфейсу під час запуску.
- Скрипт-міст дає інтерфейсу `window.chrome.webview`, тому `web/` не має окремих гілок для Linux. Заголовок вікна малює сама сторінка; перетягування й подвійний клік передаються GTK.
- Термінал PowerShell (pwsh) у pseudo-terminal, з правильними сигналами й керуючим терміналом.
- Ключ даних у системному сховищі ключів. Якщо сховища немає, ключ лежить у файлі з правами 0600, і журнал це фіксує. Якщо ключ був у сховищі, а сховище зникло, Sesway не створює новий ключ мовчки, а показує помилку.
- Блокування майстер-паролем (вікно GTK), простій за вводом у вікні Sesway.
- Діалоги файлів GTK, буфер обміну (секрет стирається через 20 с, під час блокування й виходу), сповіщення, лічильники з `/proc`, імпорт сесій PuTTY з `~/.putty/sessions`.
- `ssh-keygen` і `ssh-add` працюють у прихованому терміналі, а запити парольної фрази показуються діалогом Sesway.
- RDP відкривається у FreeRDP (`xfreerdp3`, `sdl-freerdp3`, `xfreerdp`) або Remmina через тимчасовий файл .rdp з правами 0600. Перевірку сертифіката в Sesway (`RdpCertificate.Inspect`) виконує спільний код.
- Пакети `.deb` і `.tar.gz`, ярлик меню і значок. Пакет .deb ставить профіль AppArmor (`userns`), бо Ubuntu 24.04 інакше не дає WebKitGTK запустити пісочницю bubblewrap. CI: збірка, автотест справжнього вікна під Xvfb зі справжнім сховищем ключів, встановлення .deb.

Вимоги етапу 1: x86-64, GTK 4.10+, WebKitGTK 6. Це Ubuntu 24.04+, Debian 13+, Fedora 39+, Arch, openSUSE Tumbleweed.

## Етап 2. Linux: довести до рівня Windows

1. ✅ Блокування разом із сеансом системи: сигнали `org.freedesktop.login1.Session.Lock`, `PrepareForSleep` і `ActiveChanged` від ScreenSaver (freedesktop, GNOME, MATE, Cinnamon). Ще не зроблено: системний простій через `org.gnome.Mutter.IdleMonitor` або `ext-idle-notify` на Wayland (зараз рахується простій лише у вікні Sesway).
2. ✅ Перетягування файлів у SFTP: GTK `DropTarget` над вебпереглядачем передає шляхи так само, як WebView2.
3. ✅ Профіль «Локальний термінал» з оболонкою користувача (`$SHELL`: bash, zsh, fish), бо на Linux PowerShell рідкість. pwsh лишається вибором у профілі. PowerShell через WinRM з Linux майже не працює (немає WSMan): для віддаленого PowerShell пропонувати SSH remoting.
4. ✅ Написи, що згадують Windows (`mstsc`, «порт Windows»), мають окремі тексти для Linux (ключ з суфіксом `.linux` у uk/en.json).
5. ✅ Менший пакет: часткове обрізання (trimming) бібліотек .NET у збірці CI (`-p:SeswayTrim=true`), 34 МБ замість 86 МБ, .deb 11 МБ замість 31 МБ. Автотест Linux запускається на обрізаній збірці і перевіряє також SSH і SFTP.
6. ✅ Репозиторій apt на sesway.com/apt (`apt install sesway`, оновлення разом із системою): `scripts/apt-repo.sh` і `pages.yml` збирають його з .deb двох останніх опублікованих релізів, підпис ключем із секрету `APT_SIGNING_KEY`. Пакет .deb сам додає цей репозиторій.
7. ✅ Збірка arm64 (.deb, .tar.gz, apt) на ARM-машинах GitHub Actions, з тим самим автотестом. AppImage вирішено не робити: на Ubuntu 24.04 йому заважає те саме обмеження AppArmor, що й пісочниці WebKitGTK, і потрібен libfuse2, якого там немає за замовчуванням. Для дистрибутивів без apt лишаються .tar.gz і згодом Flatpak (Flathub).
8. Ручна перевірка на GNOME (Wayland), KDE Plasma, Xfce (X11), HiDPI.

## Етап 3. macOS

1. Проєкт `src/Sesway.Mac` (`net10.0-macos`, офіційні прив'язки .NET до AppKit і WebKit). WKWebView з `WKURLSchemeHandler` для `sesway://`, `WKScriptMessageHandler` для моста, `WKNavigationDelegate` для заборон. Той самий скрипт-міст, що й на Linux.
2. Меню програми (Sesway, Правка, Вікно). Без меню «Правка» не працюють ⌘C/⌘V у WKWebView. Підписи клавіш в інтерфейсі: ⌘ замість Ctrl.
3. Термінал: на macOS `posix_spawn` не робить pseudo-terminal керуючим, тому потрібен маленький помічник (`setsid` + `TIOCSCTTY` + `exec`), зібраний у CI.
4. Ключ даних у Keychain (`kSecAttrAccessibleWhenUnlockedThisDeviceOnly`), Touch ID замість Windows Hello.
5. RDP: файл .rdp відкривається у Windows App від Microsoft (`open -a "Windows App"`), запасний варіант FreeRDP з Homebrew.
6. Пакет .dmg з універсальним .app (Intel і Apple Silicon), збірка й автотест на `macos-15` у GitHub Actions.
7. Gatekeeper: без облікового запису Apple Developer ($99 на рік) програму не можна нотаризувати. Тоді користувач відкриває її вперше через **Системні параметри → Приватність і безпека → Усе одно відкрити**. На Apple Silicon потрібен хоча б локальний (ad-hoc) підпис, він безплатний і робиться в CI.

## Етап 4. RDP усередині вкладки на Linux і macOS (окремий проєкт)

Вбудований клієнт є лише на Windows. Для інших систем найкращий кандидат — [IronRDP](https://github.com/Devolutions/IronRDP) від Devolutions (відкритий код, пакет `Devolutions.IronRdp` для .NET): екран малюється прямо на сторінці (canvas), тож немає проблеми з накладанням вікон, як була з сірим екраном на Windows. Обсяг: протокол, введення, буфер обміну, масштабування, NLA/CredSSP. Починати після етапів 2 і 3.

## Що залишається спільним і як не зламати Windows

- Будь-яка зміна `web/` перевіряється тими самими `tests/ui.mjs` у Chromium. Linux додатково запускає `tests/linux/Smoke.cs` у справжньому WebKitGTK.
- `IDesktop.Platform` за замовчуванням описує Windows, тож Windows-версія поводиться як раніше.
- Нові можливості спершу додаються у спільний код, а оболонки лише відповідають на запити `IDesktop`.

## Орієнтовні строки

| Етап | Обсяг |
|---|---|
| 1. Linux основа | зроблено |
| 2. Linux до рівня Windows | 1–2 тижні |
| 3. macOS | 2–3 тижні |
| 4. RDP у вкладці (IronRDP) | 3–6 тижнів |
