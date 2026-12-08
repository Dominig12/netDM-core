# NET-001 — Независимый аудит тестовой инфраструктуры, CI, инструментов и документации

Дата: 29.11.2026, ~00:08–00:45 (Europe/Moscow).
Роль: независимый аудитор (read-only, без права менять код/документацию проекта; единственный записанный файл — этот отчёт).
Задача: `docs/agent/tasks/NET-001.md`, shared task `task-4` (аудит тестов/CI/инструментов/документации).
Отчёт не является планом реализации: это доказательная база для решений владельца/координатора.

## 0. Паспорт аудита и границы достоверности

| Параметр | Значение |
|---|---|
| `netDM-core` (CORE) | ветка `feature/byond-native-bridge`, HEAD `5ad00f3794f237f795ce51ff675f70f2943bf55c` (27.11.2026 01:04), дерево **грязное**: 28 M + 5 `??` (незакоммиченный срез N3) |
| `MOLOT-BlueMoon-Station` (MOLOT) | ветка `net-feature-dmcore-new`, HEAD `a851d20cd63b60dc496299e2f2ea070444d376fd` (27.11.2026 01:04), дерево **грязное**: 20 M + 3 `??` |
| Окружение | Windows 10 19045, pwsh 7.7.0, .NET SDK 10.0.403 (также 8.0.127/8.0.421), Node 24.16.0, BYOND 516.1688 (`C:\Program Files (x86)\BYOND`), CMake 4.4.2, Git 2.45.1 |
| Метод | только чтение: `read`/`grep`/`glob`/`git status`/`git log`/`git show`/`git diff`, существующие логи в `CORE/TestResults/**` и `MOLOT/data/logs/**`, статический разбор скриптов и workflow. Сборки/прогоны **не запускались** (запрет задачи: тяжёлые прогоны; `dotnet build/run` параллельно занят корневым агентом) |
| `dotnet` | запускался только `dotnet --version/--list-sdks` (фиксация версии), не build/run |
| `dm.exe` | вызван `dm.exe --version`: флаг не поддерживается, компилятор печатает `DM compiler version 516.1688`, затем трактует аргумент как имя файла; файлов в дереве не создано |
| Конкурентные изменения во время аудита | в 00:15:58 другой агент установил правила v3 в `CORE/docs/netrun/policy/` и `MOLOT/docs/netrun/policy/` (14+14 файлов, untracked) и дописал индексы в `docs/netrun/README.md`; в 00:20 заполнен `CORE/docs/agent/CURRENT_STATE.md`. Отчёт фиксирует состояние **на момент чтения**; часть «пустых журналов» на момент финиша уже исправлена — это отмечено отдельно |
| Тяжёлые проверки | НЕ выполнялись: полный живой набор BlueMoon (~15 мин), 120-с бенчмарки, `check-all -Only all`, `repeat-live-suite`, пересборка DM/моста, `dotnet test/build`, `tsc/jest` |

Ограничения достоверности: CI-файлы проанализированы **статически**; реальные прогоны GitHub Actions не наблюдались (нет логов Actions, нет WSL/Linux). Утверждения о «зелёных» живых прогонах проверены только по наличию/отсутствию артефактов и по логам `TestResults`; отсутствие артефакта трактуется как «не подтверждено», а не как «не выполнялось».

## 1. Краткое резюме

Топ-находок (полные карточки — в разделах 2–6):

| # | ID | Sev | Суть |
|---|---|---|---|
| 1 | CI-01 | **HIGH** | Ни один CI не проверяет межрепозиторную интеграцию: CI ядра не клонирует игру, CI игры не клонирует ядро. Контракт DM↔C# в CI проверяется только для копии в ядре, копия в игре — нет |
| 2 | CI-02 | **HIGH** | DM-мир и DM-юнит-тесты (включая 35 netDM-тестов и мост в DreamDaemon) не запускаются ни в одном workflow. Ветка интеграции в CI только компилируется; тесты живут лишь в `ci_suite` для `master`, который на эту ветку не срабатывает |
| 3 | S-01 | **HIGH** | `check-all.ps1 -Only world` **не может быть зелёным** на штатном герметичном профиле: `door_station` падает всегда (нет кнопок на Runtime Station), а pass-предикат запрещает любой `status=1`. Механизма allowlist/known-failure нет; следовательно `-Only all` всегда красный |
| 4 | S-02 | **MEDIUM** | `check-all.ps1 -Only tgui` проверяет jest только `NetdmTopology` (3 из 11 suite) и ESLint без `NetrunView`; при этом документация заявляет 11 suite / 124 теста. Ложнозелёный для UI |
| 5 | S-03/S-04 | **MEDIUM** | Нет ни одного утверждения о количестве тестов/утверждений: удаление тестов невидимо. `NetRun.Tests`: 451→631 assertion за 3 дня (лог), а pass-критерий — только exit code/маркер |
| 6 | T-01 | **MEDIUM** | Из 35 netDM-тестов штатный список `bluemoon-netdm-tests.txt` (26 строк, 25 netDM-типов) покрывает 25; 10 тестов (map_audit, network_entity, network_console_operators, netdm_unified_terminal, netdm_workspace_access и др.) вне штатного прогона — `map_audit` идёт отдельным скриптом, остальные 9 не исполняются ни одним автоматическим путём. Каталог «24 теста» в документации не соответствует ни списку, ни коду |
| 7 | D-01 | **HIGH** | Установленный v3-кит на момент аудита: журналы `docs/agent/*` пустые шаблоны, `AGENTS.md` и весь кит **untracked**; `CURRENT_STATE/HANDOFF` не отражали факт; ссылки `AGENTS` → `docs/netrun/TESTING_STRATEGY.md` битые (кит попал в `docs/netrun/policy/`) |
| 8 | D-02 | **MEDIUM** | Гигантские журналы без статусов и без плана архивации: `status.md` 153 КБ/1222 строк (шапка «Обновлено 25.11» при содержании до 27.11, разделы вперемешку), `integration-contracts.ru.md` 169 КБ/608 строк, `docs/architecture.md` 43,9 КБ/825 строк дублирует `docs/netrun/architecture.md` |
| 9 | D-03 | **MEDIUM** | Нет ни одной проверки документации в CI: битые relative-ссылки (5 в CORE), рассинхрон копий политик, отсутствие статусов/дат/SHA, устаревшие числа (`20/24/23 из 24`, `574/584`) не ловятся автоматически |
| 10 | CI-04/CI-05 | **MEDIUM** | Политика flaky отсутствует в CI ядра (нет retry/quarantine); историческая статистика host-ipc: 9 FAIL из 40 залогированных прогонов 25–26.11, затем 13/13 PASS. Нет таймаутов job'ов и `concurrency` в `build.yml` — зависший шаг может занять до 6 ч |
| 11 | CI-08 | **MEDIUM** | Производительность нигде не гейтится: бенчмарки «no timing gate», профили — manual-only, `p10-load` проверяет только факт завершения; порогов/сравнения с baseline нет (политика это допускает, но ADR-0008-миграция незавершена — риск тихих регрессий) |
| 12 | S-06/S-07 | **MEDIUM** | Доказательства не сохраняются: `TestResults/` в `.gitignore`, в CI не выгружается; 41 каталог `check-all-*` — **все только host-группа**, ни одного прогона world/tgui/load/bridge/browser. Артефакты и числа в status.md невоспроизводимы после очистки каталога |
| 13 | E-01/E-02 | INFO | Среда воспроизводима и офлайн-пригодна: закреплённый MinGW (GCC 16.2.0 i686, SHA-256 в `build.ps1`), кэш NuGet 341 пакет/4,1 ГБ, yarn cache 87,5 МБ, `dotnet-trace`, Chrome — есть. Найдены: дрейф BYOND-пина `.tgs.yml 516.1687` vs `dependencies.sh 516.1688`; `.gitlab-ci.yml` legacy с плавающим `node:lts` |
| 14 | CI-12 | LOW | «External monitor smoke test» в CI запускает watchdog против мёртвого URL `http://127.0.0.1:1` и проверяет `targetProcessId -eq $PID` (PID самого watchdog) — это проверка цикла, не здоровья Host |

Общий вывод: базовая инфраструктура сильнее, чем документация о ней (host-ipc на 701 assert, генерация/сверка контракта, ABI-тест моста, HTTP-интеграция — реальные и содержательные). Но **CI покрывает только C#-половину**; DM-мир, TGUI-полный набор и межрепозиторный контракт в CI не проверяются, а «единый» локальный прогон `check-all` имеет гарантированно красную группу и узкий UI-набор. Документация v3 не отражала факт и не имеет машинных проверок.

---

## 2. CI: что реально запускается и что не покрыто

### 2.1 Инвентарь

| Файл | Триггер | Раннер | Что делает | Порог/артефакт |
|---|---|---|---|---|
| `CORE/.github/workflows/build.yml` | `push` (все ветки), `pull_request` | `ubuntu-latest` + `windows-latest`, 2 job | build Host/BenchmarkHost; SmokeTests; NetRun.Tests; `gen-ipc-contract.ps1 -Check`; `check-ipc-contract.ps1` **без** `-GameRepository`; `host-ipc.ps1`; `host-integration.sh` (только Linux); `run-profiles -Sizes 160` smoke; `capture-stalls -DurationSeconds 2 -BaseUrl http://127.0.0.1:1`; на Windows ещё `test-byond-bridge.ps1` и upload artifact `netdm-byond-win32` | Только exit code шагов. Артефакт — DLL/moст (14 дней). Логов/TestResults нет |
| `CORE/.github/workflows/gameplay-benchmark.yml` | PR по путям `src/NetDM.Core/**`, `Benchmarks/**`, `wwwroot/**`, `compare-gameplay.py`; `workflow_dispatch` | ubuntu, timeout 15 мин | J/K/L/M/N suite по HTTP, `compare-gameplay.py` (29 assert корректности), upload `ss13-gameplay-jklmn` | Явно «no timing gate» (строки 3, 16) |
| `CORE/.github/workflows/routing-profiles.yml` | только `workflow_dispatch` | ubuntu, timeout 45 мин | `run-profiles.ps1 -LaunchHost` (1k/10k/30k) | Артефакт JSON/CSV; без порогов |
| `MOLOT/.github/workflows/netdm-branch-check.yml` | push/PR в `net-feature-dmcore-new` (+dispatch) | ubuntu-24.04, 2 job, timeout 30/25 | `check_dme_order.py tgstation.dme`; `tools/build/build --ci dm-test-build -DCITESTING --warnings-as-errors` (компиляция); `tools/build/build --ci lint` (ESLint+tsc+**jest** TGUI) | Только компиляция DM и lint; DM-тесты не запускаются |
| `MOLOT/.github/workflows/ci_suite.yml` | push/PR в `master`, `upstream-merge` | ubuntu, матрица | Полный suite: линтеры (dreamchecker, maplint, changelog…), hermetic/full-map сборки, `dm-test-run --retry-failed`, test report | `--retry-failed` + `flaky.json` (обработка флейков), артефакты логов 14 дней; **на ветку интеграции не срабатывает** |
| `MOLOT/.github/workflows/*` (ещё 12 файлов) | разные | ubuntu | changelog/map diff/nanomaps/labeler/TGS-merge и т.п. | К netDM-тестам отношения не имеют |
| `MOLOT/.gitlab-ci.yml` | MR/master с изменениями `tgui/**/*.js|scss` | `node:lts` (плавающий) | `tgui/bin/tgui --ci` | Legacy-дубль GitHub; артефактов нет |
| `MOLOT/.tgs.yml`, `TGS3.json` | TGS deployment | TGS | BYOND `"516.1687"`, PreCompile-скрипты | Не CI-проверка; версия расходится с `dependencies.sh` |

### 2.2 Матрица покрытия (что проверяется, где и чем)

