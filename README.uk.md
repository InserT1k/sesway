<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/brand/sesway-logo-dark.svg">
    <img src="docs/brand/sesway-logo-light.svg" alt="Sesway" width="360">
  </picture>
</p>

# Sesway

[English](README.md) · **Українська**

Sesway — консоль адміністратора для Windows, Linux і macOS. Профілі серверів зібрано в одному вікні, а сесії SSH, RDP і локального термінала відкриваються вкладками. Є вбудовані SFTP, менеджер ключів, сейф паролів та інструменти сервера.

**Сайт:** [sesway.com/uk](https://sesway.com/uk/) · **Завантажити:** [Releases](https://github.com/InserT1k/sesway/releases)

> **Стан: попередня версія.** Найповніша версія — для Windows. Linux і macOS — попередні версії з тим самим інтерфейсом і тими самими SSH, SFTP та інструментами сервера. Пакети поки без цифрового підпису, тому Windows SmartScreen і macOS Gatekeeper можуть показати попередження. Інтерфейс доступний українською та англійською, мову можна змінити в налаштуваннях.

![Головний екран Sesway](docs/screenshots/home.png)

## Можливості

- **Сесії у вкладках.** SSH з терміналом xterm-256color, локальний термінал, робочі столи RDP і VNC на кожній системі (RDP у вкладці на Linux і macOS поки попередня версія). На Windows також дистрибутиви WSL, PowerShell і віддалений PowerShell через WinRM. Дві вкладки можна поставити поруч або розкласти кілька терміналів сіткою. Профіль може підключатися через SSH bastion, і Sesway сам відкриває bastion, якщо його ще немає у вкладці.
- **VNC.** Екран сервера VNC (робочі столи Linux, «Спільний екран» macOS, TigerVNC, x11vnc) відкривається у вкладці, напряму або через SSH-профіль, який ховає нешифрований трафік VNC у SSH. Вкладка вписує віддалений екран у свій розмір або змінює розмір віддаленого столу, має Ctrl+Alt+Del і надсилання буфера обміну. Пароль VNC вводиться під час кожного підключення і не зберігається.
- **Перенесення серверів.** Імпорт із MobaXterm (`.mobaconf`, `.mxtsessions`, `MobaXterm.ini`), PuTTY, mRemoteNG (`confCons.xml`), Remote Desktop Connection Manager (`.rdg`), файлів `.rdp`, OpenSSH config (разом із `ProxyJump`) і `known_hosts`. Паролі не імпортуються, перенаправлення дисків і буфера лишається вимкненим.
- **Довіра до серверів.** Ключі хостів закріплюються за адресою й портом. Перше підключення просить підтвердити відбиток SHA-256, а змінений ключ потребує подвійного підтвердження. Сертифікати серверів RDP можна закріпити так само.
- **Сейф паролів.** Збережені паролі шифруються AES-256-GCM під майстер-паролем (PBKDF2-HMAC-SHA256, 600 000 ітерацій). Ключ даних захищає Windows DPAPI, сховище ключів Secret Service на Linux або Keychain на macOS. Вікно блокується вручну, разом із системою або після простою.
- **Файли.** Браузер SFTP із вибором кількох файлів, завантаженням цілих тек, чергою передач, перетягуванням із файлового менеджера (Windows і Linux), вирішенням конфліктів і вбудованим редактором CodeMirror для віддалених текстових файлів.
- **Інструменти сервера.** Монітор ресурсів, логи systemd і файлів, процеси, служби, Nginx, Docker, Kubernetes, тунелі до баз даних і огляд сесій із груповою діагностикою.
- **Аудит Linux.** 22 технічні перевірки за темами CIS Controls 8.0 (це не сертифікація), імпорт OSCAL XML і експорт JSON. Необов’язкове посилення SSH та UFW із таймером відкату, спершу для тестових машин.
- **Працює офлайн.** Редактор, підсвітка й піктограми працюють без інтернету. Телеметрії немає. Sesway підключається лише до серверів, які ви відкриваєте, завантажує каталог CIS на ваш запит і, якщо ви погодитеся під час першого запуску, робить один анонімний запит до списку релізів на GitHub, щоб дізнатися про нову версію. Архів діагностики створюється локально й нікуди не надсилається.
- **Для адміністраторів.** На Windows MSI для встановлення на всю машину, шаблони політик ADMX і посібник для закритих мереж; на Linux і macOS файл політик `policy.json`.

## Завантаження

Усе є на сторінці [Releases](https://github.com/InserT1k/sesway/releases). Пакети для Linux і macOS є там починаючи з 0.12.0, як попередні версії.

| Система | Пакет | Вимоги |
| --- | --- | --- |
| Windows | MSI, переносний ZIP | Windows 10 або 11 x64, збірка 19041 або новіша |
| Linux | репозиторії apt і dnf, `.deb`, `.rpm`, переносний `.tar.gz` (x86-64 і ARM64) | GTK 4.10+ і WebKitGTK 6: Ubuntu 24.04+, Debian 13+, Fedora 39+ |
| macOS | `.dmg`, одна програма для Apple Silicon та Intel | macOS 13 або новіша |

### Windows

- **MSI.** Встановлює Sesway для всіх користувачів. Потрібні права адміністратора.
- **Переносний ZIP.** Розпакуйте в нову теку й запустіть `Sesway.App.exe`.
- **`-system-webview2.zip`.** Менший ZIP, який використовує WebView2 Runtime, уже встановлений на ПК.

MSI і ZIP уже містять .NET і Microsoft Edge WebView2 Runtime, тож нічого більше встановлювати не треба.

До версії 0.11 застосунок називався HostDesk. Під час першого запуску Sesway переносить теки HostDesk з `%APPDATA%` та `%LOCALAPPDATA%` у теки Sesway, тому профілі, сейф паролів, ключі та довіра до серверів зберігаються. Перед цим закрийте попередню версію і збережіть копію цих тек.

### Linux

На Debian, Ubuntu та похідних встановіть Sesway з репозиторію apt, і далі він оновлюється разом із системою:

```sh
sudo curl -fsSLo /usr/share/keyrings/sesway-archive-keyring.gpg https://sesway.com/apt/sesway-archive-keyring.gpg
sudo curl -fsSLo /etc/apt/sources.list.d/sesway.sources https://sesway.com/apt/sesway.sources
sudo apt update && sudo apt install sesway
```

На Fedora встановіть Sesway з репозиторію dnf, і далі `sudo dnf upgrade` оновлює його разом з усім іншим:

```sh
sudo curl -fsSLo /etc/yum.repos.d/sesway.repo https://sesway.com/rpm/sesway.repo
sudo dnf install sesway
```

Обидва репозиторії підписані одним ключем, відбиток `5179 C9D8 5997 F2A3 2A0E  AB73 F692 E54B 1BC2 C0C5`; dnf покаже його один раз і спитає, чи імпортувати. Пакет `.deb` або `.rpm`, встановлений вручну (`sudo apt install ./sesway_ВЕРСІЯ_amd64.deb`, `sudo dnf install ./sesway-ВЕРСІЯ-1.x86_64.rpm`), додає той самий репозиторій. На інших дистрибутивах розпакуйте `.tar.gz` і запустіть `./sesway`.

RDP відкривається прямо у вкладці Sesway; FreeRDP або Remmina можна вибрати в профілі («Відкрити в окремому клієнті RDP»). Пакет .deb додає профіль AppArmor, без якого пісочниця WebKitGTK не запускається на Ubuntu 24.04; для переносного архіву там потрібен такий самий профіль (`packaging/linux/apparmor-sesway` зі своїм шляхом).

### macOS

Відкрийте `.dmg` і перетягніть Sesway у «Програми». Програму не нотаризовано в Apple, тож перший запуск буде заблоковано: відкрийте Системні параметри > Приватність і безпека й натисніть **Усе одно відкрити**. RDP відкривається прямо у вкладці Sesway (на справжньому Mac ще не перевірено); Windows App від Microsoft або FreeRDP можна вибрати в профілі.

## Політика підпису коду (Code signing policy)

Безкоштовний підпис коду надає [SignPath.io](https://about.signpath.io/), сертифікат від [SignPath Foundation](https://signpath.org/). Релізи поки не підписані: SignPath Foundation запропонувала подати заявку повторно, коли Sesway стане відомішим. Хто збирає, рецензує й схвалює підписані релізи, описано в [політиці підпису коду](CODE_SIGNING.md#політика-підпису-коду). Sesway нікуди не надсилає даних без вашого запиту, див. [політику конфіденційності](PRIVACY.md#політика-конфіденційності).

## Документація

- [Посібник користувача](docs/GUIDE.md): перші кроки, інструменти сервера, WSL і SFTP
- [Довідник адміністратора](docs/ADMIN-10.md), [розгортання в закритій мережі](docs/ADMIN.md) і [аудит Linux](docs/LINUX.md)
- [Linux і macOS: чим відрізняються від Windows і що далі](docs/CROSS-PLATFORM.md)
- [Журнал змін](CHANGELOG.md)

## Безпека

Не повідомляйте про вразливості в публічних issue. Як повідомити приватно, описано в [SECURITY.md](SECURITY.md).

## Участь у розробці

Звіти про помилки, ідеї та pull request вітаються. Спершу прочитайте [CONTRIBUTING.md](CONTRIBUTING.md), там же описано збірку з коду й тести. Issue та pull request можна писати українською або англійською.

## Ліцензія

Sesway поширюється за [GNU General Public License v3.0 або новішою](LICENSE) (SPDX: `GPL-3.0-or-later`). Програмою можна вільно користуватися, змінювати й поширювати її. Хто поширює змінену версію, має відкрити її код на тих самих умовах.

Сторонні компоненти мають власні ліцензії, сумісні з GPL 3.0. Їх перелік і тексти наведено в [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Windows-пакети містять Microsoft Edge WebView2 Runtime, який не є вільним програмним забезпеченням. Тому до GPL додано такий виняток:

> Additional permission under GNU GPL version 3 section 7: If you modify this Program, or any covered work, by linking or combining it with the Microsoft Edge WebView2 Runtime (or a modified version of that library), containing parts covered by the terms of the Microsoft Edge WebView2 Runtime license, the licensors of this Program grant you additional permission to convey the resulting work. Corresponding Source for a non-source form of such a combination shall not include the source code for the parts of the Microsoft Edge WebView2 Runtime used as well as that of the covered work.
