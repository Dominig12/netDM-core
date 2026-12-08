# Реестр ревизии

Обновлено: 29.11.2026 (NET-001/NET-003). Baseline-пара: `netDM-core` `5ad00f3` + `MOLOT-BlueMoon-Station`
`a851d20` (оба дерева грязные — незакоммиченный срез N3). Метод: код + воспроизводимые прогоны, без доверия
журналам. «Проверка» фиксирует, чем подтверждено: команда/тест/лог или «чтение кода (не воспроизведено)».
Полные отчёты — `docs/agent/audit/NET-001-csharp.md`, `NET-001-dm.md`, `NET-001-tgui.md`,
`NET-001-tests-ci-docs.md`, `NET-003-content.md`.

Перепроверка от 29.11.2026 — [NET-002: доказательства и поправки](review/NET-002-source-review.md).
Строки B сохраняют результаты исходного прогона Harness.

ID: `R` — процесс/состояние, `B` — baseline, `C` — C#, `D` — DM/мост/контракт, `T` — TGUI, `P` — тесты/CI/доки,
`N` — контент (NET-003), `F` — ложные находки. Severity: blocker / high / medium / low.

## 1. Процесс и состояние

### Повторная ревизия NETRUN, 05.12.2026

Срез рабочего дерева поверх Core `d0b973c` и BlueMoon `ab62c8f96a`.

| Наблюдавшийся дефект | Исправление | Регрессия |
|---|---|---|
| Команда встроенному сервису считалась выданной ещё в очереди. Потеря подтверждения занимала слот. | Host различает ожидание выдачи и подтверждения, проверяет срок и политику при выдаче. | `NetDM.SmokeTests`, сценарии очереди Host |
| Очередь Shell повторно читала карту игрока, отказ без полезной нагрузки оставался в ожидании. Поздняя страница каталога могла закрыть новый поиск РНД. | DM фиксирует права при отправке и сопоставляет квитанции и страницы с активным запросом. | `netdm_query_replies` |
| По одному сервису сохранялся единственный ключ подписки получателя. Удаление устройства с конфликтующим именем затрагивало владельца. | Обратный индекс хранит все ключи. Снятие подписки отзывает подтверждение в пути. Очистка проверяет владельца. | `netdm_subscription_lifecycle` |
| Позднее чтение диска заменяло черновик. Подтверждение записи могло перейти на другой носитель. | Редактор принимает только ответ своей операции, подтверждение привязано к носителю и файлу. | `NetdmTerminal.test.tsx` |
| Списки исходников свежего экспорта и повторной сборки расходились. | Один манифест перечисляет исходники DM и TGUI, ресурсы и удаляемые из базового архива файлы. | `netdm-source.json`, SHA-256 исходных и экспортированных файлов |

| ID | Путь / SHA | Доказательство | Требование | Риск | Решение | Статус / проверка |
|---|---|---|---|---|---|---|
| R-01 | `docs/agent/*` обоих репозиториев, 28.11 08:31 | Канонические CURRENT_STATE/TASK_QUEUE/AUDIT_REGISTRY/HANDOFF были пустыми шаблонами v3 при развитом коде (631 утверждение домена, 22 DM-интеграции); прежние журналы кончались 27.11 (`status.md` §41) | MULTI_AGENT_POLICY, CONTEXT_POLICY | high: следующий агент не может определить состояние | Заполнены CURRENT_STATE/HANDOFF/PROGRESS/DECISIONS/KNOWN_ISSUES, очередь, карточки, отчёты | Закрыто этой сессией |
| R-02 | Оба репозитория, dirty | `git status`: core 28 M + 5 ??, game 20 M + 3 ??; срез нигде не описан; контракт изменён (`netrun_complete` удалён, `operations=70`) | LEGACY_AUDIT п.1/2; MULTI_AGENT_POLICY (пара SHA) | high: незакоммиченная половина контракта | NET-004; commit не выполнялся (DECISIONS D-002) | Открыто → NET-004 |
| R-03 | Корневой комплект v3 (`README.md`, `PROMPTS.md`, `docs/*.md`) | AGENTS ссылаются на `docs/netrun/{TESTING_STRATEGY,MULTI_AGENT_POLICY,…}.md` — их не было; установка v3 (README п.3) не выполнена | DOCUMENTATION_POLICY | medium | D-001: 14 файлов установлены в `docs/netrun/policy/` (канон — ядро) и в игру; индексы в README | Закрыто; 14+14 файлов |
| R-04 | `docs/netrun/status.md` (156 КБ), `docs/archive/*` (605 КБ), `docs/integration-contracts.ru.md` (173 КБ) | Журнал используется как «текущий статус»; §20/§23/§35–37 устарели (L-3/L-4 сняты, пакетный слой сделан) | DOCUMENTATION_POLICY | medium: дорогой handoff, ложные приоритеты | NET-013 | Открыто → NET-013 |
| R-05 | `docs/netrun/adr/0005-*.md` | ADR-0005: «тулчейна/Docker нет, живой DreamDaemon заблокирован» — ложно: BYOND 516.1688, MinGW toolchain, `netdm_byond.dll`; 29.11 `NETDM_WORLD_PASS` | DOCUMENTATION_POLICY | medium: действующий «блокер» устарел | NET-013: SUPERSEDED + факт | Открыто → NET-013 |
| R-06 | `MOLOT-BlueMoon-Station/README.md` | Upstream-README без упоминания netDM/NETRUN; инструкция только в `docs/netrun/README.md` | DOCUMENTATION_POLICY | low/medium | NET-013: раздел в README игры | Открыто → NET-013 |
| R-07 | Ветки обоих репозиториев | core ahead 5, game ahead 4; пара коммитов 27.11 01:04 синхронна | MULTI_AGENT_POLICY | medium | HANDOFF фиксирует пару SHA и dirty; публикация — с разрешения владельца | Открыто (ожидает владельца) |