| Требование/слой | CI ядра (Linux/Win) | CI игры (ветка) | Локально (`check-all`/скрипты) | Вердикт |
|---|---|---|---|---|
| C# build + smoke + домен | да / да | нет | да (host) | покрыто |
| Живой Host IPC (named pipe/Unix socket) | да / да | нет | да | покрыто |
| HMAC/фрейминг/негативы IPC | да (host-ipc 701 assert) | нет | да | покрыто |
| Генерация и truth-сверка контракта (ядро) | да | нет | да | покрыто |
| Дрейф копии моста в игре (`-GameRepository`) | **нет** | нет | да | **пробел** |
| HTTP host + benchmark + visualizer | да (ubuntu, `host-integration.sh`) | нет | **нет** (в check-all отсутствует) | частично |
| Win32 BYOND ABI (`netdm_bridge_test.exe` + x64 Host) | да (windows) | нет | да (`bridge` группа) | покрыто (одна ABI) |
| DM-сборка герметичного мира | **нет** | да (compile, не run) | да (world, ~15 мин) | частично |
| DM-юнит-тесты netDM (35 тестов) | **нет** | **нет** | world-группа (но см. S-01) | **пробел** |
| Живой мир BlueMoon + мост | **нет** | нет | world/bridge | **пробел** |
| Tgui tsc + jest (Netdm/Netrun) | **нет** | да (`--ci lint`: eslint+tsc+jest) | tgui-группа (узкая, S-02) | частично |
| Браузерный рендер сцены | **нет** | нет | `browser` (нужен Chrome, ручной) | пробел |
| Нагрузка/бенчмарки с порогами | smoke без порогов | нет | load/profiles без порогов | пробел |
| Документация/ссылки/копии политик | нет | нет | нет | пробел |

### 2.3 Находки

#### CI-01 — CI не проверяет межрепозиторную интеграцию (HIGH)
- **Где:** `CORE/.github/workflows/build.yml:9,45` (единственный `actions/checkout` — только ядро); `build.yml:21-26,57-62` (`check-ipc-contract.ps1` вызывается без `-GameRepository`); `MOLOT/.github/workflows/netdm-branch-check.yml:25` (checkout только игры).
- **Доказательство:** `check-ipc-contract.ps1:132-144` добавляет вторую копию моста только при `-GameRepository`; в CI параметр не передаётся, т.е. проверяется 1 мост из 2. `gen-ipc-contract.ps1 -Check` без `-GameRepository` сверяет 3 файла ядра, но не 2 файла игры (`gen-ipc-contract.ps1:350-365`). При этом `bluemoon-netdm-tests.txt`, `build-bluemoon-unit-dmb.ps1:17-40`, `Export-Source.ps1:20-50` копируют DM-мост из игры — дрейф возможен вне CI.
- **Риск:** расхождение C#↔DM-копий и «половинчатый» межрепозиторный контракт (класс дефектов, который ловит именно `-GameRepository`) останется незамеченным до ручного прогона; PR может быть зелёным при несовместимой паре.
- **Рекомендация:** добавить job `integration` (ubuntu или windows): checkout обоих репозиториев (по согласованной паре веток/ref), затем `pwsh -File scripts/check-ipc-contract.ps1 -GameRepository ../MOLOT-BlueMoon-Station` и `gen-ipc-contract.ps1 -Check -GameRepository ...`; при недоступности второго репозитория — явный skip с предупреждением, а не молчаливое сужение проверки.
- **Статус:** CONFIRMED (статически).

#### CI-02 — DM-мир и DM-тесты отсутствуют во всех CI (HIGH)
- **Где:** `CORE/.github/workflows/build.yml` — нет BYOND, нет `build-bluemoon-unit-dmb.ps1`/`test-bluemoon-unit.ps1`/`test-byond-world.ps1`; `MOLOT/.github/workflows/netdm-branch-check.yml:31-37` — только `dm-test-build` (компиляция), без `dm-test-run`; `MOLOT/.github/workflows/ci_suite.yml:3-11` — тестовый suite только для `master`/`upstream-merge`.
- **Доказательство:** в `ci_suite` hermetic/full-map тесты запускаются только для master-PR (строки 230-269, 271-305); `netdm-branch-check` для ветки интеграции ограничен компиляцией. 35 netDM-тестов и живой мост в DreamDaemon не исполняются ни в одном workflow.
- **Риск:** регрессии DM/моста (жизненный цикл хостов, дверь, камеры, R&D, присутствие) обнаруживаются только человеком; «23 из 24» — ручная цифра без CI-защиты.
- **Рекомендация:** отдельный workflow `netdm-world` (workflow_dispatch + nightly, не PR-gate) на Windows runner: BYOND 516.1688, установка/кэш портативного MinGW (`native/byond/build.ps1`), сборка герметичного DMB (кэш по SHA игры+ядра), `test-bluemoon-unit.ps1` с явным allowlist (см. S-01), `test-byond-world.ps1`; артефакт — `unit_tests.json`, `dd.log`, `host.log`, `netdm-source.json`. Для PR-гейта — только быстрые: компиляция + `test-byond-bridge.ps1`.
- **Статус:** CONFIRMED (статически).

#### CI-03 — «Единый» `check-all` и CI расходятся в обе стороны (MEDIUM)
- **Где:** `CORE/scripts/check-all.ps1:21-27,57-122`; `CORE/.github/workflows/build.yml`.
- **Доказательство:** CI запускает `tests/host-integration.sh`, `run-profiles` smoke и `capture-stalls`, которых **нет** в `check-all`; `check-all` запускает `tgui`, `world`, `load`, `browser`, `bridge`-мир и `host-ipc`, которых нет в CI (по разным причинам). Названия проверок и pass-предикаты дублируются в двух местах и уже разошлись (в частности, tgui-набор, S-02).
- **Риск:** «зелёный CI» и «зелёный check-all» означают разное; изменения одной ветки инфраструктуры не проверяют другую.
- **Рекомендация:** сделать `check-all` единственным источником групп, а CI — его подмножеством: `check-all -Only host` в CI + отдельные шаги для интеграции (или добавить в `check-all` группу `http`, вызывающую `host-integration.sh`); в README/testing-guide — только `check-all`.
- **Статус:** CONFIRMED.

#### CI-04 — Политика flaky в CI ядра отсутствует (MEDIUM)
- **Где:** `CORE/.github/workflows/build.yml` (нет retry/rerun/quarantine, нет upload логов).
- **Доказательство:** по логам `CORE/TestResults/check-all-*/Host-IPC.log`: 40 прогонов с логом, **9 FAIL** (25–26.11: `...-193330`, `-195126`, `-213443`, `-234527`, `26-003142`, `-024824`, `-032345`, `-114650`, `-115630`) и 31 PASS; затем 27.11 и 29.11 — PASS (после исправления продукта; `docs/netrun/status.md:439-450`). Флейк задокументирован, но механизма ретрая нет. В игре `ci_suite` ретрай есть (`tools/build/build.js:509-548,565-576`: `--retry-failed`, `flaky.json`, `::warning`), но он не работает на ветке интеграции. Известный флейк `test-byond-world` (overflow/reconnect, `sent=1046` vs ~1050; status.md:1190-1192) не имеет ни ретрая, ни карантина в `check-all`/CI.
- **Риск:** любой редкий флейк блокирует CI или (что хуже) приучает игнорировать красное; нет данных о частоте, нет карантина с планом.
- **Рекомендация:** в `check-all`/CI — `-Retry 1` для сетевых групп с записью `flaky.json` (как в `build.js`); в `KNOWN_ISSUES` — запись на каждый флейк с датой, частотой, ссылкой на лог; запрет «зелёного» статуса при флейке без записи (соответствует TESTING_STRATEGY §Запреты).
- **Статус:** CONFIRMED по логам; частота «после починки» — 13/13 PASS (27.11–29.11).

#### CI-05 — Нет таймаутов и сериализации job'ов в `build.yml` (MEDIUM)
- **Где:** `CORE/.github/workflows/build.yml` — ни `timeout-minutes`, ни `concurrency`; `gameplay-benchmark.yml:18` (15 мин) и `routing-profiles.yml:11` (45) — есть.
- **Доказательство:** зависший `host-ipc.ps1`/`dotnet run` упирается в дефолт 360 минут; два пуша одной ветки выполняются параллельно.
- **Риск:** сожжённые runner-минуты, очередь, конфликтующие прогоны на общем стенде (используются фиксированные порты 5080/5087 — см. S-07).
- **Рекомендация:** `timeout-minutes: 20` для job'ов; `concurrency: group: ${{ github.workflow }}-${{ github.ref }}, cancel-in-progress: true` (как в `netdm-branch-check.yml:15-17`); `permissions: contents: read`.
- **Статус:** CONFIRMED.

#### CI-06 — Дрейф версии BYOND между `.tgs.yml` и `dependencies.sh` (MEDIUM)
- **Где:** `MOLOT/.tgs.yml:5-6` → `byond: "516.1687"`; `MOLOT/dependencies.sh:8-9` → `BYOND_MAJOR=516`, `BYOND_MINOR=1688`.
- **Доказательство:** комментарий `.tgs.yml` утверждает, что версия «kept in sync with dependencies.sh by the TGS Test Suite CI job»; такого job в `.github/workflows/` нет (13 файлов, проверено), `ci_suite` версию не сверяет. Локальная машина: 516.1688. Ченджлоги: 1687 — август, 1688 — сентябрь (`html/changelogs/archive/2026-09.yml:1035`).
- **Риск:** TGS будет ставить 1687, а собранный/протестированный мир — на 1688; расхождение поведения DM-компилятора и рантайма.
- **Рекомендация:** исправить `.tgs.yml` на `516.1688`; добавить в `run_linters` дешёвую проверку `.tgs.yml` ↔ `dependencies.sh` (grep/`diff`), либо убрать обещание из комментария.
- **Статус:** CONFIRMED.

#### CI-07 — `.gitlab-ci.yml` — legacy с плавающим образом (LOW)
- **Где:** `MOLOT/.gitlab-ci.yml:1-11` (`image: node:lts`, только MR/master и только при изменениях `tgui/**/*.js|scss`).
- **Доказательство:** репозиторий публикуется/тестируется на GitHub (13 workflows); GitLab-пайплайн дублирует tgui-lint частично и не закреплён ни по Node, ни по yarn.
- **Риск:** невоспроизводимый «второй CI», расхождение правил с GitHub; ложное впечатление покрытия.
- **Рекомендация:** удалить или перенести в `docs/archive/` с пометкой HISTORICAL; если GitLab ещё используется — закрепить `node:24.16.0` и `yarn --immutable`.
- **Статус:** CONFIRMED (использование GitLab не проверялось).

#### CI-08 — Производительность не гейтится и не сравнивается с baseline (MEDIUM)
- **Где:** `CORE/.github/workflows/gameplay-benchmark.yml:3,16` («long manual tests are milestone-only», «no timing gate»); `routing-profiles.yml:2-3` (только dispatch); `CORE/scripts/run-profiles.ps1:60-86` (пишет JSON/CSV без порогов); `CORE/tests/p10-load.ps1:180-204` (assert только на успешность setup/ACK, не на latency); `compare-gameplay.py:2` («correctness, not a performance gate») — 29 assert корректности.
- **Доказательство:** ни один скрипт не сравнивает p95/allocations с сохранённым baseline; `summary.csv` перезаписывается (`run-profiles.ps1:86`). `TestResults`/`benchmarks/results` gitignored (`.gitignore:6,8`). В `status.md` заявлены измерения (Radio A* 2 965,2 µs/route и т.п. — `check-all-*/Smoke-tests.log`), но без порогов и без истории.
- **Риск:** тихие регрессии latency/allocations; числа в доках не воспроизводимы из истории.
- **Рекомендация:** не вводить жёсткие пороги «из головы» (политика), но: (1) хранить `summary.csv`+JSON в артефактах CI и в `docs/netrun/metrics/` с SHA; (2) в `Smoke-tests.log` печатать `alloc/hop` и сравнивать с предыдущим зафиксированным значением с допуском (например ±25% как предупреждение, не fail); (3) после завершения ADR-0008 — отдельный nightly-бенчмарк.
- **Статус:** CONFIRMED (порогов нет); измерения — только в логах.

#### CI-09 — Плавающие версии SDK/действий (LOW)
- **Где:** `build.yml:12,48` (`dotnet-version: '10.0.x'`); `global.json` в CORE отсутствует (локально 10.0.403); `Directory.Build.props` — `net10.0`.
- **Риск:** CI может поднять patch, локально другой; воспроизводимость ниже.
- **Рекомендация:** `global.json` с `rollForward: latestPatch` + `dotnet-version: '10.0.403'` либо явно документировать политику обновления.
- **Статус:** CONFIRMED.

