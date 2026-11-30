# NET-003 — Инвентаризация игрового контента и интеграций (netDM / NETRUN)

Дата: 29.11.2026. Роль: исследующий контент-агент (системный геймдизайнер/инвентаризация), без права менять код.
Задача: `netDM-core/docs/agent/tasks/NET-003.md` (shared task `task-5`). Отчёт — единственный записанный файл.

## 0. Паспорт аудита и границы достоверности

| Параметр | Значение |
|---|---|
| `MOLOT-BlueMoon-Station` (далее **MOLOT**) | ветка `net-feature-dmcore-new`, HEAD `a851d20cd63b60dc496299e2f2ea070444d376fd` |
| `netDM-core` (далее **CORE**) | ветка `net-feature-dmcore-new`, HEAD `5ad00f3794f237f795ce51ff675f70f2943bf55c` |
| Рабочее дерево | **грязное в обоих репозиториях**: MOLOT 23 изменённых/новых пути, CORE 33 (включая новые `NetRunHostService.Devices.cs`, `.Operator.cs`, `.RemoteCommands.cs`, `NetrunView/PlayerPanel.tsx`) |
| Метод | только чтение: `read`/`grep`/`glob`/`git status`/`git log`; живые прогоны, сборки и правки не выполнялись |
| Нотация ссылок | `MOLOT:путь:строка` и `CORE:путь:строка`; номера строк — рабочее дерево на момент аудита (файлы под git-модификациями) |
| Живой мир | **не запускался** (лимит задачи «без тяжёлых прогонов»; `dm.exe`/`DreamDaemon` не в PATH). Мост `CORE:native/byond/build/netdm_byond.dll` в дереве есть, каталог BYOND есть — живая проверка технически возможна, но не в рамках этой задачи |
| Чего отчёт не делает | не меняет игровые контракты, не предлагает «как в ТЗ» в отрыве от кода; всё, что не подтверждено кодом, помечено как гипотеза |

**Важно про актуальность документов.** `t0-audit.md` писался на других HEAD (`MOLOT 028dc25ef3`, `CORE 390c3ef`) и описывает 19 `.dm`/9 902 строки; фактически сейчас `MOLOT:code/modules/netdm/` — 22 файла, 10 549 строк (например, `netrun_adapter.dm`, `netrun_client.dm`, `network_space_actor.dm` появились позже). `status.md` — свежее, но и он местами опережает код/отстаёт (§23 перечисляет L-3/L-4/L-6 как остаток, хотя части сравнения уже удалены — см. §2). **Реестр контента строится по коду, а не по документам.**

### 0.1 Исполнительное резюме

1. Всё, что реально «в сети», собрано в `MOLOT:code/controllers/subsystem/netdm_observe.dm:144-168`: семь интеграций — `telemetry` (атмос), `research` (R&D), `messenger` (КПК), `radio` (рации/телекомм), `doors` (двери/кнопки), `diagnostics` (мультитул/каталог), `camera_access` (камеры); плюс ядро — `services` (service lane), `netrun` (адаптер устройств).
2. Второй, «картографический» слой — все АПЦ и все `/obj/machinery/computer` (создаются как узлы в `Initialize`), экспорт геометрии `apc_map.dm`; карта владеется C# (`TopologyStore`), состояние питания — DM.
3. В сервисный слой выведены 9 типов сервисов: `atmos.telemetry`, `atmos.alarm`, `research.server`, `pda.messenger`, `pda.server`, `radio.receiver`, `machine.door`, `camera.access`, `network.shell`/`network.diagnostics`/`network.query` + control-plane `netrun_*`, `research_*`, `network_life`. Полный перечень — §1.3.
4. **Камеры выключены по умолчанию** (только `NETDM_CAMERA_MODE=authoritative`, `MOLOT:code/modules/netdm/camera_access.dm:25-26`); остальные шесть интеграций включаются одним `NETDM_IPC_MODE=v1` (`netdm_observe.dm:146`). При выключенном netDM КПК-сообщения не доставляются вовсе (хук `send_to_receivers` возвращается без legacy), радиосвязь сохраняет физическую цепочку, двери/кнопки — локальный fallback.
5. «Shadow» в именах файлов — историческая: `door_control_shadow` и `radio_shadow`/`messenger_shadow` уже **авторитетные**; `research_shadow` — переходный режим «зеркало → леджер»; `atmos_telemetry` — просто пилот с устаревшим именем. Мёртвые остатки сравнения — §2.
6. **Крупнейшая непокрытая ценность** (доказательно, §3): производственные машины R&D (только узел карты, без сервиса), атмосферные насосы/венты/клапаны, силовая инфраструктура (СМЕС/солнце/турбина/генератор/монитор), весь NTNet (реле, IDS, чат, загрузки — отдельная симуляция, а не netDM), файлы/ПО (у NTNet `fileservers` вообще мёртвое поле), робототехника (консоль, зарядка, борги, загрузка законов), медицинские консоли/клонирование, консоль связи, грузовые консоли, телекомм-мониторы.
7. `modular_bluemoon`, `modular_citadel`, `modular_sand`, `modular_splurt` **не содержат ни одного упоминания netdm/netrun** (grep по `.dm`). Вся кастомная контентная база BlueMoon вне сети; отдельно `modular_bluemoon/.../research_disks.dm:11` пишет в `stored_research.researched_nodes` напрямую (собственный техуэб диска — не станции, см. `status.md` §15, но это точка, которую нельзя терять при миграции).
8. Главная архитектурная развилка для контента: **NTNet и netDM — две параллельные сети**. NTNet — игровая симуляция (`SSnetworks`, `/obj/machinery/ntnet_relay`, «есть ли хоть одно рабочее реле»), netDM — транспорт/топология. Прежде чем «подключать NTNet-реле», нужно решить: netDM управляет NTNet-устройствами (реле как игровое устройство) или NTNet становится транспортом внутри netDM. Рекомендация — первое (дешёвый, обратимый срез), см. кандидат C3.

---

## 1. Что уже подключено к netDM/NETRUN: доказательный инвентарь

### 1.1 Несущий каркас (всё остальное опирается на это)

| Механизм | Путь + символ | Поведение | Владелец | Ключевые строки |
|---|---|---|---|---|
| Узел сети | `MOLOT:code/modules/netdm/netdm_node.dm:13` `/datum/component/netdm_node` | отдаёт факты мира: турф, anchored, mount, radio range, power/operational; добавляется только при Observe | DM-объект | `:22-129`, `netdm_make_node()` `:126` |
| Сессия/карта | `MOLOT:code/controllers/subsystem/netdm_observe.dm:22` `SUBSYSTEM_DEF(netdm_observe)` | map lane: снимок, `area_update_*`, `world_delta`, `heartbeat`, `topology_view`; чанки по 64 факта с md5 | C# (`TopologyStore`) | `:557-885` |
| Экспорт геометрии | `MOLOT:code/modules/netdm/apc_map.dm:26` `/datum/netdm_apc_map_export` | обход строк уровней, `area_span`/`area_apc`, доступ по АПЦ | DM → C# | `:50-170` |
| Service lane | `MOLOT:code/modules/netdm/netdm_service_lane.dm:110` `/datum/netdm_service_lane` | endpoint’ы на узел, `offer/want/invoke/publish`, доставки, ACK, bounded | C# (`ServiceRuntime`) | `:171-201`, `offer()` `:196` |
| Сервисный диспетчер | `MOLOT:code/modules/netdm/netdm_services.dm:80` `/datum/netdm_effect_dispatcher` | allowlist команд/эффектов, дедуп по deliveryId, ACK | DM (handlers) | `:80-235` |
| Мост | `MOLOT:code/modules/netdm/netdm_bridge_ops.g.dm` (генерируется из `CORE:contracts/ipc-1.1.json`) | IPC 1.1: snapshot/service/packet/`research()`, `netrun()` | C# | `:4-173` |
| NETRUN-адаптер | `MOLOT:code/modules/netdm/netrun_adapter.dm:23` `/datum/netrun_adapter` | каждый принятый сервис → цифровой хост NETRUN; раздача прав владельцу устройства | C# (`NetRunHostService`) | `:54-144`, `:262-275`; вызов из lane `MOLOT:code/modules/netdm/netdm_service_lane.dm:674` |

### 1.2 Устройства и подсистемы, реально подключённые к сети

Колонка «Режим»: **NET** — есть сервис/команды в service lane; **NODE** — только узел/карта; **UI** — только окно/проекция.

