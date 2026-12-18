# ADR-0008 — бенчмарки живут вне production Host

**Принято.** `NetDM.Benchmarks` и `NetDM.BenchmarkHost` — отдельный разработческий
инструмент с собственным HTTP-портом (по умолчанию 5080) и Observatory. Они зависят от
`NetDM.Core`, но не от `NetDM.Host`, не имеют IPC-моста и не входят в production-бинарь.

Production `NetDM.Host` не содержит `/api/benchmark*`, `/api/comparison*` или UI
Observatory. Синтетические профили и A/B-замеры запускаются через BenchmarkHost; их
результаты лежат в `benchmarks/results/`. Это сохраняет production Host нейтральным и
позволяет развивать оптимизации `SharedMediumNetwork`, `RadioPacketTransport`,
`PriorityWorkScheduler` и маршрутизаторов без игровых зависимостей.