## 2. Baseline (29.11.2026, грязное дерево)

| ID | Команда | Результат | Статус |
|---|---|---|---|
| B-01 | `dotnet build src/NetDM.Host -c Release` | 0 предупреждений, 0 ошибок | PASS |
| B-02 | `tests/NetDM.SmokeTests` | PASS | PASS |
| B-03 | `tests/NetRun.Tests` | 631 утверждение PASS | PASS |
| B-04 | `tests/host-ipc.ps1` | `NETDM_IPC_PASS` (153 с) | PASS |
| B-05 | `scripts/gen-ipc-contract.ps1 -Check` | `IPC_CONTRACT_GEN_OK files=3` | PASS |
| B-06 | `scripts/check-ipc-contract.ps1 -GameRepository …` | `IPC_CONTRACT_PASS operations=70 dm2host=64 host_ops=76 bridges=2` | PASS |
| B-07 | `scripts/test-byond-world.ps1 -BridgeDll native/byond/build/netdm_byond.dll` | `NETDM_WORLD_PASS`; DM 516.1688 0/0; init/renegotiate/research/restore/services/commands/overflow(1066)/APC/device-attachment PASS | PASS |
| B-08 | фокусный живой набор N3 (5 тестов) **до K-01** | 4/5 PASS; `netrun_client` FAIL («Действие выполнено.») | FAIL → K-01 |
| B-09 | фокусный живой набор N3 **после K-01** (пересобранный DMB) | **5/5 PASS**, `clean_run.lk: True`; `netrun_door_slice` 41,2 с | PASS |
| B-10 | полный живой набор, `repeat-live-suite -Rounds 2/3` | не выполнялись (тяжёлые) | Не проверено → NET-009 |
| B-11 | 120-с бенчмарки/профили (12k) | не выполнялись (тяжёлые; после ADR-0008 — бенчмарк-хост) | Не проверено → NET-011 |
| B-12 | TGUI `tsc --noEmit` / `jest (Netdm\|Netrun)` | exit 0 / 11 suites, 127 tests PASS (2 прогона, флейков нет) | PASS |

## 3. C# — подтверждённые находки (отчёт `audit/NET-001-csharp.md`)