| # | Подсистема | Путь + символ | Точка регистрации | Сервис / схема / команды | Режим | Владелец состояния | Цепочка вызовов (кратко) | Окно / тест |
|---|---|---|---|---|---|---|---|---|
| 1 | Карта, АПЦ, кабели, питания зон | `MOLOT:code/modules/netdm/apc_map.dm`, `MOLOT:code/modules/netdm/netdm_observe.dm:823 start_scan` | автоскан `GLOB.apcs_list` | `add_node`/`node_state`/`area_span`/`area_apc` (map lane) | NODE | DM: АПЦ; C#: граф | `netdm_observe.fire` → `scan_batch` → `map_export.advance` → `bridge.snapshot_*/area_update_*` | `NetdmTopology` (админ, `topology_view.dm:8`); тесты `area_map`, `power_state` |
| 2 | Состояние АПЦ | `MOLOT:code/modules/power/apc.dm:1868` `netdm_state()` | `netdm_observe.dm:437 collect_apc_states` | `node_state` (powered/operational) | NODE | DM (АПЦ) | `apc.netdm_state()` → `collect_apc_states` → `flush_nodes` → `world_delta` | `power_state` |
| 3 | Сетевой модуль АПЦ / терминал | `MOLOT:code/modules/netdm/network_terminal.dm:110` `open_terminal`, `:270` `/datum/netdm_terminal` | мультитул `apc.dm:857`, действие UI `apc.dm:1197`, админ-верб `admin_verbs.dm:975` | `network.shell` (`shell.output`), `network.diagnostics` (`link_state`), `network.query` (`services/schema/state`) | NET | C#: shell/каталог; DM: доступ/сессия | `diagnostics.open_terminal` → `terminal_operator` → `run_line/run_script` → `queue_shell` → `lane.invoke` → Host `network.shell` → `shell.output` в TGUI | `NetdmTerminal.tsx`/`NetdmSpace`; `network_terminal`, `network_diagnostics` |
| 4 | Личные терминалы (КПК/имплант/адаптер/консоль) | `network_terminal.dm:627` `/datum/netdm_terminal/local`; КПК `:680` `open_netdm_terminal`; имплант `:725`; адаптер `:820`; консоль `:1082` | `MOLOT:code/modules/modular_computers/computers/item/computer_ui.dm:138`, `netrun_client.dm:662`; консоли — `network_terminal.dm:1072 netdm_open_space` | те же `network.shell` | NET | DM-устройство + C#-сессия | устройство/имплант → оператор → `offer_shell` на узле-провайдере | тесты `netdm_unified_terminal`, `network_console_operators` |
| 5 | Кнопки/двери/шлюзы | `MOLOT:code/modules/netdm/door_control_shadow.dm:21` `/datum/netdm_door_shadow`; кнопки `MOLOT:code/modules/assembly/doorcontrol.dm:41`; двери `MOLOT:code/game/machinery/doors/door.dm:84`; кнопки `MOLOT:code/game/machinery/buttons.dm:53` | `add_button`/`add_door` (+prewarm `:129`); первая регистрация сервиса при нажатии/эдвансе | `machine.door` / `set_state`, `control` (airlock panel), `netrun_control` (NETRUN) | NET (авторитетно) | C#: команда/квитанция; DM: дверь исполняет | `button.activate()` → `doors.plan` → `control.netdm_plan_doors` → `doors.mirror` → `lane.invoke(...,"set_state")` → C# `ServiceRuntime` → delivery_poll → `door_set_state.execute` → `door.netdm_apply_controls()`; квитанция обратно | `NetdmSpace` панель; `door_station`, `network_airlock_panel`, `netrun_door_slice` |
| 6 | Шлюзная панель в окне | `network_space.dm:956 device_action`, `:971 airlock_for_service`; `door_control_shadow.dm:507` `netrun_airlock` | сервис `machine.door` | `machine.door/control` | NET | DM: доступ панели; C#: тикет/квитанция | NetdmSpace `device_action` → `prepare_machine_command` (тикет) → `send("act", "invoke <instance> control ticket=… action=…")` → `network.shell` → C# → `airlock_panel.execute` → `claim_machine_action` → `run_airlock_panel_action` → `door.apply_panel_action` → receipt | `NetdmSpace`; `netdm_airlock_panel_actuator` |
| 7 | NETRUN-управление дверью | `door_control_shadow.dm:507-551` `/datum/netdm_command_handler/netrun_airlock`; `netrun_adapter.dm:250 can_control_door` | сервис `machine.door` | `machine.door/netrun_control` | NET | C#: действие `device.door.open/close`, права; DM: `netrun_can_operate` | NETRUN-клиент `execute` → `netrun_execute` (C# ActionPipeline) → `INetRunTransport` → `GameNetworkService.Invoke` → `netrun_control` → `netrun_can_operate` → `open/close` → `netrun_complete` | `NetrunView`; `netrun_door_slice` (живой модульный тест) |
| 8 | Камеры + консоль охраны | `MOLOT:code/modules/netdm/camera_access.dm:29 netdm_register_camera_node`, `:44 select`; камера `MOLOT:code/game/machinery/camera/camera.dm:91`; консоль `MOLOT:code/game/machinery/computer/camera.dm:49` | инициализация камеры/консоли (только при env) | `camera.access/acquire` (аренда фида 8 с, продление 3 с) | NET, **выключено по умолчанию** | DM: камера/консоль решают доступ; C#: маршрут/квитанция | `console.netdm_camera_select` → `netdm_camera_pump` → `lane.invoke camera acquire` → `camera_acquire.execute` → `camera_access` result → `netdm_camera_answered` → `active_camera` | `NetdmSpace` (`select_camera`); `network_cameras` (требует env) |
| 9 | Датчики атмосферы | `MOLOT:code/modules/netdm/atmos_telemetry.dm:59 add_sensor`; датчик `MOLOT:code/game/machinery/computer/atmos_control.dm:98,112` | `air_sensor/Initialize` | `atmos.telemetry` / `atmos.sample` (publish, snapshot `sample`) | NET | DM: датчик (замер) | `air_sensor.report` → `telemetry.sensor_reported` → `report_for` → `service_publication` (`publish`) → C# доставки → `atmos_shadow.apply` → `console.netdm_received` | `AtmosControlConsole` (старый UI), тест `atmos_telemetry` |
| 10 | Консоли атмосферы | `atmos_telemetry.dm:73 add_console`; консоль `atmos_control.dm:172` | `atmos_control/Initialize` | подписка `wat` на `atmos.sample`, снапшот `atmos.telemetry/sample` | NET | DM: консоль | консоль → `add_console` → `services.want` на инстансы датчиков → доставка событий; снапшот по `invoke` | `AtmosControlConsole`; тест `atmos_telemetry` |
| 11 | Настенная атмосферная тревога | `atmos_telemetry.dm:275` `/obj/machinery/airalarm` (`:289 netdm_refresh_alarm`, `:304 offer`, `:325 publish`, `:382 set_alert`) | `Moved/set_anchored` + `netdm_refresh_alarm` | `atmos.alarm` / `read`, `set_alert`; событие `atmos.alarm_state` | NET | DM: панель (локальные правила доступа) | `alarm` → `netdm_publish_alarm_state` (publish) / `lane.invoke read|set_alert`; `netdm_can_set_alert` на панели | `NetdmSpace` (`read_alarm`, `machine_alert`); `network_air_alarm` |
| 12 | Рации / телекомм-приёмники / речь | `MOLOT:code/modules/netdm/radio_shadow.dm:25 add_radio`, `:34 add_telecomms`; `MOLOT:code/modules/netdm/radio_uplink.dm:48 setup`, `:257 send_to_receivers`; радио `MOLOT:code/game/objects/items/devices/radio/radio.dm:141`; телекомм `MOLOT:code/game/machinery/telecomms/telecomunications.dm:95` | инициализация радио/телекомма | `radio.receiver` / `uplink`; schema `radio.uplink` | NET (аплинк), эфир — legacy | DM: телекомм-цепочка исполняет; C#: маршрут | `signal.send_to_receivers` → `radio.uplink()` → `lane.invoke uplink` на приёмники → `received_uplink` → `would_take` → очередь `relay` → `receiver.receive_signal(signal)` → subspace broadcast; физический fallback при отсутствии сети | нет своего окна; тест `radio_uplink` |
| 13 | Сообщение-сервер + КПК-мессенджер | `MOLOT:code/modules/netdm/messenger_shadow.dm:27 setup`, `messenger_relay.dm:52 setup_relay`, `:506` hook; программа `MOLOT:code/modules/modular_computers/file_system/programs/messenger/messenger_program.dm:947,1155`; сервер `MOLOT:code/game/machinery/telecomms/machines/message_server.dm:111` | инициализация сервера/мессенджера `messenger_shadow.dm:149` (`hard_drive.store_file`) | `pda.server` / `relay`; `pda.messenger` / `deliver`, `status`; схемы `pda.relay`, `pda.message` | NET (авторитетно) | C#: сервер сообщений Host-леджер; DM: презентация | `messenger.send_message` → `signal.send_to_receivers` hook → `shadow.relay` → `choose_server` → `lane.invoke relay` → C# msgsrv → delivery `deliver` → `shadow.show` → `recipient.receive_message` → receipt `status` → sender notice | нет своего окна (PDA TGUI); `messenger_authoritative` |
| 14 | R&D-сервер (леджер) | `MOLOT:code/modules/netdm/research_shadow.dm:43` `/datum/netdm_research_shadow`, `:193 add_server`; сервер `MOLOT:code/modules/research/server.dm:42-44` | `server/Initialize` | `research.server` / `research`, `status`, `sync`, `backup`, `restore`; schema `research.status` | NET (ledger после `authorize()`) | C#: `ResearchLedger` (milli-points, журнал); DM: проекция техуэба | `server` → `add_server` → `register_entry`/`catalog`/`seed` → `lane.invoke`/`control` (`research_state`, `research_effects`, `research_knowledge`) → Host ledger | `R&D Console` (tgui) показывает сеть; `research_authoritative`, `research_p6`, `outbox` |
| 15 | R&D-консоль | `MOLOT:code/modules/research/rdconsole.dm:106-120`; `research_shadow.dm:228 add_console`, `:946 console_research`, `:1351 console_disk` | `rdconsole/Initialize/LateInitialize` | клиент `research.server` + команды купли/диска | NET | C#: покупка; DM: локальная проверка | `rdconsole.research_node` → `research.console_research` → `lane.invoke research` → ledger effect → settle → `apply_effect` (unlock) | `R&D Console`; `research_authoritative` |
| 16 | Примитивы техуэба (крючки) | `MOLOT:code/modules/research/techweb/netdm_research_hooks.dm:9-141` | оверрайды `add_point_list/add_point_type/remove/modify/research_node/boost_with_path/get_price/commit_income` | события зеркала + `research_knowledge` | NET (ledger) | C#: леджер | любой потребитель `techweb` → хук → `shadow.ledger_points/evidence_points/legacy_*` → Host | покрыто кодом и тестами R&D |
| 17 | Карта/окно присутствия `NetdmSpace` | `MOLOT:code/modules/netdm/network_space.dm:1`; UI `MOLOT:tgui/packages/tgui/interfaces/NetdmSpace.tsx` | открывается из терминала/консоли/АПЦ/КПК/импланта | `network_life` (presence/chat/hack/agents), сервисные действия, двери/камеры/тревоги, `network.shell` | UI+NET | C#: `NetworkSpace`/`NetworkLifeRuntime`; DM: физический актор | `network_space.dm` → `netdm_space_actor` (`network_space_actor.dm:10`) → `services.control/send` → проекция Host → TGUI; UI-действия — allowlist `network_space.dm:1361-1393` | `NetdmSpace.tsx` (90 КБ), `NetdmSpaceDock`, `NetdmServiceActions`, `NetdmScriptIDE`, `NetdmBreach`, `NetdmDelivery`; тесты `network_terminal`, `network_immersion*`, `network_life_physical` |
| 18 | Нейропогружение (immersive dive) | `MOLOT:code/modules/netdm/network_immersion.dm:10`; флаг `:167` `NETDM_NET_IMMERSION`; актор `network_space_actor.dm:225` | имплант/терминал → `dive` | `network_life` (`inspect`, вход/выход), `netrun_presence` | NET/UI, opt-in env | DM: тело/имплант; C#: присутствие | `network_immersion` → `netdm_space` → `services.control network_life` → Host presence; снятие при shutdown | `NetdmSpace`; `network_immersion`, `network_immersion_dive`, `network_life_physical` |
| 19 | NETRUN-клиент | `MOLOT:code/modules/netdm/netrun_client.dm:17`; UI `MOLOT:tgui/packages/tgui/interfaces/NetrunView.tsx` + `NetrunView/` | verb `NETRUN` у PDA/`netrun_client.dm:662`; админ-консоль | операции `netrun_panel`, `netrun_execute`, `netrun_complete`, `netrun_program`, `netrun_life`, `netrun_agent`, `netrun_presence`, `netrun_grant`, `netrun_host` | UI+NET (N4) | C#: `NetRun.Core`/`NetRunHostService`; DM: привязка устройства | `netrun_client` → `lane.control(netrun_*)` → `bridge.netrun` → `NetRunHostService` → `NetRun.Core`/`Observability` → проекция `netrun_panel` → TGUI | `NetrunView.tsx` (7 вкладок); `netrun_client`, `netrun_adapter`, `netrun_client_life`; `jest NetrunView` |
| 20 | Диагностика (мультитул/верб) | `MOLOT:code/modules/netdm/network_diagnostics.dm:20`, `:87 verb netdm_diagnostic`, `:96 inspect`, `:128 watch`, `:174 query_services` | мультитул по АПЦ (`apc.dm:857`), верб у АПЦ | `network.diagnostics/link_state`, `network.query/services|schema|state` | NET | C#: link_state/каталог от имени АПЦ | `inspect` → `lane.offer/invoke` → `Host` → `link_state` → `answered` → чат-отчёт; каталог: `query_services` → `network.query` | нет своего окна; верб; `network_diagnostics` |
| 21 | Админ-топология | `MOLOT:code/modules/netdm/topology_view.dm:8`; UI `MOLOT:tgui/packages/tgui/interfaces/NetdmTopology/` | верб `netdm_topology` (`:99`) | `topology_view` (map lane) | UI (админ) | C#: проекция графа | `client/proc/netdm_topology` → `add_viewer` → `poll_view` → `bridge.topology_view` → push в TGUI | `NetdmTopology`; `area_map/topology_view` |
| 22 | NETRUN-хосты из сервисов (адаптер) | `netrun_adapter.dm:54 service_registered`, `:88 declare`, `:262 grant_operator`; `netrun_host_class`/`netrun_host_security` `:278-298` | любой `lane.offer` (`netdm_service_lane.dm:674`) | `netrun_host`, `netrun_grant` (control-plane) | NET | C#: домен NETRUN (Hosts, Security, Resources) | `offer` → `service_registered` → очередь `declare` → `lane.control netrun_host` → Host создаёт хост/поколение; владельцу — 4 права на своё устройство (10 мин) | `NetrunView`; `netrun_adapter` |

