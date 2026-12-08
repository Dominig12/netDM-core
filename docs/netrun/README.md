# NETRUN — документация

Целевая спецификация — `NETRUN_Implementation_Specification_RU.md` (у владельца проекта, вне репозитория).
Текущая сводка — [status.md](status.md); канон разработки — [docs/agent/CURRENT_STATE.md](../agent/CURRENT_STATE.md); исторический журнал — [history/status-journal-2026-11.md](history/status-journal-2026-11.md). Этот файл только связывает документы.

| Документ | О чём |
|---|---|
| [t0-audit.md](t0-audit.md) | Аудит обоих репозиториев: карта решения, модель потоков, очереди, IPC, точки расширения, инвентарь DM-устройств, baseline, соответствие MUST |
| [migration-matrix.md](migration-matrix.md) | Решение по каждому механизму: reuse / adapt / replace / remove / defer, с обоснованием и этапом |
| [architecture.md](architecture.md) | Целевые слои, направление зависимостей, владение состоянием, конвейер действия, ресурсы, права, каналы проверки |
| [ADR-0011](adr/0011-n3-contract-and-runtime-ownership.md) | Границы N3, IPC 1.2, жизненный цикл эффекта и этапы миграции |
| [Совместная диагностика](station-diagnostics.md) | Первый игровой сценарий и приоритет подключения устройств |
| [Оборудование и вход в сеть](equipment-access.md) | Точки входа, профили, регистрация машин и сценарии приёмки |
| [Игровой сценарий оборудования](station-device-journey.md) | Генератор, физические команды, цифровые действия и совместная диагностика |
| [adr/README.md](adr/README.md) | ADR-0001…0006: размещение, один писатель, реестр действий, сборка без `.sln`, ограничения стенда, виртуальные ресурсы; ADR-0007 — снятие легаси, ADR-0008 — бенчмарки вне production-хоста, ADR-0009 — резерв полосы планировщика |
| [roadmap.md](roadmap.md) | Этапы N0…N9 с зависимостями и gates |
| [status.md](status.md) | Краткая сводка: пара, проверенное, открытые ворота; полный журнал — [history/](history/) |
| [legacy-removal.md](legacy-removal.md) | Очередь снятия легаси: что удаляется, почему и чем проверено (ADR-0007) |
| [policy/](policy/) | Канонический экземпляр общих правил v3 (роли, риск, мультиагентность, тесты, документация, аудит наследия). Копия в игре — `MOLOT:docs/netrun/policy/`; правится здесь, в игру синхронизируется |

## Быстрые команды

```powershell
dotnet build src/NetDM.Host -c Release                 # сборка всего C#-слоя, 0 предупреждений
dotnet run --project tests/NetRun.Tests -c Release     # домен NETRUN (584 утверждения)
dotnet run --project tests/NetDM.SmokeTests -c Release # транспорт и сервисы
pwsh -NoProfile -File tests/host-ipc.ps1               # живой Host через IPC: NETDM_IPC_PASS
pwsh -File scripts/gen-ipc-contract.ps1 -Check         # сгенерированные контракты не устарели
pwsh -File scripts/check-ipc-contract.ps1 -GameRepository <MOLOT>  # DM↔C# операции: IPC_CONTRACT_PASS
pwsh -File scripts/check-all.ps1 -Only host            # группа проверок Host целиком
```

Состав слоёв: `NetRun.Content` (игровые фронтенды), `NetRun.Observability` (проекции),
`NetRun.Runtime` (IR/планировщик), `NetRun.Core` (домен), `NetDM.Services`/`NetDM.Core` (транспорт),
`NetDM.Host` (composition root). Единый IPC-контракт — [contracts/README.md](../../contracts/README.md).

## Границы, которые нельзя размывать

1. `NetDM.Core` не знает о NETRUN и о DM.
2. `NetDM.Services` — транспортные контракты; игровой контент туда не добавляется (существующий переносится, см. матрицу T-09…T-12).
3. `NetRun.*` зависит от `NetDM.*`, не наоборот.
4. Только `NetDM.Host` собирает оба слоя (ADR-0001).
5. Ни одно игровое сетевое взаимодействие не идёт в обход NETDM (G-001, INT-001).
## Состояние на конец сессии 26.11.2026 (HISTORICAL)

| Проверка | Результат |
|---|---|
| Домен (`tests/NetRun.Tests`) | написано 481 прежних + `DefenderTests`; прогон — по команде владельца |
| Сборка (`dotnet build src/NetDM.Host`, `tests/NetRun.Tests`) | **0 предупреждений, 0 ошибок** |
| Типы окна (`yarn tgui:tsc`) | PASS (exit 0) |
| Окно (`jest NetrunView`) | 29 прежних + 11 новых (слои карты, трафик); прогон — по команде владельца |
| Живой мир (`scripts/bluemoon-netdm-tests.txt`) | последний измеренный: **23 из 24**, единственное падение `door_station` — в герметичном мире нет кнопок blast-дверей |
| Сквозной путь NETRUN в игре | ядро → присутствие → переход по маршруту (`netrun_client_life`) |

За второй заход 26.11.2026 добавлены: след защитника в знаниях (§9.4), тревога от сноса ICE и от гостя
у закрытого хоста, IDS как компонент защиты, затухание тревоги на тике, слои карты (движение, тревога,
свежесть), вкладка «Трафик» и пять способностей §8.2 (`net.disrupt`, `net.drain`, `net.shield`,
`net.cloak`, `net.reveal`) с настоящим потребителем маскировки. Подробности и границы —
[history/status-journal-2026-11.md](history/status-journal-2026-11.md) §32–§37.

## Baseline Harness от 29.11.2026

Каноническое состояние, очередь, реестр аудита и передача — теперь в [docs/agent/](../agent/):
`CURRENT_STATE.md`, `TASK_QUEUE.md`, `AUDIT_REGISTRY.md`, `HANDOFF.md`, `KNOWN_ISSUES.md`, карточки `tasks/`,
отчёты `audit/`, пакет ревью `review/ARCH_REVIEW_PACKET.md`. Исторический журнал вынесен в
[history/status-journal-2026-11.md](history/status-journal-2026-11.md) (запись §42 о baseline 29.11 сохранена).

Фактический baseline 29.11.2026 (грязное дерево, пара `5ad00f3` + `a851d20`): сборка 0/0; `NetDM.SmokeTests`
PASS; домен **631 утверждение** PASS; `host-ipc` `NETDM_IPC_PASS`; контракт `IPC_CONTRACT_PASS`; BYOND smoke
world `NETDM_WORLD_PASS`; герметичная DM-сборка 0/0; TGUI `tsc` exit 0 и jest 11 suites / 127 tests PASS;
фокусный живой набор среза N3 — 5/5 PASS после исправления K-01.

Открыто и не считается зелёным: полный живой набор (NET-009), нагрузочный baseline после архитектурного
прохода (NET-011), незавершённая миграция ADR-0008 L8-4 в CI (NET-005), HIGH-дефекты среза N3 (NET-004).
Слой пакетов на карте и квитанции с концами маршрута уже реализованы (§40); из прежнего списка остаются
мост principal→identity и способности FREEZE/SILENCE/JAM/DASH. Причина падения `door_station` подлежит перепроверке.

Результат архитектурного ревью и свежего прогона — [CURRENT_STATE](../agent/CURRENT_STATE.md).
