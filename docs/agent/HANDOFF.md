# Передача состояния

## netDM-core завершён

Единоличный исполнитель Codex завершил радикальную очистку и доработку ядра. Изменения
лежат в рабочем дереве ветки `feature/byond-native-bridge`, базовый HEAD
`c46d72e73d7ff9fed4be983f44617dfbb5a1a20a`; commit/push не выполнялись.

### Что готово

- `NetDM.Core` — нейтральные слои и `AuthoritativeNetworkRuntime`;
- `NetDM.Host` — только IPC v2 и нейтральная диагностика;
- `dm/netdm_bridge.dm`, `dm/ssnetdm.dm`, `native/byond` — framed-only v2 transport/facade;
- контракт `contracts/ipc-2.0.json` и генератор/проверки;
- smoke, Host IPC, native ABI/limits/queues и реальный DreamDaemon v2 сценарий.

### Что удалено

`NetDM.Services`, `NetRun.*`, `NetDM.ResearchExport`, test/NetRun.Tests, IPC 1.1/1.2
контракты и генераторы, старый `PipeHostedService`/`GameNetworkService`/snapshot stage,
APC/device/diagnostics legacy-типы, BlueMoon deploy/manual scripts и устаревшие документы.

### Следующий шаг

Начинать BlueMoon-интеграцию: перенести include v2-файлов в игровое дерево, подключить
SSnetDM к подсистеме мира, описать реальные ноды/сервисы и обработчики, затем выполнить
живой раунд и замер tick time. Core-репозиторий для этого больше не требует legacy-кода.
