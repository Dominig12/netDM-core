# NET-027 / D-040 — независимая проверка Harness

30.11.2026. Пара `5ad00f3794f237f795ce51ff675f70f2943bf55c` /
`a851d20cd63b60dc496299e2f2ea070444d376fd`, оба checkout с локальными изменениями.
[Полные артефакты и SHA](../../../TestResults/net-027-harness-verify/README.md).

## Что проверено

**Граница сборок.** Обычный `dotnet publish` и сборка с
`-p:NetDMSchedulerProfile=true` разведены отдельными `--artifacts-path`. Probe запускал оба
Host без игры:

| Сборка / `NetDM__SchedulerProfile` | GET | POST | Повтор |
|---|---|---|---|
| default / false | 404 | 404 | — |
| default / true | 404 | 404 | — |
| profile / false | 404 | 404 | — |
| profile / true | 405 | 200 | 409 |

Профильная сборка с `NetDM__Deployment=true` и с `NetDM__ReadinessPort` завершилась
ненулевым кодом до health с сообщением о локальном test launch. Маршрут действительно
отсутствует в обычном Release на этапе компиляции, а не скрывается только runtime-флагом.

**Живой профиль.** Профильный Host, Runtime Station, 22 APC, 6 воркеров, `-SchedulerProfile`:
1/1 PASS, `clean_run.lk: True`, exit 0, 62 с. Один burst: `accepted=128`,
`backgroundQueued=104`, `budgetWaitsBackground=6`, `budgetWaitsDelivery=0`. Read-only
`network.query/schema` между APC 26→28 прошёл через обычный service lane; callback вернул
`status=complete`, `schema=network.link_state`, `instance=netdiag.e13` за **302,454 мс**
(stream `5bf6aa22…`). После ответа `budgetWaitsBackground=29`, `budgetWaitsDelivery=0`.
Повторный POST получил 409 (`SCHEDULER_PROFILE_SINGLE_BURST_PASS`).

**Полный обычный Release.** 28/28 `status=0`, `clean_run.lk: True`, DreamDaemon exit 0,
502 с, 243 health-пробы 200 без сбоев, пик 686 узлов. K-29 не проявился. Host peak
WS/private 147 304 448 / 86 401 024 B.

**Runner exit (K-36).** Код `test-bluemoon-unit.ps1` проверен: `$testFailure` становится
true для любого `unit_tests.json.status != 0`, после чего возвращается exit 1; environment
failure остаётся exit 2. В профильном прогоне получен exit 0, повторный HTTP-триггер 409.
Независимый replay на текущем runner с фиктивным DreamDaemon (exit 0) и архивным JSON
`status=1` вернул **exit 1** и `clean_run.lk: False`; провал unit-теста больше не маскируется.
[Replay](../../../TestResults/net-027-harness-verify/README.md).

## Замечания

- Бинарные SHA независимой сборки отличаются от архива Codex из-за отдельного
  `--artifacts-path`; DMB совпадает (`3b15db0a…`), source-хэши совпадают. Поведение
  проверено на независимо собранном Host.
- Профильный Host с `NetDM__Deployment`/readiness падает необработанным исключением
  (`-532462766`) вместо аккуратного exit code; для локального профиля это допустимо, но
  сообщение стоит оставить явным.
- Один burst фиксирован 128×2 мс; второго запуска в процессе нет. Это соответствует D-040 и
  не является общей нагрузочной политикой.

## Вердикт

**D-040 принят.** Компиляционная изоляция, runtime opt-in, одна партия, callback и полный
обычный Release подтверждены. Профиль остаётся отдельным измерением NET-027; причина K-29
открыта и требует Triage по D-026 при повторе симптома. Интеграция/commit — за владельцем.
