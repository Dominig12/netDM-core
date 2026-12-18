# Текущее состояние netDM-core

**ACTIVE · 18.12.2026.** Ядро и Host завершены в объёме нейтральной архитектуры.
Legacy-проекты и совместимость IPC 1.x удалены; production Host использует только
`NetDM.Core`.

## Реализовано

- `NetDM.Core`: typed IDs/epochs, node registry, immutable topology snapshots, Dijkstra
  resolver, discrete-event transport на Game Clock, service registry, request lifecycle и
  единый `AuthoritativeNetworkRuntime`.
- `NetDM.Host`: только generic IPC v2 listener, one-owner admission, Host ACK/completion,
  bounded pending output, staged snapshot commit/rollback, reconcile, readiness и метрики.
- `dm/netdm_bridge.dm`, `dm/ssnetdm.dm`: неблокирующие enqueue/poll, bounded pending,
  duplicate/late обработка, callbacks в DM context, reconnect и reissue snapshot.
- `native/byond`: framed-only ABI с жёстким лимитом 1 MiB, byte-бюджетами очередей,
  observable overflow/disconnect и без replay после reconnect.
- `NetDM.BenchmarkHost` и `NetDM.Benchmarks` остаются отдельным инструментом и не входят
  в production Host.

## Проверки текущего состояния

См. [CURRENT_STATE](../agent/CURRENT_STATE.md) и [тестовое руководство](../testing-guide.ru.md).
Обязательный набор:

- `dotnet run --project tests/NetDM.SmokeTests -c Release`;
- `pwsh -File tests/host-ipc.ps1`;
- `pwsh -File scripts/gen-ipc-v2-contract.ps1 -Check`;
- `pwsh -File scripts/check-ipc-v2-contract.ps1`;
- `pwsh -File scripts/check-architecture.ps1`;
- `pwsh -File scripts/check-all.ps1 -Only host`;
- `pwsh -File scripts/check-all.ps1 -Only bridge` на Windows с BYOND.

Дальнейшие игровые сценарии относятся к следующему этапу — интеграции BlueMoon.
