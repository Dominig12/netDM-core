# NET-001 · Аудит C#-слоя netDM-core (независимый, по коду)

Аудитор: subagent `core-csharp` (роль — исследователь, код не менялся).
Дата: 2026-11-29. Репозиторий: `netDM-core`, ветка `feature/byond-native-bridge`,
HEAD `5ad00f3794f237f795ce51ff675f70f2943bf55c`, дерево **грязное** (28 modified + 5 untracked,
незакоммиченный срез remote door / operator sessions / device registration).

Метод: чтение кода, `git diff`/`git show`, grep/glob. Собственных `dotnet build/run` и тестов
не запускал (по условию задачи — параллельный прогон корневого агента). Baseline взят из свежего
каталога, созданного корневым агентом: `TestResults/check-all-20261129-000642/`:

| Проверка | Результат (из лога) |
|---|---|
| Host build | `0 Warning(s) 0 Error(s)` (`Host-build.log`) |
| NetRUN domain tests | `All NetRun.Core checks passed (631 assertions)` (`NETRUN-domain-tests.log`) |
| NetDM.SmokeTests | `All netDM-core smoke tests passed` (`Smoke-tests.log`) |
| Host IPC (живой Host) | `NETDM_IPC_PASS` (`Host-IPC.log`) |
| IPC contract | `IPC_CONTRACT_PASS operations=70 dm2host=64 host_ops=76 bridges=2`; `IPC_CONTRACT_GEN_OK files=3` |

То есть незакоммиченный срез **компилируется и проходит живые IPC-проверки** (включая новый
operator/door/device путь в `tests/host-ipc.ps1`). Ниже — то, что эти проверки не ловят.

---

## 1. Сводная таблица находок

| ID | Sev | Область | Суть | Статус |
|---|---|---|---|---|
| C-01 | high | NetDM.Core · планировщик | Потерянный wakeup семафора при отказе бюджета окна: задача может «зависнуть» в очереди | подтверждено чтением, не воспроизведено |
| C-02 | high | NetDM.Services · очередь операций | Нет срока жизни у нетранзиентных операций и `directory.describe`-проб: утечка до глобального `LimitExceeded` | подтверждено чтением, не воспроизведено |
| C-03 | medium (известно) | IPC · default mode | `legacy` по умолчанию: нет fence/sequence/stream, нет `CurrentUserOnly`, нет дедлайна чтения, несколько писателей | подтверждено чтением |
| C-04 | medium | NetRun.Core/Host · блокировки | A*-маршрутизация выполняется на IPC-потоке и на тике домена под `_gate`, минуя `PriorityWorkScheduler` | подтверждено чтением |
| C-05 | medium | Границы слоёв/покрытие | Доменные правила нового среза живут в `NetDM.Host/Transport` (адаптер), вне `NetRun.*`; unit-тестов нет | подтверждено |
| C-06 | medium | NetRun.Core · отзыв прав | `CancelRevoked` больше не закрывает `InTransit`; комментарии/ревью утверждают обратное (SVC-003/AT-08) | подтверждено (расхождение) |
| C-07 | medium | NetRun.Core · идемпотентность | Удалён guard «окно ретированных ключей исчерпано → отказать»: вытесненный ключ снова «новый» | подтверждено чтением |
| C-08 | medium | IPC · контракт | Часть сгенерированных лимитов/таймаутов не используется (дрейф кода от `ipc-1.1.json`) | подтверждено |
| C-09 | medium (известно) | Границы слоёв | Игровой контент остаётся в `NetDM.Services` (Research/Shell/Life/Bot) и `NetDM.Host/Research` | подтверждено, известно из t0-audit |
| C-10 | medium | Границы слоёв | Контент видит и использует конкретные `IGameSession.Medium/Packets`, а не только узкий `IGameNetwork` | подтверждено чтением |
| C-11 | medium | Владение/поколения | Повторный hello того же раунда не сбрасывает NETRUN-домен; устройства/операторы fence-ятся потоком, обычные хосты/права — нет | гипотеза (код+) |
| C-12 | low | Память | `_latestOperatorSessions` не чистится при выходе оператора (только на новый раунд) | подтверждено |
| C-13 | low | Конкурентность | `CanDiscover` читает доменные словари без `_gate` (сейчас безопасно только по негласному инварианту) | подтверждено |
| C-14 | low | Device tracker | Кэш `RefreshDeviceHosts` не инвалидируется при смене узла endpoint'а без изменения directory revision | гипотеза |
| C-15 | low | Валидация входа | Имена principal в `netrun_grant`/`netrun_execute` без верхней границы длины (до размера кадра) | подтверждено |
| C-16 | low | Мёртвый код | Неиспользуемые константы контракта, `HostRegistry.Identifiers`, `NetRunRuntime.RebindHost`, лишняя ProjectReference | подтверждено |
| C-17 | low | Комментарии | Устаревшие/задвоенные summary и комментарии (NetRunIpcModule, ServiceRuntime, Security.cs, ADR-0009) | подтверждено |
| C-18 | low | Исключения | Faulted-задачи `SendPacketAsync` могут выпадать из `tasks` без наблюдения исключения; не-faulted shutdown-пути | подтверждено чтением |
| C-19 | medium | Покрытие | `NetRun.Content` (3481 стр.), `NetRun.Observability` (443) и Host-адаптер не покрыты unit-тестами; `legacy` IPC не тестируется нигде | подтверждено |

Ни один пункт не является подтверждённым blocker'ом в смысле «падает сейчас на baseline»:
baseline зелёный. Все high — это доказанные по коду механизмы отказа при определённых условиях
(нагрузка/длительность раунда/режим развёртывания), которые текущие проверки не моделируют.

---

## 2. Границы слоёв: факты

### 2.1. Матрица ProjectReference (фактически, из `*.csproj`)

| Проект | Ссылается на | Вердикт |
|---|---|---|
| `NetDM.Core` | — | OK (правило 1) |
| `NetDM.Services` | `NetDM.Core` | OK по направлению |
| `NetDM.Host` | `NetDM.Core`, `NetDM.Services`, `NetRun.Core`, `NetRun.Runtime`, `NetRun.Observability`, `NetRun.Content` | OK (composition root, правило 4) |
| `NetRun.Core` | `NetDM.Core` | OK (NetRun.* → NetDM.*, правило 3) |
| `NetRun.Runtime` | `NetRun.Core` | OK (Runtime → Core, обратной ссылки нет) |
| `NetRun.Observability` | `NetRun.Core`, `NetRun.Runtime` | OK |
| `NetRun.Content` | `NetDM.Core`, `NetDM.Services`, `NetRun.Runtime` | направление OK; **ссылка на `NetRun.Runtime` не используется** (C-16) |
| `NetDM.Benchmarks` | `NetDM.Core` | OK (ADR-0008, бенчмарки вне Host) |
| `tests/NetDM.SmokeTests` | `NetDM.Core`, `NetDM.Services` | — |
| `tests/NetRun.Tests` | `NetRun.Core`, `NetRun.Runtime` | **Host/Content/Observability не тестируются** (C-19) |

Grep `using NetRun`/`using NetDM.Host` по `NetDM.Core` и `NetDM.Services`: обратных зависимостей нет.
Единственное «упоминание» BYOND в Core — комментарий `src/NetDM.Core/SharedMediumNetwork.cs:335`.

### 2.2. Правила architecture.md §1

