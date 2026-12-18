# Текущее состояние netDM-core

**18.12.2026 — нейтральное ядро, production Host, native bridge и DM v2 завершены.**

Ветка `feature/byond-native-bridge`, исходный HEAD `c46d72e73d7ff9fed4be983f44617dfbb5a1a20a`.
Все изменения находятся в рабочем дереве; commit/push не выполнялись. Второй checkout Core
`0d14987b07bfa8685cc8a9839539acea60d12c9a` и checkout BlueMoon не изменялись.

## Реализовано

- `NetDM.Core`: typed ID/epochs, `NodeRegistry`, `ServiceRegistry`,
  `RequestLifecycleTable`, immutable topology snapshots, Dijkstra resolver,
  `DiscreteEventTransport` на Game Clock и `AuthoritativeNetworkRuntime` как единственный
  writer с bounded очередями и route workers.
- `NetDM.Host`: только neutral IPC v2 listener и HTTP-диагностика
  (`/api/health`, `/api/network/authority`, `/api/metrics`, `/api/scheduler`,
  `/api/readiness/ipc`, `/api/readiness/network`). One-owner admission, session/epoch/
  sequence fences, bounded pending output, staged snapshot commit/rollback, reconcile.
- IPC: единственный контракт `contracts/ipc-2.0.json`; C#/DM генерация перенесена в
  `NetDM.Core.Contracts` и `dm/netdm_ipc_v2_version.g.dm`. IPC 1.1/1.2 и их генераторы
  удалены.
- DM/BYOND: `dm/netdm_bridge.dm` — framed-only native transport + v2 envelope/session;
  `dm/ssnetdm.dm` — bounded callbacks, duplicate/late handling, session settlement,
  snapshot reissue. Native shim поддерживает только framed режим, 1 MiB кадр,
  256/1024 frame limits и 8 MiB byte budget на направление.
- Удалены без слоя совместимости: `NetDM.Services`, `NetRun.Core/Runtime/Content/
  Observability`, `NetDM.ResearchExport`, донорные тесты, game-specific APC/device/
  diagnostics типы, BlueMoon deploy/manual scripts, golden/smoke 1.2 миры.
- `NetDM.Benchmarks` и `NetDM.BenchmarkHost` сохранены как отдельный инструмент;
  generic `SharedMediumNetwork`, `RadioPacketTransport`, spatial/dense/A* и scheduler
  покрыты smoke-тестами.

## Проверки 18.12.2026

| Команда | Результат |
|---|---|
| `dotnet build src/NetDM.Host -c Release` | 0 ошибок, 0 предупреждений |
| `dotnet build src/NetDM.BenchmarkHost -c Release` | 0 ошибок, 0 предупреждений |
| `dotnet run --project tests/NetDM.SmokeTests -c Release` | PASS |
| `pwsh -File scripts/gen-ipc-v2-contract.ps1 -Check` | `IPC_V2_CONTRACT_GEN_OK` |
| `pwsh -File scripts/check-ipc-v2-contract.ps1` | `IPC_V2_CONTRACT_PASS` |
| `pwsh -File scripts/check-architecture.ps1` | `ARCHITECTURE_GUARD_PASS` |
| `pwsh -File tests/host-ipc.ps1` | `NETDM_HOST_V2_IPC_PASS` |
| `pwsh -File scripts/test-byond-bridge.ps1 -BridgeBuild TestResults/p3-bridge` | native IPC v2 + `NETDM_LIMITS_PASS` + `NETDM_QUEUES_PASS` |
| `pwsh -File scripts/test-byond-v2.ps1 ...` | `NETDM_V2_DM_PASS` (generic RPC, snapshot, reconnect) |
| `pwsh -File scripts/check-all.ps1 -Only all` | **10/10 PASS**, `TestResults/check-all-20261218-112835/` |
| `bash tests/host-integration.sh` | PASS: benchmark comparison/metrics/scheduler/suite/HTTP surfaces |

## Следующий этап

BlueMoon-интеграция: подключить SSnetDM к штатной подсистеме мира, объявить реальные ноды и
сервисы, реализовать игровые обработчики в DM, измерить тик DreamDaemon. Ядро для этого
готово; дальнейших legacy-зависимостей в Core/Host нет.
