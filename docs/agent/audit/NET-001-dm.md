# NET-001 / DM + BYOND-native + IPC-контракт: независимый аудит

**Роль:** независимый аудитор DM/BYOND и IPC-контракта (исследователь; исходники не менялись, git-записи не выполнялись).
**Дата аудита:** 29.11.2026, 00:08–00:30 MSK.
**Окружение:** Windows, pwsh 7.7, BYOND 516.1688 (`dm.exe`, `dd.exe`).

## 0. Итог

Срез netDM/NETRUN по контракту и DM-коду **в целом работоспособен**: герметичная DM-сборка проходит (0/0),
генератор контракта и `check-ipc-contract` на обеих копиях моста проходят, детерминированная генерация подтверждена
экспериментами. Найдены один **критический** дефект нативного шима (латентное переполнение буфера на кадре
ответа >60 КиБ при поднятом до 1 МиБ контрактном лимите), **существенный дрейф** не-мостовой DM-копии
(`netdm_services.dm`), **системные пробелы контракта** (вложенные факты и payload-схемы, host2dm-документы,
CI без MOLOT-копии) и **потеря callback** в окне при сбросе сессии.

| ID | Severity | Статус | Кратко |
|---|---|---|---|
| N-1 | **critical** | подтверждено кодом | `answer()` в нативном шиме: TLS-буфер 60 КиБ под кадры до 1 МиБ; в v1 гарантированное переполнение при ответе >61441 Б |
| D-1 | high | подтверждено | `netdm_services.dm` (core) отстаёт от MOLOT на 80 строк поведения (yield-команды, capture_event, weak registry); заголовок «Update together» нарушен |
| C-1 | high | подтверждено | контракт не описывает и не проверяет вложенный словарь `world_delta`/snapshot-фактов и payload-схемы 29+ операций; дрейф = ресинк сессии в рантайме, а не провал проверки |
| C-4 | medium | подтверждено | `check-ipc-contract` переоценивает accepted ops (76 против 64), принимает коды ошибок/легаси-алиасы; C#-диспетчеризация на литералах, `IpcOperations` — мёртвый код |
| C-5 | medium | подтверждено | 6 протокольных констант контракта не используются; C#/DM дублируют их жёстко (5 с/30 с/5 с, 50 тиков, 32/256) — правка контракта молча не меняет поведение |
| C-3 | medium | подтверждено прогонами | CI проверяет только core-копию (`files=2`, `bridges=1`); вендоренная MOLOT-копия и не-мостовые DM-файлы не проверяются ни в одном workflow |
| C-2 | medium | подтверждено экспериментом | `wireKeys`/`repliesTo`/`moduleOwners` не попадают ни в один сгенерированный файл: правка host2dm-метаданных проходит `-Check` |
| C-6 | medium | подтверждено | 29 family-операций (research/netrun/network_life) генерируются в DM префиксным guard'ом: удаление операции из контракта не меняет DM-файлы; DM может отправить любой `netrun_*`/`research_*` |
| D-2 | medium | подтверждено | golden-frame теста нет (требование review §4 п.6/§6 п.1 выполнено только на уровне имён операций) |
| L-1 | medium | подтверждено кодом | при `reset_session` теряются callbacks, а `/datum/netdm_space.pending` не обнуляется → после серии ресинков открытое окно перестаёт опрашивать знание/присутствие/чат |
| L-2 | medium | подтверждено кодом (эффект — гипотеза) | один просроченный/отказной ответ lane = полный ресинк сессии (20 с, без retry/backoff) с пересборкой всех endpoint'ов и сбросом операторов |
| F-1 | medium | подтверждено по логу чужого прогона | в незакоммиченном срезе `netrun_client` падает по тексту notice (`Действие выполнено.` против ожидаемых «Итог/отправлено/запущена»); корневой агент перезапускает прогон в момент аудита |
| N-2 | low | подтверждено | комментарий DM «кадр не более 48 КиБ» устарел (контракт 1 МиБ); DM не ограничивает размер входящего кадра |
| L-3 | low | подтверждено | мёртвые/рассинхронизированные ветки `netrun_client` (debug-путь, `ui_host/ui_state` для встроенного окна), точечные `SSnetdm_observe.netrun.` без `?.` |
| L-4 | low | подтверждено | `declare()` копирует весь `wanted` (до 4096) на каждом тике, пока висят декларации; `refresh_apc_attachments` — полный проход на публикации |
| T-1 | medium (гипотеза) | не проверено (бенчмарки запрещены) | подсистема `wait=1` (≈10 Гц) и полный pump/lane/6 интеграций каждый fire; стоимость тика не измерена |

**Ключевой вывод для NET-003:** контракт — источник истины только для «конверта» (имена операций и поля
22 staged-запросов + лимиты/коды). Семантика NETRUN/research-пейлоадов, внутренний словарь фактов карты/устройств
и все host2dm-документы остаются ручными и не проверяются ни генератором, ни чекером.

## 1. Базовое состояние

| Репозиторий | Ветка | HEAD | Дерево |
|---|---|---|---|
| netDM-core | `feature/byond-native-bridge` | `5ad00f3794f237f795ce51ff675f70f2943bf55c` | грязное (28 M + 3 ?? по `src/`, `contracts/ipc-1.1.json` изменён) |
| MOLOT-BlueMoon-Station | `net-feature-dmcore-new` | `a851d20cd63b60dc496299e2f2ea070444d376fd` | грязное (20 M + `PlayerPanel.tsx`) |

Во время аудита оба дерева **активно правились корневым агентом** (в MOLOT появились `docs/netrun/README.md`,
`docs/netrun/policy/`; в `TestResults/audit` шли прогоны). Аудит относится к срезам файлов, зафиксированным хэшами
в Приложении A (сняты в 00:26); после этого возможны дальнейшие правки. Не-мостовой C#-слой — вне этого отчёта
(см. NET-001-csharp).

Проверялись: `contracts/ipc-1.1.json`, `scripts/gen-ipc-contract.ps1`, `scripts/check-ipc-contract.ps1`,
`dm/*` (core), `native/byond/*`, `code/modules/netdm/*.dm` (MOLOT), `code/controllers/subsystem/netdm_observe.dm`,
`code/modules/unit_tests/netdm_observe.dm`, `netrun_client_life.dm`, `scripts/build-bluemoon-unit-dmb.ps1`,
CI-workflow обоих репозиториев, канонические журналы `docs/netrun/*`.