- **Правило 1 (`NetDM.Core` не знает NETRUN/DM)** — выполнено (csproj + grep).
- **Правило 2 (`NetDM.Services` — только транспортные контракты)** — **нарушено**:
  `src/NetDM.Services/Research/ResearchLedger.cs` (1052 строки — каталог, кошельки, механика R&D),
  `Research/ResearchJournal.cs`, `Shell/NetShell.cs` (539), `Contracts/ShellContracts.cs`,
  `NetworkLifeRuntime.cs`, `NetworkBotBehaviors.cs`, `NetworkInteractionTools.cs`.
  `architecture.md:17` прямо перечисляет `NetDM.Services` как «схемы, каталог, подписки, команды,
  доставки, контракты расширений», а §2 архитектуры относит предметную информацию R&D к
  «конкретному игровому сервису» (этап N3). Нарушение **известно** (`docs/netrun/t0-audit.md:162`:
  «~5 тыс. строк игрового контента лежат в `NetDM.Services`/`NetDM.Host`»), но остаётся
  незакрытым; ADR-0010 §2 вынес в контент только `Host/Diagnostics`. См. C-09.
- **Правило 3 (`NetRun.*` → `NetDM.*`, не наоборот; Runtime → Core без цикла)** — выполнено.
- **Правило 4 (Host — composition root)** — по ссылкам выполнено. Но в Host живут:
  `Transport/NetRunHostService*.cs` (5 файлов, 1025 строк: сервис домена + адаптер + новые
  operator/device/remote) и `Research/ResearchHost.cs` (869 строк — полноценная подсистема
  R&D с диском, программами, выдачей команд). Правило 5 разрешает C#-адаптеры в
  `NetDM.Host/Transport`, но `ResearchHost` — не адаптер, а контентная подсистема (C-05/C-09).
- **Правило 5 (адаптеры на границе)** — частично: `GameNetworkService` (IGameNetwork),
  `NetRunIpcModule`, `NetRunHostService` — адаптеры; `ResearchHost` — нет.
- **Правило 6 (контент не видит Host)** — по `using` выполнено (NetRun.Content не ссылается на
  `NetDM.Host`). Но контент видит `IGameSession`, который отдаёт `ServiceRuntime Services`,
  `SharedMediumNetwork Medium`, `RadioPacketTransport Packets` (`Contracts/IGameNetwork.cs:62-69`),
  и фактически пользуется `Medium/Packets` напрямую — см. C-10.

---

## 3. Конкурентность и владение

### 3.1. Карта потоков (по коду)

| Поток/цикл | Что делает | Синхронизация |
|---|---|---|
| Kestrel-потоки HTTP | `/api/*`: read-only снапшоты `NetworkRuntime`, `GameNetworkService.Status`, `/api/research/status` | без доменных локов; `_gate` NetRun не берётся |
| Pipe reader (на соединение) | выполняет control-plane операции **синхронно** (`PipeHostedService.ReadCommandsAsync`), включая `game.Invoke/Publish/Discover`, `netrun_*` | `GameNetworkService._sessionGate`, `ServiceRuntime._gate`, `NetRunHostService._gate`, локи транспорта |
| Pipe writer (на соединение) | один writer-таск, bounded outbox | `Channel` + счётчик байт |
| Packet tick (LongRunning) | `RadioPacketTransport.Advance` | транспортный `_gate` → при терминальном receipt `ServiceRuntime.OnTransportReceipt` (`_gate`) |
| Reroute worker (`Task.Run` цикл 20 мс) | `DrainSubmissions`, `ServiceRuntime.Advance` (раз в 100 мс), до 2 reroute-задач | `_drainGate`, `_sessionGate`, планировщик |
| `NetRunHostService` тик (`PeriodicTimer` 100 мс) | `RefreshDeviceHosts/RefreshOperatorSessions/ObserveRemoteCommands` → `_runtime.Tick()` → `_programs.Reap/Advance` | `NetRunHostService._gate` весь тик |
| `ResearchHost` — 2 цикла по 20 мс | `AnswerCommands`, публикация watch-сервисов, `ShellPrograms.Tick`, `NetworkSpace.Tick` | общий `_gameplayGate` |
| `PriorityWorkScheduler` workers (1..8) | маршрутизация/доставки, рантайм-задачи | `_gate` очередей, семафор сигналов |
| `ProgramScheduler` | не свой поток: вызывается из тика `NetRunHostService` | тот же `_gate` |

### 3.2. Порядок блокировок — проверено

Комментарий `NetRunHostService.cs:31-33` задаёт порядок: **домен `_gate` → `_sessionGate` →
`ServiceRuntime._gate`**. Фактически:

- `NetRunHostService.Execute/ExecuteOperator/Send/ObserveRemoteCommands/Panel/Refresh*` берут `_gate`
  и внутри вызывают `_game.CaptureSession/CapturePowerState` (=`_sessionGate`) и/или
  `transport.Services.*` (=`ServiceRuntime._gate`) — порядок соблюдён.
- `GameNetworkService.ApplyWorldTopology/InvokeTrusted/UpdateRadio` держат `_sessionGate` и внутри
  берут `ServiceRuntime._gate` — порядок соблюдён.
- `RadioPacketTransport` держит свой `_gate` и вызывает `OnTransportReceipt(ServiceRuntime._gate)` —
  порядок «транспорт → сервисы».
- Обратного пути «`ServiceRuntime._gate` → session/packets/домен» не найдено: `ServiceRuntime`
  нигде не вызывает транспорт (только кладёт в `_outbox`), контентные `IHostServiceExtension`
  вызываются вне `_gate` сервисов (`ResearchHost.AnswerCommands` берёт команды, затем отвечает).
- `_gameplayGate` — отдельный верхний лок контента; `NetRunHostService` контент не вызывает,
  `ResearchHost` домен `_gate` не берёт ⇒ цикла нет.

**Вывод:** доказанного deadlock'а по порядку блокировок не найдено; найденные проблемы —
потеря сигнала (C-01), расход CPU под локом (C-04) и утечки учёта (C-02/C-12).

### 3.3. C-01 (high). Потерянный wakeup в `PriorityWorkScheduler` при бюджете окна

**Доказательство:** `src/NetDM.Core/PriorityWorkScheduler.cs`
- очередь и сигнал: `_signal = new(0)` (:97); каждый `TrySchedule` делает ровно один
  `_signal.Release()` (:183) и кладёт один элемент (:177-179) ⇒ в покое «сигналов == элементов»;
- worker **сначала** забирает сигнал: `await _signal.WaitAsync(...)` (:192), затем сканирует
  очереди (:199-222);
- если бюджет окна не пускает **все** непустые бакеты (`_budget.TryEnter(...)` :210-217),
  элемент **не изымается** (:218 не достигнут), worker уходит в `Task.Delay(waitMilliseconds)`
  и `continue` обратно в `WaitAsync` (:225-234). Сигнал уже потрачен, повторного `Release` нет.
  Дефицит `signals = items - refusals` не восстанавливается: следующая успешная выдача уменьшает
  и сигналы, и элементы, сохраняя дефицит. Когда сигналы кончились, а элементы остались,
  все worker'ы стоят на `WaitAsync`, пока **кто-нибудь не поставит новую задачу**.
- Host включает бюджет: `src/NetDM.Host/Program.cs:47-50` — `BudgetMillisecondsPer100Ms: 65`,
  `DeliveryBudgetMillisecondsPer100Ms` по умолчанию `25` (`PriorityWorkScheduler.cs:11`).
  Отказ наступает, когда за 100 мс-окно уже израсходовано ≥65 мс (или ≥40 мс фоновыми).
