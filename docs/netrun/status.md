# Состояние реализации NETRUN / netDM (краткая сводка)

Обновлено 30.11.2026. Документ содержит текущую сводку и результаты предыдущих проверок.
Каноническое состояние разработки, очередь, вердикты, аудит и передача — в [docs/agent/](../agent/):
[CURRENT_STATE](../agent/CURRENT_STATE.md), [TASK_QUEUE](../agent/TASK_QUEUE.md),
[REVIEW_QUEUE](../agent/REVIEW_QUEUE.md), [HANDOFF](../agent/HANDOFF.md).
Полный исторический журнал реализации (до 29.11.2026, §-нумерация сохранена) —
[history/status-journal-2026-11.md](history/status-journal-2026-11.md).

## Оборудование и точки входа

Текущая исходная пара в локальных коммитах `d0b973c4` (Core) и `ab62c8f96a` (Game).
В рабочем diff реализованы статус фабрикатора и реле NTNet, вход через приложение NtOS и профили устройств.
Новые сборки и прогоны открыты. [Руководство](equipment-access.md) · [Передача](../agent/HANDOFF.md).

## Пара и стенд предыдущих проверок

- Core: `netDM-core` @ `feature/byond-native-bridge`, HEAD `5ad00f3794f237f795ce51ff675f70f2943bf55c`.
- Game: `MOLOT-BlueMoon-Station` @ `net-feature-dmcore-new`, HEAD `a851d20cd63b60dc496299e2f2ea070444d376fd`.
- Оба дерева с локальными изменениями; публикации нет (нужно разрешение владельца).
- Стенд: Windows, .NET SDK 10.0.403, BYOND 516.1688, портативный MinGW-w64 i686 (GCC 16.2.0),
  Node 24 + pinned Yarn 4.18.1. Docker/WSL-дистрибутив для Linux-путей недоступны.

## Проверено (с артефактами)

| Проверка | Результат | Где |
|---|---|---|
| C#-сборка `NetDM.Host` / `BenchmarkHost` | 0 предупреждений, 0 ошибок | `check-all-20261129-024108`, `net-024-observatory` |
| `NetDM.SmokeTests`, `NetRun.Tests` | PASS (домен 631 утверждение) | `check-all-20261129-024108` |
| `tests/host-ipc.ps1` | `NETDM_IPC_PASS` (в составе `check-all -Only host` 7/7) | `check-all-20261129-024108` |
| IPC-контракт (генерация/сверка) | PASS | там же |
| Win32 ABI/limits/queues | ABI + границы + lifecycle + byte-бюджеты PASS (`test-byond-bridge.ps1` exit 0) | `net-021-lifecycle-review/`, `net-024-observatory/README.md` |
| DreamDaemon smoke world | `NETDM_WORLD_PASS` + large topology 3072 | `TestResults/net-021-lifecycle-review/` |
| Observatory (NET-024) | benchmark-хост 5080, headless Chromium PASS; игровой 5087 — 404 UI, API только | `net-024-observatory/` |
| HTTP-пара benchmark/game | `tests/host-integration.sh` 10/10 PASS | лог прогона 29.11.2026 |
| Живой фокусный срез N3 | 5/5 PASS (deferred delivery и NETRUN) | `audit-net022-013824` |
| Карта и атмосфера (NET-009) | Дверь и `network_air_alarm` 2/2, `clean_run.lk: True` после исправления страницы знаний | `TestResults/net-009-codex-review/` |
| Исходный повтор NET-009 | R1/R3 — два падения, R2 потерян | `TestResults/net-009/` |
| Итоговый повтор NET-009 | Три герметичных раунда по 27/27, проверены ID и чистое завершение | `TestResults/net-009/three-rounds/` |
| MetaStation и срок привязки двери (K-31) | Независимо 102/102 доставки и квитанции, 44 доставки после ожидания готовности. Управляемый тест подтвердил открытие после задержки | `TestResults/net-009/station-k31/`, `TestResults/net-009/codex-k31-guard/` |
| Очереди моста NET-026 | Полная MetaStation, 30 167 B / 14 315 B при лимите 8 МиБ, `lostResponses=0` | `TestResults/net-009-k31-review/netdm_door_station.json` |
| Сцена и HUD (NET-012) | TypeScript, Jest 131/131, Chromium WebGL/Canvas с маркерами NETRUN | `TestResults/net-012-codex-visual/` |
| Синтетический baseline NET-011 | 12k/1337, CSR-bidir p95 658,5 мкс. В suite 3×30 с очередь 128/128 и отказы до маршрутизации 94,75–95,68% | `TestResults/net-011/` |
| Checkpoint Shell NET-023 | Release 0/0, IPC и smoke PASS. Контроль на старом Host воспроизвёл запуск при отказе записи | `TestResults/net-023/` |
| Handshake IPC 1.2 и рестарт Shell | Сверка generated, IPC и отказ старого клиента при действующем владельце. Сценарий `InPhase` восстановлен | `TestResults/net-007-codex-review/` |
| Golden полей IPC 1.2 | Endpoint/service и операторские enter/leave. Полные поля обеих DM-копий, парсинг Host, отрицательный контроль | `TestResults/net-007-codex-golden-review/` |
| Намерения и отзыв NET-020 | D-033 принят. Повтор пресета, ACK, независимый grant после выхода и отказ старым stream/generation. Независимый живой 27/27, полный IPC | `TestResults/net-018-020-verify/`, `TestResults/net-018-scoped-codex-review/` |
| Квота scoped операций NET-018 | Приём и повтор отдельно по поколению endpoint, восстановление при лимите одной операции, отказ прежнему stream. Открыт wire `invoke_effect` | `TestResults/net-018-scoped-codex-review/` |
| Метрики NETRUN NET-019 | Длительность тика и окно проверены управляемым тестом и живым `netrun_door_slice` | `TestResults/net-019-codex-review/` |