| ID | Sev | Путь | Доказательство | Требование | Влияние | Решение | Статус |
|---|---|---|---|---|---|---|---|
| C-01 | high | `PriorityWorkScheduler.cs:188–235` | При отказе бюджета терялся permit без dequeue. Smoke дошёл до таймаута второй задачи | ARCH-004 | принятая работа ждёт новой постановки | NET-017 | Локально исправлено, smoke до/после, ожидает независимого ревью |
| C-02 | high | `ServiceRuntime.cs:930–937,964–977,1424–1455` | Удаляются только transient-операции. Для discovery-пробы `false` означает `countsTowardsInitiator` | ARCH-004, SVC-002 | квота ограничена и не восстанавливается для долгоживущих записей | NET-018 | Подтверждено чтением |
| C-03 | medium (INT-001) | `NetDM.Host/Transport/PipeHostedService.cs:87-92,146-163,282-289` | IPC по умолчанию `legacy`: нет fence/sequence/stream, `CurrentUserOnly`, дедлайна чтения; 16 idle-соединений могут вытеснить; автотестами legacy не покрыт (`host-ipc.ps1` всегда v1) | INT-001, SEC | medium/high при развёртывании | NET-006 | Подтверждено чтением |
| C-04 | medium | `NetRunHostService.cs:247-285`, `Actions.cs:556-564`, `Presence.cs:220` | A*/Dijkstra вызываются на тике домена и IPC-потоке под `_gate`, минуя `PriorityWorkScheduler` (`GameNetworkService.cs:475-479`) | ARCH-003/004, производительность | тик/`netrun_*` могут блокироваться (расчётно, без замера) | NET-019 | Подтверждено чтением |
| C-05 | medium | `NetDM.Host/Transport/NetRunHostService.{Devices,Operator,RemoteCommands}.cs` | 434 строки доменных правил среза в Host-адаптере; `tests/NetRun.Tests` не ссылается на Host → только сквозной `host-ipc.ps1` | ARCH-002, TESTING_STRATEGY | регрессии ловятся только интеграционно (K-01 подтвердил) | NET-004/NET-018 | Подтверждено |
| C-06 | medium | `NetRun.Core/Actions.cs:803-820`, `Security.cs:93-98` | `CancelRevoked` закрывает только `Preparing`; комментарии/review §9/A3 утверждают отмену отправленных; в срезе поведение намеренно изменено (transport-owned, тест `RemoteActionTests.cs:130-160`) — доки устарели | SVC-003/AT-08 | расхождение кода и контракта; решения нет | NET-020 | Подтверждено (drift) |
| C-07 | medium | `Actions.cs:507-514,982-999` | Удалён guard «окно ретированных ключей исчерпано → отказ»; вытесненный ключ снова «новый» → возможен повтор эффекта; тест покрывает только «ключ ещё в окне» | SVC-002 | повтор игрового эффекта | NET-020 | Подтверждено чтением |
| C-08 | medium | `IpcContract.g.cs:11,13,27,30` vs `PipeHostedService.cs:258,287,1205` | Сгенерированные лимиты/таймауты контракта не используются (жёсткие значения) | INTEGRATION_CONTRACTS | дрейф кода от источника истины | NET-007 | Подтверждено |
| C-09 | medium (известно) | `NetDM.Services/Research/*`, `Shell/NetShell.cs`, `NetworkLifeRuntime.cs`, `NetworkBotBehaviors.cs`; `NetDM.Host/Research/ResearchHost.cs` | Игровой контент остаётся в транспортном слое (T-09); ADR-0010 вынес только Host/Diagnostics | ARCH-002, architecture.md §1 п.2 | слои размыты, тестируемость | NET-008 | Подтверждено (известный долг) |
| C-10 | medium | `NetRun.Content/**` | Контент видит и использует конкретные `IGameSession.Medium/Packets`, не только `IGameNetwork` | architecture.md §1 п.6 | границы слоя держатся компилятором не полностью | NET-008 | Подтверждено чтением |
| C-11 | medium (гипотеза) | `NetRunHostService.cs:58-75` | Повторный hello того же раунда не сбрасывает NETRUN-домен; устройства/операторы fence-ятся потоком, обычные хосты/гранты — нет | HOST-001 | `Conflict` при переобъявлении | NET-004 (негативы) | Гипотеза (код+) |
| C-12 | low | `NetRunHostService.Operator.cs` | `_latestOperatorSessions` не чистится при выходе (только новый раунд) | ARCH-004 | медленный рост | NET-014 | Подтверждено |
| C-13 | low | `NetRunHostService.Operator.cs:128-137` | `CanDiscover` читает доменные словари без `_gate` (сейчас безопасно только по негласному инварианту) | ARCH-003 | риск при изменении | NET-014 | Подтверждено |
| C-14 | low (гипотеза) | `NetRunHostService.Devices.cs:49-70` | Кэш `RefreshDeviceHosts` не инвалидируется при смене узла endpoint без роста directory revision | HOST-001 | устаревшая привязка | NET-004 | Гипотеза |
| C-15 | low | `NetRunIpcModule.cs` | Имена principal в `netrun_grant/execute` без верхней границы длины (до кадра) | INT-001/SEC | мусорные ключи | NET-004 | Подтверждено |
| C-16 | low | несколько | Неиспользуемые константы контракта, `HostRegistry.Identifiers`, `NetRunRuntime.RebindHost`, лишняя ProjectReference `NetRun.Content → NetRun.Runtime` | ARCH-001 | мёртвый код | NET-014 | Подтверждено |
| C-17 | low | несколько | Устаревшие/задвоенные summary и комментарии (`NetRunIpcModule`, `ServiceRuntime`, `Security.cs`, ADR-0009) | DOCUMENTATION_POLICY | вводит в заблуждение | NET-013/014 | Подтверждено |
| C-18 | low | `GameNetworkService.cs` | Faulted-задачи `SendPacketAsync` могут выпадать из `tasks` без наблюдения исключения | BRIDGE-001 | потеря ошибок | NET-014 | Подтверждено чтением |
| C-19 | medium | `tests/NetRun.Tests.csproj` | Host-адаптер (1025), `NetRun.Content` (3481), `NetRun.Observability` (443) без unit-тестов; legacy IPC не тестируется | TESTING_STRATEGY | слабое покрытие | NET-004/NET-008 | Подтверждено |


Проверено и **не является** дефектом (не «чинить»): исключения `PacketTickRunner` (намеренная политика с
`SuperviseAsync`), удаление текущей записи из `Dictionary` в `foreach` (.NET Core 3.0+), lease допуска пакетов,
семантика `WorkBudgetWindow`, порядок локов (обратного пути нет), рост `_operations` в `ActionPipeline`
(ограничен), MD5 в `WorldSnapshotStage` (контроль целостности, не криптография), `receipt_page` truncation.
Подробно — `audit/NET-001-csharp.md` §7.

## 4. DM / мост / контракт

Сводно по отчёту `audit/NET-001-dm.md` (DM-аудит) и проверкам корневого агента.

