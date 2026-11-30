# NET-001 · Независимый аудит TGUI: окно NETRUN, карта netDM, состояние, тесты

- **Аудитор:** независимый аудитор TGUI/TypeScript (роль: исследователь, код не менялся).
- **Дата прогонов:** 2026-11-29 (Europe/Moscow).
- **Репозиторий MOLOT-BlueMoon-Station:** ветка `net-feature-dmcore-new`, HEAD `a851d20cd63b60dc496299e2f2ea070444d376fd`, **дерево грязное**: 20 изменённых файлов (10 TGUI + 10 DM) и новый `tgui/packages/tgui/interfaces/NetrunView/PlayerPanel.tsx`.
- **Второй checkout netDM-core:** HEAD `5ad00f3794f237f795ce51ff675f70f2943bf55c`, **дерево тоже грязное** (в т.ч. `NetRunProjector.cs`, `NetRunHostService.Projections.cs`, `Presence.cs`, `MachinesContracts.cs`, `Actions.cs`). Контракт «dirty TGUI ↔ dirty Host/DM» сборкой не проверялся (вне разрешённого объёма).
- **Метод:** чтение кода, `git diff`, прогон `tsc --noEmit` и jest по маске `(Netdm|Netrun)` дважды; живой клиент BYOND, Pixi-рендер и Host не запускались.
- **Ограничение роли:** файлы проекта не изменялись; отчёт — единственная запись (область записи `netDM-core/docs/agent/audit/NET-001-tgui.md`).

## 0. Сводка находок

| ID | Sev | Находка | Файл:строка | Статус |
|---|---|---|---|---|
| TGUI-01 | **HIGH** | Встроенный NETRUN потерял полноценное окно: программы/ядро/агенты/трафик больше не доступны игроку (остался только `PlayerPanel`), полное окно `NetrunView` открывается только админом по `R_DEBUG` | `NetdmSpace.tsx:1708–1716`, `netrun_client.dm:638–647` | подтверждено |
| TGUI-02 | **HIGH** | Кнопка «Восстановить» резервную копию не может работать: DM-прок `life()` не пробрасывает `backup`, Host читает `backup=0` → `InvalidRequest("backup")` | `NetrunView.tsx:730`, `netrun_client.dm:265–297`, `NetRunIpcModule.cs:554–563`, `DigitalLife.cs:443–457` | подтверждено по коду |
| TGUI-03 | **HIGH** | «Перенести ядро» не завершает миграцию: окно шлёт только `migrate` (Begin), commit-шага (`migrate_commit`) в UI нет | `NetrunView.tsx:174–182`, `NetRunHostService.cs:347–357`, `DigitalLife.cs:140–200` | подтверждено |
| TGUI-04 | HIGH→MED | NETRUN-проекция молча обрезается до 64 хостов; `knowledge.total` тоже считается по обрезанной странице — усечение невидимо UI | `netrun_client.dm:13,602–607`, `NetRunIpcModule.cs:306`, `NetRunProjector.cs:92,96,111,215` | подтверждено |
| TGUI-05 | MEDIUM | При входе в NETRUN карта подменяется разреженной картой только цифровых хостов, без флагов устройств/радио/устаревания; легенда «Устройства» при этом пуста | `NetdmSpace.tsx:1175–1184,1648–1668`, `NetrunView/model.ts:193–200`, `NetRunProjector.cs:245–274` | подтверждено |
| TGUI-06 | MEDIUM | Клиент `parseView` молча режет уровень до 4096 узлов / 8192 связей (сервер обещает 10–20k) без признака усечения | `NetdmTopology/model.ts:89–90,118–120,133–141`, `status.md:1210–1211` | подтверждено |
| TGUI-07 | MEDIUM | На карте NETRUN тревога/устаревание/недоступность хоста кодируются **только цветом**; текстовые хелперы `alertStroke`/`alertShort` — мёртвый код; слой `alerts` не используется | `scene.ts:790–849`, `NetrunView/model.ts:546–575`, `model.ts:156–163`, `NetworkMap.tsx:128–130` | подтверждено |
| TGUI-08 | MEDIUM | UI-002: камера карты (pan/zoom) теряется при переключении вкладок в отдельном окне `NetrunView` (canvas размонтируется) | `NetrunView.tsx:696–706,783–805`, `NetdmTopology/index.tsx:222–227` | подтверждено |
| TGUI-09 | MEDIUM | Скрытые панели дока размонтируются: теряются черновик сообщения чата, правки профиля, позиция скролла панели | `NetdmSpaceDock.tsx:69–85`, `NetdmSpace.tsx:871,1041–1045` | подтверждено |
| TGUI-10 | MEDIUM | Тесты закрепляют мёртвый код и не проверяют живой NETRUN-слой (drawNetrun/setNetrun); есть тесты, зелёные при сломанном поведении (restore, «удалённые» вкладки) | `model.test.ts:69–170`, `NetrunView.test.tsx:165–175`, `index.test.tsx:18–33` | подтверждено |
| TGUI-11 | LOW | `available` (= powered && operational) подписан как «Питание: нет питания» | `NetrunView.tsx:290–292`, `NetRunProjector.cs:69` | подтверждено |
| TGUI-12 | LOW | В окне `NetrunView` нет fallback при отказе рендерера: пустая область 420px без сообщения | `NetworkMap.tsx:106,118–126` | подтверждено |
| TGUI-13 | LOW | Хрупкая дедупликация notice по `startsWith('Команда принята.')` | `PlayerPanel.tsx:144`, `netrun_client.dm:426` | подтверждено |
| TGUI-14 | LOW | Дрейф/дубли словарей статусов и названий между тремя интерфейсами | `PlayerPanel.tsx:4–33`, `NetrunView.tsx:43–52,332–348`, `NetdmSpace.tsx:268–321` | подтверждено |
| TGUI-15 | LOW | `Panel` не нормализуется (в отличие от `parseView`/`lifeOf`): отсутствие/порча `hosts` даёт падение окна | `NetrunView/model.ts:207–246,249–277`, `NetdmSpace.tsx:202–209` | гипотеза |
| TGUI-16 | LOW | Дублированный глобальный слушатель `ResizeObserver loop` регистрируется на импорте двух интерфейсов и никогда не снимается | `NetdmSpace.tsx:28–35`, `NetdmTopology/index.tsx:24–32` | подтверждено |
| TGUI-17 | INFO | При активации присутствия окно автоматически шлёт `hack_keys` (скрытый трафик; тест его отфильтровывает) | `NetdmSpace.tsx:1226–1230`, `NetdmSpace.test.tsx:91–94` | подтверждено |
| TGUI-18 | INFO | Монолитность: `NetdmSpace.tsx` 1865 строк, `eslint-disable complexity`, `scene.ts` 1202 строки | `NetdmSpace.tsx:1145–1146` | подтверждено |

## 1. Прогоны: команды, результаты, длительность

Все команды — из каталога `MOLOT-BlueMoon-Station/tgui`, yarn pinned `node .yarn/releases/yarn-4.18.1.cjs`.

### 1.1 tsc

```text
node .yarn/releases/yarn-4.18.1.cjs tsc --noEmit
EXIT=0   DURATION_SEC=22.83   (вывод пуст: 0 ошибок, 0 предупреждений)
```

### 1.2 jest (маска `(Netdm|Netrun)`)

```text
# прогон 1
node .yarn/releases/yarn-4.18.1.cjs jest 'packages/tgui/interfaces/(Netdm|Netrun)' --ci
EXIT=0   11 suites / 127 tests PASS   Time: 16.373 s   (wall 20.15 s)

# прогон 2 (контроль флейков)
EXIT=0   11 suites / 127 tests PASS   Time: 10.907 s   (wall 13.41 s)
```

Suites: `NetdmSpace`, `NetrunView`, `NetrunView/model`, `NetdmTopology/index`, `NetdmTopology/model`,
`NetdmTopology/MapChrome`, `NetdmTerminal`, `NetdmScriptIDE`, `NetdmServiceSchema`,
`netdmNodeTravel`, `netdmPresenceNavigation`.

