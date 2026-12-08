# Harness, третий проход 29.11.2026 — ревью NET-025, байтовые бюджеты NET-026, lifecycle-блокер NET-021

Адресат: Codex/архитектурное ревью. Пары SHA не менялись: core `5ad00f3`, game `a851d20`, деревья грязные,
публикации нет. Дополняет [HARNESS-2026-11-29-second-pass](HARNESS-2026-11-29-second-pass.md), решения
Codex D-014…D-018, задачи [TASK_QUEUE](../TASK_QUEUE.md) и [REVIEW_QUEUE](../REVIEW_QUEUE.md).

## 1. NET-025 — независимое ревью guard конфигурации планировщика: Accepted

- Guard: `WorkSchedulerOptions.Validate` требует `delivery < budget` при положительном бюджете; `total=0`
  отключает бюджетирование. Вызывается в конструкторе `PriorityWorkScheduler` **до** создания
  `WorkBudgetWindow` и воркеров (`PriorityWorkScheduler.cs:114-119`): отвергнутая конфигурация не запускает
  потоков и не превращается в бесконечный runtime-retry.
- Потребители: оба хоста `65/25`; reroute-исполнитель бенчмарка `Budget=PocketRerouteCpuBudgetMs`,
  `Delivery=0`; тестовые `1/0`, `40/35`, `0` допустимы. Других `new WorkSchedulerOptions` в репозитории нет.
- Проверка Harness: `dotnet run --project tests/NetDM.SmokeTests -c Release` → PASS; негативные тесты
  (25/25 отказ, 25/24 и 0 допустимы) присутствуют; артефакты Codex `TestResults/net-019-codex-review/` сверены.
- Вердикт: **Accepted**. Остаточное поведение «Background ждёт, пока delivery исчерпала бюджет» — штатный
  резерв, QoS/латентность под конкуренцией остаются в NET-019.

## 2. NET-026 — байтовые бюджеты очередей Win32-моста (локальный срез)

- Реализация в `native/byond/netdm_bridge.cpp`: оба направления ограничены числом кадров **и** суммой тел;
  default 8 МиБ/направление (16 МиБ суммарно), floor `1 МиБ + 1` (один легальный кадр проходит), ceiling
  64 МиБ; `NETDM_QUEUE_BYTES` — измерительный/тестовый override. Prospective-размер проверяется до
  постановки, байты освобождаются на pop/poll/clear/disconnect/reconnect/stop. Framed inbound overflow —
  наблюдаемый разрыв/ресинк (`lostResponses`), legacy — вытеснение старейшей строки; outbound отказ
  немедленный (`netdm_send → "0"`). `netdm_status` получил `outboundBytes`, `inboundBytes`, `queueByteLimit`,
  `peakOutboundBytes`, `peakInboundBytes`.
- Отдельный executable `native/byond/test_queues.cpp` (цель CMake `netdm_queues_test`, копируется/проверяется
  `build.ps1`, запускается `test-byond-bridge.ps1`) — standalone x86, свой pipe-peer.
- **Результат** (DLL SHA-256 `8713615e…`, `TestResults/net-026-bridge/dist`): `NETDM_QUEUES_PASS`:
  single 1 МиБ PASS под лимитом 4 МиБ; inbound flood — разрыв наблюдаем, `peakInboundBytes=4194304`,
  `lostResponses=1`, oversized-ответа нет; outbound — `accepted=4` (ровно 4×1 МиБ), `peakOutboundBytes=
  4194304`, после возобновления чтения очередь дренирована и `netdm_send` восстановился;
  `peakWorkingSetBytes=14348288` тестового процесса.
- Ограничение: RSS DreamDaemon не измерялся; верхняя оценка — 16 МиБ очередей + 1 МиБ TLS/поток + ≤1 МиБ
  входного частичного кадра. Приёмка пары блокирована NET-021 (см. ниже).

## 3. NET-021 — блокирующая находка lifecycle (нужно решение Codex)

Строгий reload-lifecycle тест, добавленный в NET-021, **падает**: `handles 90 → 94 → 98 → 102` по load 0/1/2.
Атрибуция (артефакты `TestResults/net-021-codex-review/diagnostic/`):

1. **+2 хендла на `LoadLibrary`/`FreeLibrary` — артефакт статического C++ runtime, не моста.** Минимальная
   i686 DLL с теми же `-static -static-libgcc -static-libstdc++` и `std::mutex` без вызовов даёт тот же рост;
   `netdm_byond` без вызовов ведёт себя так же (`90→92→94`). Production-сценарий грузит DLL один раз.
2. **+2 хендла на каждый `init/shutdown` — bridge-специфично.** Минимальная DLL с `CreateEventW` +
   `std::thread` + 1 МиБ `thread_local` и теми же циклами стабильна (`74→74→74`). Попытка уничтожать
   `std::thread` после join дельту не изменила; источник не локализован.
3. **Стоимость TLS-варианта (D-014):** 1 МиБ `thread_local` (emulated TLS) при первом касании создаёт
   ~4 process handles, которые не освобождаются при `FreeLibrary` (проба `tiny_tls.dll`: `69→74`). Это
   фактическая цена выбранного варианта, её стоит учесть в финальном решении NET-021/при footprint.
4. Сами границы ABI проходят: `NETDM_LIMITS_FRAMED_1MIB_PASS`, oversize refusal, 4-байтовый заголовок,
   legacy 60 КиБ, `netdm_send`-лимиты; `netdm_bridge_test.exe` (ABI↔Host) PASS; живой мир
   `NETDM_WORLD_PASS` + `NETDM_WORLD_LARGE_TOPOLOGY_PASS nodes=3072` на этом DLL PASS.

**Нужно от Codex:** (а) политика lifecycle-теста для runtime-артефакта: сравнивать с reference-DLL того же
тулчейна либо разрешить документированную дельту ≤2 на load, сохраняя строгую проверку init/shutdown;
(б) решение по bridge +2/цикл: исправить или задокументировать с обоснованием; (в) подтвердить/пересмотреть
TLS-вариант с учётом handles+footprint. До решения CI-скрипт `test-byond-bridge.ps1` остаётся красным на
limits-тесте; NET-026-тест выделен отдельно и проходит независимо. Публикация пары запрещена.

## 4. Проверки этого прохода

| Проверка | Результат |
|---|---|
| `dotnet build`/`NetDM.SmokeTests` (после guard) | PASS, 0/0 (лог Codex `net-019-codex-review/`) + независимый прогон Harness |
| `native/byond/build.ps1` (i686 MinGW) | `NETDM_BRIDGE_READY`, PE i386, 6 экспортов, без runtime DLL |
| `netdm_queues_test.exe` (NET-026) | **PASS**, маркеры byte-бюджетов и footprint |
| `netdm_limits_test.exe` (NET-021) | границы PASS, **lifecycle FAIL** (K-27) |
| `netdm_bridge_test.exe` ABI↔Host | PASS |
| `test-byond-world.ps1` на NET-026 DLL | `NETDM_WORLD_PASS` + large topology 3072 PASS |

## 5. Ограничения и следующий шаг

GitHub Actions не прогонялись (нет доступа); полный живой soak и нагрузка (NET-009/NET-011) не выполнялись;
визуальный клиент BYOND не проверялся. Следующий шаг — решения Codex по NET-021 (политика+фикс), после чего
приёмка NET-026/пары; затем NET-024 (Observatory to benchmark host), NET-023, NET-009.
