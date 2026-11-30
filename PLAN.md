# Сканування — план

Живий план. Оновлюється після кожного кроку: що зроблено, що далі, які рішення прийняті.
Новий чат з Claude починає звідси.

**Мета:** користувач на формі документа натискає «Зі сканера» (у полі-вкладенні, у
«Файлах» документа, у «Мої файли») — сканер на його комп'ютері сканує, сторінки
переглядаються, і результат (PDF або JPEG) лягає в документ так само, як завантажений
з диска файл.
**Принцип:** ядро про сканування не знає нічого — воно дає лише точку розширення
`file_sources` (IDEAS 6.34). Усе про сканер — тут і в локальному агенті.

Оновлено: 2026-11-30 (агент на .NET Framework 4.8, репо публічне)

---

## Де ми зараз

- Код: `apps/scan` у bench `~/my-site`, git локальний, лише коміт CLI
  («Initial commit (grunt create-app)»). GitHub-репозиторію ще немає — створює власник.
- **30.11: агент переведено на .NET Framework 4.8** (не закомічено): .NET 10 вимагав від користувача
  .NET Desktop Runtime і ASP.NET Core Runtime — інсталятор зупинявся з попередженням. 4.8 є в Windows 10/11.
  Kestrel замінено власним HTTP/1.1-сервером; 79 тестів net10 зелені, net48-тести компілюються
  (запуск — CI на Windows). Далі — CI-збірка й перевірка інсталятора на Windows (див. етап 2).
- **30.11: збірка агента — лише GitHub Actions** (власник): на сервері прибрано .NET SDK і кеші NuGet,
  проєкт Headless видалено; job-и `windows` (тести net48+net10, інсталятор) і `sane` (ubuntu, `libsane1`,
  справжнє сканування віртуальним сканером).
  Репо — **GruntUA/scan, публічне** (локальний `origin` ще вказує на rareMaxim/scan — GitHub перенаправляє).
- Агент — `agent/` (net48 + net10 для розробки): ядро, оболонка Windows і тести готові; етап 3 (діалог зі сканером)
  готовий і перевірений наживо; інсталятор Inno Setup (`agent/installer/`) і CI написано; усе не закомічено.
  Далі — GitHub-репо (власник) → перша збірка інсталятора в CI, перевірка на Windows з реальним
  сканером; Grunt#305 (Tailwind) злито. Випуск ядра поки відкладено (власник, 29.11); репо поки приватне, згодом публічне.
- Каркас — **лише командами `grunt`**; чого CLI не вміє — спершу виправляється ядро
  (IDEAS 9.6), потім застосунок.
- `required_grunt = ">=0.26.1.dev0"` — тимчасово: точка `file_sources` у develop
  (Grunt 35ade952), ще не випущена. Після випуску ядра — справжня версія.
- Автор у pyproject — з `git config` («Taras»), так і лишаємо.

## Точка розширення ядра (вже є)

- `apps/scan/file_sources/scanner.ts` — у **корені репо застосунку**, не в Python-пакеті
  (glob ядра `@apps/*/file_sources/*.ts`). Default export — `defineFileSource({...})`.
- Компонент діалогу отримує `FileSourceProps` = `{imageOnly, multiple, doctype, docId}`,
  видає `files: File[]` або `cancel`. Завантажує файли хост (та сама тека, той самий
  документ, ті самі перевірки) — джерело їх лише створює.
- `available(ctx)` — ховати на телефонах; `wide: true` — широкий діалог (мініатюри).
- Джерело показується лише на сайтах, де застосунок встановлено (`apps` з whoami).
- `label` — message id; пишемо українською прямо, як esign (переклад не потрібен).

## Архітектура

```
Браузер (сайт Ґрунту)                    ПК користувача
┌────────────────────────┐   HTTP     ┌──────────────────────────────┐
│ file_sources/scanner.ts│──────────▶ │ Агент «Ґрунт Сканер»         │
│ desk/ScannerDialog.vue    │ 127.0.0.1  │ (.NET Fx 4.8, трей, автозапуск)│
│  ↳ scan.api.client_    │  :<порт>   │  NAPS2.Sdk → WIA/TWAIN/ESCL  │
│    settings (порт,     │            │  рідне вікно драйвера         │
│    інсталятор, мін.    │            └──────────────────────────────┘
│    версія агента)      │
└────────────────────────┘
       │ File[] → хост завантажує як звичайний файл
       ▼
  Сервер Ґрунту (scan: ScanSettings, api.py)
```