**Флейки:** не наблюдались; два независимых прогона дали одинаковый набор и число тестов, падений нет.
Известный флейк из `status.md` (overflow/reconnect) относится к BYOND-миру, не к TGUI.
Для сравнения: `status.md` §40–41 фиксирует `jest Netdm|Netrun` = 11 suites / 124 tests; текущие 127 —
следствие незакоммиченных правок тестов (`git diff` добавляет тест в `NetdmSpace.test.tsx` и
`NetrunView/model.test.ts`, плюс мелкие правки `NetrunView.test.tsx`).

`tsc`/`jest` валидируют только TGUI-дерево против его типов и моков; соответствие реальному
Host/DM (dirty оба репозитория) ими не проверяется.

## 2. Что прочитано (инвентарь)

| Файл | Строк/байт | Роль |
|---|---|---|
| `interfaces/NetdmSpace.tsx` | 1865 | основное игровое окно сети; встраивает NETRUN |
| `interfaces/NetdmSpace.test.tsx` | 637 | тесты окна |
| `interfaces/NetrunView.tsx` | 807 | отдельное окно NETRUN (вкладки) |
| `interfaces/NetrunView/model.ts` | 619 | контракт панели, слои, форматирование |
| `interfaces/NetrunView/PlayerPanel.tsx` | 154 | **новый (незакоммиченный)** встроенный пульт NETRUN |
| `interfaces/NetrunView/NetworkMap.tsx` | 133 | карта NETRUN поверх `TopologyCanvas` |
| `interfaces/NetdmTopology/index.tsx` | 455 | общий `TopologyCanvas` (найден здесь), окно админ-топологии |
| `interfaces/NetdmTopology/scene.ts` | 1202 | PixiJS-сцена: узлы, слои, NETRUN-overlay |
| `interfaces/NetdmTopology/model.ts` | 254 | `parseView`, диффы, viewport, hit-testing |
| `interfaces/NetdmTopology/MapChrome.tsx` | 257 | HUD/легенда карты |
| `interfaces/NetdmTopology/nodeBadge.ts`, `devices.ts` | 4.3K/3.3K | бейджи устройств |
| `interfaces/NetdmSpaceDock.tsx` | 89 | рейл панелей (a11y) |
| `interfaces/NetdmTerminal.tsx` | 629 | терминал устройства |
| `styles/interfaces/NetdmTerminal.scss` | SCSS | токены темы, focus-visible, responsive grid |
| DM/C# контракт | — | `netrun_client.dm`, `network_space.dm`, `netrun_adapter.dm`, `NetRunProjector.cs`, `NetRunHostService*.cs`, `NetRunIpcModule.cs`, `DigitalLife.cs`, `Presence.cs` |

## 3. Поток данных DM → TGUI → Host (сверка полей)

Цепочка: `netrun_client.ui_data()` → TGUI `Data` → `NetdmSpace`/`PlayerPanel`/`NetrunView`;
источник — C# `NetRunProjector.Panel(...)`, сериализация `JsonSerializerDefaults.Web`
(camelCase, `PipeHostedService.cs:76`) → DM-список → TGUI.

**Проверено соответствие (совпадает в dirty-срезе):**

- `panel.hosts[]`: `host/name/node/hostClass/level/confidence/ageMs/stale/available/bufferCu/effects/identified/alert`
  + `services` — `ObservationView` (`NetRunProjector.cs:401–406`, поле `Services` добавлено в незакоммиченном
  C#). `PlayerPanel` использует ровно `services` (тип сервиса `machine.door` — ключ `ServicesComponent.Instances`,
  `Hosts.cs:48`, `door_control_shadow.dm:88`), чтения несуществующих полей нет.
- `panel.presence`: `identity/host/state/destination/hops/arriveAt`; `state` = `PresenceState.ToString().ToLower()`
  = `idle|traveling` (`Presence.cs:4`), поэтому проверки `state === 'idle'/'traveling'` в
  `PlayerPanel.tsx:58–59`, `NetrunView.tsx:133,317`, `NetrunView/model.ts:229` корректны.
- `panel.operations[]`: `operation/status/kind/category/reason/result`, порядок «newest first»
  (`Actions.cs:838–849`); `result` — JSON-строка из `TrustedOperation.ResultJson` (`ServiceRuntime.cs:1069–1079`),
  схема `machine.door_motion_result = {state, changed}` (`MachinesContracts.cs:61–67`) —
  разбор `{"state":"open"}` в `PlayerPanel.tsx:35–47` соответствует контракту.
- `panel.network`: `levels/nodes[{id,x,y,z}]/edges[{a,b}]` (`NetRunProjector.cs:245–274`);
  `NetworkView.edges` в TS уже объекты `{a,b}` (незакоммиченная правка `model.ts:190`), что совпадает
  с C# (`new { a, b }`). Прежняя форма `[number,number]` была ошибочной и молча теряла все рёбра.
- `panel.packets[]`: `from/to/bytes/status/ageMs`; `from/to` — **NodeId**. C# фильтрует квитанции
  (`VisiblePackets`, `NetRunProjector.cs:281–306`) и берёт их из `RecentReceipts` (`GameNetworkService.cs:105`) —
  это реальные квитанции транспорта, не выдуманный трафик.
- `panel.visuals[]`, `panel.traffic[]`, `panel.programs/lives/agents/backups/presets` — соответствуют
  TS-типам; `presence`/`presences` корректны.
- `entryHost`/`ready` (для встроенного пульта): `netrun_client.dm:107–117`; DM кладёт
  `ready=false`, пока shell-присутствие не подтверждено (`network_space.dm:1251–1254`).
