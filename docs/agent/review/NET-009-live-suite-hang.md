# NET-009: зависание Host в Round 2 живого набора — материалы для архитектурного ревью

Дата: 29.11.2026, Harness. Пара: core `5ad00f3`, game `a851d20`, DLL `87cc8e8a…` (FLS), DMB
`TestResults/audit/dmb`. Артефакты: `TestResults/net-009/round2/` (`FACTS.txt`, `FAILURES.txt`,
`host-readiness-trace.log`, `round2-dd.log`, `round2-host.log`, `logs/`), лог раундов
`TestResults/net-009-three-rounds.log`.

## Что произошло

- Round 2: 02:37:41 старт; Host поднялся и отвечал `/api/readiness/game` 200 с 02:38:48 по 02:38:58
  (в мире 598→648 узлов, `lastFactSequence=10`).
- 02:39:02 Host перестал отвечать на HTTP: **214 последовательных таймаутов** probes по 2 с до конца
  раунда; Host-процесс на момент снимка отсутствует, но лог Host содержит только startup-строки, т.е. на
  момент 20-минутного таймаута он расценивался как живой и был снят скриптом.
- DreamDaemon продолжал тикать и тесты упирались в свои 180-секундные ожидания; раунд завершился
  `DreamDaemon timed out` после 20 минут, `unit_tests.json` не записан (repeat-script показал
  `failed: none`, т.к. RESULT-строк нет).
- Разбор dd-лога Round 2 (`round2-dd.log`) дал 6 падений/таймаутов:
  `netdm_observe/netrun_door_slice` (72 с), `netdm_observe/netrun_client_life`, `netdm_observe/netrun_client`,
  `netdm_observe`, `netdm_observe/area_map`, `netdm_observe/area_map/node_attachment` (≈180 с каждый).
  Причина одинаковая в 5 из 6: `Observe must publish the initial map (phase=none published=0 fence=0
  pending=none facts=0 … endpoints=0/58 unsettled=58 … published=0 …)`, т.е. после зависания Host
  DM-адаптер не получил/не опубликовал исходную карту, а тесты ждали IPC-ответы.
- WER/Application Error событий в 02:39 нет; `Environment.ExitCode` Host неизвестен (скрипт не печатал).

## Почему это фундаментально

1. **Host может «тихо зависнуть» под живой нагрузкой, не отвечая HTTP и не завершаясь** — супервизия
   процесса (TGS/агент) такой случай не увидит (health-check в реальности упал бы, но стенд этого не
   делает), а DreamDaemon ждёт IPC до собственных таймаутов. Это нарушает контракт «наблюдаемый отказ,
   затем реконнект/снапшот» из ADR-0011 и делает живой набор недетерминированным.
2. **Тестовый харнесс не диагностировал отказ**: HTTP-probe таймауты игнорировались до 20-минутного
   лимита; выход Host по worker-fault (exit 70) тоже не распознавался; dd-лог сохранялся, но repeat-script
   не извлекал FAIL-строки без `unit_tests.json`. Round 2 потерян как прогон.
3. Найденный код-путь: `GameNetworkService.SuperviseAsync` при остановке packet/reroute worker'а по
   дизайну делает `Environment.ExitCode = 70` и `StopApplication()`; при этом в логах Host (warning level)
   могло не остаться сообщения, если stdout не был вычитан. Нужно различать «worker fault → exit 70» и
   «зависание»; оба сейчас выглядят как «Host пропал».

## Гипотезы (проверять, не считать доказанными)

- ThreadPool starvation / блокировка Kestrel: 628-узловая станция + netdm_observe + bridge; в состоянии
  DM видно `fire_gap=221ms`, `poll_gap=1000ms`. Возможна конкуренция за `PriorityWorkScheduler`/reroute
  или блокирующий native-мост.
- Дедлок native bridge worker'а (named pipe/потоки) — HTTP не зависит напрямую, но threadpool exhaustion
  через синхронные ожидания возможен.
- Worker fault по дизайну (exit 70) + потерянный critical-лог: тогда это не зависание, а штатный выход,
  который не увидели из-за буферизации stdout; надо снять `dotnet-dump`/`dotnet-counters` в момент отказа.

## Что уже сделано (harness)

- `scripts/test-bluemoon-unit.ps1`: fail-fast при `Host exited` (печатает exit code) и при 15 подряд
  неудачных readiness-probe (печатает `Host stopped responding to readiness probes`); Host-лог
  сохраняется в `netdm-unit-host.log` в любом случае.
- `scripts/repeat-live-suite.ps1`: эти маркеры превращаются в явные отказы раунда
  (`environment:host_exit_<code>`, `environment:dreamdaemon_timeout`), чтобы пересечение раундов было честным.
- Round 3 запущен с fail-fast по выходу Host; полная последовательность шагов для следующего прогона —
  K-29.

## Требуется от Codex/владельца

- Решение по приоритету: считать «тихое зависание Host» HIGH-дефектом NET-009/ADR-0011 и включить его в
  NET-002/NET-011, а не только в тестовый долг.
- Направление диагностики: при срабатывании probe-fail-fast автоматически снимать `dotnet-dump collect`
  + `dotnet-counters`/`dotnet-stack` с Host (или включить `HostOptions.ShutdownTimeout`/health-логи), затем
  воспроизвести на фокусном наборе (`netrun_client_life` + `netdm_observe/area_map`) без полного раунда.
- После исправления — повторный запуск трёх раундов NET-009 на той же паре; round2-артефакты хранить как
  доказательство (не перезаписывать).