Сервер у самому скануванні не бере участі: байти йдуть агент → браузер → звичайне
завантаження ядра. Сервер дає лише налаштування.

## Агент (`apps/scan/agent/`, Windows першим)

Код агента — у цьому ж репозиторії, тека `agent/` (рішення власника 29.11): контракт
діалог ↔ агент змінюється в одному коміті. У Python-wheel не потрапляє (`packages = ["scan"]`).
Як збирати й запускати — `agent/README.md`.

**Чому програма, а не служба:** `ScanOptions.UseNativeUI` + `DialogParent` (hwnd)
показують рідне вікно драйвера — це можливо лише в сесії користувача. Служба Windows
живе в сесії 0 без UI. Тож агент — програма в треї, автозапуск через `HKCU\…\Run`.

**Стек:**
- NAPS2.Sdk 1.6.1 (LGPL-2.1+; сам застосунок NAPS2 — GPL, його не беремо). Агент — .NET Framework 4.8
  (є у Windows 10 1903+/11; NAPS2 має збірки `net462`), розробка й тести на Linux — .NET 10.
- Не публікувати single-file: LGPL вимагає, щоб DLL можна було замінити (або тримати
  агент відкритим — рішення власника).
- TWAIN на Windows — 32-біт: `NAPS2.Sdk.Worker.Win32` + `scanningContext.SetUpWin32Worker()`.
  Типовий драйвер — WIA; ESCL — мережеві (інколи USB) сканери.

**HTTP API** на `127.0.0.1:<порт>` (порт — з налаштувань сайту, типово фіксований):

| Метод | Шлях | Доступ | Що робить |
|-------|------|--------|-----------|
| GET | `/status` | відкритий | версія агента, `paired` для цього Origin |
| POST | `/pair` | відкритий | починає спарювання: агент показує код у своєму вікні |
| POST | `/pair/confirm` | відкритий | код від користувача → токен для Origin |
| DELETE | `/pair` | токен | забути цей Origin |
| GET | `/devices[?timeout=N]` | токен | сканери `[{driver, id, name}]`; кожен драйвер шукає 6 с або `N` (1–30) — «Шукати ще раз» на сайті просить 15 с для мережевих (eSCL) |
| GET | `/devices/caps?driver=&id=` | токен | `{sources, dpi, colors}` пристрою |
| POST | `/scans` | токен | `{driver, device_id, source, dpi, color, native_ui}` → 202 `{id}`; зайнято → 409 |
| GET | `/scans/{id}` | токен | `{id, state: scanning\|ready\|failed\|cancelled, pages, error}` |
| POST | `/scans/{id}/pages` | токен | ще прохід у ту саму задачу («Ще сторінку»), тіло — необов'язкові зміни параметрів |
| GET | `/scans/{id}/pages/{n}/thumb` | токен | мініатюра сторінки |
| DELETE | `/scans/{id}/pages/{n}` | токен | прибрати сторінку |
| GET | `/scans/{id}/result?format=pdf\|jpeg[&page=n]` | токен | PDF усіх сторінок або JPEG сторінки `n` (для `imageOnly`) |
| DELETE | `/scans/{id}` | токен | скасувати / прибрати |

Слова API: `source` — `auto|flatbed|feeder|duplex`, `color` — `color|gray|bw`, `driver` —
`wia|twain|escl|sane|apple`, `dpi` 50–1200; сторінки нумеруються з 1. Помилки — `text/plain`
українською (діалог показує текст як є). Одна задача сканує за раз; задачі сайту бачить лише
він; до 5 задач на сайт; непотрібні зникають через 30 хв.

**Безпека:**
- Перевірка `Host` (лише `127.0.0.1:<порт>` / `localhost:<порт>`) — від DNS rebinding.
- Перевірка `Origin`: робочі запити — лише від спарених origin.
- Спарювання: `POST /pair` → агент показує код у своєму вікні → користувач вводить код
  у діалозі сайту → токен для origin (у `localStorage` браузера і в конфігу агента).