- Цена зависания: `GameNetworkService.DrainSubmissions` (:427-443) изымает delivery из outbox,
  инкрементит `_deliverySubmissions` (:439) и запускает `SubmitDeliveryAsync`, который
  **ждёт** `routeTask` из планировщика (:507-518). Если задача зависла, delivery не
  отправляется и слот `MaxDeliverySubmissions = 256` (:26) не освобождается. При накоплении
  256 таких слотов `DrainSubmissions` навсегда возвращает `capacity <= 0` — все доставки стоят.
  В Host частичное самоизлечение возможно: цикл reroute раз в 20 мс и новые операции снова
  дергают `TrySchedule`, добавляя сигнал; но при простое сети (нет новых постановок) застрявшая
  доставка не просыпается.
- **Расхождение с ADR-0009:** `docs/netrun/adr/0009-budget-wait-before-dequeue.md` п.3
  утверждает «Отказ никогда… не теряет её: задача остаётся в своём бакете» и «воркер спит до
  конца окна, не держа задачу» — задача действительно остаётся, но wakeup после окна не
  гарантирован; сам ADR заявляет, что проверка — только живой прогон.

**Что ломается и когда:** под нагрузкой (много маршрутизаций/бенчмарк с
`BudgetMillisecondsPer100Ms > 0` — `src/NetDM.Benchmarks/BenchmarkRunner.cs:449-452`) один
или несколько уже принятых элементов очереди не стартуют до следующей внешней постановки;
в Host — задержка/зависание доставок и утечка слотов доставки. Проверок на этот сценарий нет:
smoke-тест бюджета проверяет только `WorkBudgetWindow` и счётчики `BudgetWaits* == 0`
(`tests/NetDM.SmokeTests/Program.cs:299-327`), реальный отказ+догон не тестируется.

**Как проверить:** добавить в `CheckSchedulerAsync` кейс: `Workers:1, QueueCapacity:8,
BudgetMillisecondsPer100Ms:1, DeliveryBudgetMillisecondsPer100Ms:1`; поставить первую задачу,
которая спит 5 мс (исчерпывает окно), затем вторую; больше ничего не ставить; `await` второй
с таймаутом 1 с — по коду она не завершится без новой постановки. Команда:
`dotnet run --project tests/NetDM.SmokeTests -c Release`.

**Рекомендация (1-2 варианта):**
1. После `Task.Delay` в отказе снова выставлять сигнал (`_signal.Release()`) или не потреблять
   сигнал до успешного изъятия (семафор «проснулся — пересканируй», а не «1 сигнал = 1 item»).
2. Минимально: после `Task.Delay` не `continue` в `WaitAsync`, а в отдельный цикл-пересканирование
   с ожиданием `WaitAsync(timeout: waitMilliseconds)`; плюс регрессионный тест из `как проверить`.

### 3.4. C-02 (high). Утечка записей операций `ServiceRuntime` до глобального отказа

**Доказательство:**
- срок жизни есть только у «транзиентных» операций: `ServiceRuntime.cs:936-937` ставит в
  `_transientOperations`, `ExpireTransientOperations` (:1421-1436) — единственное место, где
  делается `_operations.Remove` (:1433-1434);
- `Discover` (:946-980) на **каждого** кандидата (до `MaxDiscoverFanout = 16`, :78) создаёт
  операцию `StartOperation(... countsTowardsInitiator:false)` (:974). Команда `directory.describe`
  синтезируется в `Schemas.cs:121-124` как `new CommandDefinition(..., HostHandled: true)` —
  `Transient` остаётся `false` (record `CommandDefinition` :58-60), поэтому в
  `_transientOperations` она не попадает;
- нетранзиентные команды обычных контрактов тоже копятся: `MachinesContracts.cs:19`
  (`machine.control/set_power`), `:43` (`machine.door/set_state`), `:56`
  (`machine.door/control`) — `transient` не указан;
- жёсткий потолок: `Invoke` (:930-931) и `Discover` (:964-965) при
  `_operations.Count >= MaxOperations = 65 536` (`ServiceRuntimeOptions` :76) отвечают
  `LimitExceeded` до конца раунда (очистки на новый раунд — пересоздание `Session` в Host).
- Хранение: `OperationRecord` держит `Definition`, `Result byte[]` (до 8 KiB на схему),
  `Permit`, строки — до 65 536 записей ≈ десятки–сотни МБ.

**Что ломается и когда:** каждый сетевой `discover` (оболочка/терминал/DM-мост) навсегда
съедает до 16 слотов операций; обычные нетранзиентные `invoke` — по одному. По достижении
65 536 `invoke`/`discover` для **всех** перестают работать (`limit_exceeded`) до конца раунда,
память растёт монотонно. Утечка не зависит от активных доставок: это ретенция записей.
Известный `t0-audit.md:82` список «не ограничены» `_scans` уже исправлен (`ExpireScans`
:1002-1018, `Advance` :988-996), но операции в этот список не входили.

**Проверки/покрытие:** `tests/NetDM.SmokeTests/ServiceSmokeTests.cs:157` тестирует
`MaxOperations: 1` (мгновенный отказ), но не ретенцию; тестов на «много discover → invoke
перестал работать» нет.

**Как проверить:** в `ServiceSmokeTests` на `Stand` с `ServiceRuntimeOptions(MaxOperations: 4,
MaxDiscoverFanout: 2)`: два `Discover` с разными `scanKey` (4 операции) → затем `Invoke` →
ожидается `LimitExceeded`; после `Advance` + `Cross(TransientOperationTicks)` записи не исчезают.

**Рекомендация:**
1. Ввести срок ретенции для терминальных нетранзиентных операций (по аналогии с
   `TransientOperationTicks`, очередь `_finishedOperations`) и/или пометить `directory.describe`
   транзиентной в `Schemas.FindCommand` (`Transient: true`).
2. Как минимум — отдельный счётчик/кап на probe-операции `Discover` и предупреждение в
   `/api/game/status` (`services.operations` уже есть в `Capture()` :1325-1331 — можно
   сравнить с `MaxOperations` и заранее сигналить).

### 3.5. C-04 (medium). A*-маршрутизация на тике домена и IPC-потоке под `_gate`

**Доказательство:**
- `NetRunHostService.FindRoute` (`NetRunHostService.cs:276-280`) синхронно вызывает
  `SharedMediumNetwork.Route(_game.Snapshot, from, to, 4096, out _)`; `Distance` (:247-257) и
  `Plan` (:263-274) публично вызываются под доменным `_gate` из:
  - `ActionPipeline.Prepare` — дважды на действие (`Actions.cs:556-564`: `Distance(origin,target)`
    и `Distance(executionHost,origin)`), а подготовка идёт из `NetRunHostService.Execute`
    под `_gate` (`NetRunHostService.cs:311`) и из `NetRunHostService.ExecuteOperator`
    (`NetRunHostService.Operator.cs:153`);
  - `PresenceRegistry.Tick` — для **каждого** traveling-presence (`Presence.cs:220`), а
    `NetRunRuntime.Tick` вызывается под тем же `_gate` (`NetRunHostService.cs:89-114`);
  - `OperatorOrigin` — `Distance` дважды на операторскую операцию (`Operator.cs:147`).
