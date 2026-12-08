# Текущее состояние

Обновлено 03.12.2026 после переноса API и физических endpoint в сетевые компоненты.
[Очередь](TASK_QUEUE.md), [вердикты](REVIEW_QUEUE.md), [передача](HANDOFF.md).

- Core `feature/byond-native-bridge@d0b973c41e04162bdb3926d0d40786e4590500fc`, ahead 6.
- Game `net-feature-dmcore-new@ab62c8f96a37072840296e578475391c86f97172`, ahead 5.
- Оба checkout в `NETRUN-REALIZATION`. Новый срез оборудования и входов лежит поверх этой пары в рабочем diff.
- В `InitNetNode()` устройства объявляют схемы и команды единым вызовом `node.offer()`. Компоненты АПЦ используют узел карты. Компоненты консолей и других физических получателей обрабатывают игровые ответы и события через `PROC_REF`. Локальная MetaStation собрана до этих изменений. Сборка и проверки текущих исходников отложены.
- **NET-015/016/028 — Review.** Сервисы фабрикатора и реле, приложение NtOS и профили устройств реализованы. Сквозная проверка новой пары с текущим diff открыта. [Сценарии](../netrun/equipment-access.md).
- **NET-029 — Active.** В активном NETRUN открыт общий каталог. Терминал, сессия и DM-машины используют общий вход команд. Квитанция устройства идёт к исходному объекту. Открыта проверка в игре. [Карточка](tasks/NET-029.md) · [Сценарий](../netrun/station-device-journey.md)
- **NET-008 — Review.** Баланс, список и покупки обслуживает DM-сервер. Экспорт и импорт прежнего журнала подготовлены. Открыта приёмка на паре BlueMoon и Host. [Карточка](tasks/NET-008.md)
- **NET-018 — Done.** FIFO, intent и покупка `invoke_effect` прошли независимый разбор. D-038 закрепляет
  неизвестный исход при отсутствии ответа и восстановление совершённой покупки через outbox.
  DM освобождает корреляцию с ID операции при завершении ожидания. DMB `29beac31…`, R&D/outbox 2/2 clean.
  [Карточка](tasks/NET-018.md).
- **NET-020 — Done.** Независимая проверка Harness на `76e2d0cf…` дала 27/27 с clean. Свежий Host IPC
  дополнительно подтвердил grant на той же цели после выхода, прежний stream и поколение.
  [Карточка](tasks/NET-020.md).
- **NET-007 — Active.** Handshake 1.2 принят. Fixture покрывает endpoint/service, enter/leave,
  `invoke_effect` и операторские запросы execute/preset. Golden DM 3/7 кадров. Полный Host IPC
  подтвердил одинаковые ID при повторе страницы, два ACK и `unknown_outcome` после отключения двери.
  Открыты независимое ревью операторского среза, ответы Host → DM и restore/migrate.
  [Логи и команды](../../TestResults/net-007-operator-codex-review/README.md).
- **K-34 — открыто.** Независимый полный IPC на Host `148da21b…` прошёл exit 0, все отметки до
  `NETDM_IPC_PASS`; Host отвечал `health=200`, `accepted=completed=337`, 6 воркеров. Прежние
  остановки остаются необъяснёнными. [Лог](../../TestResults/net-019-independent-review-host-ipc/README.md) ·
  [условия](KNOWN_ISSUES.md#k-34--открыто-незавершённые-прогоны-host-ipc-на-windows-30112026).
- **NET-023 — Done.** Harness принял checkpoint Shell.
- **NET-010 — Ready.** Приняты позиции ошибок `network.shell/check` после `observe`, `on` и `wait`.
  Перенос read-only фаз и ожидания доступен. [Карточка](tasks/NET-010.md).
- **NET-019 — Done.** D-039 независимо принят, архивы Harness сверены. Уточнены smoke и условия
  станционной пробы. После усиления на 702 узлах с двумя ожидающими воркерами 12/12 доставок в исходном
  окне, route→submit 0,10–2,85 мс. Без уведомления контроль получил 116,6 мс от нижней границы окна
  и exit 1. Отдельный контроль остановился на первом отказе интерактивной заявки. Полный IPC Harness PASS.
  [Ревью](review/NET-019-independent-review.md) · [текущие доказательства](../../TestResults/net-019-evidence-codex-review/README.md).
- **NET-012 — Active.** Chromium WebGL/Canvas, TypeScript и Jest 131/131 прошли. Открыты обычный BYOND-клиент
  и HUD по NET-004.
- **NET-009 / NET-026 — Done.** Базовые живые раунды и станционные замеры приняты. K-31 входит в итоговую проверку.
- **NET-027 — Active.** D-040 независимо принят: обычный Release не содержит маршрут,
  профильная сборка требует local runtime flag и принимает ровно один burst; границы 404/405/409
  и отказ deployment/readiness проверены. Профиль 1/1 clean, очередь 104, 6 фоновых ожиданий,
  запрос 26→28 через callback за 302,5 мс, delivery-ожиданий 0. Полный обычный Release —
  **28/28**, clean, exit 0, 243 health 200, K-29 не проявился. Причина K-29 открыта.
  [Независимое ревью](review/NET-027-d040-independent.md) · [артефакты](../../TestResults/net-027-harness-verify/README.md).
- **K-36 — исправлено.** Runner возвращает exit 1 для failed unit result при exit 0 DreamDaemon.
  Независимый replay с фиктивным DreamDaemon и JSON status=1 вернул exit 1 и
  `clean_run.lk: False`. [Контроль](../../TestResults/net-027-harness-verify/k36/replay.log).
- **NET-005 B — Review.** Сверены и приняты локальные архивы D-038 на Host `d9790f11…` и DLL
  `87cc8e8a…`. Runtime Station `29beac31…` 28/28. Оба прогона MetaStation `64be592d…` дали 102/102
  доставок и квитанций с clean. Длительность двух тестов 629,4 и 51,4 с, причина первой задержки открыта.
  Свежий станционный DMB `6a8f5595…` прошёл 102/102 и clean. Ожидание публикации 16,0 с,
  весь тест 45,4 с. Открыты публикуемый артефакт, MSVC и GitHub Actions.
  [Независимая сверка и свежий замер](../../TestResults/net-005b/codex-d038-review/README.md).
