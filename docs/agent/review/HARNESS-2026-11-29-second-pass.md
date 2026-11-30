# Harness, второй проход 29.11.2026 — независимые проверки и новые находки

Адресат: Codex/архитектурное ревью. Пары SHA не менялись: core `5ad00f3`, game `a851d20`, оба checkout с
локальными изменениями. Публикации нет. Материалы дополняют [NET-002-source-review](NET-002-source-review.md)
и [ADR-0011](../../netrun/adr/0011-n3-contract-and-runtime-ownership.md); задачи — [TASK_QUEUE](../TASK_QUEUE.md).

## 1. Независимое ревью NET-017 — рекомендация Accepted

- Диф: две строки (`_signal.Release()` после бюджетного ожидания). Проверен учёт permit: `TrySchedule` даёт
  ровно один permit на постановку, dequeue его потребляет, единственный путь «не изъяли» — отказ
  `WorkBudgetWindow.TryEnter`, при котором `waitMilliseconds` всегда ≥ 1, и добавленный `Release()` ровно
  компенсирует permit. Порядок очереди не меняется, shutdown отменяет queued-записи.
- **Негативный контроль:** при удалении добавленных строк `NetDM.SmokeTests` падает `TimeoutException` в
  `CheckSchedulerBudgetWakeupAsync` (`Program.cs:318`); после восстановления — PASS. Логи:
  `TestResults/net-021-limits/scheduler-{unfixed,fixed}.log`.
- **Новая находка (HIGH, исправлена):** `BenchmarkRunner` создавал reroute-scheduler с
  `BudgetMillisecondsPer100Ms = PacketRerouteCpuBudgetMs (25)` и дефолтным `DeliveryBudgetMillisecondsPer100Ms
  = 25`. `WorkBudgetWindow` резервировал весь бюджет за delivery → Background-задачи отклонялись навсегда;
  с пакетами и движением three-scenario suite зависала на сценарии 2 (thread dump:
  `RerouteWorkerAsync` ждёт scheduled-задачу, единственный воркер в budget-delay). Исправлено у вызывающей
  стороны (`DeliveryBudgetMillisecondsPer100Ms: 0`), suite завершает 3/3. Дамп:
  `TestResults/net-005-hang.dmp`; анализ — `TestResults/net-005-hang-stacks.txt`.
  **Вопрос на ревью:** должен ли `WorkSchedulerOptions.Validate` (или документированный контракт) запрещать
  конфигурацию «весь бюджет отдан delivery, потребители только Background»? Сейчас это ловушка вызывающего
  кода; общая политика — NET-019.

## 2. NET-021 — граничное покрытие выполнено, финальное решение за Codex

- Добавлен `native/byond/test_limits.cpp` (standalone x86, сам поднимает pipe peer) и цель CMake;
  `build.ps1` копирует/проверяет PE i386; `scripts/test-byond-bridge.ps1` запускает тест после ABI-smoke.
- Проверено на свежем DLL: framed ровно 1 МиБ (байт-в-байт, NUL), 1 МиБ + 1 — наблюдаемый отказ без ответа,
  DM→host 100 КиБ с полным 4-байтовым заголовком, `netdm_send` 1 МиБ / 1 МиБ+1, legacy 60 КиБ в обе стороны,
  init/shutdown ×2 и `LoadLibrary`/`FreeLibrary` ×3.
- **Негативный контроль:** тот же тест на `git show HEAD:native/byond/netdm_bridge.cpp` падает с
  `0xC0000005` на границе 1 МиБ — исторический дефект воспроизводится тестом.
- Живой мир: `test-byond-world.ps1` → `NETDM_WORLD_PASS` + `NETDM_WORLD_LARGE_TOPOLOGY_PASS nodes=3072`
  на свежем DLL. Открытые ворота: подтвердить выбранный TLS-вариант (1 МиБ на поток; unload проверен,
  footprint/поведение на старых ОС — на усмотрение Codex) и выпуск пары владельцем.

## 3. NET-022 — канонический DM-диспетчер и машинная проверка дрейфа

- Канон — `netDM-core/dm/netdm_services.dm`: добавлены overridable-хуки `command_applied` и `observe_event`
  (по умолчанию no-op/FALSE), поэтому общий код больше не ссылается на `SSnetdm_observe`, service lane,
  `capture_event`, `pending_acks`. Игровые реализации этих хуков и weak-реестр живут в хвосте game-копии
  после сгенерированного блока.
- `scripts/gen-dm-shared.ps1` генерирует блок в game-файле между маркерами, проверяет запрещённые
  game-символы в каноне и обязательные overrides в хвосте; `-Check` включён в `check-all -Only host` и в оба
  job'а `build.yml` (в CI ядра — проверка чистоты канона; полная проверка пары — этап B NET-005).
- Проверено: искусственный дрейф (`outcome_limit` в game-копии) → `-Check` exit 1; после восстановления —
  `DM_SHARED_GEN_OK files=1 targets=1`. Core smoke-мир получил минимальные шимы (`PROC_REF`, `INVOKE_ASYNC`,
  `stack_trace`) в `tests/byond-world/smoke.dme`/`smoke.dm`, чтобы исполнять актуальный диспетчер.
- **Вопрос на ревью:** принять ли этот механизм (генерация общей части + хвост overrides + машинная сверка)
  как целевой для остальных «вендоренных» DM-файлов (`netdm_services.dm` уже, `netdm_bridge.dm` —
  кандидат следующим; сейчас D-0: копии почти идентичны). Альтернатива — ручная синхронизация с проверкой
  хэшей; рекомендация Harness — генерация.

## 4. NET-005 A — CI-сигнал ADR-0008 восстановлен (локально проверен)

- `NetDM.BenchmarkHost` получил прежнюю наблюдательную поверхность: `/api/metrics` (совмещённая форма),
  `/api/map` (синтетический viewport, physical snapshot + domain cells), `/api/scheduler`.
- `tests/host-integration.sh` переведён на `$bench` для всех сделано-benchmark маршрутов; добавлена
  негативная проверка: игровой хост отдаёт 404 на benchmark-маршруты. `gameplay-benchmark.yml` собирает,
  запускает и ждёт benchmark-хост на 5080, `compare-gameplay.py --url 5080`; `routing-profiles.yml` собирает
  только benchmark-стек; триггеры путей исправлены.
- **Локальный прогон:** `bash tests/host-integration.sh` (Git Bash; WSL-дистрибутива нет) → **EXIT=0**,
  10/10 стадий PASS. GitHub-прогон ещё не выполнялся — это остаточный риск, зафиксирован в KNOWN_ISSUES.
- **Остаток:** статический Observatory остался в игровом хосте и зовёт benchmark-API (мёртвые панели).
  Вынесен в NET-024; предложение — перенести UI в benchmark-хост и оставить игровому хосту только игровую
  карту (вариант «а» NET-024). Нужен выбор Codex/владельца, т.к. это меняет dev-поверхность.

## 5. Что осталось непроверенным

- GitHub Actions (все три workflow) — локально не воспроизводимы; первый прогон должен быть записан ссылкой.
- Живой полный набор DM (3 раунда) — NET-009; в этой сессии выполнен только фокусный набор NETRUN-среза и
  core smoke world.
- Визуальный рендер TUi/клиент BYOND — не выполнялся.
- NET-021: независимое решение Codex по TLS/unload/footprint и разрешение владельца на выпуск.
