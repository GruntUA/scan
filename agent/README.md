# Ґрунт Сканер — локальний агент

Програма на комп'ютері користувача, через яку сайт Ґрунту сканує документи: HTTP API на
`127.0.0.1:47380`, сканування через [NAPS2.Sdk](https://github.com/cyanfish/naps2)
(WIA, TWAIN, ESCL). Агент — лише для Windows; Linux — середовище розробки (SANE `test`). Діалог на сайті — `../desk/ScannerDialog.vue`,
план і контракт — `../PLAN.md`.

## Структура

| Проєкт | TFM | Що це |
|--------|-----|-------|
| `src/GruntScan.Agent.Core` | `net10.0` | HTTP API, перевірки Host/Origin, спарювання, токени, NAPS2 (бібліотеку зображень дає оболонка) |
| `src/GruntScan.Agent.Windows` | `net10.0-windows` | трей, вікно коду спарювання, автозапуск (`HKCU\…\Run`), TWAIN 32-біт, зображення через GDI+ |
| `src/GruntScan.Agent.Headless` | `net10.0` | агент у терміналі для розробки на Linux (Skia); не поставляється |
| `tests/GruntScan.Agent.Tests` | `net10.0` | xUnit: API на TestServer, справжнє сканування через SANE `test` |
| `installer` | Inno Setup | `GruntScanAgent.iss` — інсталятор на всю машину (збирається лише на Windows) |

## Розробка (Linux)

```bash
export DOTNET_CLI_TELEMETRY_OPTOUT=1
cd apps/scan/agent
~/.dotnet/dotnet build            # збирає й Windows-оболонку (EnableWindowsTargeting)
~/.dotnet/dotnet test             # SANE_CONFIG_DIR тести ставлять самі (sane/dll.conf = test)

# Агент у терміналі з віртуальним сканером; код спарювання друкується тут
SANE_CONFIG_DIR=~/.config/sane: ~/.dotnet/dotnet run --project src/GruntScan.Agent.Headless -- --memory
```

`--memory` — не писати конфіг; без нього — `~/.config/grunt-scan-agent/config.json`
(Windows: `%APPDATA%\Grunt\ScanAgent\config.json`). У конфігу — `port` і спарені сайти
з SHA-256 токенів (самі токени не зберігаються).

## Збірка для Windows

```bash
~/.dotnet/dotnet publish src/GruntScan.Agent.Windows -c Release -r win-x64 --self-contained false -o out/win-x64
```

Framework-dependent (~11 МБ стиснуто): агент ставить IT з правами адміністратора, на машині
потрібні .NET Desktop Runtime 10 і ASP.NET Core Runtime 10 (x64). Автозапуск для всіх користувачів —
`HKLM\Software\Microsoft\Windows\CurrentVersion\Run\GruntScanAgent` (ставить інсталятор; тоді пункт
у треї лише показує стан). Без нього агент при першому запуску вмикає автозапуск собі в `HKCU`.

Не single-file: NAPS2.Sdk — LGPL-2.1+, його DLL мають лишатися замінними.

## Інсталятор (Inno Setup)

```powershell
dotnet publish src/GruntScan.Agent.Windows -c Release -r win-x64 --self-contained false -p:DebugType=none -o out/win-x64
iscc /DAppVersion=0.1.0 installer\GruntScanAgent.iss     # → installer\Output\GruntScanAgent-0.1.0-x64.exe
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
- не встановлюється без .NET Desktop Runtime 10 і ASP.NET Core Runtime 10 (x64) — каже, що поставити
  (без адміна — що це до IT: рантайми ставляться лише на всю машину); тихо — код виходу 1;
- ярлик у меню «Пуск»;
- перед оновленням/видаленням зупиняє агент у всіх сесіях (`taskkill` — спершу WM_CLOSE, далі `/F`);
- встановлений вручну — пропонує одразу запустити агент; тихо — агент стартує при вході.

Не MSI: через GPO «Software installation» не розгорнути — лише скриптом запуску або Intune (Win32 app).
CI: `.github/workflows/agent.yml` (`windows-latest`, артефакт `GruntScanAgent-setup`). На Linux не збирається.

**Випуск агента:** `<Version>` у `Directory.Build.props` → коміт → тег `agent-v<версія>` (напр.
`git tag agent-v0.1.0 && git push origin agent-v0.1.0`). CI перевіряє, що тег збігається з `<Version>`,
і створює GitHub Release з `GruntScanAgent-<версія>-x64.exe` (не «latest» — той для релізів застосунку).
Посилання на файл релізу — у «Налаштуваннях сканування» (`installer_url`), разом із `min_agent_version`.
Ліцензія Inno Setup дозволяє будь-яке використання; комерційну ліцензію автори *просять* (не вимагають)
лише в прибуткових організацій з доходом понад $5000.

## Безпека

- Слухає лише `127.0.0.1`; `Host` має бути `127.0.0.1|localhost|[::1]:<порт>` — захист від DNS rebinding.
- `GET /status`, `POST /pair`, `POST /pair/confirm` — відкриті; решта — лише спарений `Origin`
  зі своїм `Authorization: Bearer`. Чужий сайт відсікається вже на preflight.
- Спарювання: 6-значний код у вікні агента, 2 хвилини, 5 спроб; одне очікування на сайт, до 3 разом.

## Ліцензія

Агент відкритий. NAPS2.Sdk — LGPL-2.1+; SkiaSharp (лише розробка) — MIT.