## 2. Контракт IPC 1.1 как источник истины

### 2.1 Что проверено прогонами (см. §8 за командами)

- `gen-ipc-contract.ps1 -Check -GameRepository ..\MOLOT-BlueMoon-Station` → `IPC_CONTRACT_GEN_OK files=3`, exit 0.
  Генератор детерминирован: C#-константы, core-обёртки (4 пробела, 230 строк), MOLOT-обёртки (табы, 173 строки) — текущие.
- `check-ipc-contract.ps1 -GameRepository ..\MOLOT-BlueMoon-Station` → `IPC_CONTRACT_PASS operations=70 dm2host=64
  host_ops=76 bridges=2`, exit 0. Все 64 dm2host-операции контракта имеют обработчик, все операции модулей есть в контракте.
- CI-вариант без `-GameRepository` → `GEN_OK files=2` / `PASS bridges=1` (проверяется только core-копия).
- Эксперименты с временной копией контракта (`-ContractPath`, только `-Check`, ничего не пишется):
  - A: изменены `welcome.wireKeys`, `error.repliesTo`, добавлен фиктивный `moduleOwners` → **`GEN_OK files=3`** (не проверяется);
  - B: добавлен код ошибки → `GEN_FAILED`: `stale: IpcContract.g.cs` (проверяется);
  - C: переименовано json-поле `snapshot_begin` → `GEN_FAILED`: stale оба DM-файла (проверяется).

### C-1 (high, подтверждено). Контракт «конверта», а не протокола: факты карты/устройств и payload-схемы вне контракта

**Где.** `contracts/ipc-1.1.json:133-144,207-218` — `factsJson`/`changes` описаны как `json`/`list` без схемы;
`contracts/ipc-1.1.json:417-735` — research/netrun/network_life несут только `payload: list`;
`netDM-core/src/NetDM.Host/Transport/PipeHostedService.cs:611-630` (словарь device-фактов), `:947-990`
(словарь фактов карты); производители в DM: `netdm_node.dm:108-123` (`device_state`),
`netdm_observe.dm:336-366,437-455` (`device_remove`, `node_state`), `apc_map.dm:82,140,159,170`
(`add_node`, `area_span`, `area_apc`).

**Доказательство.** Ни один из этих вложенных `op`-литералов не встречается в `contracts/ipc-1.1.json`; генератор
их не видит (он читает только `operations[].fields`), чекер сканирует литералы `"op" = "..."` только в двух
`netdm_bridge.dm` (`check-ipc-contract.ps1:120-162`). Аналогично 29 family-операций (11 research + 17 netrun +
`network_life`) передают payload, схема которого нигде не зафиксирована: DM собирает словари в
`netrun_adapter.dm:117-134`, `research_shadow.dm`, C# разбирает их `JsonElement`-ами (`NetRunIpcModule.cs`,
`ResearchHost.cs`).

**Влияние.** Переименование поля факта/пейлоада проходит все машинные проверки, но в рантайме C# отклоняет
неизвестный факт (`ArgumentException` в `ApplyWorldFacts`) → DM уходит в `resynchronize()` (см. L-2): ресинк
сессии вместо понятной ошибки сборки. Для payload-операций поле просто читается как default/`null` — отказ или
потеря действия без диагностики. Это главный разрыв между заявлением «single source of truth» и реальностью.

**Как проверить.** Сравнить `git grep '"op" = "' -- code/modules/netdm` с контрактом; прогнать `-Check` с
временной правкой имени fact-поля (проверки промолчат); см. эксперимент A.

**Рекомендация.** Добавить в контракт `factOps` (device_state/device_remove/node_state + add_node/connect/
game_radio/area_span/area_apc с полями и типами) и `payloadSchemas` для research/netrun/life; расширить
`check-ipc-contract` сверкой DM-производителей и C#-case'ов по этим словарям; min-версия — golden-frame
фикстуры на каждый fact-op и на каждое семейство payload.

### C-2 (medium, подтверждено экспериментом). host2dm-документы (`wireKeys`, `repliesTo`) — только документация

**Где.** `contracts/ipc-1.1.json:862-911`; генератор C# вообще не использует `wireKeys`/`repliesTo`
(`scripts/gen-ipc-contract.ps1:279-335` выводит только имена операций/коды/лимиты); DM-приёмник читает поля
вручную: `netDM-core/dm/netdm_bridge.dm:135-230` (MOLOT-копия `:134-229`): hello `:178-189`
(`session["protocolMajor"]`, `session["protocolMinor"]`, `session["ownerFence"]`, `message["streamId"]`),
приём квитанций `:202-223` (`submission["streamId"]`, `receiptPage["streamId"/"gap"/"receipts"/"nextSequence"]`),
ошибки `:199-201`.

**Доказательство.** Эксперимент A: правка `welcome.wireKeys`, `error.repliesTo` и добавление `moduleOwners` —
`IPC_CONTRACT_GEN_OK files=3`. Плюс `repliesTo` не проверяется и `check-ipc-contract` (он не читает host2dm-часть).
В самих `wireKeys` не описаны вложенные документы, которые фактически читает DM: `session.ownerFence`,
`session.protocolMajor/Minor`, `receiptPage.streamId/gap/receipts/nextSequence`, `submission.streamId` — их нет
ни в одном списке.

**Влияние.** Дрейф имён в host2dm-ответах (welcome/error/stage_ack/receipt_page/submission) не ловится ни одной
проверкой; согласование моста держится на ручной сверке. Это ровно тот класс, что ловит golden-frame.

**Рекомендация.** Генерировать host2dm-ключи в C# (константы/декораторы) и в DM (константы или комментарий +
проверка чекером), либо перейти на golden-frame фикстуры; как минимум описать вложенные документы (`session`,
`receiptPage`, `submission`) в контракте.

### C-3 (medium, подтверждено прогонами). CI не проверяет вендоренную копию и не-мостовые DM-файлы

**Где.** `netDM-core/.github/workflows/build.yml:21-26,57-62` — `./scripts/check-ipc-contract.ps1` **без**
`-GameRepository`; `scripts/check-ipc-contract.ps1:132-144` в этом случае строит только core-мост.
MOLOT CI `netdm-branch-check.yml:29-37` — только компиляция DM, без контрактных скриптов.