#### CI-10 — Разные поколения actions между репозиториями (LOW)
- **Где:** `CORE/build.yml` — `actions/checkout@v4`, `setup-dotnet@v4`, `upload-artifact@v4`; `MOLOT/netdm-branch-check.yml` — `actions/checkout@v7`; `ci_suite.yml` — `checkout@v7`, `upload-artifact@v7`, `download-artifact@v8`, `cache@v6`.
- **Риск:** если `@v7/@v8` в используемом окружении не существуют/несовместимы, job падает ещё до проверок; нет единого стандарта.
- **Рекомендация:** зафиксировать одну мажорную линейку actions на оба репозитория и проверить первый прогон в GitHub (в сессии недоступно).
- **Статус:** UNVERIFIED (нет доступа к Actions; версии действий не проверялись).

#### CI-11 — Сильные стороны (INFO, чтобы не «ослабить при ремонте»)
- `gen-ipc-contract.ps1 -Check` в CI — защита от устаревших генератов; `check-ipc-contract.ps1` — truth-check 70 операций (лог: `IPC_CONTRACT_PASS operations=70 dm2host=64 host_ops=76 bridges=2`); `host-ipc.ps1` — 701 assert, негативы и фрейминг; `test-byond-bridge.ps1` на Windows — реальный 32-битный ABI-тест; `host-integration.sh` — HTTP/бенчмарк/визуализатор. Всё это не надо трогать без причины.

#### CI-12 — Watchdog-шаг проверяет сам себя (LOW)
- **Где:** `CORE/build.yml:36-41,85-90`: `capture-stalls.ps1 -DurationSeconds 2 -BaseUrl http://127.0.0.1:1 -HostProcessId $PID -SkipTrace`, затем `$manifest.targetProcessId -ne $PID` → throw; `rows.Count -lt 5`.
- **Доказательство:** BaseUrl заведомо мёртв, HostProcessId — PID текущего шага (не Host). Проверяется только, что watchdog пишет CSV и манифест, а не способность мониторить Host.
- **Риск:** шаг создаёт иллюзию проверки наблюдаемости; реальный монитор (`observe-host.ps1` против живого Host) не тестируется.
- **Рекомендация:** переименовать в «watchdog self-test» (честность), либо добавить шаг против живого Host (например после `run-profiles -LaunchHost` — но порт 5080/5087, см. S-07).
- **Статус:** CONFIRMED.

---

## 3. Скрипты и стенды

### 3.1 Инвентарь (`CORE/scripts`, `CORE/tests`)

| Скрипт | Назначение | Группа/вход | Окружение | Длительность | Артефакты/порог | Оценка |
|---|---|---|---|---|---|---|
| `check-all.ps1` | единый раннер 6 групп | `-Only host,tgui,browser,world,load,bridge,all` | .NET; BYOND — для world/bridge; Node/yarn — tgui; Chrome — browser; игра — tgui/world | host ~2–3 мин (Host-IPC 119–153 с), world ~15 мин, all — 17+ мин (историческая цифра) | логи `TestResults/check-all-<ts>/*.log`; exit 1 при FAIL | units: маркер/exit; известные проблемы S-01,S-02,S-04 |
| `check-ipc-contract.ps1` | truth-check DM↔C# операций | `-GameRepository` (опц.), `-Verbose` | pwsh, оба дерева | секунды | `IPC_CONTRACT_PASS operations=…` | сильный; в CI без игры проверяет 1 копию |
| `gen-ipc-contract.ps1` | генерация 3+2 файлов, `-Check` | `-ContractPath`, `-GameRepository`, `-Check` | pwsh | секунды | `IPC_CONTRACT_GEN_OK files=3` | сильный; `-Check` не пишет |
| `test-bluemoon-unit.ps1` | живой DreamDaemon + Host + мост, список тестов | `-BuildDirectory`, `-BridgeDll`, `-TestList`, `-Map`, `-NetworkCameras`, `-TimeoutMinutes 20` | BYOND `dd.exe` hardcoded `Program Files (x86)`; Host DLL; свободный HTTP-порт (probe) | 5–20 мин | `data/logs/netdm-p3-<HHmmss>/unit_tests.json`, `clean_run.lk`, `RESULT … status=` | ключевой, но критерии слабые (S-04) |
| `build-bluemoon-unit-dmb.ps1` | DM-компиляция герметичного DMB из экспорта | `-GameRepository -BuildDirectory -Defines -WithTgui` | BYOND `dm.exe`; короткий путь (MAX_PATH) | ~267 с (BASELINE) | `UNIT_DMB_READY`, требование `0 errors, 0 warnings` | копирует hardcoded список файлов (S-05) |
| `test-byond-world.ps1` | маленький мир `smoke.dme` + мост + Host | `-BridgeDll` | Windows-only, BYOND `dm.exe`/`dd.exe`, мост Win32 | ~секунды–минуты | `NETDM_WORLD_PASS` в `smoke.log`; нет retry (S-08) | хороший быстрый E2E моста; флейк |
| `test-byond-bridge.ps1` | Win32 ABI: реальный `netdm_bridge_test.exe` + x64 Host | `-BridgeBuild`, `-Portable` | VS x86 **или** портативный MinGW; порт 5087 hardcoded | минуты | exit code exe | ценность высокая; порт/сборка (S-13) |
| `repeat-live-suite.ps1` | N повторов живого набора, пересечение падений | `-Rounds 3` | те же, что world | N × 15 мин | «Failed in every round»; exit 1 только при «всегда» (S-09) | полезен для триажа флейков |
| `play-bluemoon.ps1` / `start-bluemoon-stand.ps1` / `stand-status.ps1` | ручной стенд в BYOND-клиенте | `-Map metastation|boxstation|runtime`, `-NetworkCameras` | BYOND, TGUI, мост, экспорт, короткий путь | интерактивно | `netdm-stand-*.log`, HTTP `/api/health` и др. | хороший ручной стенд; не автоматизирован |
| `setup-bluemoon-stand.ps1` | подготовка машины (4 шага) | — | git/dotnet/node/BYOND, скачивание toolchain | первый запуск минуты | проверки версий | честные preflight-проверки, но покрывают не всё (S-07) |
| `capture-stalls.ps1` + `observe-host.ps1` | EventPipe-трейс + независимый watchdog | `-BaseUrl`, `-HostProcessId`, `-SkipTrace` | требует глобальный `dotnet-trace`; Host с `/api/health.processId` | по `-DurationSeconds` | `.nettrace`, `*-external.csv`, манифест | качественная диагностика; CI-версия — самопроверка (CI-12) |
| `run-profiles.ps1` | профили 1k/10k/30k через BenchmarkHost | `-Sizes -Seeds -Routes -ViewportQueries -MoveBatches -LaunchHost` | .NET, порт 5080/5087; BenchmarkHost | до 15 мин на точку | `benchmarks/results/*.json`, `summary.csv` | без порогов/сравнения |
| `audit-bluemoon-maps.ps1` | 24 карты ротации, `map_audit` | `-Maps`, `-OutDirectory` | BYOND, мост, поддержка карт; долго | десятки минут | `TestResults/map-audit/<map>/netdm_map_audit.json` | полезный, но вне CI |
| `test-netdm-scene-browser.ps1` + `netdm-browser-harness.ts` | PixiJS-сцена в headless Chrome | `-ChromePath` hardcoded | Chrome, yarn/esbuild | минуты | `scene-{webgl,canvas}.png`, `HARNESS_OK` | проверяет только «отрисовалось», без pixel-diff; не в CI |
| `test-byond-world-linux.ps1`, `build-bridge-mingw.ps1` | Linux/Docker-варианты | Docker-образы | Docker daemon (сейчас не запущен), сеть | долго | `.so`, логи | вне стенда/CI; не проверялись |
| `compare-gameplay.py` | J/K/L/M/N через HTTP | host log | python3, Host на 5087 | 5×6 с + анализ | `benchmarks/results/gameplay-ci/` | correctness-only; 29 assert; CI есть |
| `tests/host-ipc.ps1` | живой Host по pipe/socket | — | .NET; сокет/pipe | 119–153 с | `NETDM_IPC_PASS`, 701 assert | сильный контрактный тест |
| `tests/host-integration.sh` | HTTP host/benchmark/visualizer | bash | ubuntu, curl, python3 | ~минуты | exit 0 + печать PASS | сильный, но только Linux/CI |
| `tests/p10-load.ps1` | нагрузка P10 | `-Apcs -Seconds -Rates -Rules -Output` | .NET | `-Seconds` × фазы | `NETDM_P10_LOAD_DONE`, опц. JSON | smoke-нагрузка без порогов |
| `tests/NetRun.Tests`, `NetDM.SmokeTests` | консольные харнессы | аргумент-фильтр (NetRun) | .NET | секунды | `All … passed (N assertions)`; exit code | без фреймворка/отчётов; см. T-03 |

### 3.2 Находки

#### S-01 — `check-all -Only world` гарантированно красный; `-Only all` не может быть зелёным (HIGH)
- **Где:** `CORE/scripts/check-all.ps1:104-111`; `MOLOT/code/modules/unit_tests/netdm_observe.dm:2009-2015`.
- **Доказательство:** pass-предикат world: `$rows.Count -gt 0 -and -not ($rows -match ' status=1 ') -and ($out -match 'clean_run.lk: True')`. Тест `door_station` содержит `TEST_ASSERT(length(candidates) >= 4, "The station needs door buttons: [length(candidates)].")` (`netdm_observe.dm:2014`), а штатная сборка группы — `UNIT_TEST_PROFILE_HERMETIC` + `LOWMEMORYMODE` (Runtime Station), где таких кнопок нет (`check-all.ps1:101`; `build-bluemoon-unit-dmb.ps1:6`; `status.md:377`). Документация сама фиксирует «door_station падает всегда» (`status.md:405,532,873,1126-1129`), а «принятое» состояние — 23 из 24.
- **Риск:** двойной: (а) `-Only all` всегда FAIL → люди перестают запускать «всё» / привыкают к красному; (б) нет механизма known-failure → любая попытка «сделать зелёным» провоцирует ослабление теста, что запрещено политикой.
- **Рекомендация:** не трогая сам тест, добавить в `check-all` (и/или в `test-bluemoon-unit.ps1`) явный **allowlist ожидаемых падений** с полями `test`, `reason`, `expires`/`tracking` (например `door_station: needs full-map profile, see NET-004`); проверять, что (1) все ожидаемые падения действительно упали (иначе — fail: allowlist устарел), (2) нет неожиданных. Плюс отдельный «station profile» запуск (`-Map metastation` без LOWMEMORYMODE — как в `audit-bluemoon-maps.ps1`), где `door_station` должен проходить. Allowlist хранить в репозитории (`scripts/known-failures.json`), а не в голове.
- **Статус:** CONFIRMED (код + предикат + документированное ограничение).

#### S-02 — Группа `tgui` в `check-all` проверяет 3 из 11 suite и не покрывает `NetrunView` (MEDIUM)
- **Где:** `CORE/scripts/check-all.ps1:85-93`.
- **Доказательство:** ESLint-список: `NetdmTerminal.tsx, NetdmSpace.tsx, NetdmTopology, CameraConsole.js, NtosMain.js` — нет ни одного `NetrunView*`/`netdm*.test`; jest: `node $yarn jest packages/tgui/interfaces/NetdmTopology` — только 3 suite (`index`, `MapChrome`, `model`). Фактический набор Netdm/Netrun: 11 suite/123 `test()`-вызова на HEAD (подсчёт `git show HEAD:<file>`): `NetdmTopology/{index,MapChrome,model}`, `NetrunView/model`, `netdmNodeTravel`, `netdmPresenceNavigation`, `NetdmScriptIDE`, `NetdmServiceSchema`, `NetdmSpace`, `NetdmTerminal`, `NetrunView.test`. Документация заявляет «11 suites / 124 tests» (`status.md`, хвост §41) и ранее «12/114» (`review-2026-11-26.md:38`).
- **Риск:** регрессия окна NETRUN (7 вкладок, карта, модель) проходит `check-all` зелёной; цифры в доках проверить нечем.
- **Рекомендация:** jest — паттерн `Netdm|Netrun` (или явный список 11 файлов), ESLint — все `interfaces/Netdm*.tsx`/`NetrunView*` (или весь `packages/tgui/interfaces`); печатать число suite/tests и сверять с baseline (S-03).
- **Статус:** CONFIRMED.