### 1.3 Полный перечень сервисов/схем и команд (по коду)

| service type | instance (пример) | schema | команды/события | Кто владелец handler | Регистрация |
|---|---|---|---|---|---|
| `atmos.telemetry` | `atmos.<freq>.<id>` | `atmos.sample` | событие `sample`, команда `sample` | `atmos_shadow`, `atmos_sample` | `atmos_telemetry.dm:62` |
| `atmos.alarm` | `atmos.alarm.<ep>` | `atmos.alarm_state` | `read`, `set_alert`, событие `atmos.alarm_state` | `atmos_alarm`, `atmos_set_alert` | `:304` |
| `research.server` | `research.<storage>` | `research.status` | `research`, `status`, `sync`, `backup`, `restore` | result handlers `:141-145` | `:202` |
| `pda.messenger` | `pda.<ep>` | `pda.message` | `deliver`, `status` | `pda_deliver`, `pda_status` | `messenger_shadow.dm:46`, `messenger_relay.dm:55` |
| `pda.server` | `msgsrv.<ep>` | `pda.relay` | `relay` | `pda_relay` | `messenger_relay.dm:80` |
| `radio.receiver` | `rx.<ep>` | `radio.uplink` | `uplink` | `radio_uplink` | `radio_uplink.dm:60` |
| `machine.door` | `door.<ep>` | `machine.door_set` | `set_state`, `control`, `netrun_control` | door handlers | `door_control_shadow.dm:88` |
| `camera.access` | `camera.<ep>` | `camera.access` | `acquire` | camera handlers | `camera_access.dm:38` |
| `network.shell` | `netshell.<ep>` | `shell.output` | `run`, `run_script`, `start`, `stop`, `migrate`, + space-команды | `network_query_page` | `network_terminal.dm:52`, `network_diagnostics.dm:54-61` |
| `network.diagnostics` | `netdiag.<ep>` | `network.link_state` | `link_state`, событие `network.link_state` | diagnostics handlers | `network_diagnostics.dm:116,138` |
| `network.query` | `netquery.<ep>` | `query.directory` | `services`, `schema`, `state` | diagnostics handlers | `:204,225` |
| control-plane | — | — | `netrun_host`, `netrun_grant`, `netrun_execute`, `netrun_complete`, `netrun_program`, `netrun_life`, `netrun_agent`, `netrun_presence`, `netrun_panel`; `research_state`, `research_effects`, `research_knowledge`; `network_life`; `radio_reach` | C# `NetRunHostService`/`ResearchHost`/`NetworkSpace` | `netdm_service_lane.dm:674,711-712`; `netdm_bridge_ops.g.dm:165-173` |

Полный IPC-контракт: `CORE:contracts/ipc-1.1.json` → `netdm_bridge_ops.g.dm`: map (`snapshot_*`, `area_update_*`, `world_delta`, `heartbeat`, `topology_view`), endpoints/services (`endpoint_attach/detach`, `service_register`, `discover`, `subscribe`, `publish`, `invoke`, `command_status`, `delivery_poll/ack/status`), control (`research()`, `netrun()`).

### 1.4 Владение состоянием (сводка по факту)

| Данные | Владелец | Где |
|---|---|---|
| Физика, питание, доступ, двери, камеры, атмос-замеры, рации, техуэб-проекция | **DM** | MOLOT-объекты |
| Топология, маршруты, пакеты, сервисный каталог/доставки/ACK | **C#** NetDM | `ServiceRuntime`, `TopologyStore`, `SharedMediumNetwork` |
| R&D-очки/знания (после `authorize()`), цифровые хосты, права/capability, ресурсы, программы, присутствие | **C#** NETRUN | `ResearchLedger`, `NetRun.Core` |
| UI, карта, черновики, вкладки | **TGUI** | `NetdmSpace`, `NetrunView`, `NetdmTopology`, `NetdmTerminal` |
| Привязка окна к устройству/оператору | DM + C# (сессия) | `netrun_client`/`network_terminal_operator` |

---

## 2. Shadow/legacy: что живо, что мертво

Названия файлов исторические. «Shadow» сегодня означает не «теневой путь», а «пилот, перенесённый в авторитетный режим» либо «переходный режим».

