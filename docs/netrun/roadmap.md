# План и состояние доработки netDM-core

**ACTIVE.** Базовая архитектура реализована полностью на уровне ядра, Host, native bridge
и DM-фасада. Работа над BlueMoon начинается отдельным этапом после этой фиксации.

| Фаза | Результат | Статус |
|---|---|---|
| A. Нейтральные примитивы | typed IDs, epochs, generations | Done |
| B. Nodes / Topology / Routing | реестры, immutable snapshots, Dijkstra baseline | Done |
| C. Services / Request lifecycle | generic descriptors, update/remove, идемпотентный жизненный цикл | Done |
| D. Authoritative runtime | single writer, bounded command queue, immutable snapshots, bounded route workers | Done |
| E. Discrete transport / Game Clock | per-hop доставка, reverse route, TTL, generation, bounded byte queue | Done |
| F. IPC v2 | contract/generation, framed native transport, one-owner sessions, ACK/completion, staged snapshot, reconciliation | Done |
| G. BYOND integration | DM bridge, SSnetDM callbacks, real DreamDaemon request/reply/snapshot/reconnect | Done for standalone generic path |
| H. Cleanup | удалены IPC 1.x, `NetDM.Services`, `NetRun.*`, game-specific host code и устаревшие документы | Done |

## Следующий этап (вне этого репозитория)

Интеграция в `MOLOT-BlueMoon-Station`: подключение SSnetDM к штатной подсистеме мира,
регистрация игровых нод/сервисов, обработчики BlueMoon, замер времени тика DreamDaemon и
приёмочный сценарий на реальной карте. Ядро предоставляет для этого стабильный IPC v2 и
нейтральные контракты; игровые правила и домены должны оставаться в DM.