| ID | Путь | Доказательство | Требование | Риск | Решение | Статус |
|---|---|---|---|---|---|---|
| D-01 | `MOLOT:code/modules/netdm/netrun_client.dm:424-432` (срез N3) | Живой тест `netrun_client` падал на «Действие выполнено.» вместо исхода Host (assert §24) | §24/UI-003 | medium (ложный успех, регрессия) | K-01: сообщение из результата Host; перепрогон 5/5 PASS | **Закрыто 29.11** |
| D-02 | `MOLOT:code/modules/netdm/netrun_adapter.dm` (срез N3) | Хост на endpoint (`provider`/`providerGeneration`), операторы через weakref, `can_control_door` на DM-стороне; capacityCu 2→4, rateCu 1→2 | HOST-001, SEC-001 | high (см. C-05/RQ-1) | NET-004 + Codex review | Открыто |
| D-03 | `netDM-core/dm/*`, `MOLOT:code/modules/netdm/*` | Генератор покрывает имена и поля прямых обёрток. Handshake/pump, family payload и replies требуют поведенческих проверок | INTEGRATION_CONTRACTS | medium: дрейф поведения | NET-007 | Открыто |
| D-04 | `contracts/ipc-1.1.json` + `NetRunIpcModule.cs` | N3 меняет семантику нескольких операций, включая `netrun_host` и `netrun_execute`, и удаляет `netrun_complete`. Версия осталась 1.1 | INTEGRATION_CONTRACTS | high | NET-007: staged 1.2 | Открыто (K-09) |
| D-05 | `MOLOT:code/modules/netdm/door_control_shadow.dm`, `netdm_services.dm`, `netdm_service_lane.dm` (срез N3) | Добавлен `netrun_control` handler/`netrun_can_operate`; изменена доставка/обработка (deferred delivery) | INT-001/INT-002 | medium | NET-004 | На ревью |
| D-06 | `MOLOT:code/modules/unit_tests/netrun_client_life.dm`, `netdm_observe.dm` | Новые/изменённые тесты среза (`netrun_door_slice`, `netdm_deferred_delivery`); список тестов пополнен | TESTING_STRATEGY | — | — | Проверено живым прогоном |

### 4.1 Дополнение по отчёту `audit/NET-001-dm.md` (DM + native + контракт)

| ID | Sev | Путь | Доказательство | Требование | Влияние | Решение | Статус |
|---|---|---|---|---|---|---|---|
| N-1 | **critical** | `native/byond/netdm_bridge.cpp:65–77,110–117` | В HEAD TLS и длина отправки расходились с 1 МиБ. В текущем dirty diff уже есть граница TLS и 32-битная длина | ABI/безопасность памяти | граница ABI требует проверки | NET-021 | Свежая сборка i386, ABI PASS и 3 072 узла в DreamDaemon. Точный предел и lifecycle на ревью |
| D-07 | high | `netDM-core/dm/netdm_services.dm` vs `MOLOT:code/modules/netdm/netdm_services.dm` | Core-копия отстаёт на ~80 строк поведения (allows_yield/отложенные команды, capture_event, weak-реестр); заголовок «Vendored … Update together» | MULTI_AGENT_POLICY, INTEGRATION_CONTRACTS | core-smoke проверяет не тот диспетчер, что работает в игре | NET-022 | Подтверждено сравнением |
| D-08 | high | `contracts/ipc-1.1.json`, генератор | Поля прямых обёрток генерируются. Внутренние факты, ручные family payloads и семантика reply вне проверки | INTEGRATION_CONTRACTS | дрейф не виден сборке/CI | NET-007 | Подтверждено |
| D-09 | medium | `contracts/ipc-1.1.json` (`wireKeys`/`repliesTo`/`moduleOwners`) | Эксперимент: правка host2dm-метаданных проходит `-Check` — не генерируются | INTEGRATION_CONTRACTS | host2dm-документы = комментарий, не контракт | NET-007 | Подтверждено экспериментом |
| D-10 | medium | `.github/workflows/build.yml`, `netdm-branch-check.yml` | CI ядра запускает `check-ipc-contract` **без** `-GameRepository` (`files=2/bridges=1`); CI игры не запускает чекер; вендоренная MOLOT-копия и не-мостовые DM-файлы не проверяются | MULTI_AGENT_POLICY | межрепозиторный дрейф не ловится в CI | NET-005/NET-007 | Подтверждено прогонами |
| D-11 | medium | `scripts/check-ipc-contract.ps1` | Грубая эвристика по литералам: переоценивает accepted ops (76 против 64 dm2host), принимает коды ошибок/легаси-алиасы; `IpcOperations` — мёртвый код, диспетчеризация на литералах | TESTING_STRATEGY | ложное чувство контрактной проверки | NET-007 | Подтверждено |
| D-12 | medium | `IpcContract.g.cs` vs `PipeHostedService.cs`/DM | 6 протокольных констант контракта не подключены: 5 с/30 с/5 с, 50 тиков, 32/256 жёстко дублируются; правка контракта молча не меняет поведение | INTEGRATION_CONTRACTS | дрейф констант | NET-007 | Подтверждено |
| D-13 | medium | DM family-операции (`netrun_*`, `research_*`, `network_life`) | Генерируются префиксным guard'ом: удаление операции из контракта не меняет DM-файлы; DM может отправить любой `netrun_*` | INTEGRATION_CONTRACTS | контракт не закрывает набор операций | NET-007 | Подтверждено |
| D-14 | medium | `MOLOT:network_diagnostics.dm`, `netrun_client.dm`, `netdm_service_lane.dm` | Диагностика завершает отправленные запросы при reset. Риск прямого callback оператора остаётся. Просрочка вызывает ресинк, отказной ACK повторяется трижды | HOST-001/BRIDGE-001, UI/UX | восстановление сессии и окна | NET-004/009 | Утечка общего pending не подтверждена, отдельная гипотеза для enter/leave |
| D-15 | low/info | `netrun_client.dm`, `netdm_bridge.dm`, `native/*` | L-3/L-4/L-5, N-2, W-1: мёртвые ветки клиента, `declare()` копирует весь `wanted` (до 4096) на тике; устаревший комментарий «48 КиБ»; безопасность окна — явных дыр не найдено | поддерживаемость | низкое | NET-004/014 | Чтение кода |
| D-16 | medium (гипотеза) | `MOLOT:code/controllers/subsystem/netdm_observe.dm` | T-1: подсистема `wait=1` (~10 Гц) с полным pump/lane/6 интеграций каждый fire; стоимость тика не измерена | производительность | риск лагов мира при плотной станции | NET-019 | Не проверено (бенчмарки запрещены) |

