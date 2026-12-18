# Как тестировать netDM-core

Команды выполняются из корня `netDM-core` в PowerShell 7 (`pwsh`).
Требования: .NET SDK 10; для native/DreamDaemon проверок на Windows — установленный BYOND
и закреплённый MinGW toolchain, который использует `native/byond/build.ps1`.

## Быстрый набор

```powershell
pwsh -File scripts/check-all.ps1 -Only host
pwsh -File scripts/check-all.ps1 -Only bridge
pwsh -File scripts/check-all.ps1 -Only all
```

`host` проверяет:

- Release-сборку `NetDM.Host`;
- `tests/NetDM.SmokeTests` — нейтральные слои, scheduler, Game Clock, транспорт,
  authority runtime, backpressure, snapshot/session boundaries;
- `tests/host-ipc.ps1` — реальный IPC v2, negative protocol/owner/sequence/unknown cases,
  batch, staged snapshot rollback/commit, reconcile и новый `HostEpoch` после рестарта;
- генерацию и truth-check `contracts/ipc-2.0.json`;
- `scripts/check-architecture.ps1` — нейтральность Core/Host и отсутствие legacy.

`bridge` дополнительно собирает Win32 DLL, запускает native ABI/limits/queues тесты,
интеграционный x86→x64 IPC v2 тест и реальный DreamDaemon generic-сценарий.

Логи и таблица результатов сохраняются в `TestResults/check-all-<timestamp>/`.

## Отдельные команды

```powershell
dotnet build src/NetDM.Host -c Release
dotnet build src/NetDM.BenchmarkHost -c Release
dotnet run --project tests/NetDM.SmokeTests -c Release

pwsh -File scripts/gen-ipc-v2-contract.ps1 -Check   # IPC_V2_CONTRACT_GEN_OK
pwsh -File scripts/check-ipc-v2-contract.ps1         # IPC_V2_CONTRACT_PASS
pwsh -File scripts/check-architecture.ps1             # ARCHITECTURE_GUARD_PASS
pwsh -File tests/host-ipc.ps1                        # NETDM_HOST_V2_IPC_PASS
```

`tests/host-ipc.ps1` работает на Windows через named pipe, а на Linux — через Unix socket
в приватном временном каталоге.

## Native bridge и DreamDaemon

```powershell
pwsh -File native/byond/build.ps1 -Destination TestResults/p3-bridge
pwsh -File scripts/test-byond-bridge.ps1 -BridgeBuild TestResults/p3-bridge
pwsh -File scripts/test-byond-v2.ps1 `
  -BridgeDll TestResults/p3-bridge/netdm_byond.dll `
  -HostDll src/NetDM.Host/bin/Release/net10.0/NetDM.Host.dll
```

Ожидаемые маркеры:

- `NETDM_BRIDGE_READY` — i386 PE, 6 exports, без MinGW runtime DLL;
- `NETDM_LIMITS_PASS` — 1 MiB boundary, oversize refusal, lifecycle/FLS;
- `NETDM_QUEUES_PASS` — byte budgets, inbound refusal, outbound drain, no replay;
- `x86 BYOND string ABI -> framed IPC v2 -> x64 Host: PASS`;
- `NETDM_V2_DM_GENERIC_RPC_PASS`, `NETDM_V2_DM_SNAPSHOT_PASS`,
  `NETDM_V2_DM_RECONNECT_PASS`, `NETDM_V2_DM_PASS`.

## Host runtime probes

При запуске `NetDM.Host` (по умолчанию `http://127.0.0.1:5087`):

```powershell
Invoke-RestMethod http://127.0.0.1:5087/api/health
Invoke-RestMethod http://127.0.0.1:5087/api/readiness/ipc
Invoke-RestMethod http://127.0.0.1:5087/api/readiness/network
Invoke-RestMethod http://127.0.0.1:5087/api/network/authority
Invoke-RestMethod http://127.0.0.1:5087/api/metrics
Invoke-RestMethod http://127.0.0.1:5087/api/scheduler
```

`/api/readiness/ipc` проверяет listener, `/api/readiness/network` — listener, живой writer,
активную v2-сессию и свежесть контакта.

## Benchmark host

Синтетические профили и Observatory запускаются отдельно:

```powershell
dotnet run --project src/NetDM.BenchmarkHost -c Release
pwsh -File scripts/run-profiles.ps1 -Sizes '160' -Seeds '7331' -Routes 20 `
  -ViewportQueries 20 -MoveBatches 4 -LaunchHost
```

Benchmark host не является production Host и не содержит игровых доменов.