| Файл | Фактический статус | Доказательство | Что мертво / остаток |
|---|---|---|---|
| `door_control_shadow.dm` | **ЖИВОЙ, авторитетный.** `var/authoritative = TRUE` жёстко; дверь двигается только после сетевой команды; локальный fallback кнопки — только когда сеть не может принять план (`activate() → legacy_activate()`) | `:21-24`, `:156-241`, `:257-281`; `MOLOT:code/modules/assembly/doorcontrol.dm:41-63` | Сравнительные счётчики `presses/compared/kept/differs/notes/arrivals` (`:33-48`, `:366-495`) больше не влияют на поведение — только диагностика. Легаси-путь кнопки сохранён осознанно (INT-002). |
| `radio_shadow.dm` + `radio_uplink.dm` | **ЖИВОЙ, аплинк авторитетный.** Речь идёт по сети до приёмников; эфирное вещание — физическое исполнение. Если сеть не может (нет приёмника/сессии) — физическая цепочка. | `radio_uplink.dm:65-97`, `:257-265`; `radio_shadow.dm:74-80` | `legacy_broadcast` — уже не «сравнение», а маркер «дошло до эфира» (`radio_shadow.dm:55-64`). |
| `messenger_shadow.dm` + `messenger_relay.dm` | **ЖИВОЙ, авторитетный.** Сообщение уходит только через message server; при отказе — ошибка отправителю, **без** telecomms fallback. | `messenger_relay.dm:26-28`, `:128-163`, `:506-515`; `messenger_program.dm:947` | Сравнение удалено. `begin_send/end_send/stamp` — живой путь презентации; счётчик `legacy` и `push/percentile_ms` в `messenger_shadow.dm:110-133` — мёртвый код. Отклоняются (не доставляются): broadcast/everyone, фото, automated, rigged, >8 целей, >4000 символов (`messenger_relay.dm:135-137`; лимиты `MOLOT:code/__DEFINES/netdm.dm`). |
| `research_shadow.dm` | **ЖИВОЙ, переходный.** До `authorize()` — зеркало: legacy-техуэб решает, изменения зеркалятся в Host-леджер; после полной синхронизации — леджер авторитетен, legacy-техуэб становится проекцией. | `:28-42`, `:82-90`, `:437-478`, `:531-577`, `:1484-1501` | `mirror_lost`/`legacy_*` — живой механизм миграции, а не мёртвый код. Легаси-путь покупки в консоли отключён: `netdm_research_hooks.dm:13-24`. |
| `atmos_telemetry.dm` | **ЖИВОЙ пилот.** Сенсор больше не рассылает радио-отчёт; консоль обновляется сетевыми доставками; аварийные панели — сервис `atmos.alarm`. | `:9-20`, `:114-140`, `:254-366` | Сравнение «shadow vs legacy» удалено (см. `status.md` §23 L-3 — устарело). Осталось только `unmirrored` для публикаций, не дошедших до Host. |
| `camera_access.dm` | **ЖИВОЙ, но gated env.** `netdm_cameras_enabled()` требует `NETDM_CAMERA_MODE=authoritative`; без флага консоль работает локально. | `:25-26`, `:28-38` | — |
| `netrun_adapter.dm` | **ЖИВОЙ**, не shadow. Каждый accepted service → хост NETRUN; posture по типу сервиса (research → secure+IDS). | `:54-66`, `:294-298` | — |
| `setup()`-заглушки `set_authoritative()` | В `messenger_relay.dm:60-65` выключить нельзя (возвращает FALSE); в `door` такого метода нет. `status.md` §23/матрица упоминают их как долг — фактически удалены/зафиксированы. | grep по `set_authoritative` | — |

**Вывод:** «теневая механика» как второй транспорт больше не существует; есть диагностические остатки сравнения (двери, R&D-зеркало) и сохраняемые физические fallback’и (кнопки, эфир, при отсутствии сети — отказ). Перед удалением остатков сначала нужен живой прогон, т.к. сравнения используются в тестах/наблюдаемости.

---

## 3. Не подключено к сети: карта ценных мест (доказательно)

Легенда: **NODE** — объект есть только как узел карты (если вообще); **LOCAL** — полностью локальная механика; **SEPARATE** — своя сеть/симуляция, не netDM; **DEAD** — поле/ветка без потребителей.

### 3.1 R&D: `techweb_holder` и потребители очков

| Объект/подсистема | Путь + символ | Сейчас | Ценность | Статус |
|---|---|---|---|---|
| Производственные машины (протолат, техфаб, импринтер, департаментские) | `MOLOT:code/modules/research/machinery/_production.dm:1` `/obj/machinery/rnd/production`; `:39-56` `Initialize/LateInitialize`; `:363 do_print`, `:392 user_try_print_id`; подтипы `protolathe.dm:1`, `techfab.dm:1`, `circuit_imprinter.dm:1`, `departmental_*.dm` | **NODE**: `netdm_make_node(src)` в `Initialize` (`:42`), но сервиса нет; `stored_research` — локальная копия через `techweb_holder` (`:52-56`) | Высокая: печать/очередь/материалы — ядро цикла R&D; удалённый статус и заказ | NODE |
| `techweb_holder` как компонент | `MOLOT:code/datums/components/techweb_holder.dm:1-45` | локальная привязка техуэба, мультитул | Средняя: единая точка «к какому техуэбу подключена машина» | LOCAL |
| Потребители очков/техуэба (наука) | `server.dm:11`; `collector.dm:80` (`/obj/machinery/power/rad_collector`); `tesla/coil.dm:32,104,146`; `doppler_array.dm:190,231`; `experimentor.dm:466`; `destructive_analyzer.dm:140`; `nanites/nanite_program_hub.dm:27`; `nanites/nanite_programs/utility.dm:168,203`; `wiremod/core/component_printer.dm:27`; `atmospherics/gasmixtures/reactions.dm:691-940`; `mob/living/carbon/life.dm:719,799`; `modular_computers/.../tetris.dm:149`; `surgery/experimental_dissection.dm:89-111`; `antagonists/nukeop/.../nuclear_challenge.dm:108` | часть — через крючки `netdm_research_hooks.dm` попадает в леджер (если веб с сервером авторитетен); **но машины как сетевые устройства не опубликованы** | Средняя/высокая: источники очков — готовые точки для подписок и тревог, сейчас невидимы в сети | LOCAL (через хуки) / NODE |
| R&D-диски (кастом BlueMoon) | `MOLOT:modular_bluemoon/white_steel/inner/super_cruise/orbital_poi_generator/loot/research_disks.dm:1-76`, прямая запись `:11` | локальный предмет; пишет в **свой** техуэб диска | Средняя: лут/POI; должна остаться совместимой с леджером | LOCAL |
| Мед/научные потребители техуэба | `MOLOT:code/game/machinery/computer/Operating.dm:4,22`; `computer/dna_console.dm:239`; `vehicles/mecha/mech_fabricator.dm:37`; `hydroponics/biogenerator.dm:16`; `ninja/suit/suit.dm:29` | `techweb_holder`, локальные копии; не сетевые сервисы | Медицина/мехи/биоген — циклы, которым нужен счётчик/статус | LOCAL |

**Не повторять:** R&D-сервер/консоль/хуки уже подключены (строки 14–16 §1.2); вторая запись в `teleweb` из диска — не нарушение (`status.md` §15).

### 3.2 NTNet (реле/сектора)

| Объект/подсистема | Путь + символ | Сейчас | Ценность | Статус |
|---|---|---|---|---|
| Сеть NTNet | `MOLOT:code/modules/NTNet/network.dm:1` `/datum/ntnet`; `:250` `/datum/ntnet/station` | отдельная симуляция: интерфейсы по hardware_id, сервисы, логи, чат-каналы, списки ПО, `relays`, `check_function()`; сеть «работает», если есть хоть одно рабочее реле | Высокая: это уже «сеть» в игре для КПК/ноутбуков; связать с netDM — самый дешёвый способ дать цифровому миру физику | SEPARATE |
| Реле | `MOLOT:code/modules/NTNet/relays.dm:2` `/obj/machinery/ntnet_relay`; `:27 is_operational`, `:42 process`, `:79 ui_act` (toggle/restart), `:95 Initialize` (регистрация в `SSnetworks.station_network.relays`) | только питание/DoS/вкл-выкл; никакой сетевой идентичности в netDM | Высокая: естественный «сетевой узел» с состоянием, отказом и контрмерами (DoS, IDS) | LOCAL/NODE (нет своего узла) |
| Подсистема NTNet | `MOLOT:code/controllers/subsystem/processing/networks.dm:8` `station_network`, `:16-17` создание | владеет NTNet | — | SEPARATE |
| Интерфейс/карта | `MOLOT:code/datums/components/ntnet_interface.dm:14`; `MOLOT:code/modules/modular_computers/hardware/network_card.dm:3` | беспроводные подключения, `check_function` | Средняя: физический «радиомодем» для цифровых хостов | LOCAL |
| Монитор NTNet / логи | `MOLOT:code/modules/modular_computers/file_system/programs/ntmonitor.dm:1` (`ntnetmonitor`); `:53-74` показывает состояние, реле, IDS, логи; tgui `MOLOT:tgui/packages/tgui/interfaces/NtosNTnet.tsx`, `NtnetRelay.js` | локальная консоль-программа | Высокая для инженера/безопасности: готовый UI мониторинга | LOCAL |
| Чат NTNRC | `MOLOT:code/modules/modular_computers/NTNet/NTNRC/conversation.dm:3` `/datum/ntnet_conversation`; клиент `.../file_system/programs/ntnrc_client.dm:12` | отдельные чат-каналы станции | Средняя: социальный канал, пересекается с NETRUN-чатом | SEPARATE |
| Загрузка ПО | `.../programs/ntdownloader.dm:1` `/datum/computer_file/program/ntnetdownload`; репозиторий `network.dm:180-203` | локальная загрузка программ по NTNet | Средняя: файлы/ПО — цикл для цифрового мира | SEPARATE |
| DoS-атака | `.../programs/antagonist/dos.dm:1` (`ntnet_dos`), `:49-89` | атака на реле через `dos_overload`; срабатывает crash реле | Средняя: готовая контрмера/антагонистический цикл | LOCAL (не в netDM) |
| Файловые серверы | `network.dm:15 fileservers` | **поле объявлено и нигде не используется** (grep: 1 вхождение) | — | DEAD |

**Ключевой вывод:** «NTNet-реле/сектора» — не «сектора», а один `/datum/ntnet/station` со списком реле по z-уровням (`network.dm:126-133`, `:253-256`). Секторов как сущностей в NTNet нет. NTNet — кандидат на срез «устройство в netDM» (реле как узел+сервис), но **не** на дублирование маршрутизации в C#.

### 3.3 Атмос: что не подключено (датчики/тревоги — подключены, см. §1)

