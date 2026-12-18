# Журнал фактов

## 18.12.2026 — завершение netDM-core

- Core/Host переведены на единственный target-путь: `AuthoritativeNetworkRuntime`,
  `DiscreteEventTransport`, Game Clock, generic IPC v2.
- Удалены legacy IPC 1.1/1.2, `NetDM.Services`, `NetRun.*`, `NetDM.ResearchExport`,
  game-specific APC/device/diagnostics типы, старые тесты и BlueMoon-скрипты.
- Native bridge очищен до framed-only; DM-мост объединён в `dm/netdm_bridge.dm`, фасад —
  `dm/ssnetdm.dm`.
- Обновлены `check-all.ps1`, GitHub Actions, architecture guard, контрактные проверки,
  README, архитектурная документация и тестовое руководство.
- Проверено: Host/BenchmarkHost Release 0/0, SmokeTests PASS, IPC v2 contract/gen/guard
  PASS, Host IPC PASS, native ABI/limits/queues PASS, DreamDaemon v2 PASS,
  `check-all.ps1 -Only all` 10/10 (`TestResults/check-all-20261218-112835/`),
  benchmark HTTP integration PASS.
