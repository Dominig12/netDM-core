# Реестр контента (NETRUN / netDM)

Статус: **ACTIVE**, обновлено 29.11.2026 по коду (NET-003). Канонический экземпляр — в `netDM-core`;
копия в `MOLOT-BlueMoon-Station/docs/netrun/policy/` синхронизируется при изменении.
Доказательный инвентарь и кандидаты срезов — `netDM-core/docs/agent/audit/NET-003-content.md`.

Режимы: **NET** — сервис/команды в netDM service lane; **NODE** — только узел карты; **LOCAL** — локальная
механика; **SEPARATE** — отдельная симуляция (NTNet); **DEAD** — код без потребителей; **BLOCKED** — запрещено
решением. Для каждой записи: пути+символы, владелец состояния, ценность, контрмеры, риск, срез, приёмка.

## 1. Уже в сети (NET) — не подключать повторно

| ID | Подсистема (точка входа) | Владелец | Ценность | Риск | Примечание |
|---|---|---|---|---|---|
| MAP-01 | Карта АПЦ/питание зон (`apc_map.dm:26`, `netdm_observe.dm:823`) | DM (АПЦ) / C# граф | высокая | LOW | map lane |
| MAP-02 | Камеры (`camera_access.dm:29`, env `NETDM_CAMERA_MODE`) | DM камера/консоль | высокая | MEDIUM | выключено по умолчанию |
| MAP-03 | Терминал/шелл (`network_terminal.dm:270`) | DM доступ / C# shell | высокая | LOW | APC/КПК/имплант/консоль |
| MAP-04 | Диагностика/каталог (`network_diagnostics.dm:96,174`) | C# каталог | средняя | LOW | мультитул/верб |
| MAP-05 | Двери/кнопки (`door_control_shadow.dm:21`; `doorcontrol.dm:41`) | C# команда / DM дверь | высокая | MEDIUM | авторитетно; локальный fallback кнопки |
| MAP-06 | Airlock-панель (`door_control_shadow.dm:507`) | DM панель / C# тикет | средняя | MEDIUM | `machine.door/control` |
| MAP-07 | Рации/телекомм (`radio_uplink.dm:48,257`) | DM приёмник / C# маршрут | высокая | MEDIUM | физический эфир — исполнение |
| MAP-08 | PDA-мессенджер (`messenger_relay.dm:52,506`) | C# message server / DM ПДА | высокая | MEDIUM | eligible-форматы; без legacy-fallback |
| MAP-09 | R&D-сервер/консоль/хуки (`research_shadow.dm:43`; `netdm_research_hooks.dm:9`) | C# `ResearchLedger` / DM проекция | высокая | MEDIUM | зеркало → леджер |
| MAP-10 | Атмос-датчики/консоли/тревога (`atmos_telemetry.dm:21,275`) | DM датчик/панель | высокая | LOW | команды `atmos.alarm` |
| MAP-11 | NetdmSpace (`network_space.dm:1`) | C# NetworkSpace / DM актор | высокая | MEDIUM | окно присутствия |
| MAP-12 | NETRUN-клиент/адаптер (`netrun_client.dm:17`; `netrun_adapter.dm:23`) | C# NetRun / DM устройство | высокая | MEDIUM | срез N3 — на ревью |
| MAP-13 | Нейропогружение (`network_immersion.dm:10`, env) | DM тело/имплант | средняя | MEDIUM | opt-in |
| MAP-14 | NETRUN-дверь (`door_control_shadow.dm:507`, `netrun_control`) | C# ActionPipeline / DM `netrun_can_operate` | высокая | MEDIUM | доверенный путь — RQ-1 |

## 2. Ценно и не подключено (GAP) — кандидаты срезов