| Объект | Путь + символ | Сейчас | Ценность | Статус |
|---|---|---|---|---|
| Венты/скрубберы | `MOLOT:code/modules/atmospherics/machinery/components/unary_devices/vent_pump.dm:8`; `vent_scrubber.dm:4` | локальное управление + радиосигналы (`receive_signal`), нет netDM-хуков | Высокая: цикл атмосферного техника «тревога → настроить вент → проверить» | LOCAL |
| Насосы/клапаны/инжекторы | `.../binary_devices/volume_pump.dm:13`; `binary_devices/valve.dm:5`; `unary_devices/outlet_injector.dm:1` | локально/радио | Высокая для инженерии/атмоса | LOCAL |
| Криогейт/температурный насос/кристаллизатор | `binary_devices/sensor_valves.dm:2,137`; `gas_recipe_machines/crystallizer.dm:6` | локально | Средняя | LOCAL |
| Пожарная сигнализация | `/obj/machinery/firealarm` (grep в `code/game/machinery/`; хуков netDM нет) | локально/радио, не в сервисах | Средняя: тревоги и эвакуация | LOCAL |

**Не повторять:** `air_sensor` + `atmos_control` + wall `airalarm` уже в сервисном слое; насосы/венты — следующий шаг, а не «подключение атмосферы с нуля».

### 3.4 Питание/инженерия

| Объект | Путь + символ | Сейчас | Ценность | Статус |
|---|---|---|---|---|
| СМЕС | `MOLOT:code/modules/power/smes.dm:19`; UI `:380-433` | локально; в netDM только через «зону» АПЦ карты | Высокая: инженерный цикл, отказ/саботаж | LOCAL |
| Солнце/контроллер | `code/modules/power/solar.dm:3`, `:286 solar_control` | локально | Средняя | LOCAL |
| Турбина/генератор/коллекторы | `code/modules/power/turbine.dm:65`; `generator.dm:1`; `singularity/collector.dm:8` | локально | Средняя/высокая | LOCAL |
| Монитор питания | `code/modules/power/monitor.dm:6`; программа `.../programs/powermonitor.dm:3` | локальная консоль/программа | Высокая: готовый UI — можно дать сетевую подписку | LOCAL |
| АПЦ (управление) | `code/modules/power/apc.dm:1868 netdm_state`, `:993-1005 netdm_emag_intrusion`, `:1128-1130 ui_data`, `:1197 netdm_network` | АПЦ уже в сети как узел/канал терминала; рубильник по сети — только через «украденный доступ» (netrun key_use) | Высокая: штатное сетевое управление рубильником пока отсутствует | NODE |

**Не повторять:** карта АПЦ/питания зон уже строится (map lane); диагностика АПЦ есть.

### 3.5 Двери/камеры/сенсоры: покрыто и где пробелы

- **Покрыто:** судовые двери/кнопки (airlock, poddoor), воздушные панели, камеры (при env), атмос-сенсоры/тревоги, рации/телекомм, серверы сообщений.
- **Пробелы:** прочие контроллеры `MOLOT:code/modules/assembly/doorcontrol.dm:140-216` — massdriver, igniter, flasher, crematorium, electrochromatic `legacy_activate()` без netDM-ветки (только blast/airlock получили `netdm_*`); firelocks `MOLOT:code/game/machinery/doors/firedoor.dm` (grep netdm = 0); windoor имеет свой NTNet-интерфейс (`MOLOT:code/game/machinery/doors/windowdoor.dm:436-445`), но не netDM; `/obj/machinery/door/window` не в каналах дверей.
- **Вывод:** расширение дверного среза — дешёвое (тот же `machine.door`), но ценность ниже, чем у латов/атмоса; включать в C1–C4 не нужно.

### 3.6 Роботы/борги/ИИ

| Объект | Путь + символ | Сейчас | Ценность | Статус |
|---|---|---|---|---|
| Консоль робототехники | `MOLOT:code/game/machinery/computer/robot.dm:1` `/obj/machinery/computer/robotics`; UI `:105` (lockdown/self-destruct/…) | локальная консоль; узел карты как все компьютеры | Высокая: удалённый контроль боргов — сильный игровой рычаг | NODE (без сервиса) |
| Загрузка законов ИИ/боргов | `MOLOT:code/game/machinery/computer/law.dm:4` `/obj/machinery/computer/upload`; `:77 ai`, `:101 borg`; проверки `can_upload_to` | локально, физическая близость | Очень высокая, но **HIGH-риск** (правила ролей, G-12 defer) | LOCAL |
| Мониторинг боргов | `.../programs/borg_monitor.dm:1`; `robotact.dm:1`; `robocontrol.dm:2`; ноутбуки/КПК (`role_tablet_presets.dm`) | локальные программы через NTNet | Средняя | SEPARATE (NTNet) |
| Борги/ИИ | `MOLOT:code/modules/mob/living/silicon/robot/robot.dm:1`; `code/modules/mob/living/silicon/ai/ai.dm:131` | у боргов/ИИ есть радио (узел), но собственного цифрового присутствия/хоста нет | Очень высокая для «цифровой жизни», но **требует решения по mind/embodiment (G-12, LIFE-001)** | BLOCKED по правилам |
| Зарядная станция | `MOLOT:code/game/machinery/rechargestation.dm:1` | локально | Средняя | LOCAL |
| Мех-фабрикатор | `MOLOT:code/modules/vehicles/mecha/mech_fabricator.dm:37-96,523-535` | локальный `stored_research`, синк с консолью РнД в 7 тайлах | Средняя | LOCAL |

**Вывод:** роботы/борги — самая «цифровая» и одновременно самая рискованная зона; без решения владельца по G-12 делать только read-only телеметрию (заряд/модуль/статус), не законы и не управление.

### 3.7 Консоли и терминалы (не подключены как сервисы)

| Консоль | Путь + символ | Ценность | Статус |
|---|---|---|---|
| Консоль связи (шаттл, объявления, ERT) | `MOLOT:code/game/machinery/computer/communications.dm:11`, действия `:125-722`, `ai_call_shuttle` `ai.dm:370` | Очень высокая (командование), но HIGH-риск (вызов шаттла) | NODE/LOCAL |
| Грузовые консоли | `code/modules/cargo/console.dm:1`; `cargo/expressconsole.dm:10` | Высокая (экономика/цикл карго) | NODE/LOCAL |
| Мед-записи | `code/game/machinery/computer/medical.dm:10` | Высокая (врач), риск приватности | NODE/LOCAL |
| Клонирование | `code/game/machinery/computer/cloning.dm:3`; клон-под `code/game/machinery/cloning.dm:11` | Высокая (медбей), HIGH-риск | NODE/LOCAL |
| ROBOTICS/upload | см. §3.6 | — | NODE/LOCAL |
| Телекомм-мониторы | `code/game/machinery/telecomms/computers/telemonitor.dm:7`; `logbrowser.dm:6` | Высокая для инженера связи; готовая логика | NODE/LOCAL |
| Телепорт/голодек/библиотека | `computer/teleporter.dm:1`; `modules/holodeck/computer.dm:21`; `modules/library/computers/*` | Средняя/низкая | NODE/LOCAL |
| Операционная/ДНК-консоль | `computer/Operating.dm:4`; `computer/dna_console.dm:239` | Средняя (хирургия/генетика), риск | LOCAL (техуэб-хуки) |
| Все прочие компьютеры | `network_terminal.dm:1067` (`/obj/machinery/computer/Initialize` → `netdm_make_node`) | — | NODE (узлы без сервисов: «молчаливые» компьютеры станции) |

**Важно:** все компьютеры станции уже видны в топологии как узлы (`network_terminal.dm:1064-1078`), но «узел без сервиса» нельзя превращать в «действие» — UI честно показывает сервисы, а их нет.

### 3.8 Фабрикаторы, файлы, загрузки

| Объект | Путь + символ | Сейчас | Ценность | Статус |
|---|---|---|---|---|
| Протолаты/техи/импринтеры | §3.1 `_production.dm` | только узел | Высокая | NODE |
| Автолат | `code/game/machinery/autolathe.dm:6` | локально, без узла | Средняя | LOCAL |
| Мех-фабрикатор | `vehicles/mecha/mech_fabricator.dm:37` | локально | Средняя | LOCAL |
| Компонентный принтер (wiremod) | `modules/wiremod/core/component_printer.dm:27` | `techweb_holder`, локально | Средняя | LOCAL |
| Биогенератор | `modules/hydroponics/biogenerator.dm:16` | локально | Низкая/средняя | LOCAL |
| Файлы/ПО NTNet | `NTNRC`, `ntdownloader.dm`, `file_browser.dm`; `fileservers` — DEAD | отдельная симуляция | Средняя: цифровые файлы — прямой кандидат в NETRUN `StorageComponent` | SEPARATE/DEAD |
| Диски/носители | `code/modules/research/...` `netdm_script` (`network_terminal.dm:18`), portable drive (`network_terminal.dm:455-506`) | локальные носители скриптов NETRUN | Средняя | LOCAL (частично в сети: скрипты терминала) |

### 3.9 Мед/науки (сверх §3.1/§3.7)

| Объект | Путь + символ | Сейчас | Ценность | Статус |
|---|---|---|---|---|
| Экспериментатор/деструктивный анализатор | `modules/research/experimentor.dm:466`; `destructive_analyzer.dm:140` | локально; очки идут через хуки, но события не публикуются | Средняя: «наука» как наблюдаемый процесс | LOCAL |
| Нанит-хаб/программы | `modules/research/nanites/nanite_program_hub.dm:27`; `nanites/nanites.dm:505` | локально, очки через `science_tech` напрямую (не через веб-владельца) | Средняя | LOCAL |
| Аномалии/ксенобиология/ксеноарх | `modules/research/anomaly/*`, `xenobiology/*` | локально | Низкая/средняя | LOCAL |
| Криоподы/вирусология/химия | остаются вне сети | — | Средняя | LOCAL |

