# Архитектурные решения

Актуальные решения для завершённого нейтрального ядра:

- [ADR-0008](0008-benchmarks-outside-host.md) — инструменты бенчмарков отделены от production Host;
- [ADR-0009](0009-budget-wait-before-dequeue.md) — bounded scheduler резервирует полосу доставки до изъятия работы из очереди;
- [ADR-0012](0012-netdm-runtime-boundary-and-clock.md) — BYOND владеет игровыми эффектами, Host — сетевым состоянием и симуляцией на Game Clock.

Решения, относившиеся к удалённым IPC 1.x, `NetDM.Services` и `NetRun.*`, из активного
набора исключены.
