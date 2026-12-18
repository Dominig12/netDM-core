# Журнал решений

## D-041 — Целевая граница netDM-core

Принята восстановленная спецификация: BYOND владеет игровыми правилами и обработчиками,
Host — сетевым состоянием, маршрутизацией, транспортом и Game Clock. Реализация ведётся
с единым писателем и generic IPC v2.

## D-042 — Полное удаление legacy без обратной совместимости

По прямому указанию владельца от 18.12.2026 обратная совместимость не требуется.
Удалены IPC 1.1/1.2, transitional `NetDM.Services`, все `NetRun.*` и game-specific
C#-домены, старые game/BlueMoon скрипты и документация. Production Host использует только
`NetDM.Core`; единственный wire-контракт — `contracts/ipc-2.0.json`.

## D-043 — Framed-only native bridge

Native шим всегда использует 4-байтовый big-endian префикс и 1 MiB ceiling. Режимы
`NETDM_IPC_MODE=legacy/v1` удалены; overflow всегда наблюдаем и завершается disconnect,
без replay после reconnect.

## D-044 — Разделение benchmark-инструментов и production Host

`NetDM.Benchmarks` и `NetDM.BenchmarkHost` остаются отдельным инструментом с собственным
HTTP-портом. Generic оптимизации (`SharedMediumNetwork`, `RadioPacketTransport`,
scheduler, dense/A* routing) сохранены только как проверяемая benchmark/research часть
Core и не подключены к production Host как второй путь запросов.