#### S-03 — Нет проверки количества тестов/утверждений (MEDIUM)
- **Где:** `CORE/scripts/check-all.ps1:60-63` (только exit code), `CORE/.github/workflows/build.yml:17-20` (только exit code); `CORE/tests/NetRun.Tests/Harness.cs:9-20` (счётчик только печатается), `Program.cs` (финальная строка).
- **Доказательство:** логи `TestResults/check-all-*/NETRUN-domain-tests.log`: 451 (26.11 03:25) → 474 → 479 → 481 → 565 → 574 → 584 (27.11) → **631** (29.11, грязное дерево). Доки фиксируют 584 (CORE `docs/netrun/README.md:21`) и 574 (MOLOT `docs/netrun/README.md:35`). `NetDM.SmokeTests` печатает «All netDM-core smoke tests passed.» без счётчика.
- **Риск:** удаление/отключение тестов невидимо и никак не блокируется; «584 утверждения» в документации не является проверяемым инвариантом.
- **Рекомендация:** в `check-all` и CI проверять regex `All NetRun.Core checks passed \((\d+) assertions\)` и floor-порог (например ≥ текущего baseline из `scripts/test-baseline.json`); при осознанном удалении — обновлять baseline тем же коммитом (аудит-трейл). Для DM — считать `PASS:`/`FAIL:` строки и сверять с ожидаемым числом из списка тестов.
- **Статус:** CONFIRMED.

#### S-04 — Pass-критерий живого набора DM допускает частичный/усечённый набор (MEDIUM)
- **Где:** `CORE/scripts/check-all.ps1:104-111`; `CORE/scripts/test-bluemoon-unit.ps1:78-89`.
- **Доказательство:** набор считается пройденным при `rows.Count > 0`, отсутствии `status=1` и наличии `clean_run.lk`. Нет требования «все N тестов из списка присутствуют и имеют status=0»; `unit_tests.json` содержит только фактически записанные результаты (пишется в конце `RunUnitTests()`; при падении/таймауте мира может остаться старая/частичная картина — каталог лога уникален по времени, но состав проверяется только по `rows.Count>0`). Хорошая новость: неизвестное имя в списке тестов фреймворк помечает FAIL (`unit_test.dm:427-447`), т.е. список не «протекает» молча на опечатках.
- **Риск:** если часть тестов не запустилась (таймаут мира, ранний выход), проверка может остаться зелёной при `rows.Count > 0`; «23 из 24» невозможно отличить от «3 из 24».
- **Рекомендация:** парсить `unit_tests.json`: ожидаемое число = число строк списка с учётом `UNIT_TEST_SKIPPED` (явно перечислять допустимые skip), требовать `status=0` для всех, `status=1` для allowlist; `SKIPPED` без причины — fail. Дублировать проверку в `check-all` и в отчёте.
- **Статус:** CONFIRMED (слабость критерия); фактическое усечение не зафиксировано.

#### S-05 — Стенд собирается из смеси HEAD и рабочего дерева; жёсткие списки файлов (MEDIUM)
- **Где:** `CORE/deploy/bluemoon/Export-Source.ps1:13` (`git archive HEAD`), `:20-55` (hardcoded `observeFiles` + `netdm-source.json`); `CORE/scripts/build-bluemoon-unit-dmb.ps1:17-40` (второй, другой hardcoded список); `CORE/docs/testing-guide.ru.md:24` («если появились новые файлы — удалить build dir»).
- **Доказательство:** экспорт берёт коммит игры, затем поверх копируются 53 файла из worktree; списки в `Export-Source.ps1` и `build-bluemoon-unit-dmb.ps1` **не совпадают** (второй содержит `netrun_adapter.dm`, `netrun_client.dm`, research hooks, `network_space_actor.dm` и др.). Грязное дерево игры (20 M + 1 `??`, в т.ч. неизвестные спискам `tgui/.../PlayerPanel.tsx`) в мир не попадает.
- **Риск:** живой тест проверяет не текущий worktree, а «HEAD + подмножество»; новые файлы молча не попадают в сборку (или ломают её) — ложнозелёный/ложнокрасный; воспроизводимость зависит от ручной дисциплины.
- **Рекомендация:** один канонический манифест файлов (JSON) для export+build, с проверкой: каждый путь существует, sha256 совпал, `commit` в `netdm-source.json` == `git rev-parse HEAD` игры, а для dirty worktree — явный флаг `worktree-overrides` со списком и хэшами; живой прогон должен печатать пару SHA+dirty.
- **Статус:** CONFIRMED.

#### S-06 — Доказательства не версионируются и не выгружаются (MEDIUM)
- **Где:** `CORE/.gitignore:6` (`TestResults/`), `:8` (`benchmarks/results/`); `build.yml` не выгружает `TestResults`; в `status.md`/`review`/`BASELINE.md` — ссылки на `TestResults/...` как на доказательства.
- **Доказательство:** в `CORE/TestResults` 41 каталог `check-all-*`; все — только host-группа. Нет ни одного лога world/tgui/load/bridge/browser. `NETDM_WORLD_PASS` не найден ни в одном файле `TestResults/**` (grep) — только текст `smoke.dm:11` (сам тест) и `BASELINE.md`; `UNIT_DMB_READY` есть только в baseline (25.11) и `TestResults/audit/dmb-build.log`. jest/tsc-артефактов нет нигде.
- **Риск:** после `git clean`/новой машины ни одно утверждение о живых прогонах не воспроизводимо; аудит/ревью не могут проверить «зелёное» независимо.
- **Рекомендация:** (1) писать `TestResults/<group>-<ts>/summary.json` с SHA пары, dirty-флагом, инструментами и результатами; (2) в CI — `upload-artifact` при `if: always()`; (3) в документах ссылаться не на «результат», а на `run-id`/файл артефакта.
- **Статус:** CONFIRMED.

#### S-07 — Жёсткая привязка к окружению и фиксированным портам (MEDIUM)
- **Где:** BYOND-путь hardcoded — `test-byond-world.ps1:3`, `test-bluemoon-unit.ps1:6`, `play-bluemoon.ps1:23`, `start-bluemoon-stand.ps1:31`; Chrome — `test-netdm-scene-browser.ps1:3`; порт 5087 — `test-byond-bridge.ps1:61`, `observe-host.ps1:25`, `capture-stalls.ps1:13`; порт 5080 — `run-profiles.ps1:10`; `dotnet-trace` — `capture-stalls.ps1:37-40`; Docker — `build-bridge-mingw.ps1:30`, `test-byond-world-linux.ps1:10-13`.
- **Доказательство:** `test-bluemoon-unit.ps1:21-22` корректно берёт свободный HTTP-порт, а `test-byond-bridge.ps1` — нет (запускает Host на 5087 и не проверяет занятость; если порт занят — проверяется чужой Host или падение). Ни один скрипт, кроме `setup-bluemoon-stand.ps1`, не делает preflight всех зависимостей.
- **Риск:** параллельные прогоны (как в этой сессии — root-агент и субагенты) конфликтуют; «зелёный» на одной машине не значит «зелёный» на другой; непонятные падения из-за окружения.
- **Рекомендация:** `scripts/Test-Preflight.ps1` (версии, пути, порты, наличие данных) + выбирать свободные порты probe-методом везде, где запускается Host; параметризовать пути (уже частично есть) и записывать их в отчёт.
- **Статус:** CONFIRMED (порты/пути); конфликт в этой сессии — по факту параллельной работы агентов.

#### S-08 — Известный флейк `test-byond-world` без ретрая/карантина (MEDIUM)
- **Где:** `CORE/scripts/test-byond-world.ps1` (одна попытка, `WaitForExit(90000)`, строки 61-68); `check-all.ps1:117-122` (bridge-группа — один вызов).
- **Доказательство:** `status.md:1190-1192`: первый прогон упал на native mailbox overflow/resync (`sent=1046` вместо ~1050), повторный — `NETDM_WORLD_PASS`; это «не регрессия сгенерированного моста, но сценарий остаётся флейки». В `PROGRESS.md` (root, 00:19) зафиксирован прогон 29.11 с `overflow(sent=1066)` PASS.
- **Риск:** блокирующий/неблокирующий флейк без статистики; карантин без записи запрещён политикой, но и ретрай-политики нет.
- **Рекомендация:** обёртка `-Retry 1` (с записью `flaky.json` и причиной) в `check-all`/CI; `repeat-live-suite` — основной инструмент триажа (уже есть); в `KNOWN_ISSUES` — карточка на overflow с гипотезой и планом.
- **Статус:** CONFIRMED по документации; воспроизвести в этой сессии нельзя (тяжёлый/сетевой).

#### S-09 — `repeat-live-suite` не падает при флейке в 2 из 3 раундов (LOW, осознанно)
- **Где:** `CORE/scripts/repeat-live-suite.ps1:30,40-47` (`$always` = тест, падавший в каждом раунде).
- **Доказательство:** exit 1 только если тест упал во всех раундах; иначе «Tests seen failing: …» и exit 0. Это соответствует комментарию (флейк vs дефект), но результат нигде не сохраняется, кроме stdout.
- **Риск:** кратность/история флейков теряется; при переносе в CI легко «принять» флейк.
- **Рекомендация:** писать `flaky.json` (round, test, clean) и прикладывать к отчёту; порог «≥2 из N» сделать настраиваемым и явным.
- **Статус:** CONFIRMED.

#### S-10 — `p10-load` и `run-profiles` не имеют порогов; «load»-группа — smoke (LOW/MEDIUM)
- **Где:** `CORE/tests/p10-load.ps1:180,204` (assert только на успешность setup/ACK), `CORE/scripts/run-profiles.ps1:60-86` (только запись), `check-all.ps1:113-116` (маркер `NETDM_P10_LOAD_DONE`).
- **Риск:** нагрузочная регрессия не заметна; «нагрузка прогнана» в отчётах может означать «команда не упала».
- **Рекомендация:** печатать и сохранять ключевые метрики (p95 stage timing) в JSON; сравнивать с baseline-файлом как warning; не делать жёсткий gate без согласованного SLA.
- **Статус:** CONFIRMED.

#### S-11 — Pass по текстовому маркеру, а не по exit code (LOW)
- **Где:** `CORE/scripts/check-all.ps1:64-79` (`-match 'IPC_CONTRACT_PASS'`, `IPC_CONTRACT_GEN_OK`), `:100-111` (микс маркеров и `$LASTEXITCODE`).
- **Доказательство:** `Invoke-Check` для контрактных проверок игнорирует `$LASTEXITCODE` (для `pwsh -File` он доступен), т.е. скрипт, напечатавший PASS и упавший позже, может быть зачтён как PASS.
- **Риск:** ложнозелёный на частичном сбое.
- **Рекомендация:** предикат = `$LASTEXITCODE -eq 0 -and маркер`; для всех групп.
- **Статус:** CONFIRMED.

#### S-12 — Тяжёлые группы не имеют ни одного записанного прогона (MEDIUM)
- **Где:** `CORE/TestResults/check-all-*` (41 каталог, 25–29.11).
- **Доказательство:** распределение: 37×4 файла, 1×3, 1×5, 2×6 — и во всех только `Host-build`, `Host-IPC`, `NETRUN-domain-tests`, `Smoke-tests` (+`IPC-contract*` в трёх). Ни одного `World*`, `TGUI*`, `Bridge*`, `Load*`, `Browser*`.
- **Риск:** утверждения «`-Only all` прошёл целиком», «23 из 24», «jest 11/124» не подкреплены ни одним сохранённым прогоном; при следующей сессии нет точки отсчёта.
- **Рекомендация:** на контрольных этапах запускать и **архивировать** полный набор хотя бы раз на пару SHA; добавить в `check-all` печать `git rev-parse HEAD`/dirty и сохранять в `summary.json`.
- **Статус:** CONFIRMED.