- Запити з `Authorization: Bearer` — не-simple → preflight; чужий origin відсікається
  на preflight.

**Chrome 142+ Local Network Access:** публічний сайт → `127.0.0.1` потребує дозволу
`loopback-network`. Запит дозволу — лише з жесту користувача (кнопка в діалозі); стан —
через `navigator.permissions.query`; при `denied` — інструкція, як увімкнути. На старі
PNA-preflight заголовки не покладаємося.

## Модель даних і сервер

- **`ScanSettings`** (singleton, «Налаштування сканування»):
  - `agent_port` (Int, типово фіксований порт агента);
  - `installer_url` (Data) — посилання «Завантажити агент»;
  - `min_agent_version` (Data) — старіший агент → «Оновіть агент»;
  - `default_dpi` (Select 150/200/300), `default_color` (Select Кольоровий/Сірий/ЧБ).
- `scan/settings.py` — значення з `DEFAULTS`, поки singleton не збережено (як idoc/esign).
- `scan/api.py` — `@whitelist()` `client_settings()` для фронтенду (порт, інсталятор,
  мін. версія, типові параметри) — будь-якому користувачу з сесією.

## Фронтенд

- `file_sources/scanner.ts` — `label: 'Зі сканера'`, `icon: ScanLine`, `wide: true`,
  `available` — не телефон/планшет.
- `desk/ScannerDialog.vue` — стани: «агент не знайдено» (посилання на інсталятор) →
  «дозвіл браузера» (LNA) → «спарювання» (поле коду) → «сканування» (пристрій,
  параметри, мініатюри, «Ще сторінку», видалити сторінку) → `files`.
- `desk/agentClient.ts` — HTTP-клієнт агента (токен у `localStorage` за origin сайту).
- `tsconfig.json` — як в esign (`@/` і `node_modules` ядра) для редактора й vue-tsc.

## Етапи

### 0. Каркас (лише CLI) — ✅ (29.11, не закомічено)
- [x] Прогалини CLI (IDEAS 9.6, гілка `feat/app-create-flags`, не закомічено):
  `grunt doctype scaffold --singleton --label --field`, `grunt app add frontend|api|file-source`;
  попутно виправлено шаблон `hooks.py` (невикористаний `Any`, хибний `grunt.core.hooks`).
- [x] Каркас scan цими командами:
  ```bash
  grunt doctype scaffold ScanSettings --app scan --singleton --label "Налаштування сканування" \
    --field "agent_port:Int:Порт агента" --field "installer_url:Data:Посилання на інсталятор агента" \
    --field "min_agent_version:Data:Мінімальна версія агента" \
    --field "default_dpi:Select:Роздільність за замовчуванням" \
    --field "default_color:Select:Колір за замовчуванням"
  grunt app add api --app scan
  grunt app add file-source scanner --app scan --label "Зі сканера" --icon scan-line --wide
  ```
  (`app add file-source` сам поставив `tsconfig.json` і прибрав `jsconfig.json`.)
  ruff, pyright, vue-tsc — чисто.
- [x] Встановлено на dev2 (29.11): таблиця, меню, singleton засіяно типовими. Сервер з `--reload` не стежить за новою текою scan — до перезапуску `grunt serve` зміни в `scan/` не підхоплюються самі.

### 1. Сервер і діалог без агента — ✅ (29.11, не закомічено)
- [x] `ScanSettings`: секції «Агент» / «Типові параметри», options Select (150/200/300;
  Кольоровий/Сірий/Чорно-білий), default-и (порт **47380**), описи, права System Manager; пункт меню «Налаштування сканування».
- [x] `scan/settings.py` — default-и з JSON, збережене поверх, поганий порт → типовий.
- [x] `scan.api.client_settings` (замість прикладу `ping`).
- [x] `available` у `scanner.ts` — не телефон/планшет.
- [x] `desk/agentClient.ts` — `clientSettings`, `loopbackPermission`, `versionAtLeast`, клас
  `Agent` (`status` з тайм-аутом 2 с, `startPairing`, `confirmPairing` → токен у
  localStorage `scan.agentToken`, `unpair`).