## 5. TGUI (отчёт `audit/NET-001-tgui.md`)

| ID | Sev | Путь | Доказательство | Влияние | Решение | Статус |
|---|---|---|---|---|---|---|
| T-01 | **high** | `NetdmSpace.tsx:1708-1716`, `netrun_client.dm:638-647` | Встроенный NETRUN рендерит только `PlayerPanel`; полное окно — админский `R_DEBUG` | игрок теряет программы/ядро/бэкапы/агентов/трафик (UI-001) | NET-004 (K-03) | Подтверждено |
| T-02 | **high** | `NetrunView.tsx:730`, `netrun_client.dm:265–297`, `NetRunIpcModule.cs:554–563` | `backup` теряется на пути DM → Host, как в игровом HEAD | restore недоступен | NET-004 (K-04) | Подтверждено |
| T-03 | **high** | `NetrunView.tsx:174–182`, `DigitalLife.cs:140–220` | UI не отправляет commit, как в игровом HEAD. Host-тест умеет выполнить commit напрямую | LIFE-001 через обычный UI | NET-004 (K-05) | Подтверждено. Нужен уникальный билет плана |
| T-04 | high→med | `netrun_client.dm:13,602-607`, `NetRunIpcModule.cs:306`, `NetRunProjector.cs:92,96,111,215` | Проекция молча режется до 64 хостов; `knowledge.total` по обрезанной странице | игрок не видит полный список (против §41 «8192») | NET-012 (K-06) | Подтверждено |
| T-05 | medium | `NetdmSpace.tsx:1175-1184,1648-1668`, `NetrunView/model.ts:193-200` | При входе карта подменяется разреженной без флагов устройств/радио/устаревания; легенда «Устройства» пуста | UI-003/визуализация | NET-012 | Подтверждено |
| T-06 | medium | `NetdmTopology/model.ts:89-90,118-120,133-141` | Клиент молча режет топологию до 4096 узлов / 8192 связей (сервер обещает 10–20k) | потеря данных без признака | NET-012 | Подтверждено |
| T-07 | medium | `scene.ts:806-816`, `NetrunView/model.ts:546-575` | Тревога/устаревание/недоступность — только цвет; текстовые хелперы мёртвы | нарушение UI_UX_GUIDELINES «не только цвет» | NET-012 (K-13) | Подтверждено |
| T-08 | medium | `NetrunView.tsx:696-706`, `NetdmTopology/index.tsx:222-227` | pan/zoom карты теряется при переключении вкладок в отдельном `NetrunView` | UI-002 | NET-012 | Подтверждено |
| T-09 | medium | `NetdmSpaceDock.tsx:69-85`, `NetdmSpace.tsx:871,1041-1045` | Скрытые панели дока размонтируются: теряются черновик чата/профиль/скролл | UI-002 | NET-012 | Подтверждено |
| T-10 | medium | `model.test.ts:69-170`, `NetrunView.test.tsx:165-175`, `index.test.tsx:18-33` | Тесты закрепляют мёртвый код и не проверяют живой слой; restore/migrate-тесты зелёные при сломанном поведении | TESTING_STRATEGY | NET-004/NET-012 | Подтверждено |
| T-11 | low | `NetrunView.tsx:290-292`, `NetRunProjector.cs:69` | `available` (=powered && operational) подписан как «Питание» | неверная подпись | NET-012 | Подтверждено |
| T-12 | low | `NetworkMap.tsx:106,118-126` | Нет fallback при отказе рендерера (пустая область 420px) | UX | NET-012 | Подтверждено |
| T-13 | low | `PlayerPanel.tsx:144`, `netrun_client.dm:426` | Дедупликация notice по `startsWith('Команда принята.')` | хрупко | NET-004/012 | Подтверждено |
| T-14 | low | `PlayerPanel.tsx:4-33`, `NetrunView.tsx:43-52,332-348`, `NetdmSpace.tsx:268-321` | Дрейф/дубли словарей статусов и названий | сопровождение | NET-012 | Подтверждено |
| T-15 | low (гипотеза) | `NetrunView/model.ts:207-246,249-277`, `NetdmSpace.tsx:202-209` | `Panel` не нормализуется: порча `hosts` роняет окно | UX-стабильность | NET-012 | Гипотеза |
| T-16 | low | `NetdmSpace.tsx:28-35`, `NetdmTopology/index.tsx:24-32` | Дублированный глобальный `ResizeObserver`-слушатель, не снимается | утечка | NET-012 | Подтверждено |
| T-17 | info | `NetdmSpace.tsx:1226-1230` | При активации присутствия окно авто-шлёт `hack_keys` (скрытый трафик) | честность UI | NET-012 | Подтверждено |
| T-18 | info | `NetdmSpace.tsx` 1865 строк, `scene.ts` 1202 | Монолитность, `eslint-disable complexity` | сопровождение | NET-014 | Подтверждено |