#### S-13 — `test-byond-bridge.ps1`: зависимость от stale build/порта; вопрос к портативной сборке `netdm_bridge_test.exe` (LOW/UNVERIFIED)
- **Где:** `test-byond-bridge.ps1:54-68` (Host на 5087, `dotnet run --no-build`); `status.md:358` — «Сборка тестового exe падает на гонке `objects.a` в MinGW — на DLL не влияет».
- **Доказательство:** в `TestResults/p3-bridge` `netdm_bridge_test.exe` — 25.11, `netdm_byond.dll` — 27.11 (разные даты, exe старше DLL); CI на Windows собирает через VS (не портативно), поэтому гонка не проявляется, но портативный путь может быть сломан.
- **Риск:** CI проверяет ABI на сборке, которую нельзя воспроизвести портативно; несоответствие версий exe/dll.
- **Рекомендация:** проверять совпадение хэшей/даты DLL и exe в одном каталоге; починить портативную сборку test-exe или явно исключить её из «поддерживаемого» пути; в отчёте хранить sha256 обоих артефактов.
- **Статус:** UNVERIFIED (сборку не запускал).

#### S-14 — Список DM-тестов и документация расходятся; нет проверки полноты набора (MEDIUM → см. T-01)
- **Где:** `CORE/scripts/bluemoon-netdm-tests.txt` (26 строк; в грязном дереве +2 к коммиту: `git diff` показывает добавление `netdm_deferred_delivery` и `netrun_door_slice`); `MOLOT/code/modules/unit_tests/netdm_observe.dm` + `netrun_client_life.dm` — **35** определений `Run()`.
- **Доказательство:** список содержит 25 netDM-типов (26-я строка — `verb_proc_ids` из другого файла); покрыто 25 из 35 определений. 10 тестов не входят в штатный список: `netdm_airlock_panel_actuator`, `netdm_door_dispatch`, `netdm_observe/area_map/map_audit`, `network_console_operators`, `network_entity`, `netdm_service_lane_progress`, `netdm_shell_watch_reconnect`, `netdm_space_actor_default_denied`, `netdm_unified_terminal`, `netdm_workspace_access`. `map_audit` запускается отдельным `audit-bluemoon-maps.ps1`; остальные 9 — нигде. Документация: «20 тестов» (`testing-guide.ru.md:33,64`), «23 из 24» (`status.md:405`), «24» (`MOLOT/docs/netrun/README.md:23`), «набор из 24» — разные числа.
- **Риск:** часть тестов сломана/мертва и об этом не узнать; цифра приёмки не определена.
- **Рекомендация:** зафиксировать единый инвентарь тестов (список + группы прогона + для каких профилей), сверять `Set(Run() types)` с объединением списков и падать при неучтённом тесте; в документации — генерировать числа из инвентаря, а не вручную.
- **Статус:** CONFIRMED.

---

## 4. Тест-стратегия: `docs/TESTING_STRATEGY.md` vs факт

Политика (`NETRUN-REALIZATION/docs/TESTING_STRATEGY.md`, root, вне git — см. D-01) задаёт 5 слоёв (строки 7-12), частоту (14-15) и запреты (17-18). Ниже — сопоставление.

### 4.1 Слои

