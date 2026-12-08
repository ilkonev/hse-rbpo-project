# S06. Обработка паролей в Volt

Проверили [SR-06](../security-requirements.md), [T-06](../threat-model.md) и [D-03](../design-decision.md). [AuthService](../src/backend/api/Services/AuthService.cs) сохраняет хеш пароля и проверяет его при входе через ASP.NET Core Identity.

## Запуск

Из корня репозитория с .NET SDK 9 и работающим Docker Compose:

```sh
dotnet run --project src/backend/tests/s06/Volt.S06.Checks.csproj -p:EnableProjectDataOnBuild=false
```

[Тесты](../src/backend/tests/s06/Program.cs) запускают API с отдельной PostgreSQL и удаляют временный стенд после прогона.

## Результат

Все шесть проверок прошли на рабочей копии поверх `da19752`. Некорректная регистрация вернула HTTP 400 и не создала запись. Корректная регистрация сохранила хеш, вход с верным паролем открыл профиль, вход с неверным вернул HTTP 401. В проверенных ответах и логах пароли не обнаружены. [Вывод прогона](s06-volt-output.txt)