- [x] `desk/ScannerDialog.vue` — стани: завантаження → «Підключитися» (LNA `prompt`, запит із
  кнопки) / «заборонено» (інструкція) → «агент не знайдено» (інсталятор) → «оновіть агент»
  → спарювання (6 цифр, InputOTP) → «підключено» (заглушка до етапу 3, «Від’єднати»).
- [x] pytest 3 (`tests/test_settings.py`); ruff, pyright, vue-tsc чисто; Vite на dev2 компілює.
- [x] vitest станів діалогу — `desk/ScannerDialog.spec.ts`, `desk/agentClient.spec.ts` (PR #1, 30.11).

**Контракт з агентом, який діалог уже передбачає** (агент має відповідати саме так):
- `GET /status` (з `Authorization`, якщо токен є) → `{version, paired}`; `paired` — токен дійсний
  для цього `Origin`. Агент має відповідати на preflight для спарених origin і для `/status`, `/pair*`.
- `POST /pair` → `{pairing_id}`; агент показує 6-значний код.
- `POST /pair/confirm` `{pairing_id, code}` → `{token}`; невірний код → 4xx.
- `DELETE /pair` → 204.

### 2. Агент MVP (`agent/`, Windows) — ядро й оболонка готові (29.11, не закомічено)
- [x] Структура `agent/`: `GruntScan.Agent.Core` (`net10.0`, ASP.NET Core Kestrel), `.Windows`
  (`net10.0-windows`, WinForms), `.Headless` (термінал, Linux), `tests/` (xUnit); `GruntScan.Agent.slnx`,
  центральні версії пакетів (`Directory.Packages.props`), warnings = errors.
- [x] Конфіг: `port` (47380) + спарені origin із SHA-256 токенів; запис через tmp-файл, `0600` на Unix;
  зіпсований файл → `.broken-*`, старт з нуля.
- [x] HTTP API з таблиці вище + перевірки Host/Origin, CORS лише для спарених (preflight), спарювання
  (6 цифр, 2 хв, 5 спроб, одне на сайт, до 3 разом), повторне спарювання відкликає старий токен,
  `DELETE /pair` прибирає задачі сайту. `Cache-Control: no-store`.
- [x] NAPS2.Sdk 1.6.1; бібліотеку зображень (`ImageContext`) дає оболонка: Windows — **NAPS2.Images.Gdi**
  (GDI+ є в системі, нативних файлів не везти), Headless і тести на Linux — Skia (лише розробка).
  Не ImageSharp: `NAPS2.Images.ImageSharp` застарілий, ImageSharp 3.2 — комерційна ліцензія для Release.
  Драйвери на Windows: WIA+TWAIN+ESCL. Формат A4 (крім рідного UI), JPEG 85, мініатюри, PDF.
- [x] Тести: 55 зелених — API на TestServer, справжнє сканування через SANE `test` (runsettings
  генерується в csproj — `dotnet test` без env), справжній Kestrel. Headless перевірено curl-ом.
- [x] **Перехід на .NET Framework 4.8 (30.11, не закомічено)** — рішення власника замість self-contained
  (~60 МБ) чи Go + NAPS2.Console (NAPS2 однаково треба везти, немає рідного UI/прогресу):
  - Core — `net48;net10.0` (net10 — для тестів зі SANE на Linux), Windows — `net48` (AnyCPU, 64-біт; TWAIN — через worker).
  - Kestrel → `Http/LoopbackHttpServer.cs`: свій HTTP/1.1 на `TcpListener(127.0.0.1)` (Windows —
    `ExclusiveAddressUse`), keep-alive/конвеєр, тіло `Content-Length` або `chunked` (обидва — 400),
    ліміти: заголовки 16 КБ/100, тіло 64 КБ, запит 30 с, 64 з'єднання. Не `HttpListener`: http.sys
    вимагає URL ACL для `127.0.0.1` без адміна і слухає всі інтерфейси. `Router.cs` (404/405),
    `LoopbackGuard` — та сама логіка, без ASP.NET. Ендпоінти й контракт не змінилися — фронтенд не чіпали.
  - `Compat.cs` — крипто/файли/ОС для обох рантаймів; `src/Shared/Polyfills.cs` — `init`/`required`;
    `SimpleLoggerFactory` (Windows → Event Log «.NET Runtime») — без пакетів логування.
  - Пакети лише під net48: System.Text.Json, Microsoft.Bcl.TimeProvider/AsyncInterfaces 10.0.15.
  - Тести: TestServer → справжній сервер на вільному порту; нові `HttpServerTests` (сирі сокети: розбір,
    chunked, конвеєр, 204, 400/413/431/501/505, зайнятий порт, 500). net10 — 79 зелених (з SANE);
    на Windows CI — ще й net48.
  - Вихід Windows-збірки: 31 МБ з pdb (22 МБ — `NAPS2.Worker.exe`), `GruntScanAgent.exe.config` з
    binding redirects обов'язковий. Інсталятор: перевірка `.NET Framework 4.8` (`Release` ≥ 528040)
    замість рантаймів .NET 10; прибирає `*.json` від старих збірок; `publish` → `out/agent`.
- [x] Оболонка Windows: трей (версія, порт, «Підключені сайти…», «Перевірити сканери…» (30.11), «Запускати разом з Windows», «Вийти»),
  вікно коду спарювання (TopMost, origin, відлік, «Скасувати» → скасовує спарювання), список
  сайтів з «Від'єднати», автозапуск `HKCU\…\Run` (вмикається при першому запуску), один екземпляр
  (mutex), `SetUpWin32Worker()` для TWAIN, `DialogParent` — прихована форма, помилки в Event Log.
  Збирається на Linux; `publish` кладе `NAPS2.Worker.exe`.
- [x] Перевірено власником на Windows з віртуальним TWAIN (twain-samples 2.5.0, win32 DS) — усе ок (29.11).
- [x] **Перевірка на Windows** (30.11, власник: базовий сценарій працює, сканування у фреймворку працює; глибше не перевіряли) з реальним сканером: WIA, TWAIN (32-біт), рідний UI (чи не ховається
  діалог драйвера за браузером — власник у нього прихована форма), трей, автозапуск, LNA-дозвіл у Chrome.
- [x] Іконка агента (29.11, не закомічено): `Assets/icon.svg` — зелена плитка ядра (#16a34a) + Lucide
  `scan-line` (іконка застосунку); 16 і 20 px перемальовано по пікселях (`icon-16/-20.svg`); `make_icon.py` → `icon.ico`
  (9 розмірів). exe (`ApplicationIcon`), трей і вікна (`AppIcon`), інсталятор (`SetupIconFile`).
- [x] Інсталятор (29.11, не закомічено) — **Inno Setup** (`agent/installer/GruntScanAgent.iss`; спершу був
  WiX/MSI — замінено за рішенням власника): режими «для всіх» (адмін, Program Files, HKLM) і «лише для
  мене» (без адміна, `%LOCALAPPDATA%\Programs`, HKCU) — `PrivilegesRequiredOverridesAllowed=dialog
  commandline`, `HKA`; копія з профілю за наявності машинної запускає її й виходить
  (`Autostart.OtherManagedExe`); 64-біт, AppId
  `{9D04B081-…-65E1834172C7}` — не міняти; українська мова майстра; перевірка рантаймів .NET 10 (тека
  `shared\<framework>\10.*` за InstallLocation з реєстру) у `InitializeSetup`; автозапуск `HKLM\…\Run`,
  ярлик «Пуск»; `taskkill` (WM_CLOSE → `/F`) перед оновленням/видаленням — агент виходить на WM_CLOSE;
  запуск після ручного встановлення (`postinstall skipifsilent runasoriginaluser`); прибирання старих DLL;
  `THIRD-PARTY-NOTICES.txt`. CI `.github/workflows/agent.yml`: тести без SANE → publish → Inno Setup 7.1.1
  (SHA-256 з `.issig`) → ISCC → артефакт. **Ще жодного разу не зібрано** (на Linux немає ISCC/Wine).
- [x] **Перевірити net48-агент на Windows** (30.11; agent-v0.2.0 — власник: сканування працює): запуск без жодних рантаймів .NET 10, трей, спарювання,
  сканування з віртуальним TWAIN і WIA, PerMonitorV2 DPI (`App.config` + `app.manifest`), Event Log,
  зайнятий порт (другий користувач) — повідомлення, оновлення поверх 0.1.0 (.NET 10).
- [x] Перевірити інсталятор на Windows (30.11, базовий сценарій — власник; решта режимів — за потреби): обидва режими (і «для всіх» поверх «лише для мене»), автозапуск
  для другого користувача, оновлення поверх запущеного агента (і в іншій сесії), видалення, `/VERYSILENT`. Розмір win-x64 (після переходу на Gdi):
  framework-dependent — 27 МБ / **11 МБ** у tgz (22 МБ з них — `NAPS2.Worker.exe` для TWAIN);
  self-contained — 163 МБ / 67 МБ (рантайм) — див. «Відкриті питання».
- [x] CI: `.github/workflows/agent.yml` — репо rareMaxim/scan (приватне), перший прогін 29.11 зелений:
  Inno Setup 7.1.1 зібрав інсталятор 9,6 МБ, 45 тестів. Випуск — тег `agent-v<Version>` → GitHub Release
  — працює: реліз agent-v0.1.0 (29.11). Приватне репо → файли релізу без входу не завантажити.

### 3. Діалог зі сканером — ✅ (29.11, не закомічено)
- [x] `desk/ScanPanel.vue` (стан «ready» у ScannerDialog): пристрої (пошук із спінером, «Шукати ще
  раз»), можливості пристрою (`/devices/caps`) звужують списки; джерело, DPI (стандартні 100–600 ∩
  підтримувані), колір; «Вікно драйвера» — лише WIA/TWAIN; останній вибір — у localStorage
  `scan.lastChoice`. Типові DPI/колір — з ScanSettings (`colorFromSetting`).
- [x] Одна задача агента на діалог: «Сканувати» → «Ще сторінку» докладає проходи; опитування стану
  600 мс, мініатюри підтягуються по ходу; прибрати сторінку (кошик на мініатюрі); помилка сканера —
  текстом агента; 0 сторінок → підказка. Задача видаляється при закритті діалогу.
- [x] Результат → `File[]`: PDF одним файлом або JPEG-и (`imageOnly` — завжди JPEG; «Зберегти як» для
  решти); `multiple=false` + JPEG → лише перша сторінка (з підписом). Імена `scan-YYYYMMDD-HHMMSS[-n]`.
- [x] Токен відкликано (401/403) → назад до спарювання з поясненням. Поле коду отримує фокус саме
  (`autofocus` у вже відкритому діалозі не діє — виправлено).
- [x] Перевірка версії агента проти `min_agent_version` — з етапу 1.
- [x] Перевірено наживо на dev2 (Playwright + headless-агент + SANE test): поле-зображення (логотип →
  провідник «Мої файли» → «Створити → Зі сканера» → 2 JPEG, ядро зберегло як webp) і «Файли»
  документа (→ PDF на 2 сторінки). Тимчасового адміна й файли видалено.
- [x] **Виправлено ядро** (`apps/grunt/frontend/src/assets/main.css`, не закомічено): `@source
  "../../../../*/desk"` з glob Tailwind бере як шаблон файлів — збігалися самі теки, жоден файл, тож
  класи застосунків генерувались лише ті, що є і в ядрі. Тепер `*/desk/**/*.{vue,ts}` (і
  dashboard_widgets). Grunt#305 злито 29.11, не випущено.
- Пастка dev: Vite, запущений до появи застосунку, не бачить його `file_sources` (glob) — `touch
  apps/grunt/frontend/src/core/fileSources.ts`; перезапуск `grunt serve` теж допомагає.

### 4. Випуск
- [x] Ядро з `file_sources` випущено (v0.27.0/v0.27.1) → `required_grunt = ">=0.27.1"` (30.11).
- [x] GitHub-репо rareMaxim/scan (власник, 29.11; поки приватне).
- [x] Підготовка (29.11, не закомічено): `.github/workflows/release.yml` (спільний workflow ядра, як у
  mlt_portal); README застосунку (як працює, налаштування, агент, браузер, два види випусків);
  **hatch-vcs рахує лише теги `v*`** (`raw-options.scm.git.describe_command --match v[0-9]*`) — інакше тег
  агента `agent-v0.1.0` робив пакет scan версією `0.1.1.dev0`. ruff, pytest 3, pyright чисто.
- [ ] `grunt release --app scan` (v0.1.0) — ядро випущено, можна випускати.

### Пізніше
- OCR (Tesseract, `ukr`) — PDF з текстовим шаром.
- Серверний eSCL (мережевий сканер без агента).
- Автооновлення агента.

## Рішення

- 2026-11-29 — сканування — окремий застосунок/репо; ядро дає лише `file_sources`.
- 2026-11-29 — агент — програма в сесії користувача (не служба): потрібен рідний UI драйвера.
- 2026-11-29 — NAPS2.Sdk (LGPL), не застосунок NAPS2 (GPL); без single-file.
- 2026-11-29 — каркас лише командами `grunt`; автор — з git config.
- 2026-11-29 — агент відкритий (LGPL NAPS2.Sdk без обмежень на збірку); репо поки локальне.
- 2026-11-29 — порт агента за замовчуванням 47380.
- 2026-11-29 — Safari поки не підтримуємо.
- 2026-11-29 — агент живе в `apps/scan/agent/`, не окремим репо (власник).
- 2026-11-29 — агент лише для Windows (власник). Linux — тільки середовище розробки (Headless, тести на SANE).
- 2026-11-29 — агент ставить IT з правами адміністратора → framework-dependent (.NET 10, ~11 МБ),
  інсталятор на всю машину, рантайми — передумова інсталятора; автозапуск — HKLM від інсталятора.
  *(30.11 замінено: .NET Framework 4.8, рантайми не потрібні.)*
- 2026-11-29 — зображення NAPS2: GDI+ в агенті Windows, Skia лише для розробки на Linux; не ImageSharp.
- 2026-11-29 — інсталятор — Inno Setup (EXE), не WiX/MSI (власнику до вподоби; WiX 6/7 — під OSMF EULA).
  Розгортання — Intune Win32 app / скрипт; GPO «Software installation» не підтримується. Без адміна —
  «лише для мене» в профіль (пропозиція власника), якщо рантайми .NET 10 уже стоять. Рантайми .NET 10 — передумова.
- 2026-11-30 — агент на **.NET Framework 4.8** (власник обрав з трьох: self-contained .NET 10 ~60 МБ;
  Go + NAPS2.Console; net48). Причина — інсталятор вимагав .NET Desktop + ASP.NET Core Runtime 10.
  HTTP — власний сервер на `TcpListener`, не Kestrel і не `HttpListener` (http.sys).
- 2026-11-30 — репо стало публічним: GruntUA/scan.
- 2026-11-30 — агент збирається й тестується **лише в GitHub Actions**, на сервері .NET SDK немає (власник).
  Headless (агент у терміналі на Linux) видалено; SANE-тести — job `sane` на ubuntu-latest.
- 2026-11-29 — випуск ядра v0.27.0 (file_sources) поки відкладено; репо scan приватне, згодом стане публічним
  (тоді `installer_url` → файл релізу agent-v*).
- 2026-11-29 — API розширено: `GET /devices/caps`, `POST /scans/{id}/pages`, `page` у `result`.
- 2026-11-30 — без власної іконки застосунку (власник): `extends = ["grunt"]` (`workspace` = false),
  фікстура `00_menu.json` додає «Сканування» → `ScanSettings` у меню ядра «Ґрунт», розділ «Налаштування»
  (кінець розділу). Ядро не прибирає вже створене меню застосунку, що перестав його мати, — на dev2
  меню «scan» видалено вручну (shell), потім `grunt migrate` застосував внесок.
  `installer_url` на dev2 → реліз agent-v0.2.0.
- 2026-11-30 — перевірки NAPS2 в інсталяторі не буде: агент везе NAPS2.Sdk сам, програма NAPS2 не потрібна.
  Бракувати може лише драйвера сканера — про це підказують діалог («Сканерів не знайдено»: USB — драйвер
  WIA/TWAIN, мережевий МФУ — та сама мережа й eSCL/AirScan; повторний пошук — 15 с) і трей
  «Перевірити сканери…» (результат і помилка кожного драйвера; `Scanner.Diagnose`).

## Відкриті питання


- Хто підписує інсталятор (SmartScreen).