| ID | Подсистема (символ, путь) | Сейчас | Ценность | Риск | Срез | Контрмеры |
|---|---|---|---|---|---|---|
| GAP-01 | Производство R&D (`_production.dm:42,363`) | NODE | высокая | MEDIUM | **C1/NET-015** | capability Control, очередь/материалы, идемпотентность, журнал |
| GAP-02 | Атмос-венты/насосы/клапаны (`vent_pump.dm:8`, `volume_pump.dm:13`, `valve.dm:5`) | LOCAL | высокая | MEDIUM | C2/NET-016-следующий | доступ + проверки машины, лимиты, квитанция |
| GAP-03 | NTNet-реле/IDS (`NTNet/relays.dm:2`, `network.dm:250`) | SEPARATE | высокая | LOW–MEDIUM | **C3/NET-016** | read-only сначала; не переносить маршрутизацию NTNet в C# |
| GAP-04 | Питание: СМЕС/солнце/турбина/монитор (`smes.dm:19`, `solar.dm:3`, `turbine.dm:65`, `monitor.dm:6`) | LOCAL | высокая | MEDIUM | C4 после C1–C3 | доступ, лимиты уставок, журнал |
| GAP-05 | Файлы/ПО NTNet → `StorageComponent` (`ntdownloader.dm:1`, `network.dm:180-203`) | SEPARATE/DEAD(`fileservers`) | средняя | MEDIUM | C5 | квоты, capability, аудит |
| GAP-06 | Роботы/борги (телеметрия/зарядка, **без законов**) (`robot.dm:1`, `rechargestation.dm:1`) | NODE/LOCAL | высокая | MEDIUM (HIGH для law upload) | C6 | G-12; законов не касаться |
| GAP-07 | Медицина/клонирование read-only (`medical.dm:10`, `cloning.dm:3`) | NODE/LOCAL | высокая | HIGH | C7 — только после решения владельца | приватность, аудит чтения |
| GAP-08 | ИИ/борги как присутствие (`ai.dm:131`) | BLOCKED (G-12) | очень высокая | HIGH | C8 design spike | решение владельца по mind/embodiment |
| GAP-09 | Пожарные тревоги (`/obj/machinery/firealarm`) | LOCAL | средняя | MEDIUM | позже (адъяцент C2) | — |
| GAP-10 | Прочие door-контроллеры (`doorcontrol.dm:140-216`) | LOCAL | низкая/средняя | LOW | позже | — |
| GAP-11 | Телекомм-мониторы (`telemonitor.dm:7`, `logbrowser.dm:6`) | NODE/LOCAL | средняя | MEDIUM | позже (адъяцент C3) | — |
| GAP-12 | Консоль связи/шаттл (`communications.dm:11`) | NODE/LOCAL | высокая | HIGH | отложено | правила ролей |
| GAP-13 | Грузовые консоли (`cargo/console.dm:1`) | NODE/LOCAL | средняя | MEDIUM | отложено после аудита экономики | — |
| GAP-14 | Экспериментатор/анализатор/наниты (`experimentor.dm:466`, `destructive_analyzer.dm:140`, `nanite_program_hub.dm:27`) | LOCAL | средняя | LOW | позже | — |
| GAP-15 | Автолат/мех-фаб/принтер компонентов (`autolathe.dm:6`, `mech_fabricator.dm:37`, `component_printer.dm:27`) | LOCAL | средняя | MEDIUM | после C1 | — |
| GAP-16 | NTNet DoS/IDS (`dos.dm:1`, `ntmonitor.dm:53`) | SEPARATE | средняя | MEDIUM | C3 | — |
| GAP-17 | R&D-диски кастом-контента (`modular_bluemoon/.../research_disks.dm:11`) | LOCAL | средняя | LOW | сохранить при миграции R&D | собственный техуэб диска — не нарушение |
| GAP-18 | `modular_*` (0 упоминаний netdm/netrun) | LOCAL | — | LOW | только через общие точки (`offer`/`netdm_make_node`) | — |

## 3. Shadow/legacy — фактический статус

`door_control_shadow`, `radio_shadow`, `messenger_shadow`, `atmos_telemetry` — **живые авторитетные**
(имена исторические); `research_shadow` — переходное «зеркало → леджер»; мёртвые остатки сравнения — в
`audit/NET-003-content.md` §2. Перед удалением остатков — живой прогон и запись в AUDIT_REGISTRY.

## 4. Правила поддержки

- Новое устройство: узел (`netdm_make_node`) + сервис (`lane.offer`) + allowlist команд + тест в
  `code/modules/unit_tests/netdm_observe.dm` + строка в `scripts/bluemoon-netdm-tests.txt` + строка реестра.
- Состояние машины меняет только её proc; сеть приносит намерение, не финальное поле (один писатель).
- Строка = факт с `file:line` и статусом; отсутствие строки — тоже утверждение.
- Не добавлять механику без игрового цикла и контрмер (ARCH-001).
