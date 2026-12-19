# Code signing policy

**English** · [Українська](#політика-підпису-коду)

Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

> **Status:** releases are **not signed** yet, so Windows SmartScreen may warn you. SignPath Foundation reviewed Sesway in December 2026 and asked us to reapply once the project is more widely known, which we plan to do. This page will say when signed releases start.

## What is signed

- Only files built from the source code in this repository: `Sesway.App.exe` and the Sesway MSI installer.
- They are built by the public [GitHub Actions workflow](.github/workflows/build.yml) from a `vMAJOR.MINOR.PATCH` tag. Nothing built on a personal computer is signed.
- Third-party files shipped in the packages, such as the Microsoft Edge WebView2 Runtime and the .NET/WPF native libraries, are not signed with the Sesway certificate. They keep their original publisher's signatures.
- Signed files carry the product name `Sesway` and the release version.
- Every signing request is approved by hand by an approver listed below.

## Team roles

Sesway is maintained by one person.

- Committers and reviewers: [InserT1k](https://github.com/InserT1k)
- Approvers: [InserT1k](https://github.com/InserT1k)

Committers can change the source code without additional review. Every pull request from anyone else is reviewed by a committer before it is merged, with special attention to build scripts and CI configuration. All team members use multi-factor authentication for GitHub and SignPath.

## Privacy policy

This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it. See [PRIVACY.md](PRIVACY.md) for the details.

## Reporting a problem

If you believe a signed Sesway file does something it should not, report it privately as described in [SECURITY.md](SECURITY.md). You can also write to SignPath at support@signpath.io.

---

# Політика підпису коду

Безкоштовний підпис коду надає [SignPath.io](https://about.signpath.io/), сертифікат від [SignPath Foundation](https://signpath.org/).

> **Стан:** релізи поки **не підписані**, тому Windows SmartScreen може показувати попередження. SignPath Foundation розглянула Sesway у грудні 2026 і запропонувала подати заявку повторно, коли проєкт стане відомішим. Ми так і зробимо. Коли з’являться підписані релізи, тут буде про це сказано.

## Що підписується

- Лише файли, зібрані з вихідного коду цього репозиторію: `Sesway.App.exe` та інсталятор MSI.
- Їх збирає відкритий [workflow GitHub Actions](.github/workflows/build.yml) з тегу `vMAJOR.MINOR.PATCH`. Збірки з особистого комп’ютера не підписуються.
- Сторонні файли в пакетах, як-от Microsoft Edge WebView2 Runtime і нативні бібліотеки .NET/WPF, сертифікатом Sesway не підписуються. Вони мають власні підписи видавця.
- Підписані файли мають назву продукту `Sesway` і версію релізу.
- Кожен запит на підпис вручну схвалює затверджувач із переліку нижче.

## Ролі в команді

Sesway підтримує одна людина.

- Автори змін і рецензенти: [InserT1k](https://github.com/InserT1k)
- Затверджувачі підпису: [InserT1k](https://github.com/InserT1k)

Автори змін можуть змінювати код без додаткового рецензування. Кожен pull request від інших людей рецензує автор змін перед злиттям, з окремою увагою до скриптів збирання та налаштувань CI. Усі учасники команди використовують двофакторну автентифікацію в GitHub і SignPath.

## Конфіденційність

Програма не передає жодної інформації в інші мережеві системи, якщо цього прямо не запросив користувач або людина, яка її встановлює чи керує нею. Подробиці в [PRIVACY.md](PRIVACY.md).

## Повідомити про проблему

Якщо вважаєте, що підписаний файл Sesway робить те, чого не повинен, повідомте приватно, як описано в [SECURITY.md](SECURITY.md). Також можна написати SignPath на support@signpath.io.