**Доказательство.** Локальный прогон без `-GameRepository`: `PASS ... bridges=1` (+ `GEN_OK files=2`), тогда как
с игрой — `bridges=2`/`files=3`. Плюс `check-all.ps1:64-79` добавляет `-GameRepository` только при наличии
`..\MOLOT-BlueMoon-Station`, т.е. локально, а не в CI.
`check-ipc-contract` вообще не сравнивает `netdm_services.dm`, `netrun_*.dm`, `network_space.dm` — только
`netdm_bridge*.dm`.

**Влияние.** Обе копии моста разъезжаются локально; в CI гарантирована только core-копия. Учитывая D-1
(services-копия уже разошлась), это не теоретический риск.

**Рекомендация.** В CI передавать `-GameRepository` (checkout игры/сабмодуль/артефакт) либо добавить в MOLOT
workflow вызов `gen -Check`/`check-ipc-contract` с `-GameRepository .`; добавить проверку синхронности
`netdm_services.dm`/`netrun_*.dm`-копий (hash-сверка или явная «reference copy»-проверка).

### C-4 (medium, подтверждено). `check-ipc-contract` — грубая эвристика по литералам, а не машинная сверка

**Где.** `scripts/check-ipc-contract.ps1:23-48` — «все кавычечные lowercase-токены в регионе switch + `request.Op ==`
+ `case`»; `:51-63` — модули только по regex массива `Operations`.
**Доказательство.** Accepted-набор 76 при 64 контрактных операциях. 12 «лишних»: `add_node, area_apc, area_span,
batch, connect, disconnect, game_not_ready, game_radio_batch, move_node, remove_node, route, stats` — это
legacy-алиасы non-framed режима (`PipeHostedService.cs:439-452`), имена fact-операций (`:975-990`) и **код
ошибки** `game_not_ready` (`:384,432,1012,1025`). То есть чекер не отличает обработчик от строки ошибки/факта:
контрактная операция с именем, встречающимся где-то в регионе switch как текст, пройдёт без обработчика.
Обратное направление (Host принимает операцию, которой нет в контракте) проверяется только для
`IHostIpcModule.Operations`, но не для switch-армов — поэтому `route/stats/batch/...` проходят.
Дополнительно: сгенерированные `IpcOperations.*` нигде не используются (grep по `src/`+`tests/`: только
объявление в `IpcContract.g.cs`), C#-диспетчеризация — литералы (`PipeHostedService.cs:420-453`), т.е.
компилятор не связывает C# с контрактом.

**Влияние.** Проверка ловит только самые грубые расхождения (мёртвые/неизвестные операции), но не даёт
гарантии «каждая операция контракта имеет ветку диспетчеризации», которую декларирует.
**Рекомендация.** Использовать `IpcOperations`-константы в C#-switch (compile-time связь); парсить switch
структурно (например, генерировать карту обработчиков), либо перейти на реестр операций по контракту;
сравнивать точное множество.

### C-5 (medium, подтверждено). Протокольные константы контракта частично не подключены к коду

