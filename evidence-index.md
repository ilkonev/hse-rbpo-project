# Индекс свидетельств Volt

Исходный прогон S13 до шифрования выполнен с рабочими изменениями поверх `06edc6152aa475982b54df8bd945d6688247586a`, дерево которого совпадает со слитым `5be4c0238eb45257a2d9bccfd951f5086f01ffad`. Результаты раннего прогона сохранены для сравнения. [Исходные результаты S13](evidence/s13/results.json)

[Требования](security-requirements.md) · [Модель угроз](threat-model.md) · [Решения](design-decision.md) · [Реестр](findings-register.md) · [Решение о выпуске](release-decision.md)

| ID | Свойство и связь с допуском | Проверка и вывод |
| --- | --- | --- |
| E-01 | SR-01, T-04, D-02 → G-01. API требует аутентификацию. | Анонимные операции над секретами и правами вернули 401. Штатный вход и профиль работают. Образ без JWT-ключа останавливается с ошибкой конфигурации. [Тесты](src/backend/tests/s07/Program.cs) · [Регрессия S13](evidence/s13/regression.txt) |
| E-02 | SR-02–SR-05, T-01/T-02/T-03/T-05, D-01 → G-01. Изоляция, запреты для читателя, отзыв. | Владелец управляет своим секретом. Чтение и изменение чужого секрета отклонены. Попытки читателя изменить секрет или управлять правами отклонены. После отзыва тот же токен получает 404 через Nginx. [API](src/backend/api/Controllers/SecretsController.cs) · [Регрессия](evidence/s13/regression.txt) · [HTTP-результаты](evidence/s13/results.json) |
| E-03 | SR-06/T-06/D-03 и SR-07/T-07/D-04 → G-02. Хеширование и аудит. | В повторной регрессии подтверждены сохранение хеша и штатный вход, журналирование шести операций и отсутствие синтетических значений и пароля в проверенном журнале аудита. [S06](evidence/s06-volt.md) · [Повторная регрессия](evidence/s13-followup/verification.txt) |
| E-04 | F-02 и G-02. Защита значения в резервной копии. | До шифрования после HTTP 404 маркер присутствовал в выгрузке. После шифрования HTTP 404 сохранился, маркер отсутствовал. S07 отдельно подтвердил шифрование при записи и чтение после миграции старого значения. [До](evidence/s13/results.json) · [После](evidence/s13-followup/results.json) · [Регрессия](evidence/s13-followup/verification.txt) |
| E-05 | F-01–F-03, F-08 → G-03/G-04. Статический анализ и поиск секретов. | [Локальный прогон S13](evidence/s13/results.json) · [Исходный анализ S09](evidence/s09-security.md). Исторический ключ остаётся видим в истории. Предупреждение парсера Semgrep сохранено. Результат CodeQL на S08 остаётся историческим свидетельством. |
| E-06 | F-05–F-07 → G-03/G-04. Реальный состав и сигналы для образов. | [Повторный Trivy и Syft](evidence/s13/results.json) · [Сравнение S11](evidence/s11-results.json). Локальный отчёт S13 связывает результаты с ID образов и версией базы Trivy. Табличные числа означают сигналы по пакетам. |
| E-07 | F-04, F-09–F-11 → G-03. Динамический охват. | [До и после исправлений S12](evidence/s12-dast.md) · [Пассивный повтор на образах S13](evidence/s13/results.json). Анонимный, владельческий и читательский проходы подтвердили штатные HTTP-ответы. Аутентификация ролей проверена по профилю, чтение проверено по синтетическому значению. |

## Повторный прогон после слияния S13

11 декабря 2026 года проверки повторены на чистом дереве `2f1b19f7af6a9121a81c7d229056c3bac96ad572`. Локальный прогон выполнен на `linux/arm64`. Повторный DAST подтвердил 19 ожидаемых HTTP-ответов. В новой выгрузке PostgreSQL синтетический маркер отсутствовал. [Результаты с ID локальных образов](evidence/s13-followup/results.json) · [Выдержка из регрессии](evidence/s13-followup/verification.txt)

Для того же SHA успешно завершились пять прогонов GitHub Actions по событию `push`. [CI и CodeQL](https://github.com/ilkonev/hse-rbpo-project/actions/runs/48645671040) · [Регрессия](https://github.com/ilkonev/hse-rbpo-project/actions/runs/48645671197) · [Semgrep и Gitleaks](https://github.com/ilkonev/hse-rbpo-project/actions/runs/48645670967) · [Trivy, Syft и проверка тех же образов](https://github.com/ilkonev/hse-rbpo-project/actions/runs/48645671124) · [Пассивный DAST](https://github.com/ilkonev/hse-rbpo-project/actions/runs/48645671003)

Проверенный SHA указан для воспроизводимости. При выборе другого сдаваемого SHA нужно сверить исходники с проверенным деревом и повторить затронутые проверки.

## Воспроизведение

Из корня репозитория с Docker Compose, Git, Bash, curl, jq, OpenSSL, shasum и .NET SDK 9:

```bash
report_dir=$(mktemp -d)
bash scripts/verify.sh "$report_dir/verification" &&
  bash scripts/security-checks.sh "$report_dir/security" &&
  bash scripts/component-checks.sh "$report_dir/components" &&
  bash scripts/dast-checks.sh "$report_dir/dast" "$report_dir/components"
```

Ожидаются успешная регрессия, отчёты Trivy и CycloneDX для двух образов и ожидаемые HTTP-коды. В `storage-boundary.json` ожидаются `component_image_ids_matched: true`, `reader_get_after_revoke: 404` и `marker_in_plaintext_dump: false`. Если маркер найден, сценарий завершится ошибкой. Выгрузка и маркер удаляются с временным стендом.

Полный CI-артефакт публикует workflow [Volt component analysis](.github/workflows/components.yml). При смене исходников, образа, платформы или конфигурации повторите затронутые проверки и обновите связи. Образ PostgreSQL использован в проверке выгрузки. Анализ состава S13 охватывает два образа приложения. Важные ограничения браузерного и TLS-охвата описаны в [S12](evidence/s12-dast.md).