- Транспортный контракт проекта декларирует обратное: «A route search… is NEVER executed while
  holding the radio/packet lock or the named-pipe reader… No per-request routing Task.Run: the
  process-wide scheduler owns CPU admission» (`GameNetworkService.cs:475-479`,
  `PipeHostedService.cs:399-401`). NETRUN-путь это правило обходит: маршрутизация идёт на
  pipe-reader'е и на тик-потоке под локом домена.

**Что ломается и когда:** при большом/плотном мире (A* ограничен 4096 узлами, `DenseAStar`) и
множестве traveling-presence/операторских действий один тик может превысить 100 мс: тик-таймер
`PeriodicTimer` копит пропущенные кванты без догона, `_gate` надолго блокирует все `netrun_*`
IPC-команды (DM-мост синхронный), а `TickCount` в проекциях не отражает пропуски. Замеров нет —
нужен нагрузочный профиль.

**Как проверить:** замер `StageTimer`/лог предупреждений `IPC {Operation} took N ms`
(`PipeHostedService.cs:457-459`), плюс `tests`-сценарий: 64 traveling presence + замер
`NetRunTick` в `/api/game/status`; или `check-all.ps1 -Only load`.

**Рекомендация:** 1) считать дистанцию через дешёвый кэш/`Distance`-провайдер, а не полный A*
на каждый Prepare/Tick; 2) либо вынести `Presence.Tick`-рероутинг в транспортный планировщик
(`PriorityWorkScheduler`) и проверять валидность маршрута по версии снапшота.

### 3.6. C-06 (medium). Отзыв прав и уже отправленные операции: код ≠ комментарии/ревью

`ActionPipeline.CancelRevoked` (`Actions.cs:803-820`) теперь обрабатывает **только**
`OperationState.Preparing`; `InTransit` не отменяется (это видно и в диффе: удалена ветка
`OperationState.InTransit`). Комментарий в `NetRunRuntime.cs:55-56` обновлён («Revocation
releases work still preparing here. The transport guards authoritatively presented work»), но:
- `Security.cs:93-98` (summary `Revoked`) по-прежнему утверждает: «…a command already in transit
  is no longer credited as a success (SVC-003, AT-08)»;
- `docs/netrun/review-2026-11-26.md` §9 (A3) заявляет «Отзыв гранта закрывает подготовленные и
  **уже отправленные** операции (`CancelRevoked`), позднее подтверждение не считается успехом»;
- фактически для remote-действий защита есть только «на презентации» через
  `TrustedCommandPermit` (`NetRunHostService.RemoteCommands.cs:117-120` → `ServiceRuntime.AccessFailure`
  :1697-1699) и только для команд с `TrustedOnly` (сейчас — `machine.door/netrun_control`,
  `MachinesContracts.cs:66-67`). Команда, уже доставленная DM и **применённая до отзыва**,
  завершится `Committed` (`RemoteCommands.cs:125-126`); если применена после — `UnknownOutcome`.
  Для будущих remote-действий без permit-механизма отзыв не помешает коммиту на цели.
- Для **локального** подготовленного действия отзыв по-прежнему блокирует commit
  (`Recheck` на границе, `Actions.cs:600-610`) — это корректно.

**Как проверить:** `tests/NetRun.Tests/RemoteActionTests.cs:130-160` уже переписан под новую
семантику (later confirmation → `Cancelled` вручную), т.е. тест фиксирует новое поведение, а
документы — старое. Нужен тест: remote-команда `Applied`+`Delivered` после `RevokeAll` →
проверить, что возвращается `Committed` (и решить, допустимо ли это) и что запись в
`Recent`/`Panel` это отражает.

**Рекомендация:** 1) либо вернуть явную отмену `InTransit` для remote-действий без
permit-механизма (закрывать операцию `Cancelled`/`UnknownOutcome` при отзыве и не принимать
поздний `Committed` как успех); 2) либо зафиксировать в ADR/комментариях/ревью решение
«применённое до отзыва остаётся Committed, неизвестное — UnknownOutcome» и почистить
устаревшие утверждения.

### 3.7. C-07 (medium). Идемпотентность: удалён guard на исчерпанное окно

В `ActionPipeline.Prepare` удалена проверка (была перед `targetHost`):
`if (_operations.Count >= MaxOperations && _retired.Count >= MaxRetiredIdempotencyKeys) return UnknownOutcome("idempotency_window")`
— обещание SVC-002 «неизвестный ключ = операция не выполнялась» держалось только при целом окне.
Теперь при вытеснении из `_retired` (`TryEvictFinishedOperation`, `Actions.cs:982-999`:
`: retired.Remove(_retiredOrder.Dequeue())`) древний ключ снова считается новым и **выполнится
повторно**. Дополнительно изменился порог: ретирование происходит только при вытеснении
завершённой операции на пределе `MaxOperations` (16 384), т.е. сценарий достижим в долгом
раунде с интенсивными действиями.

**Покрытие:** `tests/NetRun.Tests/RemoteActionTests.cs:178-188` проверяет только пока
ключ **в** окне (`history-6` → `UnknownOutcome`) и то, что работа продолжается; повторное
выполнение вытесненного ключа не проверяется (и не должно бы происходить — это регресс
инварианта).

**Как проверить:** тест с `MaxOperations: 2, MaxRetiredIdempotencyKeys: 1`: выполнить действие
с ключом A, затем 3+ действия, чтобы A вытеснился, снова выполнить A — по коду получим
`Committed` (повтор эффекта), а спецификация ожидает отказ/`UnknownOutcome`.

**Рекомендация:** 1) при вытеснении ключа из окна возвращать `UnknownOutcome` для
неизвестных ключей (как раньше) либо 2) хранить tombstone-идентификаторы (hash ключа)
компактнее и дольше, а `_retired` не вытеснять раньше `_operations`.

### 3.8. C-12..C-15, C-18 (low). Прочие замечания по конкурентности/владению

- **C-12.** `NetRunHostService.Operator.cs:16-17` — `_latestOperatorSessions` (principal →
  sequence) не чистится в `EndOperator` (:118-126), только в `OpenRound` (:67-68). Память
  ограничена `_principals` ≤ 65 536 (`NetRunHostService.cs:130-137`), т.е. не растёт бесконечно,
  но монотонно в рамках раунда. Рекомендация: удалять запись при `EndOperator`, если это не
  ломает анти-replay для замены сессии (сейчас «поздний leave» отсекается monotonic sequence).
- **C-13.** `NetRunHostService.Operator.cs:128-137` `CanDiscover` читает `_operatorSessions`,
  `_game.CaptureSession()` и `Services.DiscoverableProvider` **без** `_gate`; единственный
  вызов — `Actions.WorldReader.VisibleHosts` (`Actions.cs:1084`), который исполняется под
  `_gate`. Безопасно сейчас, но инвариант негласный; при появлении второго вызова — гонка
  по `Dictionary`. Рекомендация: `lock (_gate)` внутри или документировать precondition.
- **C-14.** `NetRunHostService.Devices.cs:49-71` `RefreshDeviceHosts` кэширует состояние по
  `(_inspectedDeviceStream, DirectoryRevision, ReferenceEquals(_inspectedWiring, wiring))`;
  смена узла у уже привязанного endpoint'а (same generation, `AttachEndpoint` → `existing.Node`
  меняется без изменения directory revision, `ServiceRuntime.cs:583-606`) не инвалидирует кэш,
  поэтому устройство-хост может остаться на старом узле/питании до следующего изменения
  directory/wiring/потока. Проверено чтением, не воспроизведено.