## Что реализовано и принято

- **Мост BYOND↔Host:** x86 `netdm_byond.dll` (named pipe, framed `v1`/legacy, 1 МиБ кадр, FLS-ответ
  без утечек lifecycle, байтовые бюджеты очередей), ABI-тесты и DreamDaemon-проверки.
- **Композиция:** `NetDM.Host` (5087) — игровой composition root и read-only диагностические API;
  `NetDM.BenchmarkHost` (5080) — бенчмарки и Observatory (ADR-0008/L-8, D-017).
- **Диспетчер эффектов пары:** канонический `dm/netdm_services.dm` + генератор game-копии
  (`scripts/gen-dm-shared.ps1`, машино-проверяемый дрейф), игровые хуки — `NET-022` (принят).
- **Планировщик:** бюджет окна, резерв delivery, guard `delivery < budget` (NET-017/025, приняты);
  QoS/латентность под конкуренцией — открыто в NET-019.
- **NETRUN-срез N3:** сессионный отзыв и исход действия приняты в NET-020. Приёмка рабочего пространства,
  golden IPC и scoped effect остаются в NET-004/007/018.

## Открытые ворота и известные ограничения

- K-29 под наблюдением в живом NET-027 с Triage при повторе. NET-019 проверит задержки при конкуренции
  с фоном. Синтетический NET-011 служит ориентиром для сравнений.
- Handshake IPC 1.2 и D-033 приняты. Далее `invoke_effect` по D-035, golden эффектов и сценарии цифрового
  ядра. [Очередь](../agent/TASK_QUEUE.md).
- NET-005 B проверяет точную пару SHA, манифест, герметичный и станционный отчёты. Первый GitHub-прогон
  открыт.
- MSVC-сборка, первый GitHub-прогон и визуальный BYOND-клиент остаются открыты.
- NET-002 (ADR-0011 и N3-контракты) ждёт независимого ревьюера/владельца; HIGH-изменения не публикуются
  до ревью.

## Правило артефактов

Каждый прогон в `TestResults/` привязан к паре SHA: рядом с логами — `README.md`/манифест с SHA core и game,
SHA `netdm_byond.dll`, версиями BYOND/toolchain/SDK, датой, командами и итогом. Правило зафиксировано в
[policy/TESTING_STRATEGY.md](policy/TESTING_STRATEGY.md) и применяется к новым прогонам (NET-013).