- `operatorSession` в панели (C# dirty) сверяется в DM `on_panel` (`netrun_client.dm:631–634`) —
  согласовано внутри dirty-среза.

**Замечания по контракту:**

1. `panel.links` в C# — массив кортежей `(ulong A, ulong B, uint Cost)` (`NetRunProjector.cs:370–391`).
   `System.Text.Json` с `JsonSerializerDefaults.Web` (без `IncludeFields`) сериализует `ValueTuple`
   как пустой объект → `[{},{},…]`, не `{a,b,cost}`. Живой TGUI `links` больше не читает
   (`LinkView`/`visibleLinks` — мёртвый код), поэтому сейчас это только лишние байты и ложный тип.
2. TS `Panel` не объявляет `operatorSession` (поле панели C# dirty) и `presences` объявляет, но не
   использует — приемлемо, но тип «отстаёт» от wire.
3. `knowledge.total` в C# считается как `records.Length`, где `records = Known(principal, hostLimit)`
   (`NetRunProjector.cs:96,215`) — это размер страницы, а не полное знание. См. TGUI-04.
4. В `NetdmSpace` DM по-прежнему шлёт `entityRole`, но TS его не читает (`access.mode` вместо него) —
   мёртвое поле payload (INFO).
5. TS `HostView.host/node` допускает `string|number`, live-код нормализует через `Number(...)`; тесты
   прогоняют строковые id — оба варианта покрыты.

## 4. Находки (детали)

### TGUI-01 [HIGH] Встроенный NETRUN потерял полноценное окно (регрессия незакоммиченного среза)

- **Доказательство.** В HEAD `NetdmSpace.tsx` импортировал `NetrunContent` и рендерил его во вкладке
  `netrun`; текущий файл импортирует только `NetrunPlayerPanel` (`NetdmSpace.tsx:22`) и рендерит только
  пульт (`NetdmSpace.tsx:1708–1716`). `git diff` фиксирует удаление `import { NetrunContent } ...`,
  `netrunTab/netrunSelected/netrunLayers/netrunDraft` и всего блока `NetrunContent`.
  Отдельное окно `NetrunView` (вкладки «Сеть/Трафик/Хосты/Программы/Ядро/Агенты/События», редактор
  программ, пресеты, бэкапы) открывается **только** из `/client/proc/netrun_console()`
  (`netrun_client.dm:638–647`, `if(!check_rights(R_DEBUG)) return`). Игровой путь
  PDA/терминала ведёт в `NetdmSpace`: `netrun_client.dm:655–663` → `network_terminal.dm:680`.
- **Влияние.** Обычный игрок теряет доступ к программам/файлам, цифровому ядру и бэкапам, агентам/вирусам,
  «Трафику» и «Событиям» NETRUN — при этом `status.md` §19m (стр. 545–554), §25a (стр. 584), §40
  (стр. 1145–1172) описывают эти возможности как реализованные и доступные из окна. Это регрессия
  функционала, а не косметика.
- **Как проверить.** `grep -rn "NetrunContent" tgui/packages/tgui/interfaces` → только определение в
  `NetrunView.tsx`; `grep -rn "NetrunView" code/modules/netdm` → только `netrun_console` с `R_DEBUG`;
  открыть окно сети обычным PDA и убедиться, что вкладки «Программы/Ядро/Агенты» отсутствуют.
- **Рекомендация.** До коммита решить судьбу среза: (а) вернуть `NetrunContent` в док (отдельная
  под-вкладка «NETRUN» с внутренними вкладками, как было), или (б) оставить пульт, но дать игровой
  opener полного окна (стенд/терминал), и обновить `status.md`. В текущем виде не коммитить.
- **Статус:** подтверждено по коду.

### TGUI-02 [HIGH] Восстановление из резервной копии не может сработать (потеря параметра на DM-слое)

- **Доказательство.** TGUI отправляет `act('life', {action:'restore_backup', backup, target})`
  (`NetrunView.tsx:730`, кнопка `NetrunView.tsx:154–160`). DM `netrun_client.life()` собирает payload
  только из `action`, `identity`, `host` и `destination` — поля `backup`, `integrity`, `control` не
  пробрасываются (`netrun_client.dm:265–297`). Host ожидает `backup`
  (`NetRunIpcModule.cs:554–563`), при его отсутствии `Clamp(Integer(...))` даёт 0, а
  `DigitalLife.RestoreFromBackup` с `backupId=0` возвращает `InvalidRequest("backup")`
  (`DigitalLife.cs:443–457`). DM `on_life` показывает «Сеть отказала: invalid_request»
  (`netrun_client.dm:299–317`). Тест проверяет только TGUI-полезную нагрузку
  (`NetrunView.test.tsx:165–175`) и потому зелёный.
- **Влияние.** Кнопка «Восстановить» гарантированно не работает; копии копятся, но не восстанавливаются.
  `status.md` §19m «Резервные копии видимы и восстанавливаемы из окна» не соответствует коду.
- **Как проверить.** Unit-тест DM-прокси `life()` либо live: нажать «Восстановить» при наличии бэкапа —
  в логе окна появится `invalid_request`; в `outgoing payload` нет `backup`. Сейчас путь доступен только
  в админ-окне (см. TGUI-01).
- **Рекомендация.** Пробросить в `netrun_client.life()` параметры `backup`, `integrity`, `control`,
  `reason`; для `migrate_commit/migrate_cancel` — отдельные действия. Добавить интеграционный тест
  «TGUI act → DM payload → Host request», чтобы такой дрейф не повторялся.
- **Статус:** подтверждено по коду (live не прогонялось — по заданию разрешены только tsc/jest).

### TGUI-03 [HIGH] «Перенести ядро» не завершает миграцию

- **Доказательство.** Окно шлёт только `life {action:'migrate', target}`
  (`NetrunView.tsx:174–182`, `NetrunView.tsx:729`). Host различает `commit` по действию
  `migrate_commit` (`NetRunHostService.cs:347–357`), домен требует `CommitMigration`
  с ожидаемым поколением (`DigitalLife.cs:140–200`). UI не имеет кнопки подтверждения/отмены, DM
  `life()` тоже не умеет `migrate_commit` (см. TGUI-02).
- **Влияние.** После нажатия ядро остаётся в состоянии «migrating» навсегда: источник приостановлен,
  резерв на целевом хосте держится до таймаута; игроку показывается лишь notice из `on_life`
  (`netrun_client.dm:307–315`) без шага завершения.
- **Как проверить.** Live/лог Host: операция `netrun_life` → `BeginMigration`, затем `CommitMigration`
  не приходит; `panel.lives[0].migrating == true` не снимается.
- **Рекомендация.** Реализовать двухшаговую миграцию (prepare → подтверждение с control generation или
  серверный auto-commit с таймаутом) либо убрать кнопку до готовности; тест «после миграции `migrating`
  снят, host изменился».
- **Статус:** подтверждено по коду.

### TGUI-04 [HIGH→MEDIUM] Молчаливое усечение NETRUN-проекции до 64 хостов

- **Доказательство.** DM запрашивает `"hosts" = NETRUN_CLIENT_HOSTS` = **64** (`netrun_client.dm:13,602–607`);
  Host принимает это как `hostLimit` (`NetRunIpcModule.cs:306`) и строит `views = View(..., hostLimit)`
  (`NetRunProjector.cs:92`), панель отдаёт `hosts = views` (стр. 111), `network` — только узлы этих хостов
  (245–274), а `knowledge = { known = views.Length, stale, total = records.Length }`, где `records` — та же
  страница (стр. 96, 215). Порядок — «свежайшие первыми» (`Knowledge.cs:133–142`), то есть исчезают
  самые старые знания. Признака усечения в панели нет.
- **Влияние.** На станции с сотнями цифровых хостов карта и списки NETRUN показывают ≤64; остальные
  известные хосты не видны и не помечены как «скрытые», `known/total` в футере не позволяют это заметить.
  Формально это не выдумка (UI-003), но неполнота без индикации. `status.md` §41 (стр. 1206) обещает
  «проекции окна до 8 192 хостов», фактический запрос — 64.
- **Как проверить.** На мире с >64 известными хостами: `panel.hosts.length === 64`, `knowledge.total === 64`,
  хотя реальное знание больше; в UI нет баннера «показаны N из M».
- **Рекомендация.** Поднять `NETRUN_CLIENT_HOSTS` до станционного масштаба (512–1024), добавить в панель
  `truncated`/`knowledgeTotal` из полного `Knowledge.Count`, показать «показаны N из M свежих»; либо
  явно задокументировать лимит как игровое ограничение.
- **Статус:** подтверждено (код); фактическое число хостов в живом мире — гипотеза.

### TGUI-05 [MEDIUM] Карта NETRUN подменяет станционную карту и теряет классификацию узлов

- **Доказательство.** `useNetrunMap = !!netrunNetwork && (!!netrunPresence || showNetrun)`
  (`NetdmSpace.tsx:1175`); при активном NETRUN-присутствии `mapView = networkViewForLevel(...)`
  (1179–1184) и в `TopologyCanvas` подаются `deviceServices={undefined}`, без activity/agents/operators/route
  (1648–1668). `networkViewForLevel` строит строки `[id, x, y, 0]` — все флаги нулевые
  (`NetrunView/model.ts:193–200`), а C# `NetworkView` не передаёт ни flags, ни radio, ни stale
  (`NetRunProjector.cs:245–274`). При этом `MapChrome` рисует легенду «Устройства» через
  `classifyDevices(view.nodes, deviceServices ?? [])`, которая для флагов=0 даёт только `generic`
  (`MapChrome.tsx:124–126,201–215`), а переключатели «Радиоустройства/Устройства» в этом режиме инертны
  (`scene.ts:605–612` — флагов нет).
- **Влияние.** Вошедший в NETRUN игрок теряет на карте формы устройств, радиоинтерфейсы, отметки
  устаревания и чужие присутствия; карта «худеет» до узлов известных цифровых хостов. Это расходится
  с `status.md` §41 (стр. 1213–1218): «карта одна и та же», «встроенная вкладка использует knowledge-вид
  сетевого окна». Формально ничего не выдумывается, но контекст станции теряется.
- **Как проверить.** Войти в NETRUN на станции: сравнить набор узлов/легенду до и после входа
  (`map-nodes` в тесте `NetdmSpace.test.tsx:389–394` уже фиксирует подмену). Визуальный рендер не проверялся.
- **Рекомендация.** Явно решить: (а) рисовать NETRUN-overlay поверх обычного knowledge-вида карты
  (у узлов уже есть флаги), ограничивая overlay только хостами; либо (б) дополнить `panel.network`
  флагами/радио/устареванием и добавить подпись «физическая карта хостов NETRUN (N из M)». Кнопки
  фильтров в NETRUN-режиме скрыть или сделать осмысленными.
- **Статус:** подтверждено по коду; визуальная оценка — не проверена.

### TGUI-06 [MEDIUM] Клиентское молчаливое усечение топологии (4096/8192)

- **Доказательство.** `MAX_NODES = 4096`, `MAX_LINKS = 8192` (`NetdmTopology/model.ts:89–90`);
  `parseView` обрывает приём без флага (`model.ts:118–120,133–141`). Серверный баннер `truncated`
  (`NetdmTopology/index.tsx:411`) отражает только усечение Host-вида, не клиентский предел.
  `status.md` §41 (стр. 1210–1211) заявляет «10 000 узлов с рёбрами проходят одним слоем».
- **Влияние.** На большой карте игрок видит подмножество узлов и связей и считает знание полным:
  это уже вопрос честности отображения (UI-003/UI-001), а не только производительности. Тот же предел
  действует и на админ-окно топологии.
- **Как проверить.** Подать в `parseView` 5000 корректных узлов → `view.nodes.size === 4096`, ошибок нет,
  UI-индикации нет; живой мир с >4096 узлами на уровне — не проверялся.
- **Рекомендация.** Возвращать из `parseView` `truncated` и показывать плашку/строку «показаны N из M»;
  поднять лимиты под станционные (20k, как в контракте) или синхронизировать их с серверным лимитом слоя.
- **Статус:** подтверждено.

### TGUI-07 [MEDIUM] Цвет — единственный сигнал тревоги/устаревания/недоступности хоста на карте NETRUN

- **Доказательство.** `drawNetrun` выбирает цвет кольца по `available/stale/alert`
  (`scene.ts:790–849`, цвета 806–816) без текста/формы; подписи к хостам не рисуются
  (`drawLabels` — только агенты/операторы, `scene.ts:936–986`). Подсказка окна говорит лишь «Кольца
  отмечают цифровые хосты. Зелёные и красные отметки…» (`NetworkMap.tsx:128–130`) — значения цветов
  колец не раскрыты. Текстовые хелперы `alertShort`/`alertStroke` (`NetrunView/model.ts:546–575`,
  с комментарием «кольцо и подпись описывают один и тот же уровень тревоги») в живом коде не
  используются — только в `model.test.ts:157–163`. Слой `alerts` объявлен, но не читается нигде
  (`NetrunView/model.ts:156–163`).
- **Влияние.** Нарушение `docs/UI_UX_GUIDELINES.md:11` («Не полагаться только на цвет») и доступности:
  при дальтонизме/монохроме тревога и устаревание хоста неразличимы; цветовая семантика вообще не
  объяснена игроку.
- **Как проверить.** Скриншот/цветофильтр NETRUN-карты; `grep -rn "alertShort\|alertStroke\|alerts"` в
  интерфейсах — только модель и тест.
- **Рекомендация.** Вернуть в сцену текстовую метку уровня тревоги/«устарело» (например, `alertShort`
  рядом с кольцом или бейджем), добавить в HUD/легенду расшифровку цветов и нецветовые различия
  (штриховка/форма). Либо удалить мёртвые хелперы и `MapLayers.alerts`.
- **Статус:** подтверждено.

### TGUI-08 [MEDIUM] UI-002: камера карты теряется при переключении вкладок в окне `NetrunView`

- **Доказательство.** Карта рендерится только для активной вкладки `network`
  (`NetrunView.tsx:696–706`), при уходе с вкладки `TopologyCanvas` размонтируется и сцена уничтожается
  (`NetdmTopology/index.tsx:184–227`), камера (pan/zoom) живёт внутри сцены
  (`scene.ts:215–223`). `NetrunWindow` сохраняет вкладку/выбор/слои/черновик
  (`NetrunView.tsx:783–805`), но не viewport. Встроенное окно сети эту проблему уже решило —
  canvas один на всё время (`NetdmSpace.tsx:1648–1668`), и тест проверяет сохранение того же canvas
  (`NetdmSpace.test.tsx:342,394,419`).
- **Влияние.** `UI_UX_GUIDELINES.md:5` требует «Сохранять выбранный объект, масштаб и положение карты».
  Сейчас выбранный объект/слои/черновик сохраняются, а карта каждый раз вписывается заново
  (`fitted` сбрасывается новым `levelKey` при создании сцены). Окно сейчас админское (TGUI-01),
  но требование формально не выполнено.
- **Как проверить.** В окне NETRUN: перетащить карту/приблизить → «Хосты» → «Сеть»: карта снова
  вписана целиком. Автотеста на это нет (canvas в тестах замокан).
- **Рекомендация.** Вынести `TopologyCanvas` над вкладками (как в `NetdmSpace`), скрывая его
  `visibility` при неактивной вкладке, либо добавить в `TopologyScene` `getViewport/setViewport`
  и хранить viewport в состоянии окна.
- **Статус:** подтверждено по коду.

### TGUI-09 [MEDIUM] Размонтирование скрытых панелей дока теряет введённые данные и скролл

- **Доказательство.** `NetdmSpaceDock` рендерит содержимое только текущей панели
  (`NetdmSpaceDock.tsx:69–85`; исключение — терминал, который удерживается смонтированным `:73`).
  Локальное состояние панелей: черновик сообщения чата (`NetdmSpace.tsx:871`), поля профиля
  личности (`NetdmSpace.tsx:1042–1045`), открытые `<details>` и scrollTop панелей — всё это
  сбрасывается при переключении вкладки.
- **Влияние.** Тот же класс дефекта, что UI-002 для черновика программы (уже исправлен выносом
  `draft` в окно): игрок, заглянувший на карту, теряет недописанное сообщение и несохранённые
  правки профиля.
- **Как проверить.** Начать печатать сообщение в чате → переключиться на «Карту» → вернуться в «Чат»:
  поле пустое. Автотеста нет.
- **Рекомендация.** Поднять черновики в состояние `NetdmSpace` (как `draft`/`line`) или держать панели
  смонтированными с `hidden` (по образцу терминала); сохранять/восстанавливать scrollTop.
- **Статус:** подтверждено по коду.

### TGUI-10 [MEDIUM] Тесты: закрепляют мёртвый код и не проверяют живой NETRUN-слой

- **Доказательство.**
  - `NetrunView/model.test.ts` покрывает `labelOf`, `shapeOf`, `layoutHosts`, `visibleLinks`,
    `travelProgress`, `travelMarkers`, `alertStroke`, `alertShort`, `pointAlong` (строки 69–170) —
    все эти экспорты в живом UI не используются (см. §11); тесты создают иллюзию покрытия карты.
  - `NetdmTopology/index.test.tsx` мокает `createScene` и не включает `setNetrun` в `fakeScene`
    (строки 18–33), поэтому проводка NETRUN-overlay (`TopologyCanvas` → `scene.setNetrun`) не
    проверяется вовсе. `NetrunView.test.tsx` и `NetdmSpace.test.tsx` мокают `TopologyCanvas`
    (`NetrunView.test.tsx:8–23`, `NetdmSpace.test.tsx:9–30`), то есть `sceneNetrun`/`networkViewForLevel`
    (живая логика фильтрации) проверяются только на уровне модели (один тест), а рендер — нет.
  - Тест «восстановить копию» (`NetrunView.test.tsx:165–175`) проверяет только полезную нагрузку TGUI
    и потому зелёный при полностью сломанном пути (TGUI-02). Аналогично «Ядро»/«Перенести»
    (`NetrunView.test.tsx:142–153`) — не проверяют, что миграция завершается (TGUI-03).
  - Тест `NetdmSpace.test.tsx:366–443` переписан под новое пустое поведение и **закрепляет** удаление
    вкладок NETRUN (TGUI-01): проверяются только «Войти/Сканировать/Перейти/шлюз/пресеты/статусы операций».
- **Влияние.** 127 зелёных тестов не доказывают работоспособность NETRUN-функционала; удаление слоя или
  поломка restore/migrate не будут пойманы. Разработчик получает ложный сигнал «всё покрыто».
- **Как проверить.** Временно сломать `sceneNetrun` (например, вернуть все hosts без фильтра node>0) —
  тесты останутся зелёными; аналогично удалить `backup` из `act('life')` — тест «восстановить» упадёт
  только по тексту payload, а DM-путь не проверяется.
- **Рекомендация.** Добавить тесты: `TopologyCanvas` вызывает `setNetrun` с ожидаемым объектом
  (как уже сделано для `setSignal`); `sceneNetrun` не рисует хост без узла/чужого уровня; негативные
  сценарии `PlayerPanel` (rejected/cooldown/неизвестный статус); интеграционный контракт
  act→DM payload (Jest + снимок payload, сверенный с DM-проком); тест «после миграции/restore состояние
  обновилось». Удалить тесты мёртвых хелперов вместе с хелперами.
- **Статус:** подтверждено.

### TGUI-11 [LOW] `available` смешивает питание и работоспособность, UI называет это «Питание»

- **Доказательство.** C# `ObservationView.Available = host.Powered && host.Operational`
  (`NetRunProjector.cs:69`); `HostContext` показывает `host.available ? 'в норме' : 'нет питания'`
  (`NetrunView.tsx:290–292`, то же `HostsTab` — косвенно). При этом `NetdmSpace.NodePanel` для своей
  модели уже использует честную формулировку «Нет питания или неисправен» (`NetdmSpace.tsx:524`).
- **Влияние.** Игрок получает ложную причину («нет питания») для неисправного/неоперационного хоста.
- **Рекомендация.** Отдавать в проекции `powered` и `operational` отдельно (или нейтральное «недоступен»).
- **Статус:** подтверждено.

### TGUI-12 [LOW] Нет fallback при отказе рендерера в окне NETRUN

- **Доказательство.** `NetrunNetworkMap` передаёт `onFailure={() => undefined}`
  (`NetworkMap.tsx:118–126`); карта — `Box height 420px` (`:106`). При провале WebGL/context lost
  (`scene.ts:1147–1150`) остаётся пустая область без сообщения и без списка узлов. В `NetdmSpace`
  и `NetdmTopology` fallback есть (`NetdmSpace.tsx:1635–1645`, `NetdmTopology/index.tsx:417–423`).
- **Влияние.** Админ/игрок видит «пустую карту» и не понимает, что графика недоступна.
- **Рекомендация.** Добавить `NetrunNetworkMap`-fallback (NoticeBox + список известных хостов).
- **Статус:** подтверждено.

### TGUI-13 [LOW] Хрупкая дедупликация notice в `PlayerPanel`

- **Доказательство.** `notice && !(latest && notice.startsWith('Команда принята.'))`
  (`PlayerPanel.tsx:144`); строка notice формируется в DM `on_action` («Команда принята. Ждём результат
  устройства.», `netrun_client.dm:426`). Любое изменение текста сломает дедупликацию; ошибка,
  начинающаяся с этой фразы, будет скрыта при наличии операции.
- **Рекомендация.** Не сопоставлять строки: показывать notice всегда, а операцию — отдельной карточкой
  (она уже есть); либо структурировать notice (`kind`).
- **Статус:** подтверждено.

### TGUI-14 [LOW] Дрейф и дубли словарей статусов/названий

- **Доказательство.** Статусы операций: `PlayerPanel.tsx:4–15` (`accepted|committed|…|unknownoutcome|
  unknown_outcome`) vs `NetrunView.tsx:43–52` (`…|duplicate|unknown_outcome`) — `duplicate` в пульте
  отсутствует, `out_of_range` — только в пульте. Причины шлюза: `PlayerPanel.tsx:25–33` vs
  `NetdmSpace.tsx:312–321`; подписи действий шлюза: `PlayerPanel.tsx:17–20` vs `NetdmSpace.tsx:298–303`.
- **Влияние.** Один и тот же wire-код подписан по-разному в разных окнах; правка в одном месте
  оставляет расхождение в другом.
- **Рекомендация.** Один общий модуль `netrunWire.ts` (status/reason/action → текст), использовать всеми
  тремя интерфейсами.
- **Статус:** подтверждено.

### TGUI-15 [LOW, гипотеза] `Panel` не нормализуется на неполные/старые проекции

- **Доказательство.** `sceneNetrun` и `findHost` обращаются к `panel.hosts` как к массиву
  (`NetrunView/model.ts:207–246,605–610`); `HostsTab` — `panel.hosts.map` (`NetrunView.tsx:368`);
  `host.bufferCu.toFixed(1)` (`NetrunView.tsx:295,378`). В отличие от этого `NetdmTopology.rowsOf`
  (`NetdmTopology/model.ts:75,106–151`) и `lifeOf` (`NetdmSpace.tsx:202–209`) терпимы к BYOND-вариантам
  `[]/{}`. Если Host пришлёт панель без `hosts` или с `{}` (старая/другая проекция, ошибка сериализации),
  окно упадёт в crash-экран TGUI, а не покажет частичный вид.
- **Оценка.** В текущем Host `hosts` всегда есть; сценарий реализуется при рассинхроне версий
  (TGUI обновлён, Host старый) — типичный для in-place апдейта.
- **Рекомендация.** Нормализовать `panel` (rowsOf для всех массивов, дефолты для чисел) при входе в
  `NetrunWindow`/`NetrunContent`; показать «проекция неполная» вместо падения.
- **Статус:** гипотеза.

### TGUI-16 [LOW] Дублированный глобальный слушатель ошибок

- **Доказательство.** Одинаковый `window.addEventListener('error', … 'ResizeObserver loop' …)`
  зарегистрирован на импорте в `NetdmSpace.tsx:28–35` и `NetdmTopology/index.tsx:24–32`; снятия нет.
  При открытии обоих интерфейсов слушатели дублируются.
- **Влияние.** Глобальные побочные эффекты на уровне модуля, дубль кода, неочевидное поведение
  (первый слушатель вызывает `stopImmediatePropagation`, второй не срабатывает — сейчас это маскирует
  дубль, но при изменении порядка/условий поведение изменится).
- **Рекомендация.** Один модуль-хелпер, регистрация в `useEffect` с очисткой.
- **Статус:** подтверждено.

### TGUI-17 [INFO] Скрытое авто-действие `hack_keys` при активации присутствия

- **Доказательство.** `useEffect` на `active` вызывает `actRef.current('hack_keys')`
  (`NetdmSpace.tsx:1226–1230`); тест окна фильтрует этот вызов (`NetdmSpace.test.tsx:91–94`).
- **Влияние.** При каждом входе в присутствие уходит реальная команда (не выдумка, но скрытый трафик);
  игрок её не инициировал. Стоит либо задокументировать («ключи обновляются при входе»), либо сделать
  явной кнопкой (она уже есть в панели «Приватность и ключи»).
- **Статус:** подтверждено.

### TGUI-18 [INFO] Монолитность и сложность

- **Доказательство.** `NetdmSpace.tsx` — 1865 строк, `// eslint-disable-next-line complexity`
  (`NetdmSpace.tsx:1145–1146`), `scene.ts` — 1202 строки, `NetrunView.tsx` — 807. В коде уже стоит
  `TODO(netdm-ui): split this stateful screen…`.
- **Влияние.** Аудит, ревью и правки в полёте (как текущий срез) дороги и рискованны; часть дефектов
  выше (TGUI-08/09/16) — следствие этой структуры.
- **Рекомендация.** Разнести по фичам/хукам после стабилизации контракта; не смешивать с правками
  поведения.

## 5. UI-003: честность визуализации — по пунктам

| Требование | Код | Оценка |
|---|---|---|
| Пакеты только из реальных квитанций | `panel.packets` из `RecentReceipts`, фильтр по видимым узлам в Host (`NetRunProjector.cs:281–306`); клиент дополнительно отбрасывает `age<0/>=3000` и узлы вне уровня (`NetrunView/model.ts:238–245`, `scene.ts:840–848`) | **соблюдено** (реальные квитанции, статические метки у узла; маршрут не дорисовывается) |
| Слои только из реальных фактов | движение — `panel.visuals` только при `state==='traveling'` и обоих известных узлах (`model.ts:229–237`); присутствие — `panel.presence`; агенты/операторы — `life.bots/operators`; активность — `life.activity` | **соблюдено**; удаление интерполяции по «прогрессу» в незакоммиченном `scene.ts` — шаг в сторону честности |
| Карта NETRUN = реальная карта netDM | координаты/рёбра из `panel.network` (Host), без клиентских раскладок; старая SVG-раскладка удалена | **частично**: рёбра/координаты реальные, но карта — подмножество узлов известных хостов без флагов (TGUI-05); легенда/цвет недоговорены (TGUI-07) |
| Не выдавать декоративную анимацию за трафик | пульсация активности затухает по реальным событиям (`scene.ts:134,418–441`); пакеты не анимируются вдоль маршрута | **соблюдено** |
| Различать живые события и агрегированную телеметрию | HUD-счётчики (`knowledge/stale/actions/operations`) отделены от слоёв; `clock`-независимые маркеры | **соблюдено**, но агрегаты подвержены усечению (TGUI-04/06) |

Итог по UI-003: выдуманных узлов/пакетов/рёбер в клиенте не найдено — отрисовка идёт только из
серверной проекции; главные нарушения — **неполнота без индикации** (TGUI-04/05/06) и **цвет как
единственный сигнал** (TGUI-07).

## 6. UI-002: сохранение состояния

| Состояние | Где живёт | Результат |
|---|---|---|
| Активная вкладка | `NetrunWindow` (`NetrunView.tsx:784`), `NetdmSpace` (`:1170`) | сохраняется |
| Выбранный хост/узел | `NetdmSpace` `selected`, `preferredHost` (`:1153,1172,1714`); `NetrunWindow` `selected` (`:785`) | сохраняется (встроенный пульт — тест `NetdmSpace.test.tsx:418–424`) |
| Слои карты | `NetrunWindow` `layers` (`:788`) | сохраняются |
| Черновик программы | `NetrunWindow` `draft` (`:790`); тест `NetrunView.test.tsx:318–328` | сохраняется |
| Масштаб/положение карты (отд. окно) | внутри Pixi-сцены; canvas размонтируется | **теряется** — TGUI-08 |
| Масштаб/положение карты (встроенное) | единый canvas, `NetdmSpace.tsx:1648–1668`; тест `NetdmSpace.test.tsx:342,394,419` | сохраняется |
| Черновик чата, профиль, скролл панелей | локальное состояние панелей, размонтируется | **теряется** — TGUI-09 |
| Чтение чата/unread | `readChat`/`chatOpening` в `NetdmSpace` (`:1191–1192,1329–1331`) | сохраняется между вкладками |

## 7. UI-001: фильтрация вкладок по данным/возможностям

- Полное окно: `availableTabs(panel)` — вкладка существует только если проекция exposes массив
  (`NetrunView/model.ts:303–328`); `NetrunContent` правит «протухшую» активную вкладку
  (`NetrunView.tsx:665–671`). Есть тесты `NetrunView.test.tsx:283–306`. **Соблюдено.**
- Встроенное окно: `dockTabs` собирается по фактам payload — NETRUN только при `access.netrun &&
  data.netrun`, терминал при `deviceTerminal || active`, маршруты при `inside`, чат при `chat`,
  оператор при `inside/canImmerse/persona/…` (`NetdmSpace.tsx:1283–1303`), выбор вкладки
  корректируется при исчезновении панели (`:1304–1308`). Тесты: `NetdmSpace.test.tsx:279–300`.
  **Соблюдено**, но именно эта фильтрация в dirty-срезе маскирует регрессию TGUI-01: вкладка NETRUN
  «есть», а полноценного окна за ней больше нет.
- Нюанс: после входа в NETRUN в доке остаются вкладки «Карта/Маршруты/События/Оператор/Чат/Терминал»,
  но большинство их действий опирается на shell-присутствие, которое в NETRUN подавлено
  (`access.presence=false`), поэтому панели выглядят «пустыми/отключёнными». Это стоит проверить
  визуально (не проверено).

## 8. Пустые, плотные и большие данные; частота обновления; стоимость re-render

- **Пустые состояния.** Есть и честные: нет панели (`NetrunView.tsx:691`), нет узлов на карте
  (`NetworkMap.tsx:53–60`, `NetdmSpace.tsx:1682–1697`), пустые таблицы хостов/трафика/программ
  (`NetrunView.tsx:384–390,514–520,596–602,622–627`), пустой NETRUN-пульт («Выберите известный хост»,
  `PlayerPanel.tsx:141–143`). **Хорошо.**
- **Плотная топология.** Узлы рисуются фиксированными пикселями (`NODE_PIXELS`, `scene.ts:1043–1049`),
  подписи — только агенты/операторы (`drawLabels`), карта панорамируется/зумится (`scene.ts:1103–1129`),
  hit-test линейный, но по видимым узлам (`:1131–1141`). Для игрока — приемлемо.
- **Большие данные.** Клиентский предел 4096/8192 (TGUI-06) и 64 хоста NETRUN (TGUI-04). Плюс
  `FallbackList` показывает максимум 200/300 строк (`NetdmSpace.tsx:212,818`, `NetdmTopology/index.tsx:53`)
  с подписью «Показано N из M» только в админ-списке (`NetdmTopology/index.tsx:320`). 10–20k узлов
  живьём не проверялись; реальную стоимость `parseView` (O(n) на каждый 2-секундный push) и `scene.update`
  (диффы O(n), `scene.ts:292–364`) на 20k измерить без живого мира нельзя.
- **Частота обновления.** Сервер: `NETDM_SPACE_REFRESH = 2 s` (`network_space.dm:2`),
  `NETRUN_CLIENT_REFRESH = 2 s` (`netrun_client.dm:12`); клиент своего таймера не имеет — обновления
  приходят только с сервера, это правильно. Но:
  - в отдельном окне `filters={{radio:true,devices:true}}` — новый объект на каждый рендер
    (`NetworkMap.tsx:112`) → `TopologyCanvas` вызывает `scene.setFilters` на каждый рендер
    (`NetdmTopology/index.tsx:257–259`), что перерисовывает все слои и запрашивает кадр; в `NetdmSpace`
    объект стабилен (`mapFilters` state). LOW-находка (в отчёт внесена в TGUI-18/§11 как замечание,
    не отдельным ID).
  - `scene.setNetrun` вызывается на каждый новый объект панели (каждые 2 с) — для ≤64 хостов дешево;
    `drawNetrun` полностью перерисовывает Graphics, это допустимо.
  - `NetdmSpace` перерисовывает всё окно (1865 строк компонента) при каждом push; memoization частичная
    (`useMemo` на parseView/sceneNetrun/dockTabs), но не на поддеревьях. Для 2-секундного темпа — вероятно
    приемлемо, живьём не измерено.
- **Ограничение частоты** для NETRUN-пакетов фактически задаётся `PACKET_ANIMATION_MS=3000`
  (`NetrunView/model.ts:484`) и серверным возрастом квитанций — выдуманного «непрерывного» трафика нет.

## 9. Ошибки, NaN и неизвестные состояния

- **Хорошо.** Неизвестные `delivery.state` (§2 review) — фолбэк (`NetdmDelivery.tsx:6–19`);
  `watch.state` — `WATCH_STATUS_FALLBACK` (`NetdmSpace.tsx:257–266`);
  `machineCommand.status` — `MACHINE_STATUS.unknown` (`:268–276`);
  `travel.state` — `nodePanelStatus` (`:522–533`); `routePreview.status` — `ROUTE_STATUS` + фолбэк
  (`:237–248,577–593`); `presence.state` — `STATE_TEXT` + фолбэк (`:217–222`).
- **Пробелы.** `PlayerPanel` фолбэчит только подписью raw-кода (`operationStatus[latest.status] ??
  latest.status`, `operationReason[...] ?? ...`), `duplicate` не покрыт (TGUI-14). Life-state ядра
  выводится raw-строкой (`NetrunView.tsx:112`, тест ждёт `degraded` — `NetrunView.test.tsx:148`).
- **NaN/undefined.** `formatAge(NaN)` печатает «NaN с» (`model.ts:577–584`), `host.bufferCu.toFixed(1)`
  упадёт при отсутствии числа (`NetrunView.tsx:295,378`); `trafficLatency` защищён от отрицательного
  времени (`model.ts:394–399`); `travelProgress`/`pointAlong` зажаты (но `pointAlong` мёртв);
  `progress` маршрута `presence.travelSeconds ? … : 0` — при отсутствии `arriveIn` показывает 100 %
  (`NetdmSpace.tsx:545–556`) — INFO-риск, реальные данные всегда содержат `arriveIn`.
- **Отказ/разрыв связи.** Смена stream у DM ведёт к `clear_operator_session` и честному notice
  (`netrun_client.dm:541–546,631–634`); в `PlayerPanel` ошибка показывается NoticeBox, но
  `ready = !error && …` (`PlayerPanel.tsx:60`) на время ошибки **отключает все кнопки** без явного
  повтора (автоповтор панели через 2 с спасает). LOW/INFO.

## 10. Доступность и визуальный язык

- **Хорошо.** Рейл вкладок — настоящий `role="tablist"` с roving tabindex, `aria-controls`,
  `aria-selected`, клавиши Arrow/Home/End (`NetdmSpaceDock.tsx:33–66`), is-hidden панели
  (`role="tabpanel"`), unread-бейдж с текстом (`:50–61`). `:focus-visible`-обводка для всех
  фокусируемых в рабочей оболочке (`NetdmTerminal.scss:95–98,276`), токены темы, контраст текста,
  responsive-сетка при узком окне (`NetdmTerminal.scss:250–253`). Легенда карты с нецветовыми
  символами (штриховка устаревания, пунктир радио, «перечёркнутый» offline) и счётчиками
  (`MapChrome.tsx:50–82,216–248`). Кнопки пульта получают `aria-disabled` (`PlayerPanel.tsx:74–131`),
  статус операции — `role="status"` (`:146`).
- **Пробелы.** Карта — Pixi-канвас: нет DOM-описания содержимого (для скринридера карта «пустая»;
  HUD `aria-label="Состояние сетевой карты"` даёт только счётчики, `MapChrome.tsx:130–155`).
  Тревога/устаревание/доступность на NETRUN-слое — только цвет (TGUI-07). Подписи хостов на карте
  отсутствуют вовсе (имена только в списках/пульте).
- **Стиль внутриигровой среды.** SCSS переведён на токены (`--netdm-*`), убраны градиентные
  «админ-карточки»; окно сети 1120×700, NETRUN 940×620 — в духе TGUI. Визуальная приёмка (скриншоты,
  контраст на реальном клиенте) не проводилась — см. §13.

## 11. Мёртвый код и дубли (по живому потребителю)

| Символ | Строки модели | Единственное использование |
|---|---|---|
| `tabAvailable` | `NetrunView/model.ts:330–332` | нигде (даже тестов) |
| `shapeOf`, `labelOf`, `NodeShape` | `:334–362` | `layoutHosts` + тест |
| `layoutHosts`, `mapExtent`, `MapNode` | `:336–341,364–383,408–420` | тест |
| `visibleLinks`, `LinkView` | `:106,427–431` | тест |
| `travelProgress`, `travelMarkers`, `TravelMarker`, `visuals`-слой через модель | `:437–481` | тест |
| `packetMarkers`, `PacketMarker`, `pointAlong` | `:137–153,492–540` | тест; живой слой использует `sceneNetrun`+`SceneNetrunPacket` |
| `alertStroke`, `alertShort` | `:546–575` | тест (живой рендер — цвет в `scene.ts`) |
| `MapLayers.alerts` | `:158,163` | нигде не читается |
| `Panel.presences`, `Panel.links`, `LinkView` | `:106,254,274` | UI не читает; C# `links` к тому же кривой формы |
| `BackupView.takenAt`, `ProgramView.runs/lastAction/lastOutcome`, `ActionView.rangeHops/category` | типы | не отображаются |
| `visibleHosts` | `:423–425` | только мёртвые хелперы + тест |

Итого ≈300 строк модели NETRUN живут «для тестов», а не для UI. Плюс дубль обработчика ошибок
(TGUI-16), дубли словарей (TGUI-14), дубли логики подписи хоста (`PlayerPanel.tsx:22–23` vs
мёртвый `labelOf`) и двух реализаций «какая доля пути пройдена» (модель/сцена — сцена теперь
прогресс не рисует).

## 12. Тесты: что реально проверяют и чего не хватает

**Реально проверяют (сильные тесты):** парсинг/дефензив `parseView` и диффов
(`NetdmTopology/model.test.ts`), жизненный цикл сцены/отчётов/fallback (`NetdmTopology/index.test.tsx`),
легенду (`MapChrome.test.tsx`), терминальные действия/схемы (`NetdmTerminal.test.tsx`,
`NetdmServiceSchema.test.ts`, `NetdmScriptIDE.test.ts`), навигацию присутствия
(`netdmPresenceNavigation.test.ts`, `netdmNodeTravel.test.ts`), вкладки/пустые/ошибки/черновик
(`NetrunView.test.tsx`), новые сценарии встроенного окна (`NetdmSpace.test.tsx`), `sceneNetrun` и
`networkViewForLevel` — один тест (`NetrunView/model.test.ts:46–67`, включая границу `ageMs`).

**Чего нет:**

1. `sceneNetrun`/`networkViewForLevel`: хост с `node=0`, хост на другом z, пакет к невидимому узлу,
   `presence` в `traveling/absent`, отсутствие `network`/`packets` в панели.
2. Проводка `TopologyCanvas → scene.setNetrun` (мок без `setNetrun`, `index.test.tsx:18–33`).
3. `PlayerPanel`: отказы (`rejected/cooldown/forbidden`), неизвестный статус/причина, ошибка панели,
   `presence=traveling` + операция, отсутствие `services`, большое число хостов в `<select>`.
4. Большие данные/производительность: 1k/10k узлов, 4096-обрезка, частые обновления, стоимость
   `scene.update`/`drawNetrun` (jsdom не может, нужен бенч/живой прогон).
5. Сквозной контракт act→DM: payload `restore_backup`/`migrate`/`travel`/`execute` против DM-проков
   (сейчас тест фиксирует TGUI-полезную нагрузку и «зелёный» при поломке TGUI-02/03).
6. Усечение панели/знания (TGUI-04) и `< 64`-индикации.
7. Доступность: фокус-порядок панелей, `aria` карты, нецветовые сигналы; и визуальная приёмка.
8. UI-002 для камеры и черновиков дока (TGUI-08/09) — только канва-сохранение и черновик программы.

**Тесты, проходящие при сломанном/удалённом поведении:** «восстановить копию»
(`NetrunView.test.tsx:165–175`), «Перенести ядро» (`:142–153`), мёртвые хелперы модели
(`model.test.ts:69–170`), «вкладки NETRUN» в `NetdmSpace.test.tsx:302–344,366–443` — закрепляют
урезанный пульт и удаление полноценного окна. Это важно для ревью: зелёный прогон не является
доказательством готовности NETRUN-функционала.

## 13. Незакоммиченный срез: PlayerPanel и NetdmSpace — целостность

**PlayerPanel.tsx (новый):**

- Читает только существующие поля: `panel.hosts[].host/node/name/services/stale/available`,
  `panel.presence.state/host`, `panel.operations[].status/result/reason`, `data.error/notice/ready/entryHost`.
  Несуществующих полей не обнаружено. `services` и `ready/entryHost` — часть **того же незакоммиченного**
  C#/DM среза (`NetRunProjector.ObservationView.Services`, `netrun_client.ui_data`); при откате серверной
  части пульт деградирует без падения (двери просто не показываются, `ready` null → кнопки disabled).
- Действия соответствуют DM-разрешённым: `travel` mode `enter|move|abort|leave`
  (`netrun_client.dm:319–371`), `execute` только `device.door.open|close` для оператора
  (`netrun_client.dm:143–160`), `preset` `open|close` (`:578–589`), `scan` → `net.scan`
  (`network_space.dm:180–197`). Несуществующих действий не шлёт.
- Разумная доступность (`aria-disabled`, `role=status`) и честность: показывает операции/причины
  только из проекции; пакетов/трафика не выдумывает.
- Слабые места: TGUI-13 (notice), TGUI-14 (словари), `ready` отключает всё при ошибке,
  нет отображения диапазона/стоимости действий (сервер откажет — принято), нет статуса «в пути»
  с прогрессом (только текст).

**NetdmSpace.tsx (правки):**

- `access`-контракт сверен с `network_space.dm:123–137,1249–1352`: `mode/terminal/presence/netrun/immerse/
  surface/leaveRole` — все поля есть; поля `entityRole/immersed/immersionEnabled` больше не читаются
  (DM их ещё шлёт — безвредно).
- `netrun_*`-маршрутизация `ui_act` → `netrun_act` (`network_space.dm:1349–1352,180–197`) покрывает
  `scan/execute/travel/preset` — пульт ничего не вызовет вне списка.
- **Регрессия TGUI-01** — единственная существенная целостностная проблема среза: замена
  `NetrunContent` на `PlayerPanel` убирает у игрока вкладки NETRUN. Тесты среза переписаны под это
  поведение, поэтому CI не сигнализирует.
- TGUI-05 — смена карты на NETRUN-режим; поведение согласовано с тестом, но расходится с §41 и лишает
  карту флагов устройств.
- В остальном правки когезивны: `mapLevel`/`mapView`/`hostChoices`/`netrunTarget`/`netrunOverlay`
  корректно мемоизированы, `preferredHost` переживает переключения (тест `:418–424`), события
  pointer/клика не ломают a11y, `levelKey` согласован.

## 14. Соответствие документам (и уточнение ссылок задачи)

- `docs/UI_UX_GUIDELINES.md`: п. «Информационная архитектура» (стр. 5) — выбранный объект и
  масштаб/положение карты: выбранный объект — да, камера — частично (TGUI-08); п. «Визуализация»
  (стр. 8) — реальные узлы/пакеты — да, ограничение частоты — серверное 2 с, легенда/фильтры — да,
  но см. TGUI-05/07; п. «Визуальный язык» (стр. 11) — не только цвет — **нарушено** (TGUI-07);
  п. «Проверка» (стр. 14) — пустые/плотные/ошибки частично покрыты, визуальная проверка не выполнялась.
- `netDM-core/docs/netrun/status.md` §40 (стр. 1145–1192) и §41 (стр. 1194–1222):
  - §40 «UI-003: реальный слой пакетов» (стр. 1165–1168) — серверная часть подтверждена
    (`TrafficPacketView`, `VisiblePackets`), клиент рисует только квитанции; но в незакоммиченном
    срезе слой упрощён до статических меток у узла — документация описывает анимацию «короткоживущие
    точки», что теперь неточно (не дефект, но doc-drift).
  - §40 «вкладки окна скрываются, когда данных нет» (стр. 1171–1172) — подтверждено.
  - §41 «карта NETRUN — та же карта netDM» (стр. 1213–1218) — **не соответствует dirty-срезу**
    (TGUI-05): встроенная вкладка показывает пульт, карта подменяется подмножеством узлов хостов.
  - §41 «проекции окна до 8 192 хостов» (стр. 1206) — фактический запрос DM 64 (TGUI-04).
- `docs/netrun/review-2026-11-26.md`: **уточнение ссылки из задачи** — §3 (стр. 79–92, «Проверенные и
  отклонённые „дефекты“») не содержит пунктов UI-001/UI-002/UI-003; UI-дефекты находятся в §2
  (таблица TGUI, стр. 68–77), §4 п.7–9 (стр. 114–122), §8 (стр. 188), §9 (стр. 220–221), §10
  (стр. 243–248). По ним: мёртвая цепочка/устойчивость (§2) — подтверждено (fallback-словари, честное
  «окно не привязано»); черновик программы (§8 UI-002) — исправлен; фильтрация вкладок (§9) —
  исправлена; слой пакетов и «карта игрока» (§9/§10) — реализованы, но см. TGUI-04/05/07.
- `docs/netrun/status.md` §19m (стр. 545–554) «бэкапы видимы и восстанавливаемы» — **не соответствует**
  (TGUI-02, только админ-путь).

## 15. Не проверено / ограничения аудита

1. **Живой рендер:** клиент BYOND не запускался, скриншотов нет; PixiJS-сцена, цвета, контраст,
   поведение canvas в WebView2, ширина 940×620/1120×700, поведение при 10–20k узлах — не проверены.
2. **Сборка/интеграция:** `dotnet`/`BYOND` не запускались (запрещено заданием), поэтому соответствие
   dirty C#/DM ↔ dirty TGUI не подтверждено исполнением; TGUI-02/03/04 подтверждены чтением кода,
   но не live-прогоном. Оба дерева грязные — возможны дополнительные несохранённые правки вне diff.
3. **Производительность:** бюджет re-render/рендера при больших данных и частых обновлениях не измерялся
   (нет живого мира). Оценки — по структуре кода.
4. **Доступность:** проверка скринридером/клавиатурой в живом TGUI не выполнялась; выводы — по разметке.
5. **Визуальная согласованность** новых SCSS-токенов внутри игры (на фоне остальных окон) не проверена.
6. Тесты прогонялись только в jsdom-окружении с моками Pixi; `jest` дважды — флейков не выявлено.

## 16. Приоритетный план действий

1. **Не коммитить срез как есть** до решения по TGUI-01 (вернуть полное окно/дать игровой opener).
2. Починить DM↔Host для ядра: проброс `backup/integrity/control` (TGUI-02) и двухшаговая миграция
   (TGUI-03); добавить тест act→DM-payload, чтобы дрейф не повторялся.
3. Выровнять лимиты и честно показывать усечение: `NETRUN_CLIENT_HOSTS`/`knowledge.total` (TGUI-04),
   `MAX_NODES/MAX_LINKS` (TGUI-06), подпись «показано N из M».
4. Убрать цвет как единственный сигнал на NETRUN-слое (TGUI-07) и согласовать карту NETRUN с
   обычной картой (TGUI-05).
5. Закрыть UI-002 остатки: камера в standalone-окне (TGUI-08), черновики панелей (TGUI-09).
6. Переписать тесты под живой код и негативные сценарии, удалить мёртвые хелперы вместе с их тестами
   (TGUI-10, §11).
7. Мелкие: питание/работоспособность (TGUI-11), fallback рендерера (TGUI-12), дедупликация notice
   (TGUI-13), единый словарь статусов (TGUI-14), нормализация панели (TGUI-15), один обработчик
   ResizeObserver (TGUI-16), монолитность (TGUI-18).

---

*Отчёт подготовлен по коду, `git diff` и воспроизводимым прогонам `tsc`/`jest`; все находки со
статусом «гипотеза» помечены и требуют живого прогона или теста для подтверждения.*
