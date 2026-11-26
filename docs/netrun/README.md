# NETRUN — документация

Целевая спецификация — `NETRUN_Implementation_Specification_RU.md` (у владельца проекта, вне репозитория).
Текущее состояние кода — [status.md](status.md). Этот файл только связывает документы.

| Документ | О чём |
|---|---|
| [t0-audit.md](t0-audit.md) | Аудит обоих репозиториев: карта решения, модель потоков, очереди, IPC, точки расширения, инвентарь DM-устройств, baseline, соответствие MUST |
| [migration-matrix.md](migration-matrix.md) | Решение по каждому механизму: reuse / adapt / replace / remove / defer, с обоснованием и этапом |
| [architecture.md](architecture.md) | Целевые слои, направление зависимостей, владение состоянием, конвейер действия, ресурсы, права, каналы проверки |
| [adr/README.md](adr/README.md) | ADR-0001…0006: размещение, один писатель, реестр действий, сборка без `.sln`, ограничения стенда, виртуальные ресурсы; ADR-0007 — снятие легаси, ADR-0008 — бенчмарки вне production-хоста, ADR-0009 — резерв полосы планировщика |
| [roadmap.md](roadmap.md) | Этапы N0…N9 с зависимостями и gates |
| [status.md](status.md) | Что сделано, что реально проверено, технический долг, что осталось |
| [legacy-removal.md](legacy-removal.md) | Очередь снятия легаси: что удаляется, почему и чем проверено (ADR-0007) |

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
## Состояние на конец сессии 26.11.2026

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
[status.md](status.md) §32–§37.

Работа не завершена: остались слой пакетов на карте (нужны концы маршрута в квитанции транспорта),
мост principal→identity для опознания нарушителя, остальные способности §8.2 (FREEZE/SILENCE/JAM/DASH),
легаси-слой L-8 (первый прогон CI), `door_station` и проверочный проход по всему написанному. Точки
входа и препятствия — в [status.md](status.md) §37.