**Где/доказательство.** `contracts/ipc-1.1.json:924-948` (23 ключа). В C# используются
`IpcContract.{FrameBodyBytes, LegacyFrameBodyBytes, LegacyRequestBytes, MaxFacts, MaxChunks, MaxChunkFacts,
MaxDeltaFacts, MaxConnections, MaxPendingResponses, MaxPendingResponseBytes, MaxWriteBatchBytes, PipeBufferBytes,
MaxViewNodes, MaxViewBytes, MaxDeliveryPageBytes, ProtocolMajor/Minor}`. Не используются: `HelloFrameTimeoutSeconds`,
`OwnerFrameTimeoutSeconds`, `ResponseWriteTimeoutSeconds`, `ReceiptPageLimit`, `LegacyReceiptPageLimit`, `MaxFrameBytes`.
При этом в коде жёстко: `PipeHostedService.cs:258` `CancelAfter(5 s)` (hello), `:287` `30 s` (fence), `:303` `2 s`
(wait), `:262,458` `1 s`; DM: `world.time + 50` (5 с) в `netdm_bridge.dm:96,103,128`, лимиты 32/256 в
`netdm_bridge.dm:122`. Значения сейчас совпадают с контрактом (32/256/5/30/5), но изменение контракта **не
изменит поведение** и не будет замечено.
**Влияние.** Ложное чувство «лимиты приходят из контракта»; правка ради нагрузки/латентности не сработает.
**Рекомендация.** Либо подключить эти константы (C#/DM), либо убрать их из контракта и оставить в коде
единственным местом; в чекер добавить сверку литералов с контрактом.

### C-6 (medium, подтверждено). Family-операции: DM-сторона не привязана к списку

**Где.** `scripts/gen-ipc-contract.ps1:245-263` — для family генерируется **один** proc с guard'ом по префиксу
(«extras» только для имён без префикса); `dm/netdm_bridge_ops.g.dm:165-168` (`research`), MOLOT-копия `:165-173`
(`research` + `netrun`).
**Доказательство.** В незакоммиченном дереве из контракта удалена `netrun_complete` (diff `contracts/ipc-1.1.json`;
71→70 операций), но оба сгенерированных DM-файла не изменились (`gen -Check` зелёный), изменился только
C#-файл констант — проверка ловит это лишь потому, что имя попало в C#-список.
**Влияние.** Удаление/добавление family-операции не отражается в DM; мост пропустит любой `netrun_*`/`research_*`,
а неизвестный op уйдёт на Host (отказ `unknown_operation`). Для 29 операций контракт односторонний.
**Рекомендация.** Генерировать в DM явный allowlist family-имён (guard по точному списку) и проверять его в
`check-ipc-contract`; тогда удаление операции потребует регенерации DM.

### C-7 (low, подтверждено). Пробелы валидации контракта в генераторе

`Assert-Contract` (`gen-ipc-contract.ps1:37-146`) не проверяет: дубликаты `json`/`dm` имён полей внутри операции,
существование операций из `repliesTo`, корректность `wireKeys` (тип/дубликаты), согласованность `requires` с
реально доступными DM-переменными, наличие файлов моста в `.dme`. Сейчас данные корректны — это запас прочности.

## 3. Дрейф копий моста

### D-0. `netdm_bridge.dm`: сейчас две копии почти идентичны (подтверждено)

`Compare-Object` (netDM-core/dm/netdm_bridge.dm ↔ MOLOT/code/modules/netdm/netdm_bridge.dm): 245/246 строк,
различия только в шапке: MOLOT добавляет 3 строки (`Vendored from…`, `#define NETDM_DLL (world.system_type == UNIX ? …
: …)`, `tgstation.dme: includes both`) и убирает 3 строки core-`#ifndef/#define/#endif` (9168 vs 9574 байт).
Тело (сессии, epoch, pump, receipts, callbacks) побайтово совпадает. `netdm_bridge_ops.g.dm` отличаются
**закономерно**: core содержит legacy `game_*`/`packet_*` (230 строк, 4 пробела), MOLOT — `netrun`/`network_life`
(173 строки, табы); оба генерируются из одного контракта и проходят `-Check`.

### D-1 (high, подтверждено). Вторая «вендоренная» копия `netdm_services.dm` уже разошлась на целую функцию

**Где.** `netDM-core/dm/netdm_services.dm` (173 строки) vs `MOLOT/code/modules/netdm/netdm_services.dm` (242 строки).
Заголовок MOLOT-копии: «Vendored from netDM-core dm/netdm_services.dm (P2). Update together with the Host contract.»
Фактический `git diff --no-index -w`: **+80/−11** содержательных строк.

**Чего нет в core-копии:** `allows_yield` у `/datum/netdm_command_handler` и весь механизм отложенных команд
(`deferred_commands`, `command_epoch`, `execute_command`, `run_deferred_command`, MOLOT:70-75,94-96,115-116,167-210);
`/datum/netdm_endpoint_registry/weak` (WEAKREF-регистр, MOLOT:238-242); захват событий подписки
(`capture_event` в `apply_item`, MOLOT:211-235); рефакторинг `remember_outcome/make_ack`; изменение контракта
комментария «Must not yield».

**Доказательство.** `git diff --no-index -w --stat` и `git -C MOLOT log --oneline -3 -- code/modules/netdm/netdm_services.dm`
(последние изменения в игре: `2275050895`, `2fa6f417cd`, `e7957045ea`); core-копия обновлялась в `06e41c9`.
Smoke-мир самого netDM-core копирует core-версию: `scripts/test-byond-world.ps1:14-17` (и
`test-byond-world-linux.ps1:15-17`), т.е. core-тест гоняет старый диспетчер без yield/capture.

**Влияние.** Для игры (build-bluemoon-unit-dmb копирует MOLOT-версию) это не ошибка рантайма, но:
(1) core-копия не является источником истины и вводит в заблуждение при сопровождении;
(2) core-smoke не покрывает семантику, на которой живёт P9.1/NETRUN (async door-команды, ACK после исполнения);
(3) любая будущая генерация/вендоринг из core-копии откатит поведение игры. Ни один скрипт этого не замечает (C-3).

**Как проверить.** `git diff --no-index -w netDM-core/dm/netdm_services.dm MOLOT-.../netdm_services.dm`;
`Select-String -Path netDM-core/dm/netdm_services.dm -Pattern 'allows_yield'` — пусто.

**Рекомендация.** Решить направление владения: либо core-копия обновляется из MOLOT тем же коммитом и
проверяется чекером (hash/содержимое), либо убрать core-копию из поставки и оставить ссылку.
Проверку синхронности добавить в `check-ipc-contract` (сейчас он смотрит только `netdm_bridge*.dm`).

### D-2 (medium, подтверждено). Golden-frame теста нет

`docs/netrun/review-2026-11-26.md:109-113` и `:154-156` фиксировали требование: контракт + проверка «каждая
операция DM есть в C# и наоборот» + **внешний вид фрейма на каждый op** (golden-frame). Первая часть закрыта
(`contracts/ipc-1.1.json`, генератор, чекер), вторая — нет: в репозитории нет ни одного файла-фикстуры кадра
(grep `golden` по коду/тестам — только в docs/archive и review).

Что есть вместо: `native/byond/test_bridge.cpp` — интеграционный тест legacy-канала (строковые JSON-подстроки,
`test_bridge.cpp:73-121`), и `tests/byond-world/smoke.dm` — общий smoke. Ни один не проверяет байтовый/полевой
контракт v1-фреймов (welcome, stage_ack, receipt_page, submission, error) и не фиксирует точный JSON каждой op.

**Влияние.** Изменение формы любого host2dm-документа или вложенного факта не будет поймано до рантайма;
регрессии в handshake/pump/receipts (единственные негенерируемые части протокола) не блокируются.
**Рекомендация.** Каталог `contracts/frames/*.json` (запрос и ответ на каждую операцию и каждое семейство
payload + факты) + тест DM/C# на точное совпадение; в CI — `gen -Check` + сравнение фикстур.

## 4. Нативный мост (`native/byond`)

### N-1 (**critical**, подтверждено кодом; прогоном не проверялось — требуется сборка нативного шима и dotnet)

**Где.** `netDM-core/native/byond/netdm_bridge.cpp:16-17` — `kMaxLegacyBody = 60*1024`, `kMaxFrameBody = 1024*1024`;
`:65-72` — `answer()` копирует результат в **`thread_local char buffer[kMaxLegacyBody + 1]`** (61441 Б);
`:259-269` — `netdm_poll()` возвращает кадр произвольного размера через `answer(std::move(result))`.
`:110-134` — `receive()` принимает framed-кадр до `kMaxFrameBody` (1 МиБ) и кладёт его в inbound-очередь.

**Доказательство (цепочка).** Коммит `5ad00f3` («raise station-scale limits») поднял `kMaxFrameBody` 48 КиБ → 1 МиБ
и не изменил размер `answer()`-буфера; `docs/netrun/status.md:1200` заявляет «1 МиБ (C# + нативный shim; legacy
60 КиБ без изменений)» — для пути **возврата** это неверно. Любой кадр Host→DM длиннее 61441 байта даёт
`memcpy` за пределы TLS-буфера: повреждение памяти/краш DreamDaemon, а не контролируемый отказ.

**Достижимость.** Контракт сам разрешает такие ответы: `topology_view` слой до 900 КиБ (`maxViewBytes`),
страница доставки до 256 КиБ (`maxDeliveryPageBytes`), `netrun_panel.network` с картой на 10k узлов
(status §41: «кадр 1 МиБ вмещает ответ целиком»). В MOLOT `topology_view` реально запрашивается, когда открыт
слой карты (`netdm_observe.dm:467-480`), т.е. путь жив.

**Почему не пойман.** `native/test_bridge.cpp` ходит в native без `NETDM_IPC_MODE` → native default `legacy`
(`netdm_bridge.cpp:204-210`), где кадры ограничены 60 КиБ ровно под буфер. `tests/byond-world/*` — мелкие
сообщения v1. `tests/host-ipc.ps1` проверяет C#-фрейминг напрямую, минуя DLL. Теста «большой ответ через
`netdm_poll`» нет.

**Как проверить.** Тест `test_bridge.cpp`: в v1 (`NETDM_IPC_MODE=v1`) отправить `topology_view`/`delivery_poll`,
добиться ответа >61441 Б, прочитать `netdm_poll` под ASan/PageHeap (или добавить assert `value.size() <= buffer`);
также `grep -n "kMaxLegacyBody" native/byond/netdm_bridge.cpp`.
**Рекомендация.** Буфер `answer()` — `kMaxFrameBody + 1` (одна нить — 1 МиБ TLS приемлемо) **и** жёсткий отказ
`netdm_poll`, если кадр больше предела; добавить тест на максимальный кадр в обоих режимах. Проверить, какой
лимит возврата вообще способен принять BYOND `call_ext` (уточнить у BYOND-документации/экспериментом).

### N-2 (low, подтверждено). Устаревший инвариант в DM-комментарии

`netDM-core/dm/netdm_bridge.dm:154` (MOLOT-копия `:153`): «A single frame is at most 48 KiB» — после лифта лимитов
это 1 МиБ. Байтовый бюджет pump'а (16 КиБ за fire) остаётся, но проверки размера входящего кадра в DM нет —
рассчитывать на неё нельзя. Поправить комментарий и/или добавить явный предел для DM-обработки.

### Прочее по нативному шиму (наблюдения, не дефекты аудита DM)
Очереди `kOutbound=256`/`kInbound=1024`, потеря при переполнении инкрементит `lostResponses` (DM реагирует
`recover_session("native_mailbox_overflow")`, `netdm_bridge.dm:138-142`) — ограниченность и сигнал есть;
`stop()` join'ит worker; вызовы `call_ext` в DM не блокируются на I/O (worker пишет/читает сам). Это соответствует
комментарию «bounded local queues».

## 5. DM-адаптер и жизненный цикл

### L-1 (medium, подтверждено). Потеря callbacks при `reset_session` оставляет открытое окно без опроса

**Где.** `netdm_service_lane.dm:383-403` (`reset_session` чистит `inflight`, `controls`, `publishes`, `invokes`,
`queries`, `pending_acks` **без вызова callbacks**); `network_space.dm:296-324` — `refresh()`: `pending++` перед
`send("knowledge")`, `send("presence")`, `send("life")`, чат; декременты только в ответах
(`network_space.dm:388,433,482,578,660`); порог `NETDM_SPACE_PENDING = 4` (`:18,312`); при смене stream
`sync_shell_presence_stream()` (`:147-162`) сбрасывает только `presence_poll_pending` (и один `pending`).

**Сценарий.** Открытое окно `NetdmSpace` + 2–4 ресинка сессии (реконнект Host, L-2) → sent-запросы ушли, ответы
потеряны вместе с `controls`; счётчики `pending` не вернулись → `refresh()` навсегда упирается в
`pending >= 4` и не шлёт knowledge/presence/chat. Окно показывает устаревшее знание до закрытия/переоткрытия.
NETRUN-вкладка восстанавливается (свой `next_poll`, `netrun_client.dm:592-618`), shell-часть — нет.

**Как проверить.** Unit-тест: открыть `/datum/netdm_space`, вызвать `SSnetdm_observe.resynchronize()` 3–4 раза,
проверить `pending` и что `refresh()` шлёт knowledge (`netrun_client_life.dm` уже тестирует похожий сброс для
shell/workspace, но не `pending` окна).
**Рекомендация.** Инвалидировать запросы по epoch (счётчик generation в окне и в callback), при смене stream
`pending = 0`, `presence_poll_pending = FALSE`, `shell_entry_pending = FALSE`; либо хранить per-request билеты
и снимать их при reset.

### L-2 (medium, подтверждено кодом; масштаб последствий — гипотеза). Любой просроченный ответ lane → полный ресинк

**Где.** `netdm_service_lane.dm:421-427`: в `pump()` любой `inflight` старше `NETDM_LANE_TIMEOUT` (20 с,
`REALTIMEOFDAY`) → `SSnetdm_observe.resynchronize(...)` и `-1`; `:628-639`: 3 отказа подряд ACK → тоже
`resynchronize("service_ack_refused")`; `netdm_observe.dm:8,642-649`: таймаут 20 с для map-lane; `:514-518` —
`resynchronize()` → `clear_observation()` + `bridge.recover_session()`; `:596-601` — до нового hello (`next_hello =
world.time + 10`) каждый fire зовёт `clear_observation()`; `reset_node_session()` (`:240-262`) сбрасывает lane,
NETRUN-адаптер и интеграции.

**Влияние.** Один поздний ответ (пауза Host/GC/диска) рвёт **всю** сессию: сброс endpoint'ов (сотни), повторный
attach/register/subscribe, сброс операторов (`netrun_adapter.dm:169-178`, `netrun_client.sync_operator_endpoint`
`:539-546`), потеря callbacks команд/окон (L-1) и пауза NETRUN ≥10 с. Ретрая/backoff для отдельного запроса нет,
частота ресинков не ограничена — при систематической задержке возможен цикл «ресинк → нагрузка → ресинк».
**Как проверить.** Инъекция задержки ответа (в тесте/на стенде) >20 с и подсчёт ресинков/потерь; смотреть
`last_resync_reason`, `log_issue`.
**Рекомендация.** Разделить «потерян ответ» (повтор запроса с backoff/дедлайном на операцию) и «протокольная
ошибка» (ресинк); ограничить частоту ресинков (не чаще N/мин), увеличить таймаут для bulk-операций,
логировать/считать причины.

### L-3 (low, подтверждено). `netrun_client`: мёртвые ветки и точечные разыменования без `?.`

`netrun_client.dm:159,588` — `SSnetdm_observe.netrun.can_control_door(...)` без `?.` (в остальном файле —
`SSnetdm_observe?.netrun`), падение в `Cannot read null.can_control_door`, если адаптер не создан (возможно
до/после PreInit v1); `:96-117,186-197,143-184` — debug-путь «read-only наблюдатель» и осиротевшие
комментарии-блоки при том, что окно уже операторское; `:71-95` (`ui_host/ui_state/can_use_device`) для встроенного
в `NetdmSpace` окна не используются, а для APC-terminal `device_ref` — не переносимый предмет, поэтому эти методы
вернули бы `FALSE` при прямом вызове. Сегодня это не дыра (окно закрыто `netdm_space.ui_status`/`access`), но
код вводит в заблуждение и опасен при повторном использовании.

### L-4 (low, подтверждено). Мелкие расходы/аккуратность

`netrun_adapter.dm:98` — `wanted.Copy()` на каждом тике при pending<8 и непустом wanted (до 4096 записей),
пока декларации «висят»; `netdm_service_lane.dm:320-325` (`refresh_apc_attachments`) — полный проход endpoint'ов на публикации карты;
`:70-81 endpoint_retired` делает `pending--` без `max(0, …)` (инварианты сейчас держатся: outstanding и pending
меняются вместе, reset обнуляет оба; но защита хрупкая). `netrun_adapter.declare` не имеет отдельного лимита
на число попыток (старый `NETRUN_DECLARE_ATTEMPTS` удалён) — бесконечный retry с backoff 2 с; это осознанный
компромисс (см. комментарии), но стоит метрики «сколько инстансов так и не объявилось».

### L-5 (info, подтверждено по логу параллельного прогона). Срез P9.1/NETRUN-двери проходит живой тест

В журнале прогона, выполненного в это же время корневым агентом
(`netDM-core/TestResults/audit/dmb/netdm-unit-dd.log`, 00:18), новые тесты среза:
`netdm_deferred_delivery` PASS, `netrun_door_slice` PASS за 41.25 с, `netrun_client_life` PASS, `netrun_adapter`
PASS. Это подтверждает работоспособность цепочки «окно → netrun_execute → Host → `machine.door/netrun_control` →
async-дверь → результат», включая yield-команду и физические отказы двери (см. `door_control_shadow.dm:507-552`).
Это **не мой прогон** (`scripts/test-bluemoon-unit.ps1` мне запрещён), и в том же логе один тест упал — см. F-1.

### F-1 (medium, подтверждено по логу чужого прогона; срез в работе)

Тот же прогон: `netrun_client` **FAIL**: «Assertion failed: The notice is an outcome, not a silent success:
Действие выполнено.» (`code/modules/unit_tests/netdm_observe.dm:3118-3119` против
`netrun_client.on_action` `netrun_client.dm:417-434`, где для `committed/ok` ставится notice
«Действие выполнено.»). Тест ожидает «Итог/отправлено/запущена». То есть текст/семантика результата действия
в незакоммиченном срезе не совпадает с ожиданием обновлённого теста. Корневой агент в момент аудита уже
перезапускал серию (trace-лог обновлялся в 00:23–00:24), поэтому статус — **WIP, может быть исправлено**.
Рекомендация: привести notice к формату «Итог: <...>» или ослабить тест осознанно; не считать срез зелёным
до повторного прогона.

### W-1 (info). Безопасность доступа к окну: проверено, явных дыр не найдено

`netdm_space.dm:1343-1353` — `ui_act` требует `viewer_ref == user` и `ui_status == UI_INTERACTIVE`;
`ui_state/ui_status` делегируются actor'у (`:234-241`), терминальные actor'ы используют `GLOB.physical_state` /
`hands_state`, а `netrun_client.operator_user()` (`netrun_client.dm:511-522`) повторно проверяет владельца,
клиент, терминал, `can_submit`, питание APC; `operator_for()` (`netrun_adapter.dm:236-248`) проверяет
principal+session+stream+endpoint+generation; NETRUN-вкладка доступна только в terminal-режиме, не в immersion,
без shell-присутствия и не на security-консолях (`network_space.dm:123-137`, `network_space_actor.dm:165-169`).
Замечание: `doorAccess` вычисляется в DM и уходит в payload (`netrun_client.dm:159,588`) — Host доверяет
физической проверке игры; это согласуется с моделью «DM — игровой авторитет», но поле не входит в контракт
(см. C-1). Отдельно: `netrun_client.ui_host/ui_state` для встроенного окна не применяются (L-3).

## 6. Ловушки BYOND: choose/insert/span/таймеры/NULL

Проверено по коду (отдельно, т.к. часть уже проверялась ранее; «чинить заново» не требуется):
- `Insert` с ассоциированными списками: `netdm_service_lane.dm:506,590` используют `Insert(1, list(entry))` —
  **двойная обёртка**, корректно вставляет список как один элемент (пробник подтвердил: `Insert` раскрывает
  list-аргумент; одинарная обёртка нужна).
- `Cut`/`len--` на ассоциированных списках: `publishes.Cut(1,2)` (`:477,484`), `pending_acks.Cut(1, n+1)`,
  `dirty_nodes.len--`/`removed_node_ids.len--` (`netdm_observe.dm:338,343`) — семантика верная (пробник:
  `Cut(1,2)` удаляет ровно одну пару ассоц. списка, `len--` — последнюю пару; числовые индексы ассоц.
  списка — ключи).
- Циклы в `fire` без `sleep`: наблюдатель не спит; тяжёлые проходы разбиты (`scan_batch` → `MC_TICK_CHECK`,
  `flush_nodes` ≤64 фактов, `services.pump` ≤16 in-flight, `expire_declarations` ≤8, `refresh_apc_attachments`
  только на публикации). Бесконечных циклов без предела не найдено.
- Таймеры: `network_space.refresh` переустанавливается через `addtimer(..., TIMER_STOPPABLE)` и снимается в
  `Destroy` (`:215-232`); `netdm_terminal` retire-таймер снимается в Destroy; `alarm_watch`-таймеры проверяются
  на `actor.can_submit()`.
- `world.time` vs `REALTIMEOFDAY`: сетевые дедлайны lane/observe на `REALTIMEOFDAY` (осознанно — см. комментарий
  `netdm_observe.dm:816; netrun_adapter`), ретраи/UI — на `world.time`. Смешение обосновано комментариями.
- NULL: проверки `?.`/`islist`/`QDELETED` присутствуют; единственные найденные исключения — L-3.

## 7. Инвентарь интеграций для NET-003 (кратко)

«Подключено» = реально вызывается в v1-профиле (`NETDM_IPC_MODE=v1`; в compose/Windows-bundle включён).

| Подсистема / устройства | Пути и символы | Сервисы/операции netDM | Состояние |
|---|---|---|---|
| APC: карта, точки доступа, терминал | `netdm_observe.dm` (экспорт `GLOB.apcs_list`), `apc_map.dm`, `network_terminal.dm:210-260,329-359`, `network_diagnostics.dm:110-140` | `network.diagnostics`, `network.query`, `network.shell`; `device_state/node_state`, `area_span/area_apc` | подключено всегда |
| Двери/шлюзы и кнопки (P9.1) | `door_control_shadow.dm:65-129,507-552`, `assembly/doorcontrol.dm`, `network_space.dm:956-1010` | `machine.door/set_state,control,netrun_control` | подключено, authoritative; локальный fallback `legacy_activate()` |
| Атмос: датчики, тревоги, консоли | `atmos_control.dm:98,112-117,172-174`, `atmos_telemetry.dm:62,86,130,216,297` | `atmos.telemetry/sample`, `atmos.alarm/read,set_alert` | подключено |
| Камеры и консоли охраны | `camera_access.dm:25-60`, `camera.dm:147` | `camera.access/acquire` | **опционально** `NETDM_CAMERA_MODE=authoritative` (иначе legacy) |
| Рации и телекомм-приёмники | `radio_shadow.dm:29-79`, `radio_uplink.dm:48-120`, `radio.dm:141`, `telecomunications.dm:95` | `radio.receiver/uplink` | подключено; legacy-вещание — fallback |
| КПК/мессенджер и серверы сообщений | `messenger_shadow.dm:27-110`, `messenger_relay.dm:52-120`, `message_server.dm:111`, `pda.dm:169-171` | `pda.messenger/deliver,status`, `pda.server/relay` | подключено (authoritative по умолчанию); legacy для «неподходящих» сообщений |
| R&D: серверы, консоли, техвеб | `research_shadow.dm`, `rdconsole.dm:106`, `server.dm:42`, `_production.dm:42`, `techweb/netdm_research_hooks.dm` | `research.server` + семейство `research_*` | зеркало → ledger после handshake Host (runtime) |
| Терминалы: КПК/имплант/консоль/APC-оператор | `network_terminal.dm:140-260,270-400,627-740` | `network.shell/output` (полный shell), окно | подключено |
| Сетевое окно и карта | `network_space.dm`, `network_space_actor.dm`, `topology_view.dm`, TGUI `NetdmSpace/NetdmTopology` | `topology_view`, knowledge/presence/chat/life | подключено (UI-часть — вне этого отчёта) |
| NETRUN | `netrun_adapter.dm`, `netrun_client.dm`, TGUI `NetrunView/PlayerPanel`; хосты — каждый зарегистрированный сервис | `netrun_*` (17 ops через family `netrun`) | подключено; **host'ом становится только endpoint с сервисом** |
| Сетевая сущность (ghost-роль) | `network_space_actor.dm:216-441` | `network_life`, shell | подключено, роль спавнится от APC |
| Погружение (immersion) | `network_immersion.dm` | `network_life/inspect` + shell | **опционально** `NETDM_NET_IMMERSION=1` |
| Сетевая жизнь (P13) | Host + `netdm_observe.dm:667-809` | `network_life/spawn,retire,banish` | **опционально** `NETDM_NET_LIFE=1` (compose: 0) |
| Мультитул-диагностика | `network_diagnostics.dm`, `admin_verbs.dm:960-975` | shell/query | подключено (инженерный доступ) |

**Не подключено / осталось вне сети:** NTNet (в `code/modules/netdm` нет ни одного упоминания NTNet и наоборот);
вся прочая техника (вендоматы, SMES, боты, записи СБ, груз, AI-консоли и т.п.) — узлами не являются; из
телекомма — только приёмники/рации, не шины/hub; устройства без сервиса не становятся NETRUN-хостами.
**Теневые/легаси пути, оставленные как fallback:** `legacy_activate()` у кнопок (`assembly/doorcontrol.dm`),
`legacy_broadcast` раций, легаси-путь мессенджера, research-«зеркало», admin-консоль NETRUN (read-only),
режим IPC `legacy` (Host его принимает: `route/stats/batch/add_node` и т.п., см. C-4) — в игре не используется,
но живёт в C#. Имена `*_shadow.dm` историчны: в v1 это production-интеграции, а не выключенные shadow-пути;
«тень» — только fallback-ветки внутри них.

## 8. Прогоны (команды и результаты)

Все прогоны — read-only по отношению к исходникам; запись только в `netDM-core/TestResults/audit/`.

| # | Команда | Результат |
|---|---|---|
| 1 | `pwsh -File scripts/gen-ipc-contract.ps1 -Check -GameRepository ..\MOLOT-BlueMoon-Station` | `IPC_CONTRACT_GEN_OK files=3`, exit 0, 1.7 с |
| 2 | `pwsh -File scripts/check-ipc-contract.ps1 -GameRepository ..\MOLOT-BlueMoon-Station -Verbose` | `IPC_CONTRACT_PASS operations=70 dm2host=64 host_ops=76 bridges=2`, exit 0, 1.2 с |
| 3 | те же без `-GameRepository` (как в CI) | `GEN_OK files=2`; `PASS ... bridges=1` (MOLOT-копия не проверяется) |
| 4 | `-ContractPath TestResults/audit/ipc-contract-metadata.json -Check -GameRepository …` (изменены wireKeys/repliesTo/moduleOwners) | `IPC_CONTRACT_GEN_OK files=3` — host2dm-метаданные не генерируются (C-2) |
| 5 | то же с добавленным errorCode | `IPC_CONTRACT_GEN_FAILED: stale IpcContract.g.cs` (C-5, проверяется) |
| 6 | то же с переименованным json-полем `snapshot_begin` | `GEN_FAILED: stale dm/netdm_bridge_ops.g.dm + MOLOT netdm_bridge_ops.g.dm` (проверяется) |
| 7 | `pwsh -File scripts/build-bluemoon-unit-dmb.ps1 -GameRepository ..\MOLOT-BlueMoon-Station -BuildDirectory TestResults\audit\dmb` | `tgstation.m.dmb - 0 errors, 0 warnings`, `UNIT_DMB_READY defines=CBT,CIBUILDING,LOWMEMORYMODE,UNIT_TEST_PROFILE_HERMETIC`, exit 0 (логи: `TestResults/audit/dmb-build.log`, артефакт `TestResults/audit/dmb/tgstation.m.dmb`, 81.65 МБ, 00:15) |
| 8 | DM-пробник (BYOND 516.1688, `dm.exe`+`dd.exe`, мир-пробник в `TestResults/audit/listprobe`) | ассоц. список: числовой индекс = ключ, `len` = число пар; `Cut(1,2)` удаляет одну пару; `len--` — последнюю; `Insert` раскрывает list-аргумент (значит `Insert(1, list(x))` — корректная двойная обёртка); `L[6]` при 3 парах → runtime «list index out of bounds». Подтверждает корректность паттернов в lane/adapter/observe |

**Оговорка к прогону 7 (герметичность).** BuildDirectory — экспорт игры, снятый ранее (`MOLOT/tmp/baseline/game-src`,
commit `028dc25e…`), поверх которого скрипт копирует **текущие** файлы netDM из рабочего дерева (HEAD `a851d20` +
незакоммиченный срез), затем компилирует. Между `028dc25e` и `a851d20` менялся также
`code/modules/assembly/doorcontrol.dm`, которого **нет** в списке копирования
(`scripts/build-bluemoon-unit-dmb.ps1:17-40`) — в сборке участвует его базовая (до-HEAD) версия, поэтому прогон
не доказывает компилируемость именно HEAD-пары `doorcontrol.dm` + `door_control_shadow.dm`. Сборка выполнена с
переиспользованным `tgstation.m.rsc` из базового дерева (`.dmb` пересобран). Для полного «герметичного»
утверждения нужен свежий экспорт (`deploy/bluemoon/Export-Source.ps1`) текущего HEAD.

**Не выполнялось (запрещено/недоступно):** `scripts/test-bluemoon-unit.ps1` (15 мин; в момент аудита его
параллельно гонял корневой агент; в отчёте использованы только журналы его прогонов, см. L-5/F-1), бенчмарки,
`dotnet build/run`, ручное открытие окна в BYOND-клиенте, прогон нативного шима с большим кадром (N-1),
полный набор `check-all`, сама CI. Также не проверялось: C#-слой (вне задачи, см. NET-001-csharp), TGUI (вне задачи).

## 9. Приоритетные рекомендации

1. **Сразу:** исправить N-1 (размер `answer()` под 1 МиБ + отказ на кадр > предела + тест «большой ответ»);
   до исправления не поднимать `maxViewBytes`/`netDeliveryPageBytes` выше ~60 КиБ для реального трафика.
2. **До интеграции среза:** закрыть F-1 (notice/тест) и повторить живой прогон; синхронизировать
   `netdm_services.dm` (D-1) или убрать «vendored from core» из заголовка; добавить проверку синхронности копий.
3. **Контракт:** добавить factOps и payloadSchemas (C-1); генерировать/проверять host2dm-ключи (C-2);
   явный allowlist family-операций в DM (C-6); подключить неиспользуемые константы или убрать их (C-5);
   задействовать `IpcOperations` в C# (C-4).
4. **CI:** передавать `-GameRepository` (C-3); добавить golden-frame фикстуры (D-2); включить проверку
   `check-ipc-contract` в MOLOT workflow.
5. **Надёжность окна/сессии:** инвалидация callback'ов и `pending` по stream-epoch (L-1); ретраи отдельных
   запросов и ограничение частоты ресинков (L-2); замер стоимости тика (T-1 — после согласования бюджетов).

---

## Приложение A. Хэши аудированных файлов (SHA-256, первые 16 hex, снято 29.11.2026 00:26 MSK)

```text
2da4214dbf956821  netDM-core/contracts/ipc-1.1.json
2bb4158cf2a2372b  netDM-core/src/NetDM.Services/Contracts/IpcContract.g.cs
96b6385abd2bc702  netDM-core/dm/netdm_bridge.dm
64636b7b7fb5af2d  netDM-core/dm/netdm_bridge_ops.g.dm
7c7292a81da3c8cb  netDM-core/dm/netdm_services.dm
49eb85af90667d49  netDM-core/native/byond/netdm_bridge.cpp
cf12bf078233636a  netDM-core/native/byond/local_stream.h
3fc9121bf02da175  netDM-core/native/byond/test_bridge.cpp
d0f55739c6d52d1f  netDM-core/scripts/gen-ipc-contract.ps1
cd7afb2a4e17f80f  netDM-core/scripts/check-ipc-contract.ps1
0325677136eb775a  netDM-core/scripts/build-bluemoon-unit-dmb.ps1
9dff8778fd354ec5  MOLOT.../code/modules/netdm/netdm_bridge.dm
caf252b018d7c0aa  MOLOT.../code/modules/netdm/netdm_bridge_ops.g.dm
c8d037240cc22d13  MOLOT.../code/modules/netdm/netdm_services.dm
f7b78b6fd5e74cc8  MOLOT.../code/modules/netdm/netdm_service_lane.dm
10e50a80c23a0f0b  MOLOT.../code/modules/netdm/netrun_adapter.dm
343b77da878e0faf  MOLOT.../code/modules/netdm/netrun_client.dm
4e8cbd63c33dbf88  MOLOT.../code/modules/netdm/netdm_node.dm
ac773e42243445fb  MOLOT.../code/modules/netdm/network_space.dm
e708a046aa99c4ec  MOLOT.../code/modules/netdm/network_space_actor.dm
9173c37b820c8229  MOLOT.../code/modules/netdm/door_control_shadow.dm
b953d59ce4db2bd7  MOLOT.../code/controllers/subsystem/netdm_observe.dm
17724b3784529cad  MOLOT.../code/modules/unit_tests/netrun_client_life.dm
2865b570e824e8d5  MOLOT.../code/modules/unit_tests/netdm_observe.dm
```

## Приложение B. Как воспроизвести быстрые проверки

```powershell
cd netDM-core
pwsh -File scripts/gen-ipc-contract.ps1 -Check -GameRepository ..\MOLOT-BlueMoon-Station
pwsh -File scripts/check-ipc-contract.ps1 -GameRepository ..\MOLOT-BlueMoon-Station
pwsh -File scripts/build-bluemoon-unit-dmb.ps1 -GameRepository ..\MOLOT-BlueMoon-Station -BuildDirectory TestResults\audit\dmb
# negative-эксперименты C-2/C-5/C-6 — с временной копией контракта:
pwsh -File scripts/gen-ipc-contract.ps1 -Check -ContractPath TestResults\audit\ipc-contract-metadata.json -GameRepository ..\MOLOT-BlueMoon-Station
```

Ссылка на требования: `docs/netrun/review-2026-11-26.md:109-113,154-156` (контракт + golden-frame),
`docs/netrun/status.md:1189-1223` (лимиты 1 МиБ; заявление о нативном shim).