- **C-15.** `NetRunIpcModule.cs:160,217,269,294,304,319,330,352` — имена `subject`/`principal`
  проверяются только на `Length > 0`, без верхней границы, хотя `netrun_principal` (там же :53)
  ограничивает 64. Строка вплоть до кадра (1 MiB) становится ключом `_principals`
  (`NetRunHostService.cs:124-138`, до 65 536 ключей) → нежелательное потребление памяти.
  Требуется доверенный DM-мост, но контракт стоит выровнять.
- **C-18.** `PipeHostedService.cs:785-817` `SendPacketAsync`: `catch (Exception ex) when
  (ex is not IOException)` — `IOException` уходит из задачи; список `tasks` (:387-393)
  периодически `RemoveAll(t => t.IsCompleted)`, поэтому faulted-задача с `IOException`
  может быть выброшена без наблюдения (`TaskScheduler.UnobservedTaskException`; по умолчанию
  .NET Core процесс не роняет, но след теряется). Аналогично `SendRouteAsync` (:819-838).
  Некритично; рекомендация — `catch (Exception)` с логированием или `Task.WhenAll(tasks)`.

---

## 4. IPC (named pipe / UDS)

### 4.1. Что проверено и корректно

- **Фрейминг v1**: 4-байтовый big-endian length, `size is 0 or > MaxBodyBytes` → разрыв
  (`IpcFrames.cs:16-30`); лимит из сгенерированного контракта (1 MiB). Legacy — JSON-lines с
  лимитом `LegacyRequestBytes` 64 KiB (`IpcFrames.cs:32-64`).
- **Fence/sequence/stream** в v1: hello → `fence` + `ownedStream` + `nextSequence`
  (`PipeHostedService.cs:349-378`, `:468-492`); stale owner → `owner_required`, stale
  stream/sequence → `stream_changed`/`sequence_mismatch`; единственный владелец через
  `_gameOwner` (:41, :477-478).
- **Backpressure ответов**: bounded outbox (256 фреймов), счётчик `MaxPendingResponseBytes`
  16 MiB, один writer на соединение, дедлайн записи 5 с (`PipeHostedService.cs:188-280`);
  переполнение → закрытие сессии (`:230-238`).
- **Гигантские/битые/неизвестные фреймы**: oversized → `InvalidDataException` → соединение
  закрывается (не падает Host); битый JSON/неизвестная операция → ответ с ошибкой без
  отключения в v1 после fence (`:321-347`, `:453`); до fence — закрытие (`:330-332`, `:337-339`,
  `:358-363`).
- **Ограничение приёма**: `MaxConnections = 16` семафором (`:24`,`:33`,`:107`), при отказе
  `AcceptPipeAsync` слот освобождается (`:108-120`); чтение фрейма имеет дедлайн 5 с до
  fence и 30 с после (`:282-289`), ответы ограничены; один writer ⇒ нет конкурентной записи
  в поток.
- **Снапшоты**: число stage-объектов не больше двух (`stage` + `areaUpdate`, `:494-545`,
  `:702-764`), факты ограничены `MaxFacts 262 144` / `MaxChunkFacts 128` / `MaxChunks 2048`
  (`WorldSnapshotStage.cs:44-55`, `:107-123`), digest-манифест проверяется (`:107-112`);
  размер ответа представления ограничивается `MaxViewBytes` делением лимита (:686-693) и
  `SendAsync` фолбэком `response_too_large` (:227-229).
- **Контракт**: `check-ipc-contract.ps1`/`gen-ipc-contract.ps1 -Check` зелёные (70 операций,
  64 dm2host, 76 host_ops, 2 моста; из baseline-лога). Удаление `netrun_complete` из
  `contracts/ipc-1.1.json` согласовано с C#-генерацией и DM-мостами (проверено скриптом).

### 4.2. C-03 (medium; известно как INT-001, но недокументированные части — новые)

**Доказательство:** `PipeHostedService.cs:87-92` —
`NETDM_IPC_MODE` `null` или `"legacy"` → `framed = false`; `v1` только при явной переменной.
В legacy:
- нет hello/fence/sequence и проверки pending stream: любой из до 16 соединений может
  слать `game_batch`/`game_reset`/`game_radio`/`add_node...` (`:441-453`) — несколько
  писателей топологии одновременно (`GameNetworkService.ApplyTopology/UpdateRadio` сериализованы
  `_sessionGate`, но порядок операций клиента не гарантирован);
- `AcceptPipeAsync` ставит `PipeOptions.CurrentUserOnly` **только** для framed
  (`:146-152`) ⇒ у legacy-пайпа ACL по умолчанию процесса, а не «только владелец»;
- дедлайна на чтение **нет вообще**: `if (!framed) return await wire.ReadAsync(disconnect.Token);`
  (`:282-289`) ⇒ простаивающее legacy-соединение бесконечно занимает слот из 16;
- `_sync.Phase` в legacy не выставляется в `"ready"`, поэтому `NetworkReady` всегда false,
  но `packet_send` в legacy не требует NetworkReady (проверка только `if (stagedProtocol && !NetworkReady)`
  `:380-395`) — пакеты принимаются без свежего heartbeat/снапшота.
- `docs/integration-contracts.ru.md:17` фиксирует legacy как документированное поведение для
  «существующих JSON-lines клиентов разработки», но перечисленные дефекты (ACL, отсутствие
  дедлайна чтения, конкурирующие писатели) там не описаны. Игровые стенды всегда задают `v1`
  (`scripts/start-bluemoon-stand.ps1:28`, `test-bluemoon-unit.ps1:37`, `test-byond-world.ps1:27`,
  `tests/host-ipc.ps1:14`).

**Что ломается и когда:** если развёртывание не выставило `NETDM_IPC_MODE=v1` (голый
`dotnet run src/NetDM.Host`, сервис без env), локальный недоверенный процесс/пользователь
машины может подключиться и менять игровую топологию/слать пакеты; 16 idle-соединений
полностью блокируют IPC; при legacy-клиентах состояния `phase=ready` не будет никогда
(`/api/readiness/network` всегда 503), что может ввести эксплуатацию в заблуждение.

**Проверка:** запустить Host без `NETDM_IPC_MODE` и двумя legacy-клиентами (по образцу
`tests/host-ipc.ps1`, но без установки env `v1` строки 14) выполнить `game_batch` из обоих;
отдельно — открыть 16 пайпов и не писать, затем проверить, что 17-й не подключается, а
`/api/readiness/ipc` всё ещё `ready`. Ни один автотест legacy не покрывает: `host-ipc.ps1`
всегда `v1` (`:14`, `:1843`).

**Рекомендация:** 1) переключить default на `v1` (или требовать явного режима, падая при
отсутствии переменной в Release-сборке), 2) как минимум: `CurrentUserOnly` и дедлайн чтения —
в оба режима, пометить legacy как dev-only (`#if DEBUG`/явный флаг), описать в
`docs/integration-contracts.ru.md`.

### 4.3. C-08 (medium). Дрейф: сгенерированные лимиты не используются кодом

`src/NetDM.Services/Contracts/IpcContract.g.cs` (генерируется из `contracts/ipc-1.1.json`,
`gen-ipc-contract.ps1 -Check` зелёный), но `PipeHostedService` жёстко задаёт значения:

| Константа (генерированная) | Значение | Использование в коде |
|---|---|---|
| `HelloFrameTimeoutSeconds` (:11) | 5 | 0 — захардкожено `TimeSpan.FromSeconds(5)` (`PipeHostedService.cs:287`) |
| `OwnerFrameTimeoutSeconds` (:27) | 30 | 0 — захардкожено `FromSeconds(30)` (:287) |
| `ResponseWriteTimeoutSeconds` (:30) | 5 | 0 — захардкожено `CancelAfter(FromSeconds(5))` (:258) |
| `LegacyReceiptPageLimit` (:13) | 256 | 0 — legacy `packet_receipts` не клампится (:1201-1211) |
| `ReceiptPageLimit` (:29) | 32 | 0 — v1 кламп захардкожен `Math.Min(request.Limit, 32)` (:1205) |
| `ErrorCodes`, `DmToHost`, `HostToDm` (:33-165) | — | в C# не используются (только внешние скрипты/тесты) |

То есть изменение таймаутов/страничных лимитов в `ipc-1.1.json` не изменит поведение Host, а
`-Check` этого не заметит. Это подрывает заявление «источник истины — contracts/ipc-1.1.json»
(ADR-0010 §A4, review §10). Рекомендация: заменить литералы на константы (механическая правка)
или генерировать их прямо в места использования; добавить в `check-ipc-contract.ps1` проверку
«нет числовых литералов таймаутов в `PipeHostedService`».

---

## 5. Качество кода, мёртвый код, монолиты

| Файл | Строк | Замечание |
|---|---|---|
| `NetDM.Services/ServiceRuntime.cs` | 1822 (было 1752) | по-прежнему монолит: каталог+подписки+доставки+inbox+host-команды+transport integration в одном классе с одним `_gate`; разделение по ответственности без смены поведения (review §4 п.12) не сделано |
| `NetDM.Host/Transport/PipeHostedService.cs` | 1333 (было 1327) | монолит: listener+фрейминг+снапшоты+view+legacy ops+service control plane; `PipeRequest`/`PipeResponse` record на 20+ полей внутри |
| `NetDM.Host/Research/ResearchHost.cs` | 869 | R&D-подсистема в Host (не адаптер, см. C-09) |
| `NetRun.Core/Actions.cs` | 1167 | +210 строк в срезе: `RemoteDispatch`, `TransportOwnsCompletion`, `OperatorSession`, `OriginHost`, eviction; файл остаётся монолитом (пайплайн+registry+world reader+dispatch scope) |
| `NetDM.Host/Transport/NetRunHostService*.cs` | 491+100+86+208+140 = 1025 | адаптер разросся доменными правилами (C-05) |
| `NetDM.Core/RadioPacketTransport.cs` | 1588 | монолит транспорта, но с явными инвариантами и счётчиками; не трогался в срезе |

**C-16 (low). Мёртвый/неиспользуемый код (проверено grep):**
- `NetDM.Services/Contracts/IpcContract.g.cs` — часть констант (см. C-08);
- `NetRun.Core/Hosts.cs:296-303` `Identifiers()` — нет вызовов в src/tests;
- `NetRun.Core/NetRunRuntime.cs:128-147` `RebindHost(...)` — нет вызовов в src/tests
  (при этом `HostRegistry.Rebind` используется только им);
- `src/NetRun.Content/NetRun.Content.csproj` — `ProjectReference` на `NetRun.Runtime` не
  используется ни одним файлом контента (grep `using NetRun.Runtime`/`ProgramScheduler` = 0);
- `NetDM.Services/Contracts/IpcContract.g.cs` `DmToHost/HostToDm/ErrorCodes` не читаются C#.
- `NetRunHostService.Devices.cs:13-15` поля кэша используются, не мёртвые.

**C-17 (low). Комментарии/документация, расходящиеся с кодом:**
- `NetRunIpcModule.cs:360-367` — два подряд `<summary>` (первый «Digital life operations…»
  остался от удалённого метода; дублируется перед `PresenceOperation`);
- `ServiceRuntime.cs:370` — `<summary>Changes whenever…</summary>` приклеен к следующему члену
  после `QueryDirectory` (сбивает документирование `DirectoryRevision`);
