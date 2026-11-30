# Каноническая очередь

Обновлено 30.11.2026 после проверки приёмки D-039. Ready → Active → Review → Done, Blocked при зависимости.
Карточки в [tasks/](tasks/), вердикты в [REVIEW_QUEUE](REVIEW_QUEUE.md). Высокий риск требует независимого ревью.

| ID | Задача | Риск | Зависимость / условие | Исполнитель | Статус |
|---|---|---|---|---|---|
| NET-021 | Верифицировать границы Win32 ABI текущего моста | CRITICAL | Независимое ревью Harness: FLS/lifecycle/ABI PASS, строгий тест усилен и стабилен 15/15; публикация пары — владелец, MSVC/GitHub — NET-005 | Harness (ревью) + Codex | Done |
| NET-002 | Целевая архитектура и критическое ревью | HIGH | Решения D-006…D-008 записаны | Codex + независимый ревьюер | Review |
| NET-017 | Пробуждение планировщика после исчерпания бюджета | HIGH | Принято Harness, негативный контроль воспроизведён | Codex + Harness (ревью) | Done |
| NET-005 | Восстановить CI-сигнал ADR-0008. Проверка пары и UI | MEDIUM | Архивы D-038 приняты, 28/28 и 102/102. Фокус MetaStation с замером публикации прошёл. Открыты публикуемый артефакт, MSVC и GitHub Actions | Harness | Review |
| NET-022 | Паритет общего DM-диспетчера и машинная сверка | HIGH | Независимое ревью Codex принято, CI пары входит в NET-005 B | Harness + Codex (ревью) | Done |
| NET-025 | Допустимая конфигурация планировщика, guard delivery-share < budget | HIGH | Guard и тесты Codex, принято Harness 29.11.2026 | Codex + Harness (ревью) | Done |
| NET-026 | Байтовый бюджет очередей Win32-моста и диагностика high-watermark | HIGH | Standalone и станционный замер приняты. MetaStation: 30 167 B / 14 315 B при лимите 8 МиБ, `lostResponses=0`. Замер под нагрузкой — NET-011 | Harness + Codex (ревью) | Done |
| NET-027 | Потеря прогресса Host в живом раунде | HIGH | D-040 независимо принят: границы 404/405/200/409, один burst, callback 302,5 мс; обычный Release 28/28 clean, 243 health 200; K-36 replay exit 1. Открыта только причина K-29 и Triage по D-026 | Harness + Codex (ревью) | Active |
| NET-007 | IPC 1.2 и golden cases эффектных операций | HIGH | Handshake принят. Запросы execute/preset и доставка с потерей ACK прошли через Host. Открыты независимое ревью, ответы Host → DM и restore/migrate | Harness + Codex (ревью) | Active |
| NET-018 | Восполняемая квота операций и квитанций | HIGH | FIFO и scoped покупка приняты независимо. D-038 определил неизвестный исход, очистку корреляции и восстановление через outbox. Свежий фокус 2/2 | Harness (ревью) + Codex | Done |
| NET-020 | Отзыв permit и идемпотентность эффектов | HIGH | D-033 принят. Независимый 27/27 Harness. IPC проверил grant после leave и отказ старым stream/generation в эффектной операции | Codex + Harness (ревью) | Done |
| NET-004 | N3. Дверь, сессии, игроковый workspace и цифровое ядро | HIGH | Локальная подготовка доступна. Приёмка после NET-007/020/021/022 | Harness + Codex (ревью) | Ready |
| NET-023 | Успешный checkpoint перед эффектной фазой Shell | HIGH | Независимо принят Harness. Покрытие `InPhase` и сохранения активного правила восстановлено, IPC 1.2 PASS | Codex + Harness (ревью) | Done |
| NET-009 | Три живых прогона и диагностика известных падений | MEDIUM, K-31 HIGH | **Done:** три раунда по 27 ID, 27/27 status=0, clean_run, без env-маркеров; DMB `0d81599a…`, Host `6330eebf…`, DLL `87cc8e8a…`. K-30/K-31 Accepted; артефакты `TestResults/net-009/three-rounds/` | Harness | Done |
| NET-006 | Framing `v1` по умолчанию, legacy явно | MEDIUM | NET-004/007/021 и согласованные лаунчеры | Harness | Blocked |
| NET-008 | R&D в Content и независимый Host lifecycle | HIGH | D-036 и D-037 приняты независимо. Перенос после NET-007 с проверками владения журналом и бюджета захваченной сессии | Harness + Codex (ревью) | Blocked |
| NET-010 | Одна исполняемая модель IR для двух фронтендов | HIGH | NET-023 принят. Диагностика исходника исправлена, Host IPC PASS. Первый срез переноса — read-only фазы и ожидание | Harness + Codex (ревью) | Ready |
| NET-011 | Синтетическая нагрузочная исходная линия | MEDIUM | D-029. 12k/1337, профили A/B приняты. В B 94,75–95,68% отказов до маршрутизации, очередь 128/128. 2× служит диагностикой, живой сбор — NET-027/019 | Harness + Codex (ревью) | Done |
| NET-012 | Вьюпорт, HUD и плотная карта | MEDIUM | D-024/D-032. Пунктир, недоступность и тревога проверены в Chromium WebGL/Canvas, tsc и Jest 131 PASS. Открыты BYOND-клиент и HUD NET-004 | Harness + Codex | Active |
| NET-024 | Визуализатор бенчмарков вне игрового хоста | MEDIUM | Observatory перенесён на BenchmarkHost (5080) по D-017; host-integration 10/10 + headless Chromium PASS; остаток NET-005 — этап B | Harness | Done |
| NET-013 | Сверка старых журналов, дат, SHA и README | LOW | Выполнено Harness 29.11.2026: status.md разделён (history + краткая сводка), ADR-0005 SUPERSEDED проверен, README игры дополнен, T-13/migration-matrix и legacy-removal согласованы, правило провенанса записано и применено к новым прогонам | Harness | Done |
| NET-014 | Локальное разделение монолитов | LOW | NET-004 | Harness | Blocked |
| NET-015 | Совместная диагностика, первый новый сервис фабрикатора | MEDIUM | NET-004, регистрация схем NET-008 | Harness | Blocked |
| NET-016 | Диагностика NTNet-реле read-only | LOW–MEDIUM | NET-015 | Harness | Blocked |
| NET-019 | Стоимость тика/маршрутизации в NETRUN | MEDIUM, K-35 HIGH | D-039 независимо принят. Усиленный smoke PASS, без уведомления 116,6 мс и exit 1. Строгая проба на 702 узлах 12/12. Живой профиль с занятой фоновой полосой ведётся в NET-027 | Harness + Codex (ревью) | Done |
| NET-001 | Baseline и ревизия наследия | MEDIUM | Принято как отчёт, поправки в NET-002 | Harness | Done |
| NET-003 | Инвентарь игровых интеграций | LOW | Принято как отчёт, приоритеты D-007 | Harness | Done |

Следующий срез — операторский эталон и ответы Host → DM в NET-007, затем рабочая область
и restore/migrate NET-004. D-040 и обычный Release NET-027 приняты (28/28); остаётся
только причина K-29 и Triage по D-026. Независимо доступен первый срез чтения и ожидания NET-010.
[Точные шаги](HANDOFF.md).
