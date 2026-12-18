# Архитектура netDM-core

**ACTIVE.** Канон ответственности и границ — [target-architecture.md](target-architecture.md)
и [ADR-0012](adr/0012-netdm-runtime-boundary-and-clock.md). Legacy IPC 1.x, `NetDM.Services`,
`NetRun.*` и game-specific контракты удалены из production-сборки и репозитория.

## Слои

Направление зависимостей: `Host / IPC → Services → Transport → Routing → Topology → Nodes → Primitives`.

| Слой | Реализация | Ответственность |
|---|---|---|
| Primitives | `Primitives/Identifiers.cs` | `NodeId`, `InterfaceId`, `LinkId`, `ServiceId`, `RequestId`, `HostEpoch`, `RoundEpoch`, `TopologyVersion`. |
| Nodes | `Nodes/NodeModels.cs` | нейтральные дескрипторы нод/интерфейсов, поколения, `NodeRegistry`. |
| Topology | `Topology/NetworkTopology.cs` | неизменяемые версионированные снимки направленных звеньев. |
| Routing | `Routing/NetworkRouting.cs` | `IRouteResolver` и Dijkstra как эталон; результат несёт версию снимка. |
| Transport | `Transport/DiscreteEventTransport.cs` | per-hop события на Game Clock, latency, bandwidth, bounded byte queue, TTL, поколение звена и destination checks. |
| Services | `Services/ServiceRegistry.cs`, `Services/RequestLifecycle.cs` | реестр дескрипторов и идемпотентная машина состояний запроса. |
| Authority | `Authority/AuthoritativeNetworkRuntime.cs` | единственный writer: ноды, топология, сервисы, запросы, транспорт, расписание и outbox; route workers читают immutable snapshots. |
| Host / IPC | `NetDM.Host/Transport` | framed IPC v2, one-owner session admission, epoch/session/sequence fences, staged snapshot, readiness и метрики. |

## Control plane и data plane

- Control plane: `node.*`, `topology.*`, `service.*`, `clock.advance`, `snapshot.*`, `reconcile`
  и `ping`. Эти операции меняют сетевое представление Host напрямую и не проходят через
  симулируемую сеть.
- Data plane: `service.request` и `handler.response`. Запрос проходит разрешение сервиса,
  маршрут, транспорт и выдачу `handler.invoke` в BYOND. После выполнения handler-а DM шлёт
  `handler.response`; ответ получает отдельный маршрут и транспортную доставку, после чего
  запрос завершается `request.completed`.
- Handler всегда исполняется в DM. C# не вызывает игровые обработчики из worker-потока.

## Game Clock и очередь событий

Симуляционное время — монотонный `Game Clock`; DM двигает его командой `clock.advance`.
События доставки с `dueTick <= gameTick` исполняются writer-ом с сохранением порядка и
бюджета. Пауза игрового времени останавливает доставку. Wall clock используется только для
IPC liveness, таймаутов handshake, watchdog, телеметрии и CPU-бюджетов.

Единый writer атомарно меняет реестры и очереди. Route workers выполняют поиск вне writer-а
по согласованному снимку; результат-предложение повторно проверяется на актуальность версии
топологии, поколения и отмену.

## Backpressure

Bounded лимиты заданы для IPC-кадров, batch, pending output bytes, payload, очередей команд
writer-а, route jobs, транспорта, событий, pending requests, service/terminal history и
reconciliation. Насыщение возвращает машинно-различимую ошибку (`busy`, `owner_busy`,
`request_queue_full`, `route_queue_full`, `transport_queue_full`, `limit_exceeded`,
`payload_too_large`) и не скрывается неограниченным ростом памяти.

## Граница сборки

`NetDM.Core` — dependency-free библиотека без ссылок на Host или игровые проекты.
`NetDM.Host` ссылается только на `NetDM.Core`. `NetDM.Benchmarks` и `NetDM.BenchmarkHost`
изолированы от production Host и содержат синтетические/исследовательские оптимизации.
`scripts/check-architecture.ps1` проверяет отсутствие legacy/game-специфичных имён и
зависимостей, а также актуальность сгенерированного IPC v2 контракта.