## 6. Тесты, CI, документация

| ID | Путь | Доказательство | Требование | Риск | Решение | Статус |
|---|---|---|---|---|---|---|
| P-01 | `netDM-core/tests/host-integration.sh:104,119,136,155,204,213,226,231,242,245,266,354,363,404,482` | Скрипт запускает оба хоста (5087/5080), но suite/packets и `metrics["benchmark"]` запрашивает у игрового хоста, где после ADR-0008 маршрутов нет → шаг CI обязан падать | ADR-0008 L8-4 | high для CI | NET-005 (K-02) | Подтверждено чтением; CI не прогонялся |
| P-02 | `.github/workflows/gameplay-benchmark.yml:8,35-39`, `scripts/compare-gameplay.py:145` | Workflow стартует только игровой хост; скрипт ходит на 5087 за `/api/benchmark-suite/*`; триггер пути — удалённый `src/NetDM.Host/Benchmarks/**` | ADR-0008 | high для CI | NET-005 (K-02) | Подтверждено |
| P-03 | `src/NetDM.Host/wwwroot/{app.js,index.html}` | UI обсерватории в игровом хосте зовёт `/api/benchmark*`, `/api/comparison*`, `/api/benchmark-suite*`; `NetDM.BenchmarkHost` статику не отдаёт → панели мертвы | ADR-0008, UI/UX | medium | NET-005 | Подтверждено |
| P-04 | `docs/netrun/legacy-removal.md` L-8 | Утверждает, что L8-4 выполнен («оба процесса»), фактически P-01/P-02 | DOCUMENTATION_POLICY | medium | NET-005/NET-013 | Подтверждено |
| P-05 | `.github/workflows/build.yml` | NetRun.Tests, gen/check IPC-контракта, host-ipc добавлены в оба job'а | TESTING_STRATEGY | — | — | Проверено |
| P-06 | `TestResults/` | 47+ каталогов логов вне git; не привязаны к паре SHA | TESTING_STRATEGY | low | NET-013 | Открыто |
| P-07 | CI-набор vs TESTING_STRATEGY | Нет job'ов: полная DM-сборка/живой набор, TGUI-тесты, native-мост world (кроме bridge ABI), golden-frame, property/fuzz для IPC-парсера | TESTING_STRATEGY | medium | NET-005/NET-007 (частично) | Открыто |

### 6.1 Дополнение по отчёту `audit/NET-001-tests-ci-docs.md`

