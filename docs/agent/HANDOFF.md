# Передача управления

30.11.2026, независимая приёмка D-040, полный Release 28/28 и K-36.
[Состояние](CURRENT_STATE.md), [очередь](TASK_QUEUE.md), [вердикты](REVIEW_QUEUE.md).

## Рабочая пара

- Core `feature/byond-native-bridge@5ad00f3794f237f795ce51ff675f70f2943bf55c`.
- Game `net-feature-dmcore-new@a851d20cd63b60dc496299e2f2ea070444d376fd`.
- Оба checkout с локальными изменениями. Обычный Host
  `TestResults/net-027-profile-codex-review/host-default/NetDM.Host.dll` (`61443aa6…`),
  Core `00d502fe…`, Content `0119fe17…`. Профильный Host лежит рядом в `host-profile`
  (`ecc3626e…`). DMB `3b15db0a…`, bridge DLL `87cc8e8a…`.
  Сверять зависимости отдельно. [Команды и полные SHA](../../TestResults/net-027-profile-codex-review/README.md).
- Независимая проверка D-040: `host-default` `56f6d752…`, `host-profile` `cf52dfd6…`,
  тот же DMB; [артефакты](../../TestResults/net-027-harness-verify/README.md).
- Контроль D-038 использовал Host `d9790f11…`, DMB `29beac31…` Runtime Station,
  `64be592d…` архивный MetaStation и `6a8f5595…` повторный MetaStation.
  [Архив](../../TestResults/net-005b/codex-d038-review/README.md).

## Результаты

- **NET-005 B — Review.** Приняты отчёты D-038. Runtime Station 28/28, два прогона MetaStation 102/102
  доставок и квитанций с clean. Первый тест 629,4 с, повтор 51,4 с. Причина первой задержки открыта.
  Свежий `door_station` ждёт подтверждённую карту. Публикация 16,0 с, тест 45,4 с, 102/102 и clean.
  [Независимая сверка](../../TestResults/net-005b/codex-d038-review/README.md).
- **NET-008 / D-036–037.** Принят независимый разбор исходников и пробы. Проверены закрытие журналов
  при переключении и остановке, доступный бюджет сессии доставки и повтор прежнего ответа.
  Перенос R&D остаётся за NET-007. [Ревью](../../TestResults/net-018-d037-review/README.md).
- **NET-018 — Done.** Независимый разбор подтвердил FIFO, повтор intent и `invoke_effect` покупки.
  После таймаута и смены stream консоль сообщает о неизвестном исходе. Outbox доставляет эффект
  подтверждённой покупки. DM освобождает корреляцию ID операции и состояние ожидания. R&D и outbox
  прошли 2/2 на свежем DMB с clean. [Карточка](tasks/NET-018.md).
- **NET-007 — Active.** Handshake принят. Контракт 71 операция, golden DM 3/7 кадров, полный Host IPC PASS.
  Execute/preset прошли повтор страницы с теми же ID и два ACK. Отключение двери после предъявления
  команды без ACK вернуло `unknown_outcome` с прежним ID операции. Актуальные изменения ждут
  независимой сверки. [Логи и команды](../../TestResults/net-007-operator-codex-review/README.md).
- **NET-020 — Done.** Независимый архив Harness на `76e2d0cf…` — 27/27 и clean. Свежий IPC проверил
  сохранение независимого execution grant после leave, старое поколение и старый stream в эффектном
  запросе. `NETDM_OPERATOR_FENCES_PASS`, `NETDM_OPERATOR_INTENT_PASS`, полный `NETDM_IPC_PASS`, smoke,
  639 доменных проверок и сверка 1.2 прошли. [Архив Harness](../../TestResults/net-018-020-verify/README.md).
- **NET-019 — Done.** Приёмка реализации D-039 подтверждена. Smoke сверяет время старта внутри окна
  и ждёт завершения счётчиков. Контроль без уведомления сохранил возврат permit и получил 116,6 мс/exit 1.
  Строгая станционная проба 702 узла/2 воркера дала 12/12 в исходном окне. Отказ уже отправленной
  заявки завершает прогон. Возраст первого hop берётся из квитанции конкретного пакета.
  [Ревью](review/NET-019-independent-review.md) · [новая проверка](../../TestResults/net-019-evidence-codex-review/README.md).
- **NET-027 — Active.** D-040 независимо принят: обычный Release не содержит маршрут,
  профиль требует runtime flag, GET/POST/повтор 404/405/200/409, deployment/readiness
  отклоняются. Профиль 1/1 clean, очередь 104, 6 фоновых ожиданий, callback 26→28 за
  302,5 мс, delivery-ожиданий 0. Полный обычный Release — **28/28**, clean, exit 0,
  243 health 200, 502 с; K-29 не проявился. K-36 replay вернул exit 1.
  Причина K-29 открыта. [Ревью](review/NET-027-d040-independent.md) ·
  [артефакты](../../TestResults/net-027-harness-verify/README.md).
- **NET-010 — Ready.** Диагностика Shell принята. Она учитывает `observe`, отступы и CRLF.
  Свежий IPC прошёл `NETDM_SHELL_SOURCE_POSITIONS_PASS`. [Карточка](tasks/NET-010.md).

## Следующий срез Harness

1. **NET-007 / NET-004.** Независимо сверить операторский эталон и IPC. Затем пропустить реальные
   ответы Host через игровой `netrun_client`. Проверить ожидание, подтверждение, физический отказ и
   неизвестный исход, отдельный статус запуска пресета, повтор по прежнему intent и ресинк без нового
   эффекта. По K-22 хранить исход отдельно от сообщения о состоянии подключения. Restore с ID
   бэкапа и migrate с уникальным билетом идут отдельным срезом.
   [NET-007](tasks/NET-007.md), [NET-004](tasks/NET-004.md).
2. **NET-027.** D-040 и K-36 приняты; обычный Release 28/28, профиль 1/1. Остаётся только
   причина K-29: при повторе симптома собрать Triage по D-026 и сохранить health/readiness,
   живость Host и стек. Профиль D-040 остаётся отдельным измерением, не заменой Triage.
   [Критерии](tasks/NET-027.md) · [ревью](review/NET-027-d040-independent.md).
3. **NET-005 B.** Прогнать именно публикуемую пару, собрать мост MSVC и проверить GitHub Actions.
   Записать точные SHA, ID прогонов, exit и clean. При длинном `door_station` сохранить
   `publication_wait_ms` из станционного JSON и длительность всего теста.
4. **K-34.** Полный независимый IPC на Host `148da21b…` завершился exit 0, все отметки до
   `NETDM_IPC_PASS`; Host отвечал `health=200`, `accepted=completed=337`, 6 воркеров.
   [Лог](../../TestResults/net-019-independent-review-host-ipc/README.md). Прежние остановки
   остаются необъяснёнными. При повторе фиксировать последнюю отметку, время, живость и exit.
   [Эскалация](KNOWN_ISSUES.md#k-34--открыто-незавершённые-прогоны-host-ipc-на-windows-30112026).
5. **Отдельные срезы.** NET-010 начать с read-only таймера, двух фаз через `wait` и сохранения `$state`.
   NET-012 требует обычного BYOND-клиента.
6. **NET-008 после NET-007.** Перенести R&D по карточке. Сохранить проверенный формат журнала, захват
   сессии и регрессии ротации и закрытия дескрипторов в штатном наборе.
