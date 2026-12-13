# Индекс свидетельств ЕК3

## Кандидат и воспроизведение

Базовый технически верифицированный кандидат закреплён неизменяемым тегом **ek3-r2** на коммите `d8b09cbb1b469962f9759a27dafe19bbe9c8aaf3` (`git rev-parse ek3-r2^{commit}`). Манифест кандидата, runtime-образ Linux arm64 (`sha256:9582fa0967a2be182e1964b4f5782d796e27a9014a32e5f006ac1b6117bc10f4`) и полный архив первичных результатов опубликованы в [выпуске ek3-r2](https://github.com/amirkasheesh/gymshinary-bot/releases/tag/ek3-r2).

Последующее документационное уточнение в `main` (вклад участников, реестр находок, ссылки) не изменяет ни одного файла в `src/`, `tests/`, `tools/`, `scripts/`, `security/`, `Dockerfile` и `compose.yaml`: `application_source_fingerprint` (`626f34ed36c70933246894a05a61448fdd47ead3aa2e0e55cdccba1234587202`) и `dockerfile_sha256` (`3688a8bc68d440b36bbf439887749d66824cc1239c85f924f0c6895f8a38dd84`) остаются побитово неизменными, поэтому все первичные свидетельства выпуска `ek3-r2` и оба зелёных CI на `d8b09cb` полностью применимы к сдаваемому коммиту `main`.

Собственный продукт: Gymshinary, .NET 10, Npgsql/PostgreSQL. Локальные результаты получены на Linux arm64 в Docker Desktop; GitHub Actions отдельно проверяет Linux amd64 на своих SHA. Это разные образы, и их ID не подменяют друг друга. Для каждой области `metadata.json` хранит commit, незакоммиченный статус, хеши исходников и первичных файлов; окончательный архив имеет `SHA256SUMS`. Отчёт ранней версии применим к кандидату только при совпадении релевантных исходников/объекта либо после повторной проверки.

Команды воспроизведения приведены в README. Основные сценарии: `verify-docker.sh`, `scan-static.sh`, `scan-components.sh`, `verify-dast.sh`, `verify-backup.sh`. Копии БД, локальные env-файлы и действующие credentials в публичный архив не включаются.

Предыдущий кандидат зафиксирован на коммите [`98b7b6a`](https://github.com/amirkasheesh/gymshinary-bot/commit/98b7b6aca4c886d591db52b8e7ba1fe9b627720d) ([PR #15](https://github.com/amirkasheesh/gymshinary-bot/pull/15)), а его сырые отчёты сохранены отдельно в каталоге `evidence/raw/ek3-original-final/` внутри `ek3-evidence.tar.gz` выпуска `ek3-r2`. Уточнение скриптов и документации выполнено на отдельном теге `ek3-r2` с новыми результатами; прежние SHA в свидетельствах не переименовываются. Код приложения, тесты xUnit, verification-host, `Dockerfile` и `compose.yaml` между ними не менялись.

## Требования → угрозы → решения → реализация → проверка

| Требование / угроза / решение | Реальный механизм | Фактическое свидетельство | Граница вывода |
| --- | --- | --- | --- |
| SR-01 / T-01,T-03 / D-01 | WorkoutService: проверка владельца и родительского объекта; отдельный технический DTO | xUnit `SR01_UserCannotAccessOrModifyAnotherUsersData`, PostgreSQL-тест; DAST: A/B, чужая привязка, отказ изменения и сохранность объекта | Собственные команды; прямой административный доступ к БД не является пользовательским сценарием |
| SR-02 / T-02,T-05 / D-01,D-02 | Проверка списка операторов, непустой причины, транзакционная запись статуса и аудита | xUnit: не-оператор/пустая причина/сбой INSERT аудита; DAST: 404,400,200,409 | Контрольные сбои до commit, а не все отказы хранилища |
| SR-03 / T-04 / D-02 | Актуальное состояние внутри общей PostgreSQL advisory-транзакции | Две гонки записи/закрытия в памяти, оба последовательных порядка; гонка через два пула PostgreSQL; DAST 409 после закрытия | Малый учебный стенд, не нагрузочная гарантия |
| SR-04 / T-06 / D-03 | Собственный снимок плана в сессии | xUnit: активная/завершённая/прерванная сессия сохраняют снимки после редактирования; PostgreSQL-перечитывание новым пулом | История сопоставляется по имени упражнения по паспорту |
| SR-05 / T-07 / D-01 | Message.From.Id, private chat, исходящий polling; в production нет входящего API обновлений | `SR05_TelegramCommandsEnforceIdentityAndPrivateChat`; DAST POST /telegram/update и /command = 404 | HTTP-адаптер DAST использует отдельные тестовые credentials; он не доказывает проверку Telegram-транспортом и не входит в production |
| SR-06 / T-08 / D-04 | Секреты вне Git/образа; фиксированные сообщения ошибок; конфигурация среды | Gitleaks по файлам/истории = 0; тест исключения с синтетическим секретом; анализ Dockerfile и конфигурации | Полнота правил сканера ограничена; отзыв токена Telegram не выполняется приложением, реальная ротация внешнего токена в этих прогонах не заявляется |
| SR-07 / T-09 / D-02 | Транзакция отдельной команды, JSONB-агрегат, неизвестный исход не выдаётся за успех | PostgreSQL CHECK на записи шаблона и аудита: состояние сохраняется; тест ответа UNCONFIRMED | Не моделируется каждый сценарий потери подтверждения commit; это ограничение явно сохранено |
| SR-08 / T-10 / D-02 | Постоянные SQL-шаблоны и Npgsql Parameters | Реальная PostgreSQL сохраняет SQL-подобные значения; DAST сохраняет литерал; F-01 включает разбор всех вызовов обёртки | Наличие одного безопасного литерала не доказывает отсутствие инъекций во всех будущих маршрутах |
| SR-09 / T-11 / D-05 | pg_dump/pg_restore, отдельная восстановленная БД, права 0600/0700 | [Восстановление](evidence/BACKUP.md): полное каноническое сравнение пяти наборов данных и отказ UID 65534 | Проверка POSIX-прав на Linux-томе; права macOS и доступ администратора Docker имеют отдельную модель |
| SR-10 / T-12 / D-04 | Allowlist метаданных логгера, отсутствие exception-объектов и пользовательского текста | Исторический S06 FAIL→3 PASS повторён; текущие тесты логов входят в 21 PASS; F-02 разобран по overload | Технические метаданные не анонимизированы; доступ к runtime-логам ограничивается средой |

21 xUnit-тест с PostgreSQL фактически пройден в S08, последующих CI и финальном прогоне кандидата `ek3-r2` (`d8b09cb`, зелёные CI [49005116135](https://github.com/amirkasheesh/gymshinary-bot/actions/runs/49005116135) и [49005378893](https://github.com/amirkasheesh/gymshinary-bot/actions/runs/49005378893)). Исторические 26 динамических сценариев S12 пройдены до и после исправления заголовка; уточнённый финальный прогон `ek3-r2` выполнил 37 HTTP-запросов, включая контрпример оракула истории `F-08` и контроль остановки тестовых сервисов `F-09`.

## Классы автоматизированных проверок

В архиве `ek3-evidence.tar.gz` выпуска `ek3-r2` финальный прогон кандидата хранится в `evidence/raw/final/...`, исторические прогоны этапов — в `evidence/raw/s06..s12,backup/`, архив предыдущего кандидата (`98b7b6a`) — в `evidence/raw/ek3-original-final/`.

| Класс | Версия, область и результат | Первичные файлы (в `evidence/raw/final/` и этапах) |
| --- | --- | --- |
| Сборка / xUnit / PostgreSQL | .NET 10, полный solution, 21 PASS / 0 FAIL / 0 SKIP | `final/s08/tests/*.trx`, `test-output.txt`, `health.json`, `metadata.json` |
| SAST | Semgrep 1.189.0, 5 локальных правил (21 файл в историческом S09, 22 файла в финальном `ek3-r2`); 3 сигнала с проверенным разбором F-01/F-02 | `final/s09/semgrep.json`, `security/accepted-signals.json` в Git, `triage-gate.json` |
| Секреты | Gitleaks 8.30.1, отдельные проходы файлов и доступной Git-истории (26 коммитов в S09, 36 коммитов в финальном `ek3-r2`); 0/0 | `final/s09/gitleaks-tree.json`, `gitleaks-history.json` |
| SCA | NuGet audit, прямые и транзитивные пакеты solution; 0 уязвимых пакетов на дату проверки | `final/s11/nuget-vulnerabilities.json`, `nuget.log` |
| SBOM | CycloneDX для фактического runtime-образа, 106 компонентов в S11 и `ek3-r2` | `final/s11/sbom.cdx.json`, `checked-image-id.txt` |
| Контейнер | Trivy 0.77.0: 2 HIGH до исправления → 0 HIGH/CRITICAL после; остаток 45 записей (40 MEDIUM / 5 LOW; 27 уникальных CVE в 17 пакетах) | `s11/before/image.json`, `final/s11/image.json`, `summary.json`, `component-gate.json` |
| DAST | ZAP 2.17.1, отдельные анонимная/аутентифицированная сессии; 26 исторических запросов S12; 37 запросов в финальном `ek3-r2` с контрпримером `F-08` и проверкой остановки `F-09`; `10021` до → 0 alerts после | `s12/before` и `after`, `final/s12/`: `zap-*.json`, `urls-*.json`, `http-observations.json`, `history-oracle.json`, `cleanup-before.json`, `cleanup.json`, image IDs |
| Восстановление | Реальное восстановление другой БД, контрольная проверка macOS bind-mount и отказ чтения/изменения/удаления UID 65534 на Linux-томе | `final/backup/result.json`, `access-check.txt`, `access-modify.txt`, `access-delete.txt`, `after-denials-sha256.txt`, `bind-control.json`, `protected-copy-sha256.txt` |

Сводный статус не заменяет первичный файл: каждый класс имеет собственный отчёт, область и версию. SBOM описывает состав и не объявляется списком уязвимостей.

## Прослеживаемые цепочки исправления

1. **S06 / SR-10:** историческая строка логирования → реальный отрицательный тест FAIL → исправление `637c6ff` → 3 PASS. Повторено из оригинальной Git-истории; тестовый шов явно отделён от исходной версии.
2. **S08 / CI:** ошибка разбора кавычек healthcheck на `4486555` → исправление `a14b95c` → успешные прогоны [48973514053](https://github.com/amirkasheesh/gymshinary-bot/actions/runs/48973514053), [48973518756](https://github.com/amirkasheesh/gymshinary-bot/actions/runs/48973518756).
3. **S11 / F-05:** две записи HIGH glibc → обновление пакетов образа → новый image ID → отсутствие этих записей и 0 HIGH/CRITICAL в повторном Trivy.
4. **S12 / F-07:** реальный HTTP-ответ без nosniff и ZAP 10021 → security middleware → пересборка обоих образов → 26 сценариев PASS и 0/0 alerts. Исходные хеши совпадают с `acce3b8`, хотя сам прогон выполнен до фиксации этого коммита.

## PR и CI этапов

| Этап | PR | Проверенная версия / первичный CI |
| --- | --- | --- |
| S07 | [#8](https://github.com/amirkasheesh/gymshinary-bot/pull/8) | `9649ffa` (ядро, PostgreSQL, тесты, документация; проверено в S08 CI) |
| S08 | [#9](https://github.com/amirkasheesh/gymshinary-bot/pull/9) | `a14b95c`; зелёные прогоны выше |
| S09 | [#10](https://github.com/amirkasheesh/gymshinary-bot/pull/10) | `450af4b`; [48973948739](https://github.com/amirkasheesh/gymshinary-bot/actions/runs/48973948739) |
| S11 | [#12](https://github.com/amirkasheesh/gymshinary-bot/pull/12) | `5b60fa0`; [48974560275](https://github.com/amirkasheesh/gymshinary-bot/actions/runs/48974560275) |
| S12 | [#13](https://github.com/amirkasheesh/gymshinary-bot/pull/13) | `af2b326`; [48976048769](https://github.com/amirkasheesh/gymshinary-bot/actions/runs/48976048769) |
| S13 | [#14](https://github.com/amirkasheesh/gymshinary-bot/pull/14) | `488bd74` / `8bb9360`; [48977886992](https://github.com/amirkasheesh/gymshinary-bot/actions/runs/48977886992) |
| S14 (кандидат) | [#15](https://github.com/amirkasheesh/gymshinary-bot/pull/15) · [#16](https://github.com/amirkasheesh/gymshinary-bot/pull/16) | `98b7b6a` ([48979271401](https://github.com/amirkasheesh/gymshinary-bot/actions/runs/48979271401)), уборка docs `07c4153` |
| S14 (`ek3-r2`) | [#17](https://github.com/amirkasheesh/gymshinary-bot/pull/17) | `452475f` / `d8b09cb`; CI `main` [49005116135](https://github.com/amirkasheesh/gymshinary-bot/actions/runs/49005116135), тег `ek3-r2` [49005378893](https://github.com/amirkasheesh/gymshinary-bot/actions/runs/49005378893) |

Итоговые ссылки, commit и image IDs закрепляются в [манифесте кандидата](EK3_CANDIDATE.json) и архиве выпуска. [Реестр](FINDINGS.md) содержит статусы значимых сигналов; [решение](RELEASE_DECISION.md) выводится из области, условий и остатка.

Границы отдельных критериев: внешний TLS-транспорт Telegram и реальная ротация токена SR-05/SR-06 не проверялись этими прогонами; ACL macOS и доступ администратора Docker не покрыты SR-09; SR-10 проверен для журналов обработчика, а отдельная проверка прав чтения инфраструктурных журналов не выполнялась. Эти результаты не выдаются за полное выполнение всех критериев или production-допуск.