| ID | Sev | Путь | Доказательство | Требование | Влияние | Решение | Статус |
|---|---|---|---|---|---|---|---|
| P-08 | **high** | `.github/workflows/build.yml:9,45`; `netdm-branch-check.yml` | Ни один CI не проверяет межрепозиторную интеграцию: CI ядра клонирует только ядро, CI игры — только игру; `check-ipc-contract` без `-GameRepository` | MULTI_AGENT_POLICY, INTEGRATION_CONTRACTS | контракт DM↔C# в CI сужен до одной копии | NET-005/NET-007 | Подтверждено |
| P-09 | **high** | CI-набор обоих репозиториев | DM-мир и 35 netDM-тестов не запускаются ни в одном workflow; ветка интеграции компилируется, но не тестируется; `ci_suite` — только master | TESTING_STRATEGY | живая интеграция не защищена CI | NET-005/NET-009 | Подтверждено |
| P-10 | **high** | `scripts/check-all.ps1:104–111` | Предикат допускает неполный набор и запрещает любой `status=1`. Прежнее падение `door_station` на герметичном профиле требует повторной диагностики | TESTING_STRATEGY | неполный результат может формально пройти | NET-009/NET-005 | Предикат подтверждён, постоянство падения не проверено в NET-002 |
| P-11 | medium | `scripts/check-all.ps1:85-93` | TGUI-группа: jest только `NetdmTopology` (3 из 11 suite), ESLint без `NetrunView`; документация заявляет 11 suite/124 теста | TESTING_STRATEGY | ложно-зелёный UI-гейт | NET-005 | Подтверждено |
| P-12 | medium | предикаты/логи CI | Нет проверки количества тестов/утверждений (`NetRun.Tests` 451→631 за 3 дня, доки 574/584); world-предикат допускает усечённый набор (`rows.Count>0`) | TESTING_STRATEGY | удаление тестов невидимо | NET-005 | Подтверждено |
| P-13 | medium | `scripts/bluemoon-netdm-tests.txt`, `unit_tests/*` | 35 DM-тестов; штатный список — 25 netDM-типов; 10 вне прогона (`map_audit` отдельно, 9 — нигде); «24 теста» в документации не соответствует коду | TESTING_STRATEGY | покрытие неизвестно/завышено | NET-009 | Подтверждено |
| P-14 | medium | `status.md`, `integration-contracts.ru.md`, `docs/architecture.md` | Гигантские журналы без статусов/дат/SHA; `docs/architecture.md` (43,9 КБ) дублирует `docs/netrun/architecture.md`; 5 битых relative-ссылок; нет проверки документации в CI | DOCUMENTATION_POLICY | устаревшие числа (20/24/23 из 24, 574/584) не ловятся | NET-013 | Подтверждено |
| P-15 | medium | `.github/workflows/*.yml` | Нет retry/quarantine для флейков (исторически host-ipc 9 FAIL из 40, затем 13/13 PASS), нет timeout/concurrency в `build.yml` | TESTING_STRATEGY | зависший шаг до 6 ч; флейки скрываются | NET-005/NET-009 | Подтверждено |
| P-16 | medium | `TestResults/` (gitignored) | 41 каталог `check-all-*` — все только host-группа; world/tgui/load/bridge/browser не запускались; артефакты не выгружаются в CI; жёсткие порты 5080/5087 | TESTING_STRATEGY | числа в status.md невоспроизводимы | NET-013 | Подтверждено |
| P-17 | low | `.tgs.yml 516.1687` vs `dependencies.sh 516.1688`; `.gitlab-ci.yml` | Дрейф пина BYOND; legacy GitLab-CI с плавающим `node:lts`; `capture-stalls` в CI проверяет цикл против мёртвого URL | воспроизводимость | низкое | NET-013 | Подтверждено |
| P-18 | info | toolchain/caches | Воспроизводимость хорошая: MinGW SHA-256, NuGet 4,1 ГБ, yarn cache, dotnet-trace, Chrome; `.yarn/cache`/NanoMap требуют сети на чистом клоне | воспроизводимость | — | — | Подтверждено |

## 7. Контент (NET-003)

Полный отчёт: `docs/agent/audit/NET-003-content.md` (§1 инвентарь 22 позиций, §2 shadow-статусы, §3 карта
неподключённого, §4 кандидаты C1–C8, §5 CONTENT_REGISTRY, §6 непроверенное).

| ID | Область | Доказательство | Ценность/риск | Решение | Статус |
|---|---|---|---|---|---|
| N-01 | R&D-производство | `MOLOT:_production.dm:39–56,392–469` — узел есть, печать занятость/списание/таймер | высокая / MEDIUM для read-only | NET-015: статус, печать и отмена отдельными решениями | Кандидат |
| N-02 | Атмос-распределение (венты/скрабберы/насосы/клапаны) | `vent_pump.dm:8`, `volume_pump.dm:13`, `valve.dm:5` — локально/радио | высокая / MEDIUM | C2 (после C1) | Отложено |
| N-03 | NTNet-реле/IDS | `NTNet/relays.dm:27–34,79–108`, `network.dm:156–174` — локальное и агрегатное состояние | высокая / LOW–MEDIUM | NET-016: read-only после NET-015 | Кандидат |
| N-04 | Питание (СМЕС/солнце/турбина/монитор) | `smes.dm:19`, `solar.dm:3`, `turbine.dm:65`, `monitor.dm:6` | высокая / MEDIUM | C4 после C1–C3 | Отложено |
| N-05 | Файлы/ПО NTNet → `StorageComponent` | `ntdownloader.dm:1`, `network.dm:180-203` | средняя / MEDIUM | C5 | Отложено |
| N-06 | Роботы/борги без law-upload | `robot.dm:1`, `rechargestation.dm:1`; `law.dm:4` | высокая / MEDIUM (HIGH для законов) | C6 после решения G-12 | Отложено |
| N-07 | Медицина/клонирование read-only | `medical.dm:10`, `cloning.dm:3` | высокая / HIGH | C7 после решения владельца | Blocked |
| N-08 | ИИ/борги как присутствие | G-12 (`migration-matrix.md`), `ai.dm:131` | очень высокая / HIGH | C8 design spike | Blocked |
| N-09 | Уже покрыто: 22 позиции §1.2 (карта/АПЦ, двери/кнопки/airlock-панель/NETRUN-дверь, камеры(env), атмос-сенсоры/консоли/тревога, радио/телекомм, PDA/сервер сообщений, R&D-леджер/консоль/хуки, терминал/диагностика/каталог, NetdmSpace, погружение, NetrunView/адаптер, админ-топология) | §1.2/§3.11 отчёта | — | не повторять | — |
| N-10 | Уже «в сети» отсутствует: `modular_*` (0 упоминаний netdm/netrun) | grep по репозиторию | низкая/средняя | подключать только через общие точки | — |

## 8. Ложные находки (не «чинить» повторно)

