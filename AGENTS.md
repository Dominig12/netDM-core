# Инструкции агента: netDM-core

`netDM-core` — нейтральное C#/.NET ядро сети и локальный Host для BYOND/DM.
Игровые правила, права, NETRUN и обработчики принадлежат BYOND; Host владеет только
сетевым представлением, маршрутизацией, транспортом, сервисными дескрипторами,
жизненным циклом запросов и Game Clock.

## Обязательные правила

- Не переносить игровые домены и правила в C# Core/Host.
- Не возвращать legacy IPC 1.x, `NetDM.Services`, `NetRun.*` или game-specific адаптеры;
  обратная совместимость с ними не поддерживается.
- Единственный wire-контракт — `contracts/ipc-2.0.json`; менять C#/DM генерацию только
  согласованно и проверять `scripts/gen-ipc-v2-contract.ps1 -Check` и
  `scripts/check-ipc-v2-contract.ps1`.
- Соблюдать bounded queues/backpressure, single-writer ownership, immutable snapshots,
  epoch/session/sequence fences, Game Clock и явные машинные ошибки.
- Native bridge неблокирующий: local enqueue, Host ACK и completion — разные стадии.
- Не использовать заглушки/обход сети для сокрытия дефектов.
- Не ослаблять тесты ради зелёного результата; новые изменения покрывать узкими
  вертикальными проверками.
- Не публиковать и не коммитить изменения без прямого разрешения владельца.
- Не изменять checkout BlueMoon до отдельного этапа интеграции.

## Рабочий процесс

1. Прочитай `docs/agent/CURRENT_STATE.md`, релевантный раздел
   `docs/netrun/architecture.md` и `docs/testing-guide.ru.md`.
2. Зафиксируй SHA и состояние рабочего дерева; не уничтожай пользовательские изменения.
3. Реализуй согласованный вертикальный срез: контракт → Core → Host → native → DM →
   проверки.
4. После изменений запускай минимально достаточный набор из:

```powershell
dotnet build src/NetDM.Host -c Release
dotnet build src/NetDM.BenchmarkHost -c Release
dotnet run --project tests/NetDM.SmokeTests -c Release
pwsh -File tests/host-ipc.ps1
pwsh -File scripts/gen-ipc-v2-contract.ps1 -Check
pwsh -File scripts/check-ipc-v2-contract.ps1
pwsh -File scripts/check-architecture.ps1
pwsh -File scripts/check-all.ps1 -Only host
pwsh -File scripts/check-all.ps1 -Only bridge
```

5. Обновляй `docs/agent/CURRENT_STATE.md`, `HANDOFF.md`, `PROGRESS.md` и активную
   документацию при изменении фактического состояния.

## Границы репозитория

- `src/NetDM.Core` — без project references и игровых имён.
- `src/NetDM.Host` — зависит только от `NetDM.Core`.
- `src/NetDM.Benchmarks` / `src/NetDM.BenchmarkHost` — отдельный инструмент, не production.
- `dm/netdm_bridge.dm`, `dm/ssnetdm.dm` — DM-адаптер IPC v2.
- `native/byond` — framed-only ABI и локальные очереди.
- `scripts/check-architecture.ps1` — обязательный guardrail границ.