### 3.10 Кастомный контент репозиториев

- `modular_bluemoon`, `modular_citadel`, `modular_sand`, `modular_splurt`: **0 совпадений** `netdm|netrun` в `.dm` (grep по каждому каталогу). Вся кастомная контент-база (включая white_steel/POI) не имеет сетевых хуков; единственное исключение по смыслу — прямые записи в техуэб дисков (`research_disks.dm:11`).
- Вывод для реестра: кастомный контент подключать **только** через существующие точки (`offer`/`netdm_make_node`/техуэб-хуки), не добавляя новых транспортов.

### 3.11 Что уже покрыто — повторять не нужно

- APC-карта, питание зон, кабели, топология; топология-view для админа.
- Двери/кнопки/airlock-панель; NETRUN-действие «открыть/закрыть дверь» (C# `device.door.open/close`).
- Камеры/консоль охраны (при включении env-флагом).
- Атмос-сенсоры, атмос-консоли, атмос-тревога.
- Рации/телекомм-аплинк; сервер сообщений и КПК-мессенджер (только eligible-форматы).
- R&D-сервер (леджер), R&D-консоль (покупка/диск), хуки техуэба, диск-операции, мультитул-привязка.
- Терминал `network.shell` (APC/КПК/имплант/адаптер/консоль), диагностика/каталог `network.query`, скрипты/программы/IDE.
- `NetdmSpace` (карта/присутствие/чат/взлом/агенты/погружение) и `NetrunView` (хосты/программы/события/карта).
- NETRUN-адаптер: любое новое устройство с `offer` автоматически получает цифровой хост и права владельца.

---

## 4. Кандидаты вертикальных срезов (8)

Правила оценки: **ценность** — есть ли роль игрока и цикл; **контрмеры** — что мешает злоупотреблению; **стоимость** — DM + C# + TGUI (LOC по аналогии с существующими файлами, не «человеко-дни»); **зависимости** — только существующие примитивы (§1); **риск** — LOW/MEDIUM/HIGH; **приёмка** — проверяемое утверждение. Всё, что требует изменения игровых контрактов (смена правил/баланса), в рамках NET-003 не предлагается.

### C1. R&D-производство как сетевые устройства (латы/техфаб/импринтер)

- **Ценность/цикл:** учёный/инженер видит статус латов (печатает, очередь, материалы), ставит заказ и отменяет его через сеть; цикл «исследование → заказ → печать → доставка» становится удалённым, а не «бегать к каждому лату». Роль: учёный, РД, карго-техник.
- **Доказательство:** `_production.dm:42` создаёт узел, но сервиса нет; `:52-56` техуэб локальный; `:302-343` UI-действия локальные; `:363 do_print`, `:392 user_try_print_id`.
- **Что делать (вертикальный срез):** DM-сервис `rnd.production` с командами `status`/`queue`/`cancel`; очередь — у самой машины (DM), Host только маршрутизирует и хранит capability/стоимость; C# — схема в `NetRun.Content`/`NetDM.Services` (`IServiceContractModule`, `T-06`) + при необходимости одно действие в `NetRun.Core/Actions.cs`; TGUI — переиспользовать `NetdmServiceActions` (схемная форма), отдельный экран не нужен.
- **Контрмеры:** capability Control на конкретный лат; проверка `locked`/питания/`machine_stat` на машине; материальная стоимость и очередь; идемпотентность по ключу заказа; журнал заказов; лимит очереди.
- **Стоимость:** DM ~250–350; C# ~0–80 (если только схема) / до ~150 при новом action; TGUI ~0–80 (переиспользование). **Размер S–M.**
- **Зависимости:** research ledger (`authorize`), `machine.door`-подобный command handler, terminal/NetdmSpace, адаптер (автоматический хост).
- **Риск: MEDIUM.** Печать — изменение мира; возможны эксплойты материалов/очков; нельзя делать «мгновенную доставку» мимо машины.
- **Приёмка:** (1) герметичная сборка `UNIT_DMB_READY` 0/0; (2) новый тест `netdm_observe/area_map/rnd_production` в `scripts/bluemoon-netdm-tests.txt`: сервис `rnd.production.<ep>` виден в `network.query`; `status` отвечает; заказ без права → `access_denied`; заказ с правом и материалом создаёт ровно один предмет; повтор с тем же ключом — без второго; при выключенном Host заказ отклоняется, локальной печати нет; (3) `dotnet run --project tests/NetRun.Tests` без регрессий (если добавлен action); (4) живой мир — если стенд доступен.

### C2. Атмосферное распределение: венты/скрубберы/насосы/клапаны

- **Ценность/цикл:** атмос-техник получает в сети показания (уже есть) и **управление** ключевыми узлами: включить/выключить вент, давление, направление; квитанция и «применено/не применено» вместо радиомолчания. Цикл: тревога (есть) → найти устройство → настроить → проверить замер.
- **Доказательство:** `vent_pump.dm:8`, `vent_scrubber.dm:4`, `volume_pump.dm:13`, `outlet_injector.dm:1`, `valve.dm:5` — только локальное/радио; датчики и тревоги уже в сети (§1.2 #9–11).
- **Что делать:** DM-сервис `atmos.device` (или отдельные `atmos.vent`/`atmos.pump`) с `status`/`set` (power, pressure, direction/mode); команда применяется на самой машине после её штатных проверок; C# — схема; TGUI — контекстная панель NetdmSpace/NetdmServiceActions (формы уже строятся по схеме).
- **Контрмеры:** capability Control + доступ панели/атмос-консоли; проверка питания/повреждений; лимит давления; cooldown; журнал `log_remote_use`; никакого прямого `receive_signal`-обхода.
- **Стоимость:** DM ~300–450; C# ~0–100; TGUI ~0–150. **Размер M.**
- **Зависимости:** `atmos.alarm`/`atmos.sample` (есть), `machine.door`-образец исполнителя, `netdm_service_endpoint` scope.
- **Риск: MEDIUM.** Атмос хрупок; ошибка сети может разгерметизировать отсек; нужен «только по одному устройству, с квитанцией».
- **Приёмка:** тест: `set` меняет `pressure_checks`/`on` у вента после доставки; без питания — `offline`, без права — `access_denied`; повтор ключа идемпотентен; события `atmos.alarm_state` продолжают приходить; живой прогон на 1 отсеке.

### C3. NTNet: реле и IDS как сетевые устройства

- **Ценность/цикл:** инженер/связист видит реле в сети, их состояние (enabled/operational/dos_overload), может выключить/перезапустить; безопасность видит IDS-тревогу; цикл «DoS-атака → увидеть → перезапустить/выключить → расследовать».
- **Доказательство:** `relays.dm:2,27,42,79,95-109`; `/datum/ntnet/station` `network.dm:250-256`; `check_relay_operation` `:126-133`; монитор `ntmonitor.dm:53-74`; DoS `dos.dm:49-89`.
- **Что делать:** DM: `netdm_make_node` для реле (стационарный узел) + сервис `ntnet.relay` (`status`, `control` toggle/restart) и событие `ntnet.status`; C#: 0–60 (схема), без нового транспорта; TGUI: переиспользовать схемные действия + в `NetrunView`/`NetdmSpace` badge.
- **Контрмеры:** доступ (инженерный/капитанский/IDS), capability Control; физическое питание реле; DoS-буфер и кулдаун; «выключение NTNet» — станционный эффект, логировать.
- **Стоимость:** DM ~150–250; C# ~0–60; TGUI ~0–100. **Размер S–M.**
- **Зависимости:** map lane (узел), service lane (offer/invoke), `NetdmSpace` action list (уже allowlist).
- **Риск: LOW–MEDIUM.** Начать только с read-only статуса — LOW. Главный риск — архитектурный: не переносить маршрутизацию NTNet в C#.
- **Приёмка:** тест: реле появляется узлом/сервисом; `status` возвращает enabled/operational/dos/relays; `control toggle` меняет `enabled` и `SSnetworks.station_network.check_function()`; при NOPOWER сервис `offline`; после восстановления — снова `up`; DoS-атака видна в `status` (без изменения правил атаки).

### C4. Силовая инфраструктура: СМЕС/солнце/турбина/генератор/монитор

- **Ценность/цикл:** инженер видит и меняет уставки СМЕС/солнца/турбины из сети, монитор питания становится подпиской; цикл «диагностика → настройка → проверка».
- **Доказательство:** `smes.dm:19,380-433`; `solar.dm:3,286`; `turbine.dm:65`; `generator.dm:1`; `singularity/collector.dm:8`; `monitor.dm:6`; `powermonitor.dm:3`.
- **Что делать:** DM-сервисы `power.smes`, `power.solar`, `power.turbine` (`status`/`set`) — по одному срезу на тип; C# схема; TGUI переиспользует формы.
- **Контрмеры:** доступ (инженерный), capability Control, проверки питания/повреждений, лимиты уставок, cooldown, журнал; не менять физику powernet напрямую — только методы машины.
- **Стоимость:** DM ~250–400; C# ~0–80; TGUI ~0–150. **Размер M.**
- **Зависимости:** APC diagnostics/карта (есть), `NetdmSpace`; для подписки монитора — `publish/subscribe`.
- **Риск: MEDIUM.**
- **Приёмка:** тест: `set input_level` СМЕС меняет уставку; без права — отказ; `status` монитора приходит по подписке; питание выключено → `offline`; физические лимиты не нарушены.

### C5. NTNet-репозиторий и файлы → NETRUN `StorageComponent`

- **Ценность/цикл:** игрок скачивает программу/файл через сеть в свой терминал/КПК; файлы — осязаемый цифровой ресурс; цикл «найти репозиторий → скачать → запустить/передать». Роль: любой сотрудник, нетраннер.
- **Доказательство:** `ntdownloader.dm:1,45-135`; репозиторий `network.dm:180-203`; `file_browser.dm`; `fileservers` — DEAD (`network.dm:15`); `hard_drive.dm:18`; C# уже имеет `StorageComponent` (`CORE:src/NetRun.Core/Hosts.cs`) и `ProgramSource`/импорт программ (`CORE:docs/netrun/status.md` §11–12).
- **Что делать:** DM-сервис `net.files` (`list`, `read`/`download` с размером и стоимостью), либо подключить NTNet-репозиторий как источник; C#: сервис в `NetRun.Content` + `StorageComponent` (файлы/квоты), импорт программы в IR; TGUI: файловый браузер во вкладке «Программы»/«Хосты».
- **Контрмеры:** capability Read/Execution, лимит размера/квоты, стоимость CU/RAM, IDS/лог, проверка источника, идемпотентность, отсутствие «мгновенной установки» без доставки.
- **Стоимость:** DM ~200–350; C# ~50–150; TGUI ~150–250. **Размер M.**
- **Зависимости:** service lane, `netrun_program`/`import_program` (есть), `StorageComponent` (есть), терминал/скрипты (есть).
- **Риск: MEDIUM.** Нельзя давать скачивание в обход capability и без учёта storage.
- **Приёмка:** тест: список файлов ограничен; скачивание создаёт файл в storage у хоста; программа запускается после импорта; без права — отказ; переполнение квоты — отказ; IDS-событие при подозрительном источнике.

### C6. Робототехника: телеметрия консоли ↔ боргов/станций зарядки (без законов)

- **Ценность/цикл:** роботехник видит боргов (заряд, состояние, модуль) и зарядные станции в сети, может отправить борга на зарядку/вызвать; цикл «мониторинг → вмешательство». Роль: роботехник, ИИ (наблюдатель).
- **Доказательство:** `robot.dm:1,105` (консоль); `borg_monitor.dm:1`; `robotact.dm:1`; `robocontrol.dm:2`; `rechargestation.dm:1`; борги `robot_defines.dm`; законы `law.dm:4,77,101` — **исключить**.
- **Что делать:** DM-сервис `robotics.monitor` (`status` боргов/станций через радио-ответы), `robotics.charge` (только вызов/привязка к станции); C# схема; TGUI — панель во вкладке «Хосты». **Загрузку законов не делать** (G-12).
- **Контрмеры:** доступ роботехники/ИИ; capability Read/Control; дистанция/радиопокрытие; журнал; исключить law upload.
- **Стоимость:** DM ~250–400; C# ~80–150; TGUI ~200–300. **Размер M.**
- **Зависимости:** радио-узлы (есть), service lane; для вызова — действия NETRUN.
- **Риск: MEDIUM (телеметрия/зарядка), HIGH (управление/законы — не входит).**
- **Приёмка:** тест: борг и станция видны сервисом; заряд отображается; вызов борга доставляет команду; no law-upload; без прав — отказ.

### C7. Медицина: мед-записи и очередь клонирования (read-only в v1)

- **Ценность/цикл:** врач видит записи/очередь клонирования через терминал, не бегая к консоли; цикл «пациент → запись → клон/операция». Роль: врач/хирург.
- **Доказательство:** `medical.dm:10`; `cloning.dm:3`; `clonepod` `code/game/machinery/cloning.dm:11`; `Operating.dm:4`; `dna_console.dm:239`. Локальные TGUI уже есть.
- **Что делать:** DM-сервис `med.records` (`search`/`read`) только чтение в v1; C# схема; TGUI — карточка в NetdmSpace. Клонирование/операции — отдельным срезом после решения по privacy/балансу.
- **Контрмеры:** доступ (мед/СМО), capability Read, аудит чтения, минимизация полей, запрет изменения записей.
- **Стоимость:** DM ~150–300; C# ~0–80; TGUI ~0–150. **Размер S–M.**
- **Риск: HIGH** (приватность, антагонисты, клонирование). Начинать только с read-only и явного согласования правил.
- **Приёмка:** тест: запись ищется сервисом; без права — отказ; чтение логируется; поля ограничены; изменения записей сервисом невозможны.

### C8. ИИ/цифровое присутствие силиконов (DEFERRED/BLOCKED)

- **Ценность:** огромная для «цифровой жизни»: ИИ/борг как настоящий сетевой актор (карта, присутствие, действия).
- **Доказательство блокировки:** матрица миграции `CORE:docs/netrun/migration-matrix.md:41` (G-12: «Борги/ИИ, mind, embodiment — **P** (defer) до LIFE-001 и решения владельца»); `docs/netdm-player-experience.md:104-110` требует отдельного авторитетного источника; NETRUN presence/агенты уже есть (`CORE:src/NetRun.Core/Presence.cs`, `DigitalLife.cs`).
- **Что делать сейчас:** не код, а **design spike**: кто владеет mind, что происходит при смерти/потере связи, как отзываются права; затем — срез «ИИ как наблюдатель» (read-only камеры/двери), потом «борг как присутствие».
- **Риск: HIGH.** Без решения владельца трогать нельзя.

### Отклонённые/отложенные кандидаты (чтобы не изобретать заново)

- Консоль связи/шаттл (высокая ценность, HIGH-риск: вызов шаттла/ERT — правила).
- Грузовые консоли (MEDIUM, но экономика уже связана с `remote_materials`/`ore_silo`; нужен отдельный аудит экономики).
- Дверные контроллеры прочих типов (massdriver/flasher/igniter/crematorium) — дёшево, но ценность ниже приоритетов C1–C3.
- Одиночные «точечные» сервисы для каждой машины без цикла — запрещены правилом ARCH-001 (абстракции без пользы).

---

## 5. Предложение структуры обновлённого `CONTENT_REGISTRY`

### 5.1 Принципы

1. **Факт, а не план.** Каждая строка — с `file:line` и текущим статусом; отсутствие строки — тоже утверждение.
2. Статусы: `NET` (сервис/команды в netDM), `NODE` (только узел/карта), `LOCAL` (локально), `SEPARATE` (своя сеть, напр. NTNet), `DEAD` (код без потребителей), `BLOCKED` (запрещено решением), `GAP` (ценно и не подключено).
3. Для каждой строки: направление, подсистема/символ, режим, владелец состояния, ценность, риск, кандидат среза, критерий приёмки, доказательство.
4. Не дублировать `t0-audit` §4: там снимок 25.11; реестр — живой документ, поддерживаемый при каждом срезе.
5. Уже покрытое помечать `NET` и не предлагать повторно (см. §3.11).

### 5.2 Колонки (предлагаемый формат)

`ID | Направление | Подсистема и символы (file:line) | Сейчас (NET/NODE/LOCAL/SEPARATE/DEAD) | NETDM-режим | NETRUN-режим | Владелец | Игровая ценность | Контрмеры | Риск | Срез-кандидат | Приёмка | Доказательство/обновлено`

### 5.3 Строки реестра (по факту на 29.11.2026)

| ID | Направление | Подсистема (символ, file:line) | Сейчас | Ценность | Риск | Срез |
|---|---|---|---|---|---|---|
| CTX-01 | Мета | Оба checkout, HEAD/ветки, dirty-state | — | — | — | обновлено 29.11.2026 |
| MAP-01 | Инженерия | АПЦ-карта и питание зон (`apc_map.dm:26`, `netdm_observe.dm:823`) | NET | высокая | LOW | покрыто |
| MAP-02 | Безопасность | Камеры (`camera_access.dm:29`, env-gated) | NET (env) | высокая | MEDIUM | покрыто, включить политикой |
| MAP-03 | Инженерия | Терминал/шелл (`network_terminal.dm:270`) | NET | высокая | LOW | покрыто |
| MAP-04 | Инженерия | Диагностика/каталог (`network_diagnostics.dm:96,174`) | NET | средняя | LOW | покрыто |
| MAP-05 | Безопасность | Двери/кнопки (`door_control_shadow.dm:21`; `doorcontrol.dm:41`) | NET | высокая | MEDIUM | покрыто |
| MAP-06 | Безопасность | Airlock-панель (`door_control_shadow.dm:507`; `network_space.dm:940-1000`) | NET | средняя | MEDIUM | покрыто |
| MAP-07 | Коммуникации | Рации/телекомм (`radio_uplink.dm:48,257`) | NET | высокая | MEDIUM | покрыто |
| MAP-08 | Коммуникации | PDA-мессенджер (`messenger_relay.dm:52,506`) | NET | высокая | MEDIUM | покрыто (eligible-форматы) |
| MAP-09 | Наука | R&D-сервер/консоль/хуки (`research_shadow.dm:43`; `netdm_research_hooks.dm:9`) | NET | высокая | MEDIUM | покрыто |
| MAP-10 | Инженерия | Атмос-датчики/консоли/тревога (`atmos_telemetry.dm:21,275`) | NET | высокая | LOW | покрыто |
| MAP-11 | Цифровая жизнь | NetdmSpace (`network_space.dm:1`) | NET/UI | высокая | MEDIUM | покрыто |
| MAP-12 | Цифровая жизнь | NETRUN-клиент/адаптер (`netrun_client.dm:17`; `netrun_adapter.dm:23`) | NET/UI | высокая | MEDIUM | покрыто |
| MAP-13 | Цифровая жизнь | Нейропогружение (`network_immersion.dm:10`, env) | NET (env) | средняя | MEDIUM | покрыто |
| GAP-01 | Наука | Производство R&D (`_production.dm:1,42,363`) | NODE | высокая | MEDIUM | **C1** |
| GAP-02 | Инженерия | Атмос-венты/насосы/клапаны (`vent_pump.dm:8`, `vent_scrubber.dm:4`, `volume_pump.dm:13`) | LOCAL | высокая | MEDIUM | **C2** |
| GAP-03 | Коммуникации | NTNet-реле (`relays.dm:2`) и станционная сеть (`network.dm:250`) | SEPARATE | высокая | LOW–MEDIUM | **C3** |
| GAP-04 | Инженерия | СМЕС/солнце/турбина/монитор (`smes.dm:19`, `solar.dm:3`, `turbine.dm:65`, `monitor.dm:6`) | LOCAL | высокая | MEDIUM | **C4** |
| GAP-05 | Коммуникации | NTNet-репозиторий/файлы (`ntdownloader.dm:1`, `network.dm:180`; `fileservers` DEAD) | SEPARATE/DEAD | средняя | MEDIUM | **C5** |
| GAP-06 | Робототехника | Консоль роботов/борги/зарядка (`robot.dm:1`, `rechargestation.dm:1`) | NODE/LOCAL | высокая | MEDIUM | **C6** (без законов) |
| GAP-07 | Медицина | Мед-записи/клонирование (`medical.dm:10`, `cloning.dm:3`) | NODE/LOCAL | высокая | HIGH | **C7** (read-only) |
| GAP-08 | Цифровая жизнь | ИИ/борги как присутствие (`ai.dm:131`, `robot.dm:1`) | BLOCKED (G-12) | очень высокая | HIGH | **C8** (spike) |
| GAP-09 | Безопасность | Пожарные тревоги (`/obj/machinery/firealarm`) | LOCAL | средняя | MEDIUM | позже (C2-адъяцент) |
| GAP-10 | Инженерия | Прочие door-контроллеры (`doorcontrol.dm:140-216`) | LOCAL | низкая/средняя | LOW | позже |
| GAP-11 | Инженерия | Мониторы телекомма (`telemonitor.dm:7`, `logbrowser.dm:6`) | NODE/LOCAL | средняя | MEDIUM | позже (C3-адъяцент) |
| GAP-12 | Коммуникации | Консоль связи/шаттл (`communications.dm:11`) | NODE/LOCAL | высокая | HIGH | отложено |
| GAP-13 | Коммуникации | Грузовые консоли (`cargo/console.dm:1`, `expressconsole.dm:10`) | NODE/LOCAL | средняя | MEDIUM | отложено (нужен аудит экономики) |
| GAP-14 | Наука | Экспериментатор/анализатор/наниты (`experimentor.dm:466`, `destructive_analyzer.dm:140`, `nanite_program_hub.dm:27`) | LOCAL | средняя | LOW | позже |
| GAP-15 | Инженерия | Автолат/мех-фаб/принтер компонентов (`autolathe.dm:6`, `mech_fabricator.dm:37`, `component_printer.dm:27`) | LOCAL | средняя | MEDIUM | после C1 |
| GAP-16 | Безопасность | NTNet IDS/DoS (`dos.dm:1`, `ntmonitor.dm:53`) | SEPARATE | средняя | MEDIUM | **C3** |
| GAP-17 | Наука | R&D-диски кастом-контента (`modular_bluemoon/.../research_disks.dm:11`) | LOCAL | средняя | LOW | сохранить при миграции R&D |
| GAP-18 | Мета | Кастомные модули без хуков (`modular_*`: 0 упоминаний) | LOCAL | — | LOW | подключать через общие точки |
| COV-01 | — | Уже покрыто (см. §3.11) | NET | — | — | не повторять |

*(Строки `COV-*`/`CTX-*` — служебные; при наполнении реестра их можно оставить для трассируемости.)*

### 5.4 Как поддерживать

- Обновлять строку при каждом срезе: `NETDM-режим`, `NETRUN-режим`, `Приёмка`.
- Для каждого нового устройства — обязательный минимум: узел (`netdm_make_node`) + сервис (`lane.offer`) + allowlist команд + тест в `netdm_observe.dm` + строка в `scripts/bluemoon-netdm-tests.txt`.
- Проверять отсутствие «второго писателя»: состояние машины меняет только её proc; сеть приносит намерение, не финальное поле.
- Не добавлять строки без game-value/цикла и без контрмер — это прямо запрещено духом ARCH-001.

---

## 6. Что не удалось проверить (и почему)

1. **Живой мир DreamDaemon/DD** — не запускался: лимит задачи («никаких тяжёлых прогонов»), `dm.exe`/`DreamDaemon` не в PATH. Мост и BYOND-каталог в дереве присутствуют; последний зафиксированный командой результат — 23/24 (`MOLOT:docs/netrun/README.md:22`), но это не моя проверка.
2. **Поведение в рантайме** (кнопки, камеры, доставки, реальные тайминги, клиент BYOND) — только по коду и тестам; часть тестов помечена как требующая живой Host (`netdm_observe.dm` требует `NETDM_IPC_MODE=v1`, часть — `NETDM_TEST_HTTP` и мост).
3. **TGUI-рендеринг** — не запускался (`yarn tsc`/`jest` не выполнялись); выводы о UI — по файлам и заявленным тестам (29+ тестов `jest NetrunView`, 679 `TEST_ASSERT` в двух DM-файлах).
4. **NTNet в живом раунде** (реле, DoS, IDS) — не проверялось; выводы из кода.
5. **Противоречия документации и кода**: `status.md` §23 упоминает L-3/L-4/L-6; по коду L-3 (сравнение атмосферы) и L-4 (сравнение мессенджера) уже фактически сняты (остались мёртвые поля/счётчики), L-6 (зеркало R&D) живо. Документы `t0-audit` устарели по HEAD/строкам — отчёт опирается на код.
6. **Неполнота grep-отрицаний**: «не подключено» проверялось по `MOLOT:code`, `MOLOT:modular_*` и `MOLOT:tgui`; за пределами (`goon/`, `citadel/`, `data/`, `html/`) сетевых хуков не искалось, но эти каталоги не компилируются в основной `.dme`/не содержат `.dm`-логики ядра. Утверждения «DEAD» проверялись по числу вхождений символа.
7. **Незакоммиченные изменения** (remote door/operator/device slice в полёте) — в отчёте учтены; после их фиксации номера строк могут сдвинуться, а часть статусов (NETRUN-двери/оператор) подтвердится живым тестом.

---

## 7. Приоритеты и следующий шаг

1. **C1 (R&D-производство)** — наибольшая ценность при среднем риске и максимальном переиспользовании (леджер + сервисы + схемные формы).
2. **C2 (атмос-распределение)** — продолжение уже принятого направления из `MOLOT:docs/netdm-player-experience.md:67-69`; делать после C1 той же командой-исполнителем.
3. **C3 (NTNet-реле, read-only → control)** — дешёвый быстрый срез, закрывает «NTNet-реле/сектора» и даёт материал для C5/C6.
4. **C4 (питание) / C5 (файлы)** — после стабилизации C1–C3.
5. **C6/C7** — только после явного решения владельца по G-12 и правилам приватности; **C8** — design spike, не код.
6. Параллельно — вести `CONTENT_REGISTRY` по §5 и не повторять §3.11.

---

## Приложение A. Ключевые точки входа (для проверки утверждений)

- Интеграции: `MOLOT:code/controllers/subsystem/netdm_observe.dm:144-168`.
- Сервисы/схемы: `MOLOT:code/modules/netdm/netdm_service_lane.dm:196`, `MOLOT:code/modules/netdm/netdm_services.dm:98-107`, `MOLOT:code/modules/netdm/*` (setup каждой интеграции).
- Мост/IPC: `MOLOT:code/modules/netdm/netdm_bridge_ops.g.dm:4-173`, `CORE:contracts/ipc-1.1.json`.
- NETRUN: `MOLOT:code/modules/netdm/netrun_adapter.dm:23-302`, `MOLOT:code/modules/netdm/netrun_client.dm:1-663`, `CORE:src/NetRun.Core/*`, `CORE:src/NetDM.Host/Transport/NetRunHostService*.cs`.
- Окна: `MOLOT:tgui/packages/tgui/interfaces/{NetdmSpace.tsx,NetdmTerminal.tsx,NetdmTopology/,NetrunView.tsx,NetrunView/}`.
- Тесты DM: `MOLOT:code/modules/unit_tests/netdm_observe.dm`, `netrun_client_life.dm`; список — `CORE:scripts/bluemoon-netdm-tests.txt`.
- Неподключённое: `MOLOT:code/modules/NTNet/*`, `MOLOT:code/modules/research/machinery/_production.dm`, `MOLOT:code/modules/atmospherics/machinery/components/**`, `MOLOT:code/modules/power/{smes,solar,turbine,generator,monitor}.dm`, `MOLOT:code/game/machinery/computer/{communications,medical,cloning,robot}.dm`, `MOLOT:code/game/machinery/{autolathe,rechargestation,doors/firedoor}.dm`, `MOLOT:modular_bluemoon/...`.

## Приложение B. Краткая сводка «подключено / не подключено»

- **Подключено (22 позиции §1.2):** карта/АПЦ, двери/кнопки/airlock-панель/NETRUN-дверь, камеры (env), атмос-сенсоры/консоли/тревога, рации/телекомм, PDA/сервер сообщений, R&D-сервер/консоль/хуки, терминал (APC/КПК/имплант/адаптер/консоль), диагностика/каталог, NetdmSpace, нейропогружение, NETRUN-клиент/адаптер, админ-топология.
- **Не подключено, ценно (GAP):** R&D-производство, атмос-венты/насосы, NTNet-реле/IDS/репозиторий, силовые машины, робототехника (без законов), мед-записи/клонирование, прочие консоли/контроллеры, пожарные тревоги, кастомные модули.
- **Запрещено/отложено:** mind/борги/ИИ (G-12), консоль связи/шаттл, грузовая экономика.
