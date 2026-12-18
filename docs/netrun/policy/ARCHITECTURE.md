# Архитектура и границы

Каноническая спецификация — [../target-architecture.md](../target-architecture.md).
Реализация и границы сборки — [../architecture.md](../architecture.md).

- BYOND — единственный игровой потребитель и владелец правил/обработчиков/эффектов.
- NetDM Host — единственный владелец сетевого представления с единым писателем.
- C# не содержит игровых доменов вроде NETRUN, Research, Messenger, Cameras, Shell или
  Machines.
- Control plane не симулируется как пакет; data plane не обходит маршрутизацию и транспорт.
- Все очереди и буферы bounded; насыщение возвращает явную машинно-различимую ошибку.
- IPC-протокол только v2; legacy IPC 1.x и `NetDM.Services`/`NetRun.*` отсутствуют.
- `NetDM.Core` не имеет project references; `NetDM.Host` ссылается только на Core.
