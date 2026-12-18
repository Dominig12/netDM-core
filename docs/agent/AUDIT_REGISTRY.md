# Реестр ревизии наследия

Обновлено 18.12.2026. Исходная точка:
`netDM-core@c46d72e73d7ff9fed4be983f44617dfbb5a1a20a` (dirty prior work) и второй
checkout Core `0d14987b07bfa8685cc8a9839539acea60d12c9a`; BlueMoon checkout не изменялся.

| Область | Действие | Доказательство |
|---|---|---|
| IPC 1.1/1.2 и генераторы | Удалено | `check-architecture.ps1`, отсутствие файлов |
| `NetDM.Services`, `NetRun.*`, `NetDM.ResearchExport` | Удалено | project graph Host → только Core |
| Game-specific APC/device/diagnostics Core | Удалено | Core repository и guardrails |
| Старый Host runtime (`GameNetworkService`, `PipeHostedService`, snapshot stage) | Заменено v2-only сервером | Host IPC v2 PASS |
| Native bridge legacy JSON-lines/60 KiB | Удалено | limits/queues/native v2 integration PASS |
| BlueMoon scripts/deploy/legacy docs | Удалено | репозиторий содержит только core-инструменты |
| Generic optimizations | Сохранено | `NetDM.SmokeTests` PASS, BenchmarkHost build PASS |

Не выполнялось в текущей среде: независимое ревью и живой BlueMoon-раунд (следующий этап).