| Слой (политика) | Что есть фактически | Где | Оценка |
|---|---|---|---|
| Unit/property-based (адресация, маршрутизация, топология, инварианты, очереди, владение) | Консольные харнессы `NetDM.SmokeTests` (2452+1069+750+434+… строк) и `NetRun.Tests` (~20 файлов); seeded-random циклы (5 мест в `Program.cs`, 1 в `ResearchSmokeTests.cs`); concurrency-проверки (parallel immutable reads — `Program.cs:60-61`; concurrent spend — `ResearchSmokeTests.cs:133`; `ConcurrentQueue` для порядка). Property-based/fuzz **нет** | CORE/tests/** | есть база, нет property-тестов и нет стандартной отчётности |
| Contract (ABI, сериализация, версии, ошибки, идентификаторы, совместимость C#/native/DM/TGUI) | `gen-ipc-contract.ps1` (генерация 3+2 файлов), `check-ipc-contract.ps1` (70 операций, 2 копии моста, host-op switch, схемы), `host-ipc.ps1` (701 assert: фрейминг, HMAC/owner, дубликаты, негативы, staging, cursor-негативы), `test-byond-bridge.ps1` (реальный x86 PE → x64 Host) | CORE/scripts, tests | **сильно**; нет матрицы версий протокола (old/new), нет fuzz-сериализации, Linux `.so` не в CI |
| Integration (запросы, подписки, отключения, восстановление, отмена, конкурентность, освобождение) | `host-ipc.ps1` (сессии, реконнект, смена stream, kill -9/graceful), `host-integration.sh` (HTTP, benchmark, визуализатор), `p10-load.ps1` (короткая нагрузка), SmokeTests (жизненный цикл, journal damage, outbox) | CORE/tests | есть; отсутствуют долгие/штормовые сценарии, reconnect-flood, backpressure в CI |
| E2E (реальный мир, права, отказ сети, действия UI) | 35 DM-тестов в реальном DreamDaemon + Host + bridge (ручной `test-bluemoon-unit.ps1`), мир-дым `test-byond-world.ps1`, ручной стенд `play-bluemoon`, headless-браузер сцены (`test-netdm-scene-browser.ps1`) | MOLOT/code/modules/unit_tests + CORE/scripts | реальные E2E есть, но **не автоматизированы/не в CI**; `door_station` — известная дыра; нет BYOND-клиента и нет golden-frame |
| Stress/soak/benchmark | `run-profiles.ps1`, `gameplay-benchmark`, `p10-load`, `capture-stalls`+`observe-host`, диагностика GC/аллокаций в SmokeTests | CORE | инструменты есть, порогов/soak нет; тяжёлые прогоны — manual |

### 4.2 Спецвопросы

- **Property-based/fuzz:** не найдено. Есть seeded-random проверки (детерминированные), ручные негативные кейсы IPC (80 упоминаний reject/denied/invalid/corrupt/timeout/overflow в `host-ipc.ps1`), но нет генеративного fuzzing (случайные байты/фреймы/JSON) и нет shrinking.
- **Негативные сценарии IPC:** сильные — `invalid_json`, `owner_required`, `owner_busy`, `unsupported_protocol`, `sequence_mismatch`, `stream_changed`, oversize frame, bad digest/out-of-order chunk, gap in fact sequence, `forbidden`, `stale_generation`, `invalid_cursor` (принадлежность курсора asker/filter/limit/generation), malformed settlement, `invalid_payload`, `startup rejected` для socket/regular/link, corrupt journal; в C# — journal damage/write fault, backpressure outbox. Это подтверждено кодом `host-ipc.ps1` и логами `Host-IPC.log` (PASS).
- **Конкурентность:** `SmokeTests` — параллельные чтения во время мутаций, concurrent spend, очередь порядка; `host-ipc.ps1` — смена собственника/stream, поздний ACK, reset; `review-2026-11-26.md` фиксирует найденные гонки (C-1..C-5). Нет: стресс-тестов планировщика под нагрузкой в CI, тестов на deadlock/timeout-инварианты с часами, многопоточных фазз-тестов.
- **Golden-frame/визуальные:** нет. `test-netdm-scene-browser.ps1` проверяет только `HARNESS_OK` и делает скриншоты (не сравнивает), jsdom-тесты мокают `TopologyCanvas` (`NetrunView.test.tsx:6-9`), т.е. реальный canvas в юнит-тестах не участвует. Ручная визуальная проверка — по чек-листу `testing-guide.ru.md`.
- **ABI x86:** да, два уровня: (1) сборка проверяет PE machine `0x014C` (`native/byond/build.ps1:281-284`; `build-bridge-mingw.ps1:36-38`); (2) `test-byond-bridge.ps1` запускает 32-битный `netdm_bridge_test.exe` с живым x64 Host; в CI — только Windows job (`build.yml:66-68`). Нет: проверки экспортов/орфографии ABI на Linux `.so`, нет теста «DLL загружается именно 32-битным DreamDaemon» в CI (это делает `test-byond-world` локально).
- **UI на больших данных:** частично — тесты используют `limit: 1024` и счётчики 1000 (`NetdmSpace.test.tsx:105,371`; `NetdmTerminal.test.tsx:12`), но нет тестов плотной карты (тысячи узлов/рёбер), нет перф-бюджета ре-рендера/канваса; `scene.ts` рисует Pixi-графику без теста на N узлов. Требование «плотные сети» (`PROMPTS.md`/UI) не покрыто автоматически.

### 4.3 Утверждения `status.md` / `review` → артефакты

| Утверждение | Источник | Артефакт в репозитории | Вердикт |
|---|---|---|---|
| build 0 предупреждений/0 ошибок | status.md §1, §41 | `TestResults/check-all-*/Host-build.log` (Build succeeded, 0/0) — 41 шт. | **подтверждено** логом |
| `NetRun.Tests` 584 | CORE `docs/netrun/README.md:21`, status tail | `NETRUN-domain-tests.log` 27.11: 584; 29.11: 631 | подтверждено на 27.11; **устарело** для текущего дерева |
| SmokeTests PASS | status.md | `Smoke-tests.log` (41 прогонов, 1 FAIL 26.11 00:20) | подтверждено |
| `NETDM_IPC_PASS` | status.md, README | `Host-IPC.log` 31 PASS/9 FAIL (до 27.11); 27.11, 29.11 PASS | подтверждено; флейк историчен |
| `IPC_CONTRACT_GEN_OK files=3`; `IPC_CONTRACT_PASS operations=71/70` | status.md §41, review:185 | `IPC-contract*.log` 26.11, 27.11, 29.11 | подтверждено |
| герметичная DM-сборка 0/0, `UNIT_DMB_READY` | status.md §17, §41 | `TestResults/baseline/08-dm-unit-build.log` (25.11), `TestResults/audit/dmb-build.log` | подтверждено на 25.11; свежих артефактов нет |
| `NETDM_WORLD_PASS` (мост в живом DreamDaemon) | status.md §17, review:35,140 | **нет ни одного лога** (`grep NETDM_WORLD_PASS TestResults/**` → только `tests/byond-world/smoke.dm` и BASELINE.md) | **не подтверждено** |
| «23 из 24 PASS, door_station» | status.md:528,652,702,745,1126; MOLOT README:23 | нет `unit_tests.json`/лога за 26–27.11; в `MOLOT/data/logs/**` только старые прогоны 23–24.11 (3–5 тестов, 4 FAIL в `netdm-codex-unified-102413`) | **не подтверждено**; числа в доках расходятся (20/23/24) |
| jest `11 suites / 124 tests`, tsc exit 0 | status.md tail; review:38,143 (12/114, 11/110) | нет ни tsc-, ни jest-логов | **не подтверждено**; статический счёт на HEAD = 11 suite / 123 `test()` |
| «`-Only all` прошёл целиком: 13 проверок, ~17 мин» (14.11) | testing-guide.ru.md:40 | нет лога; сегодня 6 групп/17 проверок, world гарантированно красный | **устарело** |
| «первые CI-прогоны» (L8-4) | status.md:562,989,1051; review | нет логов Actions; в workspace упоминаний run-id нет | **не подтверждено** |

### 4.4 Находки

#### T-01 — Каталог DM-тестов ≠ исполняемый набор; 10 тестов вне автоматизации (MEDIUM)
См. S-14. Дополнительно: профили игры делают зелёный прогон netDM-тестов невозможным без спецсборки: `requires_full_map` ни у одного netDM-теста не выставлен (проверено grep — 0 совпадений), поэтому hermetic-профиль их запускает (и `door_station` падает), а full-map — **исключает все** (фильтр `unit_test.dm:505-514`: `include_test = initial(requires_full_map)`). Значит штатные профили `ci_suite` не могут дать чистый netDM-прогон; зелёный путь — только ручная station-сборка без LOWMEMORYMODE (`testing-guide:103-131`, `audit-bluemoon-maps.ps1`).
**Рекомендация:** (1) классифицировать netDM-тесты: `requires_full_map = TRUE` для станционных (`door_station`, `messenger_authoritative`, `radio_uplink`, `network_cameras`? — проверить каждому, нужен ли станционный payload), hermetic-safe — оставить; (2) затем включить оба профиля в CI игры на ветку интеграции (после зелёного — сетевой контракт `das`); (3) единый инвентарь тестов (S-14).
**Статус:** CONFIRMED (код профилей + отсутствие флагов).

#### T-02 — Нет тестов версии/совместимости IPC и DM-моста (MEDIUM)
`contracts/ipc-1.1.json` и `IpcContract.g.cs` генерируются, но нет теста «старый клиент/новый хост» и «версия протокола/схемы отклонена». В `host-ipc.ps1:132` есть только `unsupported_protocol`; в C# `unsupported_schema` для major (`host-ipc:306`). Нет матрицы minor/major, нет теста согласования `protocolMinor` на обе стороны, нет проверки, что сгенерированные DM/C# файлы совместимы по полям (проверяется только наличие/имена операций).
**Рекомендация:** добавить contract-compat тест: сгенерировать golden-набор «старых» операций (v1.0) и проверить, что хост принимает/отклоняет по политике; хранить `contracts/CHANGELOG` с датами и версиями.
**Статус:** UNVERIFIED (не проверял C#-код целиком; вывод из скриптов проверки).

#### T-03 — Харнессы без отчётности: нет TRX/JUnit, нет per-test time/retry/coverage (LOW/MEDIUM)
Осознанное решение ADR-0004 (`docs/netrun/adr/README.md:42-51`: без `.sln` и фреймворка). Последствия: нельзя приложить машиночитаемый отчёт к CI, нет per-test плавающей статистики, нет coverage. Счёт assertion печатается, но не проверяется (S-03).
**Рекомендация:** не вводить фреймворк ради фреймворка, но добавить дешёвый JUnit-XML-экспорт из существующего харнесса (одна функция на `Check`/`Section`), чтобы GitHub показывал упавшие тесты; опционально — `coverlet`/`dotnet-coverage` в отдельном необязательном job.
**Статус:** CONFIRMED (решение задокументировано).

---

## 5. Документация

### 5.1 Соответствие `DOCUMENTATION_POLICY`

Политика (root `docs/DOCUMENTATION_POLICY.md`, вне git): статусы ACTIVE/PROPOSED/UNVERIFIED/SUPERSEDED/HISTORICAL + область/дата/проверенные SHA (строка 4); архивирование и объединение (8); канон `docs/netrun/` в ядре, копия в игре синхронизируется (10); не перезаписывать журналы шаблонами (10).

| Пункт политики | Факт | Вердикт |
|---|---|---|
| Статусы/дата/SHA у существенных документов | есть только у ADR (`*Статус:* принято …`) и части старых (network-space-design, archive); у `status.md`, `architecture.md`, `migration-matrix.md`, `legacy-removal.md`, `roadmap.md`, `t0-audit.md`, `review-2026-11-26.md`, `docs/architecture.md`, `docs/integration-contracts.ru.md` — нет | **нарушено** |
| Актуальное — ACTIVE, история — HISTORICAL/archive | `docs/archive/` содержит P0–P13 (306+259+13+14 КБ), но `review-2026-11-26.md` (27,8 КБ), `t0-audit.md` (21,4 КБ), `integration-contracts.ru.md` (169 КБ), `docs/architecture.md` (43,9 КБ) — активные по расположению, исторические по содержанию | **нарушено** |
| Не дублировать | три «архитектуры» (root policy `ARCHITECTURE.md` 2,4 КБ; `CORE/docs/netrun/architecture.md` 10 КБ; `CORE/docs/architecture.md` 43,9 КБ) и два roadmap/registry; плюс 3 копии policy-набора (root `NETRUN-REALIZATION/docs` вне git, `CORE/docs/netrun/policy`, `MOLOT/docs/netrun/policy`) без проверки синхронизации | **нарушено** |
| Канон в ядре, копия в игре | `MOLOT/docs/netrun/` = только `README.md` (49 строк) + policy-копия; канонические документы в игру не синхронизированы. README сам называет канон в ядре — т.е. это index, а не копия | **частично** (осознанно, но политика требует «копия синхронизируется»; для агента в игре чтение возможно только через второй checkout) |
| `CURRENT_STATE` ≤100 строк / `HANDOFF` ≤80 (CONTEXT_POLICY:2) | на момент чтения: CURRENT_STATE 38 строк (после заполнения в 00:20), HANDOFF 10 строк (шаблон) | **лимиты соблюдены**; HANDOFF не заполнен |
| Не перезаписывать журналы шаблонами | v3-кит пришёл с шаблонами; факт не был перенесён до 00:20 (см. D-01) | **нарушено установкой** |
| Ссылки/инструкции запуска актуальны | 5 битых relative-ссылок в CORE; game README ссылается на `ADR-0001…0009` (фактически 0007–0010 + inline 0001–0006 в `adr/README.md`); числа 20/24/574/584/124 устарели; `README.md:5-7` противоречит §M24 | **нарушено** |

### 5.2 Установленный v3-кит: фактическое состояние (на 29.11, ~00:15–00:25)

| Компонент | Состояние | Комментарий |
|---|---|---|
| `NETRUN-REALIZATION/README.md`, `PROMPTS.md` | на месте (28.11 08:31), вне git | источник установки; после копирования остаётся третьим экземпляром |
| `CORE/AGENTS.md`, `MOLOT/AGENTS.md` | на месте, **untracked** (`git ls-files` пусто) | правила не попадут в клон/CI; git status показывает `?? AGENTS.md` |
| `CORE/docs/agent/` | созданы 29.11 00:02 (untracked): `AUDIT_REGISTRY` — шаблон; `CURRENT_STATE` заполнен в 00:20; `DECISIONS` заполнен D-001…D-005 (00:2x); `PROGRESS` заполнен; `HANDOFF`, `KNOWN_ISSUES`, `REVIEW_QUEUE`, `TASK_QUEUE`, `tasks/*` — шаблоны/стартовые | `PROGRESS` ссылается на K-01/K-02 и `review/ARCH_REVIEW_PACKET.md`, которых нет — висячие ссылки на момент аудита |
| `MOLOT/docs/agent/` | `DECISIONS/KNOWN_ISSUES/PROGRESS` — все три шаблоны 28.11 08:31 | локальные журналы игры пустые; при этом в игре сделаны правки |
| `CORE/docs/netrun/policy/`, `MOLOT/docs/netrun/policy/` | созданы 29.11 00:15:58, 14+14 файлов, хэши совпадают (проверено), **untracked** | D-001 выбрал подкаталог из-за конфликта имён Windows (`ARCHITECTURE.md` vs `architecture.md`, `ROADMAP.md` vs `roadmap.md`); README-индексы обоих репозиториев обновлены |
| Ссылки в AGENTS на политики | `docs/netrun/TESTING_STRATEGY.md`, `DOCUMENTATION_POLICY.md`, `LEGACY_AUDIT.md`, `MULTI_AGENT_POLICY.md`, `ROLES.md`, `ESCALATION_POLICY.md`, `CONTEXT_POLICY.md` | файлы лежат в `docs/netrun/policy/` → пути **битые**; ни один агент по инструкции их не найдёт. Нужно поправить AGENTS (и/или README v3 «Установка» п.3) |
| Инструкция установки v3 README | «содержимое общей docs/ скопируй в docs/netrun/ обоих проектов» | на Windows копирование в корень `docs/netrun/` **затёрло бы** `architecture.md`/`roadmap.md` (регистронезависимая ФС) — дефект кита, обнаружен при установке (D-001); в README/PROMPTS не исправлен |
| Корневой `NETRUN-REALIZATION/docs/` | 14 файлов, вне git, LastWrite 28.11 08:31 | после установки policy-копий остаётся лишним третьим экземпляром; нет `VERSION`/`kit.json` |

### 5.3 Находки

#### D-01 — v3-кит не отражал факт; канонические журналы не версионируются (HIGH на момент установки, частично исправлено в ходе аудита)
- **Где:** `CORE/docs/agent/*` (созданы 29.11 00:02, mtime 28.11 08:31), `MOLOT/docs/agent/*`, `*AGENTS.md` (untracked), `CORE/docs/netrun/policy/`, `MOLOT/docs/netrun/policy/`.
- **Доказательство:** до 00:20 `CURRENT_STATE` был «UNVERIFIED, путь/ветка/SHA уточнить, Baseline неизвестен»; `AUDIT_REGISTRY`/`KNOWN_ISSUES`/`HANDOFF`/`REVIEW_QUEUE` — незаполненные шаблоны; при этом в репозиториях 28 M + 20 M незакоммиченных изменений и развитый код. `git ls-files AGENTS.md docs/agent` — пусто в обоих репозиториях.
- **Риск:** (1) клон/CI/другой checkout не содержит ни правил, ни очереди, ни состояния; (2) агент, следующий AGENTS, ищет политики по неверным путям; (3) PROGRESS ссылается на несуществующие K-01/K-02 и архив ревью; (4) каноническое состояние существует только на одной машине, вне git — любой `git clean -fd`/другой checkout его теряет; это прямо противоречит MULTI_AGENT_POLICY (канон в `netDM-core/docs/agent/`).
- **Рекомендация:** (1) закоммитить AGENTS.md, docs/agent/*, docs/netrun/policy/* (с согласия владельца на commit/push — README v3: «не публикуй без разрешения»; как минимум добавить в индекс/ветку аудита); (2) исправить пути в AGENTS: `docs/netrun/policy/TESTING_STRATEGY.md` и т.д. (или переименовать каталог policy в `docs/netrun/rules/` и обновить индекс); (3) заполнить HANDOFF/KNOWN_ISSUES/AUDIT_REGISTRY/TASK_QUEUE реальными данными (K-01/K-02 обязаны существовать как карточки); (4) в game — заполнить локальные журналы; (5) добавить CI-проверку, что канонические файлы существуют и копии политик совпадают.
- **Статус:** CONFIRMED; в ходе аудита частично исправлено (CURRENT_STATE/PROGRESS/DECISIONS заполнены root-агентом, policy-копии установлены), но untracked-статус и битые пути AGENTS остались.

#### D-02 — Гигантские журналы без статуса и без архивного плана (MEDIUM)
- **Где:** `CORE/docs/netrun/status.md` — 153,0 КБ / 1222 строки; `CORE/docs/integration-contracts.ru.md` — 169,0 КБ / 608 строк; `CORE/docs/architecture.md` — 43,9 КБ / 825 строк; `CORE/docs/testing-guide.ru.md` — 33,3 КБ / 476 строк; `CORE/docs/netrun/review-2026-11-26.md` — 27,8 КБ / 248; `CORE/docs/netrun/t0-audit.md` — 21,4 КБ / 174; `CORE/docs/archive/implementation-status.ru.md` — 306,2 КБ; `archive/integration-design.ru.md` — 258,9 КБ.
- **Доказательство:** `status.md:1-5` — «Обновлено 25.11.2026», при этом §41 — «27.11.2026», а §32–§40 — «26.11.2026»; нумерация разделов перемешана (22 → 19m → 25 → 25a → 25b → 28 → 29 → 26 → 27 → 20 → 21 → 23 → 24 → 30…41). Документ одновременно и handoff, и журнал, и техническая спецификация: содержит и «что сделано», и «что не сделано», и «передачу состояния». `integration-contracts.ru.md` — «Целевые требования, не описание текущего ABI» (из шапки), но лежит в корне `docs/` (не в archive) и не помечен HISTORICAL, хотя `contracts/ipc-1.1.json` + `contracts/README.md` — действующий контракт.
- **Риск:** новый агент/ревьюер вынужден читать 153 КБ, чтобы понять состояние (CONTEXT_POLICY прямо против этого); противоречивые числа (584/574/631) рождаются именно в таких журналах; невозможно понять, что АКТУАЛЬНО.
- **Рекомендация (план переноса, не «уменьшить»):**
  1. Создать `CORE/docs/netrun/status.md` заново как **ACTIVE-указатель ≤100 строк**: пара SHA, dirty, текущий этап, ссылка на `docs/agent/CURRENT_STATE.md`/`HANDOFF.md`, «последние проверки» с путями артефактов, «что осталось».
  2. Историю §1–§41 перенести в `CORE/docs/archive/netrun-status-2026-11.md` с шапкой `HISTORICAL — хронология 25–27.11.2026, SHA 5ad00f3/a851d20` и обратной ссылкой; битые/устаревшие цифры пометить «на момент записи».
  3. `integration-contracts.ru.md` → `CORE/docs/archive/integration-contracts-2026-11.ru.md` (HISTORICAL), а действующую точку входа заменить ссылкой на `contracts/README.md` и `docs/netrun/architecture.md`.
  4. `CORE/docs/architecture.md` (v2, 825 строк) → `docs/archive/architecture-v2-2026-11.md` (HISTORICAL) либо удалить после переноса актуальных инвариантов в `docs/netrun/architecture.md` (по LEGACY_AUDIT).
  5. `testing-guide.ru.md` оставить ACTIVE, но переписать разделы 2–4 под текущий `check-all` (6 групп, 26-строчный список, обязательные allowlist) и убрать/пометить «14.11.2026: 13 проверок».
  6. `t0-audit.md`/`review-2026-11-26.md` — статус **HISTORICAL** (не переписывать факты), перенести в `docs/archive/netrun/` и сослаться из нового `status.md`; в шапке — пара SHA.
  7. Проверку ссылок/статусов автоматизировать (D-03).
- **Статус:** CONFIRMED.

#### D-03 — Документация не проверяется ни в CI, ни скриптами; битые ссылки (MEDIUM)
- **Где/доказательство:** 5 битых relative-ссылок в CORE (проверено скриптом, `Test-Path`): `docs/netrun/adr/0007-legacy-removal.md → legacy-removal.md`; `docs/netrun/adr/0008-benchmarks-outside-host.md → legacy-removal.md`, `→ status.md`; `docs/netrun/adr/README.md → status.md`; `docs/integration-contracts.ru.md → ../archive/integration-design.ru.md` (файл в `docs/archive/`, а `..` из `docs/` ведёт в корень). В MOLOT/docs битых relative-ссылок 0, но README ссылается на пути второго checkout текстом.
- **Риск:** агент идёт по ссылке и не находит документ; политика «ссылки актуальны» не обеспечена.
- **Рекомендация:** `scripts/check-docs.ps1` (pwsh, без внешних пакетов): (1) все relative-ссылки в `*.md` разрешаются (тот же алгоритм, что использован в этом аудите); (2) файлы-политики в `docs/netrun/policy/` хэш-идентичны в обоих репозиториях; (3) у документов из реестра есть строка статуса/даты; (4) `CURRENT_STATE` ≤100, `HANDOFF` ≤80 строк; (5) запрет «шаблонных» маркеров (`Заполняется при первом запуске`, `Не заполнено: требуется исследование`) в committed состоянии. Подключить в `run_linters`/`build.yml` (ubuntu, ~1 с) — это дешевле любого DM-прогона.
- **Статус:** CONFIRMED.

#### D-04 — README ядра противоречит фактическому состоянию и дублирует журнал (MEDIUM)
- **Где:** `CORE/README.md` — 1606 строк / 81,2 КБ, без статуса/даты/SHA в шапке; строка 5-7: «BYOND integration, production IPC hardening and performance SLO validation are **not implemented yet**»; при этом §M24 (строка 1043+) описывает реализованный Win32-мост, есть `docs/byond-bridge.md`, DM-адаптер, CI-артефакт DLL; строка 165: «On Windows, the new CI build also compiles and executes the core smoke tests» (верно); строка 21 — «All automated checks: `check-all -Only all`» (сегодня гарантированно красный, S-01).
- **Доказательство:** противоречие внутри одного файла; статус «prototype/developer preview» не отражает ни DM-слой, ни NETRUN-домен.
- **Риск:** внешний читатель/владелец получает неверную картину зрелости; `-Only all` ведёт к красному.
- **Рекомендация:** шапку переписать: статус, дата, пара SHA, ссылка на `docs/netrun/status.md` (после D-02) и `docs/testing-guide.ru.md`; исторические разделы M0–M24 перенести в `docs/archive/readme-research-log.md` (или `docs/research/`), оставив в README обзор + текущие команды; заменить `-Only all` на рабочие команды (host / world с allowlist).
- **Статус:** CONFIRMED.

#### D-05 — STALE-документы «как актуальные» и устаревшие числа (MEDIUM)
- **Где:** `CORE/docs/testing-guide.ru.md:5,33,40,64` («Состояние на 14.11.2026», «20 тестов», «13 проверок, 17 минут», «20 тестов из bluemoon-netdm-tests.txt»); `CORE/docs/netrun/README.md:11` (ADR-0001…0006, 0007-0009 — нет 0010), `:21` (584); `MOLOT/docs/netrun/README.md:12` (ADR-0001…0009), `:23` (24 теста / 23 из 24), `:35` (574); `CORE/docs/netrun/review-2026-11-26.md:38` (12 suites/114), `:143` (11/110), `:32` (567).
- **Доказательство:** фактический список — 26 строк, 35 определений; jest на HEAD — 11 suite/123 `test()`; assertion count 631 на 29.11; ADR-0010 существует (`docs/netrun/adr/0010-runtime-content-boundary.md`).
- **Риск:** «числа-обещания» расходятся; приёмка по таким числам невозможна.
- **Рекомендация:** числа генерировать из машинных источников: assertion count — из baseline-файла (S-03), jest suites/tests — из отчёта CI (S-02), DM-тесты — из инвентаря (S-14). В документах — только «N на паре SHA X/Y», а не «N вообще».
- **Статус:** CONFIRMED.

#### D-06 — `PROGRESS`/`CURRENT_STATE` ссылаются на отсутствующие записи (LOW, in-flight)
- **Где:** `CORE/docs/agent/PROGRESS.md` (заполнен 00:19–00:25) упоминает «KNOWN_ISSUES K-01», «K-02», `docs/agent/audit/NET-001-*.md`, `review/ARCH_REVIEW_PACKET.md`; `CURRENT_STATE.md` — «см. KNOWN_ISSUES K-01».
- **Доказательство:** на момент чтения `KNOWN_ISSUES.md` — шаблон (0 записей); в `docs/agent/audit/` только `NET-003-content.md`; каталога `docs/agent/review/` нет.
- **Риск:** висячие ссылки в канонических журналах; агент не находит запись дефекта.
- **Рекомендация:** заполнить K-01/K-02 (или убрать ссылки), создать `review/` при первом пакете; добавить в `check-docs.ps1` проверку внутренних ссылок и идентификаторов.
- **Статус:** CONFIRMED (in-flight; вероятно исправляется root-агентом).

#### D-07 — Дубли политик/архитектур и отсутствие машины синхронизации (MEDIUM)
- **Где/доказательство:** три копии policy-набора (root `NETRUN-REALIZATION/docs` вне git; `CORE/docs/netrun/policy`; `MOLOT/docs/netrun/policy` — хэши равны на момент проверки); три «архитектуры»: root `docs/ARCHITECTURE.md` (18 строк, целевая), `CORE/docs/netrun/architecture.md` (108 строк), `CORE/docs/architecture.md` (825 строк, v2); два «registry» (root `docs/CONTENT_REGISTRY.md` и…); `docs/netrun/ROADMAP` vs `docs/netrun/roadmap.md` (root policy-копия vs рабочий roadmap).
- **Риск:** после любой правки политики копии разъедутся (первые же правки уже внесены в CORE, но не проверены автоматически); агент может прочитать устаревшую копию.
- **Рекомендация:** (1) канон — `CORE/docs/netrun/policy/`; копию в MOLOT синхронизировать скриптом `scripts/sync-policies.ps1` + `check-docs.ps1` (hash); (2) root `NETRUN-REALIZATION/README.md|PROMPTS.md|docs/` — перенести в `CORE/tools/agent-kit/v3/` с `VERSION` и инструкцией, либо архивировать после завершения установки; (3) `CORE/docs/architecture.md` — в archive (D-02).
- **Статус:** CONFIRMED.

#### D-08 — `docs/netrun` игры: индекс без копий (LOW/MEDIUM, осознанно)
- **Где:** `MOLOT/docs/netrun/README.md` (49 строк) — прямо пишет, что канон в ядре; остальные документы `docs/netrun/` в игре отсутствуют.
- **Анализ:** это соответствует духу политики («канон в ядре»), но не букве («копия синхронизируется»). Плюс: агент в игре обязан найти второй checkout (AGENTS это требует), что подтверждено `CURRENT_STATE` (пути обоих checkout).
- **Риск:** при работе только в game-контексте (CI игры, внешний контрибьютор) нет доступа к архитектуре/тестам; ссылки `netDM-core/docs/netrun/...` в README — текст, не ссылки.
- **Рекомендация:** либо официально закрепить в DOCUMENTATION_POLICY «в игре только индекс + policy-копия», либо синхронизировать read-only копию (архив/`docs/netrun/canon/`) скриптом в CI. Не дублировать вручную.
- **Статус:** CONFIRMED (архитектурное решение за владельцем).

---

## 6. Инструментальная среда

### 6.1 Версии (факт, 29.11.2026)

| Инструмент | Версия/путь | Проверено |
|---|---|---|
| Windows / pwsh | Windows 10.0.19045; PowerShell 7.7.0 | да (`$PSVersionTable`) |
| .NET SDK | 10.0.403 (также 8.0.127, 8.0.421); `TargetFramework net10.0`; `TreatWarningsAsErrors=true`; `global.json` нет | да |
| Node | v24.16.0 (совпадает с `dependencies.sh`); yarn-pinned `tgui/.yarn/releases/yarn-4.18.1.cjs` | да |
| BYOND | DreamMaker 516.1688 (`dm.exe` 22.09.2026); `dmd.exe/dd.exe` на месте; `Program Files (x86)\BYOND\bin` | да |
| CMake | 4.4.2 системный; портативный 4.4.5 в `native/byond/toolchain/cmake` | да |
| MinGW | `winlibs i686-posix-dwarf-gcc-16.2.0-mingw-w64msvcrt-14.0.0-r2`, SHA-256 закреплён (`native/byond/build.ps1:49-57`), собран и работает (`TestResults/p3-bridge/netdm_byond.dll`, 747 890 Б; `native/byond/build/netdm_byond.dll`) | да |
| Docker | CLI 29.9.2 (`DockerDesktop\resources\bin\docker.exe`); daemon, по BASELINE 25.11, не запущен (сейчас не проверял) | частично |
| dotnet-trace | установлен (`%USERPROFILE%\.dotnet\tools\dotnet-trace.exe`) | да |
| Chrome | `C:\Program Files\Google\Chrome\Application\chrome.exe` есть (нужен `browser`-группе) | да |
| Git | 2.45.1.windows.1 | да |

### 6.2 Toolchain / офлайн-готовность

- `CORE/native/byond/toolchain/` — 1379 МБ: `mingw32/` (gcc 16.2.0), `cmake/` (4.4.5), `downloads/` (`winlibs-…zip` 280 МБ, `cmake-4.4.5-…zip` 54 МБ с SHA-256). Скрипт `build.ps1` умеет `-Offline` и требует совпадения SHA-256 (`build.ps1:65-93,119-133`) — **хорошая воспроизводимость**; каталоги в `.gitignore`.
- NuGet: 341 пакет / 4,1 ГБ в `%USERPROFILE%\.nuget\packages` — restore/buid офлайн вероятен.
- Yarn: `tgui/.yarn/cache` — 87,5 МБ, но **не отслеживается git** и игнорируется (`tgui/.gitignore:8: /.yarn/*`), `tgui/node_modules` отсутствует; `.yarnrc.yml` с `enableGlobalCache:false`, `cacheFolder:.yarn/cache`, `enableScripts:false`. Значит `yarn install` на чистом клоне/CI требует сети (локально кэш есть, офлайн-установка возможна лишь на этой машине).
- DM/мир: `TestResults/p3-bridge/netdm_byond.dll` и `netdm_bridge_test.exe` есть; **отсутствует** `TestResults/p1/game-src` (экспорт игры) — world-группа и `play-bluemoon` требуют предварительного `setup-bluemoon-stand.ps1`/`Export-Source.ps1` (~777 МБ/21k файлов, ~24 с; старый экспорт лежит в `MOLOT/tmp/baseline/game-src` 1,37 ГБ).
- Кэш NanoMap-рендерера: `data/nanomaps.stamp` + 45 PNG `icons/_nanomaps` в checkout → локальные сборки игры без сети; в чистом CI файлов нет → `dm-test-build` (не-LOWMEMORY профиль) тянет рендерер SpacemanDMM `suite-1.11-P` из GitHub (`tools/nanomaps/renderer.cjs:8,78-145`) — **скрытая сетевая зависимость** компиляционного CI-джоба игры.
- Диск: `CORE/TestResults` 1,39 ГБ (в т.ч. полная копия игры `TestResults/audit/dmb`), `MOLOT/tmp` 1,37 ГБ, `MOLOT/data/logs` 73,3 МБ, `MOLOT/.git` 3,75 ГБ — артефакты не чистятся (не `.git`, но в рабочей копии).

### 6.3 Находки

#### E-01 — Дрейф BYOND-пина `.tgs.yml` (см. CI-06) (MEDIUM)

#### E-02 — Тяжёлые локальные артефакты вне учёта (LOW)
- **Где/доказательство:** `CORE/TestResults` 1,39 ГБ (41 check-all + baseline + копия игры `audit/dmb` 21k файлов), `MOLOT/tmp` 1,37 ГБ, `MOLOT/data/logs` 73 МБ, `MOLOT` корень — десятки `.dme/.rsc/.dmb/*.log` (сотни МБ; gitignored корректно: `*.dmb`, `*.rsc`, `*.log`). `TestResults/audit/dmb` не упоминается ни одним скриптом — «бесхозная» копия.
- **Риск:** место на диске, риск случайно тестировать старую копию (например, `audit/dmb` как BuildDirectory).
- **Рекомендация:** зафиксировать владельца/срок жизни `TestResults`, добавить `scripts/Clear-Artifacts.ps1` (с `-WhatIf`, не в CI), перенести `audit/dmb` в `MOLOT/tmp/` или удалить; в отчётах всегда печатать абсолютный BuildDirectory.
- **Статус:** CONFIRMED.

#### E-03 — `dm.exe --version` не является поддерживаемым флагом (LOW, документация/инструменты)
- **Доказательство:** вывод: `DM compiler version 516.1688`, затем `--version does not exist.`, затем `--version.dmb - 0 errors, 0 warnings` — компилятор трактует аргумент как файл. Для фиксации версии в скриптах/доках лучше использовать файловую версию `dm.exe` (22.09.2026 = 516.1688) или вывод DreamMaker; документация (`testing-guide`) требует «BYOND 516», но единого места с точной версией в репозитории нет.
- **Рекомендация:** в `setup-bluemoon-stand.ps1`/preflight проверять точную версию через `byond.exe`/`dd.exe` или `Get-Item dm.exe` + `dependencies.sh`; не полагаться на `--version`.
- **Статус:** CONFIRMED (безвредно: файлов не создано).

#### E-04 — Скрытые сетевые зависимости в «локальных» проверках (MEDIUM)
- NanoMap-рендерер при чистых `icons/_nanomaps`/`data` (CI-компиляция `dm-test-build` профиля `all` в `netdm-branch-check`) требует скачивания `SpacemanDMM-Para` (`tools/nanomaps/renderer.cjs:78-84,133-140`, версия/бинарник закреплены, но сеть нужна). `yarn install` на чистом клоне требует сети: `tgui/.yarn/cache` (87,5 МБ) **untracked/gitignored** (`tgui/.gitignore:8`). `native/byond/build.ps1` без `-Offline` тянет toolchain (локально кэш есть; в CI — скачивание).
- **Риск:** «офлайн-стенд» на самом деле требует сети для чистой машины/CI; первый прогон на новом раннере может падать по сети.
- **Рекомендация:** в `setup-bluemoon-stand.ps1` явно перечислять сетевые шаги и предусмотреть `-Offline` (уже есть у build.ps1); в CI — кэшировать `data/nanomaps.stamp`/рендерер/toolchain (частично уже есть кэш BYOND/yarn); в доке — раздел «офлайн-подготовка».
- **Статус:** CONFIRMED (по коду; сетевые прогоны не выполнялись).

---

## 7. Что не проверено (и почему)

1. **GitHub Actions на практике** — нет доступа/логов; все выводы по CI статические. Не проверены: доступность `actions/*@v7/@v8`, VS C++ на `windows-latest`, поведение NanoMaps в CI, длительности.
2. **Тяжёлые прогоны** — `check-all -Only world/load/bridge/browser/all`, полный живой набор, `repeat-live-suite`, `test-byond-world` (включая флейк overflow), `test-byond-bridge`, сборка DM/моста, `audit-bluemoon-maps`.
3. **`dotnet build/run`, `tsc`, `jest`** — запрещены/заняты корневым агентом; числа assertion/jest взяты из логов/статического подсчёта.
4. **Фактическое содержимое GitHub-веток/удалённых origin** — не смотрел (offline).
5. **`.tgs.yml`/`.gitlab-ci.yml` реально не исполнялись**; TGS/GitLab окружение неизвестно.
6. **`native/byond/build.ps1` портативная сборка test-exe** — известная гонка `objects.a` (status.md:358) не воспроизводилась; S-13 = UNVERIFIED.
7. **`TestResults/audit/dmb` и старые `MOLOT/data/logs`** — читал частично; они относятся к 23–25.11 и не являются доказательством текущих утверждений.

## 8. Приоритетный план исправлений (инфраструктура/процесс; без изменения продукта)

**P0 (безопасность процесса, дёшево):**
1. D-01: закоммитить/зафиксировать `AGENTS.md`, `docs/agent/*`, `docs/netrun/policy/*` (по разрешению владельца); заполнить HANDOFF, KNOWN_ISSUES (K-01/K-02), AUDIT_REGISTRY, TASK_QUEUE; убрать висячие ссылки.
2. Исправить пути в AGENTS (`docs/netrun/policy/...`) и «Установку» в README v3 (Windows case-collision).
3. D-03: добавить `scripts/check-docs.ps1` (ссылки, хэши policy-копий, статусы/лимиты) и запускать его в `run_linters`/`build.yml`.

**P1 (зелёный сигнал/покрытие, средняя цена):**
4. S-01: механизм known-failures (`scripts/known-failures.json`) + station-профиль для `door_station`; сделать `check-all -Only all` осмысленно зелёным.
5. S-02/S-03/S-04: расширить tgui-набор до `Netdm|Netrun`; проверять counts (assertions, jest suites/tests, DM PASS count) с baseline-файлом; строгий парсинг `unit_tests.json` (все тесты из списка, явные skip).
6. CI-01/CI-02: inter-repo contract job; ночной/ручной `netdm-world` workflow (Windows, BYOND+MinGW) с артефактами; быстрый PR-гейт: компиляция + `test-byond-bridge`.
7. S-06: `summary.json` + загрузка логов в CI (`if: always()`); пара SHA/dirty в каждом отчёте.
8. CI-04/CI-05: retry/quarantine для сетевых групп (`flaky.json`), таймауты job'ов, `concurrency`, `permissions: contents: read`.
9. D-02: разделить `status.md` на ACTIVE-указатель (≤100 строк) + HISTORICAL-архив; перевести `review`/`t0-audit`/`integration-contracts`/`architecture-v2` в HISTORICAL/archive; переписать `testing-guide` под факт; обновить README-шапку.
10. S-05: единый манифест экспорта/сборки + проверка SHA/dirty.

**P2 (улучшения, после стабилизации):**
11. T-01: классифицировать netDM-тесты (`requires_full_map`), включить оба профиля в CI игры на ветку интеграции (после зелёного).
12. T-02/T-03: contract-compat тест (версии схем/протокола), JUnit-XML из харнессов, опционально coverage.
13. CI-06: `.tgs.yml` → 1688 + проверка синхронизации; CI-07: удалить/архивировать GitLab CI.
14. CI-08/S-10: артефакты бенчмарков и trend-отчёт (без жёстких порогов до согласованного SLA); после ADR-0008 — nightly.
15. E-01/E-02: preflight-скрипт, свободные порты, очистка артефактов/бесхозных копий, `global.json`.
16. D-04: README §M-хронология → `docs/archive/readme-research-log.md`; шапка — актуальный статус.
17. S-13: починить/исключить портативную сборку `netdm_bridge_test.exe`, проверять пару DLL/exe по SHA.

---

## Приложение A. Команды/материалы, использованные как доказательства

- `git -C CORE status --porcelain`, `git log -1`, `git diff --stat`, `git show HEAD:<path>` (счётчики jest/серии).
- `CORE/TestResults/check-all-*/{Host-build,Host-IPC,NETRUN-domain-tests,Smoke-tests,IPC-contract*}.log` — 41 каталог; PASS/FAIL-статистика host-ipc 31/9; assertion counts 451→631.
- `CORE/TestResults/baseline/BASELINE.md` + `01..08*.log` (25.11; содержит FAIL host-ipc и отсутствие моста — **историческое** состояние, не текущее).
- `git ls-files` — AGENTS/docs/agent не отслеживаются; `.gitignore:6,8` — TestResults/benchmarks ignored.
- Скрипт проверки relative-ссылок (pwsh `Test-Path` по regex `\]\(([^)#]+)`), результат: 5 битых в CORE, 0 в MOLOT/docs.
- Сверка хэшей 14 policy-файлов CORE↔MOLOT — совпадают на 29.11 ~00:16.
- Статический подсчёт jest: 11 файлов `Net(dm|run)*.test.ts(x)` на HEAD, 123 вызова `test(`/`it(`; в рабочем дереве 126.
- Перечень определений DM-тестов: 35 `.../Run()` в `netdm_observe.dm`+`netrun_client_life.dm`; список `bluemoon-netdm-tests.txt` — 26 строк (24 покрытых netDM-типа + `verb_proc_ids`).
- `tools/build/build.js`/`lib/nanomaps.js`/`tools/nanomaps/renderer.cjs` — профили, retry-failed/flaky, скрытая сеть.
- `native/byond/build.ps1` — SHA-256/toolchain/PE-проверка; `build-bridge-mingw.ps1` — pinned docker image, статическая линковка, PE 0x14C.
- Версии: `$PSVersionTable`, `dotnet --list-sdks`, `node -v`, `dm.exe --version` (см. E-03), `cmake --version`, `i686-w64-mingw32-g++.exe --version`, размеры каталогов.

## Приложение B. Проверенные файлы (основное)

**CI:** `CORE/.github/workflows/{build,gameplay-benchmark,routing-profiles}.yml`; `MOLOT/.github/workflows/{netdm-branch-check,ci_suite}.yml`; `MOLOT/.github/actions/setup_ci/action.yml`; `MOLOT/.gitlab-ci.yml`; `MOLOT/.tgs.yml`; `MOLOT/TGS3.json`; `MOLOT/SpacemanDMM.toml`; `MOLOT/dependencies.sh`; `MOLOT/tools/build/build.js`, `tools/build/lib/nanomaps.js`, `tools/nanomaps/renderer.cjs`, `tools/ci/ci_config.txt`.
**Скрипты/тесты:** `CORE/scripts/*.ps1` (21 файл, прочитаны целевые), `scripts/{bluemoon-netdm-tests.txt,netdm-browser-harness.ts,compare-gameplay.py}`; `CORE/tests/{host-ipc.ps1,host-integration.sh,p10-load.ps1}`; `CORE/tests/{NetDM.SmokeTests,NetRun.Tests}/**` (структура, Harness/Program); `CORE/native/byond/{build.ps1,CMakeLists.txt}`, `scripts/{build-bridge-mingw,test-byond-bridge,test-byond-world}`; `CORE/deploy/bluemoon/Export-Source.ps1`.
**Документация:** root `README.md`, `PROMPTS.md`, `docs/*.md` (14 политик); `CORE/README.md`, `CORE/AGENTS.md`, `CORE/docs/agent/**`, `CORE/docs/netrun/**` (README/status/adr/roadmap/architecture/migration/legacy/review/t0), `CORE/docs/{architecture,testing-guide,integration-contracts,network-space-design,...}.ru.md`, `docs/archive/README.md`; `MOLOT/AGENTS.md`, `MOLOT/docs/netrun/README.md`, `MOLOT/docs/agent/*`, `MOLOT/docs/netdm-*.md`.
**Логи/артефакты:** `CORE/TestResults/check-all-*` (сводно), `baseline/*`, `netrun-*`; `MOLOT/data/logs/netdm-codex-*` (исторические, 23–24.11); `TestResults/p3-bridge/*`; `native/byond/{build,toolchain}`.

---

*Отчёт подготовлен независимым аудитором (read-only). Ни один файл кода/документации проекта не изменялся; создан только этот отчёт. Числа и даты — на момент чтения 29.11.2026 00:08–00:45 MSK; рабочее дерево и журналы изменялись параллельно другими агентами (см. §0).*
