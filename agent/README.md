# Ґрунт Сканер — локальний агент

Програма на комп'ютері користувача, через яку сайт Ґрунту сканує документи: HTTP API на
`127.0.0.1:47380`, сканування через [NAPS2.Sdk](https://github.com/cyanfish/naps2)
(WIA, TWAIN, ESCL). Агент — лише для Windows. Діалог на сайті — `../desk/ScannerDialog.vue`,
план і контракт — `../PLAN.md`.

## Структура

| Проєкт | TFM | Що це |
|--------|-----|-------|
| `src/GruntScan.Agent.Core` | `net48`, `net10.0` | власний HTTP/1.1-сервер на `127.0.0.1`, перевірки Host/Origin, спарювання, токени, NAPS2 (бібліотеку зображень дає оболонка) |
| `src/GruntScan.Agent.Windows` | `net48` | трей, вікно коду спарювання, автозапуск (`HKCU\…\Run`), TWAIN 32-біт, зображення через GDI+ |
| `src/Shared/Polyfills.cs` | — | типи компілятора (`init`, `required`), яких немає в .NET Framework |
| `tests/GruntScan.Agent.Tests` | `net48`+`net10.0` (Windows), `net10.0` (Linux) | xUnit: API і HTTP-сервер наживо на вільному порту; справжнє сканування через SANE `test` (Linux) |
| `installer` | Inno Setup | `GruntScanAgent.iss` — інсталятор |

**Чому .NET Framework 4.8:** він є в кожній Windows 10 (з 1903) і 11 — користувачу нічого не треба
ставити (раніше агент на .NET 10 вимагав .NET Desktop Runtime і ASP.NET Core Runtime). Тому й без
ASP.NET Core: HTTP-сервер свій (`Http/LoopbackHttpServer.cs`). `net10.0` у Core — лише для тестів зі
SANE на Linux; відмінності API двох рантаймів зібрано в `Compat.cs`.

## Збірка — лише GitHub Actions

Агент **не збирається на сервері** (там немає .NET SDK): усе робить `.github/workflows/agent.yml` на
кожен push/PR, що зачіпає `agent/`:

| Job | Runner | Що робить |
|-----|--------|-----------|
| `windows` | `windows-latest` | тести (`net48` — те, що поставляється, і `net10.0`), `dotnet publish` → `out/agent`, Inno Setup → артефакт `GruntScanAgent-setup` |
| `sane` | `ubuntu-latest` | `libsane1` + тести `Category=Sane`: справжнє сканування через віртуальний сканер SANE `test` (`tests/…/sane/dll.conf`, `SANE_CONFIG_DIR` — через згенерований runsettings) |
| `release` | `ubuntu-latest` | лише на тег `agent-v*`, після обох: GitHub Release з інсталятором |

Інсталятор для перевірки — артефакт прогону (Actions → прогін → Artifacts).

Конфіг агента — `%APPDATA%\Grunt\ScanAgent\config.json`: `port` і спарені сайти з SHA-256 токенів
(самі токени не зберігаються). Автозапуск для всіх користувачів —
`HKLM\Software\Microsoft\Windows\CurrentVersion\Run\GruntScanAgent` (ставить інсталятор; тоді пункт
у треї лише показує стан). Без нього агент при першому запуску вмикає автозапуск собі в `HKCU`.

Меню трею: версія й порт, «Підключені сайти…» (від'єднати сайт), «Перевірити сканери…» (що знайшов
кожен драйвер — WIA, TWAIN, мережа eSCL — і його помилка; пошук до 15 с), «Запускати разом з Windows», «Вийти».

Не single-file: NAPS2.Sdk — LGPL-2.1+, його DLL мають лишатися замінними.

## Інсталятор (Inno Setup)

Збирає CI (`ISCC /DAppVersion=<версія> installer\GruntScanAgent.iss` після `publish`). Розгортання:

```powershell
GruntScanAgent-0.1.0-x64.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART   # тихо, для всіх (Intune, PDQ, скрипт GPO)
GruntScanAgent-0.1.0-x64.exe /CURRENTUSER                               # лише для себе, без адміна
```

Inno Setup 6.4+ або 7 (CI бере 7.1.1 з перевіркою SHA-256). Що робить інсталятор:

- два режими (питає сам Inno Setup): **для всіх** (адмін) — `C:\Program Files\Grunt\ScanAgent`,
  автозапуск у `HKLM`; **лише для мене** (без адміна) — `%LOCALAPPDATA%\Programs\Grunt\ScanAgent`,
  автозапуск у `HKCU` (трей його вмикає/вимикає). Оновлення — поверх, у тому ж режимі; DLL попередньої
  версії прибираються;
- якщо є обидві копії (спершу «лише для мене», потім IT — «для всіх»), копія з профілю запускає
  машинну й виходить;
- перевіряє .NET Framework 4.8 (`Release` ≥ 528040) — його немає лише в Windows 10, старшій за 1903
  і без оновлень; тоді каже, що робити; тихо — код виходу 1;
- ярлик у меню «Пуск»;
- перед оновленням/видаленням зупиняє агент у всіх сесіях (`taskkill` — спершу WM_CLOSE, далі `/F`);
- встановлений вручну — пропонує одразу запустити агент; тихо — агент стартує при вході.

Не MSI: через GPO «Software installation» не розгорнути — лише скриптом запуску або Intune (Win32 app).

**Випуск агента:** `<Version>` у `Directory.Build.props` → коміт → тег `agent-v<версія>` (напр.
`git tag agent-v0.1.0 && git push origin agent-v0.1.0`). CI перевіряє, що тег збігається з `<Version>`,
і створює GitHub Release з `GruntScanAgent-<версія>-x64.exe` (не «latest» — той для релізів застосунку).
Посилання на файл релізу — у «Налаштуваннях сканування» (`installer_url`), разом із `min_agent_version`.
Ліцензія Inno Setup дозволяє будь-яке використання; комерційну ліцензію автори *просять* (не вимагають)
лише в прибуткових організацій з доходом понад $5000.

## Безпека

- Слухає лише `127.0.0.1` (на Windows — `ExclusiveAddressUse`: порт не перехопить процес іншого
  користувача); `Host` має бути `127.0.0.1|localhost|[::1]:<порт>` — захист від DNS rebinding.
- `GET /status`, `POST /pair`, `POST /pair/confirm` — відкриті; решта — лише спарений `Origin`
  зі своїм `Authorization: Bearer`. Чужий сайт відсікається вже на preflight.
- Спарювання: 6-значний код у вікні агента, 2 хвилини, 5 спроб; одне очікування на сайт, до 3 разом.
- HTTP-сервер: заголовки ≤ 16 КБ (≤ 100), тіло ≤ 64 КБ (`Content-Length` або `chunked`; обидва разом —
  400), увесь запит — за 30 с, до 64 з'єднань; на будь-яку помилку розбору — відповідь і закриття з'єднання.

## Ліцензія

Агент відкритий. NAPS2.Sdk — LGPL-2.1+; SkiaSharp (лише тести на Linux) — MIT.