| ID | Что | Почему не дефект | Доказательство |
|---|---|---|---|
| F-01 | `Insert(1, list(x))` в DM-очередях | BYOND раскрывает список на один уровень — обёртка сохраняет запись | review-2026-11-26 §3 |
| F-02 | «Пустой APC-мир шлёт 1 чанк» | `CEILING(0/64,1)=0`; ветка `count ? … : 0` — контракт | review-2026-11-26 §3 |
| F-03 | Неограниченные `_airtime`/`_traffic`/`_scans`/`_endpointGenerations` | Все ограничены (см. код `SharedMediumNetwork.cs:945-963`, `Runtime.cs:171`, `ServiceRuntime.cs:609-617,957-1017`) | Чтение кода 29.11 |
| F-04 | Прямая запись `research_disks.dm` в `researched_nodes` | Пишет в собственный техуэб диска, не станции | status.md §15; NET-003 §3.1 |
| F-05 | `PacketTickRunner` throw / `Dictionary` remove в foreach / MD5 stage и др. | Намеренная политика/поддерживаемое поведение/не криптография | `audit/NET-001-csharp.md` §7 |

## 9. Новые находки NET-002

| ID | Риск | Свидетельство | Решение |
|---|---|---|---|
| C-20 | HIGH | `ShellPrograms.cs:354–378,890–919` продолжает сохраняемую фазу после ошибки записи `InPhase` | NET-023. Проверка отказа записи и restart |
| D-17 | HIGH | `NetRunIpcModule.cs:515–562` принимает raw identity, а операторский путь создаёт временную identity. `DigitalLife.cs:157–220` допускает смену плана под тем же поколением | NET-004. Авторизация контроллера и уникальный билет миграции |
| C-21 | HIGH | `NetRunHostService.Operator.cs:118–125` завершает сессию через `RevokeAll` всего principal | NET-004/020. Сузить отзыв по области сессии |
| C-22 | high | `src/NetDM.Benchmarks/BenchmarkRunner.cs` | Reroute-scheduler создавался с `BudgetMillisecondsPer100Ms = PacketRerouteCpuBudgetMs (25)` и дефолтным `DeliveryBudgetMillisecondsPer100Ms = 25`: весь бюджет зарезервирован за delivery, Background-задачи отклоняются навсегда. С пакетами и движением three-scenario suite зависает на сценарии 2 (дамп потоков: `RerouteWorkerAsync` в `finally` ждёт задачу; единственный воркер бюджета в delay). Обнаружено при восстановлении CI-сигнала NET-005 | ARCH-004, NET-019 | зависание suite/бенчмарка, красный CI | Исправлено 29.11 (NET-005 A): `DeliveryBudgetMillisecondsPer100Ms: 0` у background-only исполнителя; suite 3/3 сценария; общая политика — NET-019 | **Исправлено и проверено** (dump `TestResults/net-005-hang.dmp`, повторный suite complete) |

## 9. Обновления после второго прохода Harness (29.11.2026)

| ID | Что изменилось | Доказательство |
|---|---|---|
| D-07 | **Закрыто кодом NET-022:** канонический `dm/netdm_services.dm` с хуками `command_applied`/`observe_event`; game-копия генерируется `scripts/gen-dm-shared.ps1`, дрейф ловится `-Check` (искусственный дрейф → exit 1) | `DM_SHARED_GEN_OK files=1 targets=1`; см. NET-022 |
| C-01 / K-07 | **Reviewed:** независимое ревью Harness — фикс корректен, негативный контроль воспроизведён; рекомендация Accepted | `tasks/NET-017.md`, `TestResults/net-021-limits/scheduler-{unfixed,fixed}.log` |
| C-22 (новое) | Reroute-scheduler бенчмарка резервировал весь бюджет за delivery → Background-задачи отклонялись навсегда; suite зависал. Исправлено у вызывающего | thread dump `TestResults/net-005-hang.dmp`; suite 3/3, `host-integration.sh` 10/10 |
| P-01 | **Исправлено NET-005 A:** `host-integration.sh` переведён на `$bench` + негативная проверка 404 игрового хоста | локальный прогон EXIT=0, 10/10 стадий |
| P-02 | **Исправлено NET-005 A:** workflow собирает/запускает `NetDM.BenchmarkHost`, `compare-gameplay.py --url 5080`, триггеры путей обновлены | статически + локальный прогон; GitHub-прогон — K-25 |
| P-03 | **Частично:** API benchmark-хоста восстановлены (`/api/metrics`, `/api/map`, `/api/scheduler`), но статический визуализатор остался в игровом хосте → NET-024 | `KNOWN_ISSUES` K-24 |
| P-04 | **Не закрыто:** `legacy-removal.md` L-8 требует фактической правки после первого GitHub-прогона | K-25 |
| N-1 / K-19 / K-27 | **Локально проверено:** граница 1 МиБ, наблюдаемый отказ, 4-байтовая длина, legacy и lifecycle с Win32 FLS. Негативы на HEAD и прежнем DLL воспроизводятся. Исправление lifecycle на независимом ревью | `native/byond/test_limits.cpp`, `tasks/NET-021.md` |
| R-08 (новое) | NET-017 получил независимое ревью (Harness ≠ автор Codex) и рекомендацию Accepted; остаточная политика бюджета — NET-019 | `tasks/NET-017.md`, `REVIEW_QUEUE.md` |
