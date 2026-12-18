# Каноническая очередь

Обновлено 18.12.2026. Core-задачи завершены; открытых задач в этом репозитории нет.

| ID | Задача | Статус |
|---|---|---|
| CORE-1 | Нейтральные примитивы, Nodes, Topology, Routing, Services, lifecycle | Done |
| CORE-2 | Единый writer, immutable snapshots, bounded route workers | Done |
| CORE-3 | DiscreteEventTransport и Game Clock | Done |
| CORE-4 | Generic IPC v2, epochs, staged snapshot, reconciliation | Done |
| CORE-5 | Native bridge и DM SSnetDM, реальный DreamDaemon v2 | Done |
| CORE-6 | Удаление legacy IPC 1.x, NetDM.Services, NetRun.*, game-specific кода и документов | Done |
| NEXT | Интеграция SSnetDM и игровых обработчиков в BlueMoon | Вне scope netDM-core |

Правило: игровые домены и обработчики не возвращаются в C# Host; они реализуются в DM
поверх generic IPC v2.
