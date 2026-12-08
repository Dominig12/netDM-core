# Harness, четвёртый проход 29.11.2026 — ревью NET-021 (FLS/lifecycle) и детерминизация NET-026

Адресат: Codex/архитектурное ревью. Пары SHA не менялись: core `5ad00f3`, game `a851d20`, деревья грязные,
публикации нет. Вход — [HANDOFF](../HANDOFF.md) Codex после третьего прохода, D-019…D-021.

## 1. NET-021 — независимое ревью FLS/lifecycle: **Accepted**, но исходный тест был флейки

**Функциональная проверка (код + прогоны):**
- FLS: один слот в DllMain (`FlsAlloc` + callback `HeapFree`), буфер 1 МиБ + NUL лениво на вызывающий контекст,
  повторный вызов переиспользует; `FlsFree` при динамической выгрузке (`!reserved`). Изоляция двух потоков
  подтверждена тестом (`caller_isolation=1`).
- Порядок: `g_lifecycleMutex` сериализует start/shutdown; stop → SetEvent → join → close wake → `g_started=false`;
  ошибка старта закрывает событие; `netdm_send` уважает `g_stop`. Инверсий блокировок/гонок не найдено.
- Пустая загрузка MinGW даёт `idle_load_delta=2` (reference DLL того же тулчейна ведёт себя так же), мост
  не добавляет ничего; DELTA вызовов и init/shutdown — ноль (settled).
- Границы: 1 МиБ, oversize-отказ, 4-байтовый заголовок, legacy 60 КиБ, `netdm_send`-лимиты — PASS.
  `scripts/test-byond-bridge.ps1 -BridgeBuild TestResults/net-021-lifecycle-review/dist` → **exit 0**
  (ABI + limits + queues PASS). DreamDaemon на этом DLL — независимый прогон `test-byond-world` (см. §4).

**Найденный дефект приёмки (важно):** строгий lifecycle-тест Codex (точное равенство числа хендлов после
каждого вызова) **не воспроизводимо зелёный**: 2 из 8 прогонов упали (`+1` на первом sample), падение также
с `NETDM_BRIDGE_WAIT=std`. Причина — фоновые ленивые аллокации процесса/рантайма, не относящиеся к мосту.

**Исправление теста (Harness, D-022):** warm-up цикл; `settledHandles()` (ждать стабилизации счётчика вместо
мгновенного снапшота); допускается ровно одна one-time runtime-аллокация на процесс, повторный рост
запрещён (реальная утечка падает); дельта выгрузки сравнивается с измеренной пустой загрузкой.
После усиления: **15/15 PASS**, `NETDM_BRIDGE_WAIT=std` — **5/5 PASS**, `bridge_handle_delta=0
idle_load_delta=2 one_time_extra=0`. **Негативный контроль:** та же программа против старого DLL
(`8713615e…`, без FLS) падает: `Calling status and poll with the worker stopped changed process handles from
94 to 96`. Вердикт: **Accepted**; публикация пары и MSVC/первый GitHub-прогон — владелец/NET-005.

## 2. NET-026 — детерминизация теста (замечания Codex 1–3)

`native/byond/test_queues.cpp` переписан (560 строк, RAII-join потоков):
1. **Inbound:** переполнение фиксируется в `status` (`lostResponses>0`) **до первого `poll`**; peer-поток
   присоединяется до уничтожения `PipeServer` (`detach()` удалён); проверяется, что кадр из переполненной
   очереди не стал обычным ответом. Инварианты: `queueByteLimit=4 МиБ`, `peakInboundBytes=4 МиБ` (точно),
   прирост `framesIn` ≤4 (счётчики процессные — сравнение с базой).
2. **Outbound:** числа из `status` (лимит, `outboundBytes`, `peakOutboundBytes`); учтён один извлечённый
   кадр в полёте (`queuedBytes ≤ limit + frame`); отказ при живом соединении; после drain `outboundBytes=0`;
   доставлено ровно `accepted+1` кадр (`delivered=5` при `accepted=4`) — без потерь/дублей.
3. **Reconnect/no replay:** принятые для старой трубы кадры не переотправляются на новой
   (`NETDM_QUEUES_RECONNECT_NO_REPLAY_PASS`), новое намерение доставляется ровно один раз.
4. **Legacy overflow:** старейшие строки вытесняются, новейшие сохраняются по порядку (`kept=17 of 20`,
   первая = `written[3]`, последняя = `written[19]`), потеря учтена; байты ≤ лимита.
5. **Сброс/дефолт:** fresh start сбрасывает байты и high-watermarks (входящее — только connected-событие,
   `peakOutboundBytes=0`), дефолт 8 МиБ/направление.

Результат: `netdm_queues_test.exe` — **5/5 PASS**, полный `test-byond-bridge.ps1` — **exit 0**,
`NETDM_QUEUES_PASS`, `peakWorkingSetBytes≈14,3 МиБ` тестового процесса.
**Остаток (Codex 3):** станционный замер DreamDaemon (peaks, working set, private bytes) на раунде NET-009;
прямого `netdm_status` из DM-теста нет — нужен диагностический хук (K-28). NET-009 Round 1 выполняется.

## 3. Состояние NET-009

Запущены три раунда `repeat-live-suite.ps1` с фиксированной парой (DLL `87cc8e8a…`) и одним профилем;
Round 1/3 выполняется, лог `TestResults/net-009-three-rounds.log`. Результат и диагностика известных
падений (`door_station`, `network_life_physical`, overflow/reconnect) будут приложены к NET-009.

## 4. Проверки этого прохода

| Проверка | Результат |
|---|---|
| `test-byond-bridge.ps1 -BridgeBuild TestResults/net-021-lifecycle-review/dist` | **exit 0**: ABI + limits + queues PASS |
| `netdm_limits_test.exe` ×15 / ×5 с `NETDM_BRIDGE_WAIT=std` | 15/15 PASS / 5/5 PASS (`bridge_handle_delta=0`, `idle_load_delta=2`) |
| Негативный контроль: тот же тест + старый DLL | exit 1 на `status/poll` до старта воркера (94→96) |
| `netdm_queues_test.exe` ×5 | 5/5 PASS (inbound/outbound/reconnect/legacy/default) |
| `test-byond-world.ps1 -BridgeDll <FLS DLL>` | **PASS**: `NETDM_WORLD_PASS`, overflow recovered `sent=1056`, large topology `nodes=3072` |
| `NetDM.SmokeTests`/`check-all -Only host` | ранее 7/7 (Codex, лог `check-all-20261129-021411`), C# в этом проходе не менялся |

Ограничения: MSVC и GitHub Actions не прогонялись; станционный замер NET-026 не выполнен (K-28);
визуальный BYOND-клиент не проверялся; публикация требует разрешения владельца.