- `Security.cs:93-98` и review §9/A3 — см. C-06;
- `ADR-0009` — см. C-01 (описанное «не теряет» не гарантировано wakeup'ом);
- `NetRunHostService.cs:108-111` — пустая строка внутри булева выражения после `&&`;
- `BuiltinActions.cs:137` — сбитый отступ у `pipeline.Register(new PurgeAction());`;
- `NetRunHostService.Operator.cs:360-367`-подобное дублирование описаний в `NetRunIpcModule`
  (см. выше) и в `NetRunHostService.cs:334` («round''s» — двойной апостроф в комментарии);
- `BuiltinActions.cs:207` — комментарий «idempotency key is built in that alphabet» теперь
  относится к `nr-{OperationId}`, но операция больше не `set_state`, а `netrun_control` —
  сообщение всё ещё корректно по букве, но требует перечитывания вместе с DM-контрактом.

Стилистику, не влияющую на поведение, в дефекты не записываю.

---

## 6. Незакоммиченный срез (remote door / operator / device): целостность

Проверено по 3 новым файлам и 28 изменённым. Базовая линия (root baseline) компилируется
(0/0) и проходит `host-ipc.ps1` с новыми проверками. Ниже — что срез меняет и где риски.

### 6.1. Что срез добавил (фактически)

- `NetRun.Core`: `ActionContext/Request` получили `OriginHost` и `OperatorSession`;
  `RemoteDispatch.TransportOwnsCompletion`; `InTransitDeadline = long.MaxValue` для
  transport-owned операций (`Actions.cs:646-647`); `WaitingOnTransport` (:826-828);
  `ExpireRemote` их не истекает (:706-719); завершение — снаружи (`Complete`).
- `NetRun.Runtime`: программа ждёт `PendingOperation` и возобновляется по `Committed`
  (`Programs.cs:216-255`, `:340-364`); `CancelSession` (:397-410).
- `NetRun.Core`: `HostRegistry.MergeServices` (`Hosts.cs:249-265`), `InNeighborhood`
  (:272-278), `IHostNeighborhood.CanDiscover` (`Range.cs:18-23`),
  `PresenceRegistry.EnterOperator` (`Presence.cs:120-133`), `ResourceLedger._finished` LRU
  (`Resources.cs:104-107`, `:321-331`), `CapabilityAuthority` счётчик grants на fence-ключ
  (`Security.cs:88`, `:299-308`).
- Провайдерные `netrun_host` (`provider`+`providerGeneration`) → `NetRunHostService.RegisterDevice`
  (`Devices.cs:17-47`); device-хосты живут на цифровом хосте с именем `device.<endpointId>`
  и получают питание/operational из `WiringReport` (`Devices.cs:49-85`).
- Операторские сессии: `enter/move/abort/leave` c endpoint'ом и `session` sequence
  (`Operator.cs:19-61`), авто-грант `Execution` на 6 ч (`:84-90`) и авто-грант `Control`
  на 45 с при доказанном `doorAccess` (`AuthorizeOperatorDoor` :195-207).
- Remote-команда двери: `machine.door/netrun_control` (transient, trustedOnly —
  `MachinesContracts.cs:66-67`); `Send` проверяет сессию/присутствие/дистанцию/права и
  отправляет trusted-команду через `GameNetworkService.InvokeTrusted` (`RemoteCommands.cs:15-65`);
  `ObserveRemoteCommands` каждый тик преобразует состояние transport-операции в итог действия
  (:96-139), завершая операцию только при терминальном исходе; permit отзывается при смене
  сессии/потере прав (:83-94, :110-118).

### 6.2. C-05 (medium). Доменные правила в Host-адаптере + нет unit-покрытия

- 434 строки нового кода в `src/NetDM.Host/Transport/` реализуют **игровые правила**:
  сессии оператора (idle 60 с, replace/stale rules), привязка «физическое устройство ↔
  цифровой хост», авторизация двери, корреляция remote-команд. Это не тонкий адаптер
  (ADR-0010 п.3-4: «`NetRunHostService` получает оба (runtime+scheduler) через конструктор»,
  «`NetRun.Content` — игровые фронтенды», «composition root только собирает»).
- `tests/NetRun.Tests` ссылается только на `NetRun.Core` и `NetRun.Runtime`
  (`tests/NetRun.Tests/NetRun.Tests.csproj`) — новый код недоступен unit-тестам; его покрытие —
  только `tests/host-ipc.ps1` (живой Host), 3 сценария: устройство+door через сеть,
  stale/re-enter сессии, второй раунд.
- Следствие: узкие места (`AuthorizeOperatorDoor` авто-грант, `CanPresent` при отзыве,
  `RefreshOperatorSessions` idle/traveling, `ObserveRemoteCommands` маппинг) проверяются только
  сквозным тестом; ошибки в них видны только в живом Host.

**Рекомендация:** выделить `OperatorSessions`/`DeviceBindings`/`RemoteDispatchTracker` в
`NetRun.Core` (или в новый `NetRun.Integration` внутри `NetRun.*`) с интерфейсом
транспортного адаптера (уже есть `INetRunTransport`), чтобы они тестировались в
`tests/NetRun.Tests` с FakeTransport (как `RemoteActionTests`), а Host оставить только
проводкой.

### 6.3. Проверенные положительно аспекты среза

- `_remoteCommands` не растёт бесконечно: каждая запись сопоставлена операции
  `ActionPipeline` (`Actions.cs:646-647`), а число активных операций на endpoint ограничено
  `MaxActiveOperationsPerEndpoint = 32` (`GameNetworkService.cs:61-62`); записи удаляются при
  терминальном исходе (`RemoteCommands.cs:96-139`) и при смене сессии (:110-118). Исход
  transport-операции гарантированно наступает: `TrustedOperation`-ожидание ограничено
  `DefaultTimeoutTicks = 50` + `AckTimeoutTicks = 600` (если DM уже забрал) —
  `ServiceRuntime.cs:1738-1739`, `:1723-1736`; при недоставке — `NoRoute`/`Expired`/
  `Cancelled` через transport receipt (`:1174-1202`). То есть «вечно Accepted» нет.
- `_devices` ограничен числом устройств × `MaxHosts` (`NetRunRuntimeOptions.MaxHosts = 65 536`,
  `NetRunRuntime.cs:4`), записи удаляются при смене transport-потока/отвязке endpoint'а
  (`Devices.cs:64-70`), при повторной регистрации — `RemoveDevice` до `RegisterHost`
  (`Devices.cs:31-44`).
- `EndOperator` детерминированно чистит presence/programs/actions/grants/knowledge
  (`Operator.cs:118-126`), `_operatorSessions` — ровно один на principal.
- Ошибки `ObserveRemoteCommands` не роняют тик: весь тик под `try/catch` с `_faults`
  (`NetRunHostService.cs:89-114`); `RemoteDispatch` ошибки возвращаются статусами.
- Второй раунд: `OpenRound` пересоздаёт `NetRunRuntime`/`ProgramScheduler`, отзывает permit'ы
  и чистит все новые словари (`NetRunHostService.cs:58-75`); host-ipc-тест подтверждает
  пустой NETRUN-state в новом раунде.

### 6.4. C-11 (medium, гипотеза). Повторный hello того же раунда не сбрасывает NETRUN

`PipeHostedService.Hello` при каждом новом владельце делает `game.ResetSession()`
(`PipeHostedService.cs:485`) и `modules.OpenRound(round)` (:486), но `NetRunHostService.OpenRound`
выходит сразу, если `_round == round` (`NetRunHostService.cs:62-63`). Устройства и операторские
сессии при этом fence-ятся по `ReceiptStreamId` (`Devices.cs:49-71`, `Operator.cs:100-113`), а
**обычные хосты, выданные гранты, знания и глобальные principals остаются**. Если DM
переподключается к живому Host внутри того же раунда (например, после обрыва пайпа/сброса
сессии на стороне DM) и переобъявляет `netrun_host` с изменившимся узлом/сервисами, получит
`Conflict` (имя занято другим digest'ом, `Hosts.cs:173-194`), а «ремонта» через IPC нет
(есть только `netrun_destroy`+регистрация заново). При неизменных декларациях — `Duplicate`
и это нормально. Проверить на стороне DM должен task-2 (переобъявляет ли DM хосты после
`reset_session()`), поэтому статус — гипотеза; нужен либо тест host-ipc «same-round reconnect +
повторное объявление с другим node», либо решение «в том же раунде NETRUN сохраняется — DM
обязан использовать rebind/destroy».

---

## 7. Что проверено и НЕ является дефектом (ложные срабатывания)

1. **Исключения в `PacketTickRunner`** (`src/NetDM.Core/PacketTickRunner.cs:127-137`):
   `_advance` обёрнут, `_failures++`, затем `throw` — «роняет воркер» намеренно: `_tickTask`
   наблюдается `GameNetworkService.SuperviseAsync` (`GameNetworkService.cs:188-227`), который
   логирует и останавливает приложение с `WorkerFaultExitCode = 70`; в бенчмарках задача
   включается в `workers` и awaited. Это документированная политика, не дефект.
2. **Удаление текущей записи из `Dictionary` во время `foreach`** (`RemoteCommands.cs:101-107`,
   `Devices.cs:64-70`, `Operator.cs:106-112`) — поддерживается .NET Core 3.0+; не порча коллекции.
3. **Lease допуска пакетов** (`RadioPacketTransport.PacketAdmissionLease`,
   `GameNetworkService.SendOnSessionAsync:503-527`): `using var lease` покрывает все ветки
   (scheduler busy, session changed, отмена, исключение); `Consume` идемпотентен через
   `Interlocked.CompareExchange`; underflow-проверка `ReleaseReservedAdmission` корректна.
4. **`WorkBudgetWindow`** семантика окна и долей — корректна и покрыта unit-проверкой
   (`tests/NetDM.SmokeTests/Program.cs:299-327`); дефект C-01 — в семафоре воркера, не в окне.
5. **Порядок локов** `domain → session → services`, `packets → services`, `session → packets`:
   обратного направления не найдено (см. §3.2) — доказанного deadlock нет.
6. **Рост `_operations` в `ActionPipeline`** ограничен: завершённые вытесняются
   `TryEvictFinishedOperation` (`Actions.cs:982-999`), неззавершённые transport-owned
   завершаются `ObserveRemoteCommands`; лимит `MaxOperations` соблюдается.
7. **Snapshot stage на соединение**: одновременно не более двух (см. §4.1), память ограничена
   `MaxFacts`; `BuildMap/Complete` тяжёлые, но на owner-потоке, не DoS для остальных.
8. **`WorldSnapshotStage.Digest` — MD5**: это только контроль целостности чанков, owner
   аутентифицирован fence'ом (`WorldSnapshotStage.cs:37-38`); не криптографическая уязвимость.
9. **`PipeHostedService.SendAsync` для `receipt_page`** корректно ужимает страницу и не теряет
   `NextSequence` (`:213-241`); `response_too_large` — честный отказ.
10. **`ServiceRuntime.OnTransportReceipt` под транспортным локом** берёт только `_gate`
    сервисов; обратных вызовов в транспорт оттуда нет — порядок соблюдён (см. §3.2).
11. **`_hostQueue/_hostPending`** ограничены `MaxHostCommands = 256` и имеют штатный
    потребитель — `ResearchHost.AnswerCommands` каждые 20 мс (`ResearchHost.cs:560-594`);
    `TakeHostCommands` истекает просроченные (`ServiceRuntime.cs:315-344`).

---

## 8. Покрытие тестами: какие находки ловятся, какие нет

| Находка | Покрыта? | Чем/почему |
|---|---|---|
| C-01 потеря wakeup | **нет** | smoke проверяет только `WorkBudgetWindow` и `BudgetWaits==0` при создании; реальный отказ+догон не тестируется; host-ipc живёт без sustained budget pressure |
| C-02 утечка операций | **нет** | `ServiceSmokeTests.cs:157` (`MaxOperations:1`) — мгновенный отказ, а не ретенция; нет теста «много discover → invoke limit_exceeded» |
| C-03 legacy IPC | **нет** | `tests/host-ipc.ps1:14` и `:1843` всегда выставляют `NETDM_IPC_MODE=v1`; legacy не запускается ни одним автотестом |
| C-04 A* под локом | **нет** | нет perf/тайминг-ассертов на `netrun_*`/тик; `check-all -Only load` — отдельная группа, в baseline host-группе не запускалась |
| C-05 домен в Host | **частично** | сквозной `host-ipc.ps1`: operator enter/scan, door через сеть, delayed ACK 31 с, stale/re-enter, rebind устройства, пустой второй раунд; unit-тестов нет |
| C-06 отзыв in-transit | **покрыт тестом нового поведения** | `RemoteActionTests.cs:130-160` теперь проверяет «dispatched stays pending until transport reports»; доки/ревью устарели |
| C-07 окно идемпотентности | **частично** | `RemoteActionTests.cs:178-188`: retained key → `UnknownOutcome`; replay of evicted key не проверяется |
| C-08 дрейф констант | **нет** | `gen-ipc-contract.ps1 -Check` проверяет только генерацию из JSON, не использование констант |
| C-09 контент в Services/Host | **нет** | архитектурные правила не проверяются скриптом; t0-audit фиксирует как долг |
| C-10 content → IGameSession | **нет** | нет анализа зависимостей; compile-time границ нет |
| C-11 same-round reconnect | **нет** | host-ipc тестирует «post-reconnect snapshot» и второй (новый) раунд, но не повторное объявление хостов в том же раунде |
| C-12..C-18 low | в основном нет | см. детали в §3.8/§5 |
| Регрессионные тесты среза | **есть** | `ProgramTests.cs:172-185` (возобновление программы по `Committed`), `RemoteActionTests.cs:165-188` (transport-owned lifetime, MaxOperations rollover), `ResourceTests.cs:111-136` (LRU finished-reservations), `HostLifecycleTests.cs:45` (retired names) |

Итог по покрытию: **весь NetRun.Core имеет 631 утверждение в `tests/NetRun.Tests`**, но
Host-адаптер (`NetRunHostService*`, 1025 строк), `NetRun.Content` (3481) и
`NetRun.Observability` (443) в unit-тестах отсутствуют; контент проверяется только
`tests/host-ipc.ps1` и `NetDM.SmokeTests` (последний ссылается فقط на Core+Services, т.е.
контент им не загружается). Для NET-001 это означает: срез «принят» только по интеграционному
каналу, без регрессионного юнита.

---

## 9. Что не удалось проверить и почему

1. **Ни одна находка не воспроизведена динамически.** По условию задачи нельзя было
   параллельно запускать `dotnet build/run/тесты` (конфликт с прогоном корневого агента);
   все выводы — из чтения кода и диффов. Baseline-результаты взяты из логов корневого агента
   (`TestResults/check-all-20261129-000642`), не мной.
2. **DM-сторона (MOLOT)**: частота `discover`/нетранзиентных `invoke` в живом раунде,
   поведение `netrun_adapter.reset_session()` при same-round reconnect, обработка
   `machine.door/netrun_control` в `door_control_shadow.dm` — вне C#-скоупа (task-2).
   Поэтому C-02 оценён по максимальной частоте сканирования (cooldown 2 с), а C-11 оставлен
   гипотезой.
3. **Производительность C-04**: нет замеров A* на станционном мире; вывод об «тик может
   превысить 100 мс» — расчётный, не измеренный. Нужен `check-all -Only load` + профиль.
4. **Полный аудит `RadioPacketTransport` (1588) и `SharedMediumNetwork` (1224+)** не делался:
   проверены публичные контракты, admission/lease, `Advance`-лок, receipts, reroute-цикл
   (`TryTakeReroute`/`CompleteReroute`) и пути обратных вызовов; внутренняя алгоритмика
   (airtime, spatial cells, adaptive visits) вне задачи — там уже есть отдельные
   benchmark/smoke-проверки.
5. **`NetRun.Content` (3481 строка)** просмотрен выборочно (жизненный цикл presence, reset
   по stream, ShellPrograms persistence/bind, NetworkSpace словари); глубокий аудит контента
   не проводился, т.к. он не входит в заявленный C#-срез NET-001 (это NETRUN-контент).
6. **Живой BYOND/клиент**: не проверялся (нет нативного моста/DreamDaemon в этом окружении
   по условию).
7. **`legacy` IPC** не запускался; утверждения об ACL пайпа на Windows — по коду
   (`PipeOptions.CurrentUserOnly` отсутствует) и общим знаниям о дефолтном DACL; точный
   ACL не измерялся.

---

## 10. Приоритеты для следующего шага (рекомендация владельцу)

1. **C-01** — исправление семафора/пробуждения + регрессионный тест (маленький, локальный,
   снимает риск зависания доставок в Host и бенчмарках).
2. **C-02** — срок жизни терминальных операций/`describe` (снимает деградацию долгого раунда).
3. **C-03** — default `v1` или обязательный явный режим (безопасность эксплуатации).
4. **C-06/C-07** — зафиксировать семантику отзыва/идемпотентности в ADR и вернуть отказ для
   вытесненных ключей; починить устаревшие комментарии/ревью.
5. **C-04/C-05/C-19** — вынести доменные правила среза из Host в `NetRun.*` с unit-тестами;
   маршрутизацию убрать с доменного лока/тик-потока.
6. **C-08/C-09/C-10** — починить дрейф констант контракта и зафиксировать (или закрыть)
   границы `NetDM.Services`/`IGameSession`.

---

### Приложение A. Точки входа и ссылки на доказательства

- Baseline-логи: `TestResults/check-all-20261129-000642/{Host-build,Smoke-tests,NETRUN-domain-tests,Host-IPC,IPC-contract,IPC-contract-generated}.log`.
- Диф среза: `git diff` (28 файлов, +718/−462), новые файлы:
  `src/NetDM.Host/Transport/NetRunHostService.Devices.cs`,
  `...Operator.cs`, `...RemoteCommands.cs`.
- Живой IPC-тест среза: `tests/host-ipc.ps1` (оператор/дверь/устройство/второй раунд).
- Unit-тесты среза: `tests/NetRun.Tests/{RemoteActionTests,ProgramTests,ResourceTests}.cs`.
