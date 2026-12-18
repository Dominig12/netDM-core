# Документация netDM-core

**ACTIVE.** Ядро и production Host завершены в целевом объёме; legacy IPC 1.x и игровые
C#-проекты удалены. Интеграция BlueMoon — следующий отдельный этап.

| Документ | Содержание |
|---|---|
| [target-architecture.md](target-architecture.md) | нормативная спецификация владения, слоёв, времени, IPC v2 и приёмки |
| [architecture.md](architecture.md) | фактическая структура реализации и границы сборки |
| [roadmap.md](roadmap.md) | выполненные фазы A–H и следующий этап BlueMoon |
| [status.md](status.md) | краткое состояние и обязательные проверки |
| [ADR-0008](adr/0008-benchmarks-outside-host.md) | бенчмарки и Observatory вне production Host |
| [ADR-0009](adr/0009-budget-wait-before-dequeue.md) | bounded scheduler и резерв полосы доставки |
| [ADR-0012](adr/0012-netdm-runtime-boundary-and-clock.md) | владение сетью, игровые эффекты и Game Clock |
| [../agent/CURRENT_STATE.md](../agent/CURRENT_STATE.md) | каноническое состояние и результаты проверок |
| [../agent/TASK_QUEUE.md](../agent/TASK_QUEUE.md) | очередь работ |
| [../byond-bridge.md](../byond-bridge.md) | native ABI, DM bridge и SSnetDM |
| [../../contracts/README.md](../../contracts/README.md) | IPC v2 wire-контракт и генерация |
| [../../docs/testing-guide.ru.md](../testing-guide.ru.md) | команды проверки |

Каталог [../archive/](../archive/README.md) содержит только исторические материалы,
которые не являются описанием текущего кода.
