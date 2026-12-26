# GitHub Actions

Переиспользуемые проверки .NET. Подключайте файлы из .github/workflows по полному SHA коммита. Обновляйте SHA отдельным PR после проверки изменений. Ветки и перемещаемые теги не нужны.

## Контракт

- dotnet-bot.yml и dotnet-web.yml принимают target (решение), project (публикуемый проект) и strict (предупреждения как ошибки). У веб-профиля доступны node и postgres. Используется global.json вызывающего проекта.
- docker-verify.yml восстанавливает актуальные версии NuGet один раз за запуск, проверяет Release и передаёт результат dotnet publish --no-restore в .ci-publish. Dockerfile принимает APP_SOURCE=ci для копирования готовых файлов. Обычная локальная сборка из исходников остаётся доступна.
- Скрипт .github/scripts/prepare-image.sh опционально дополняет публикацию. Обязательный .github/scripts/verify-image.sh проверяет application:ci, запускает браузеры для веб-приложения и возвращает ненулевой код при ошибке. Логи и TRX помещайте в TestResults. Не записывайте туда секреты.
- dotnet-desktop.yml принимает target, project и package. Проверяет решение на трёх ОС. На Windows вызывает .github/scripts/verify-package.ps1 для artifacts/win-x64.
- docker-publish.yml подключается отдельным job с needs: verify, contents: read и packages: write. Только push тега vX.Y.Z или vX.Y.Z-prerelease публикует проверенный образ. Версия и полный sha защищены от замены. Повторная сборка с изменившимися пакетами требует нового номера. latest соответствует максимальной стабильной версии GHCR. Восстановление старых версий не предусмотрено.

## Проверка изменений

На push, pull_request, release published и workflow_dispatch выполняйте полную проверку. PR и push одной ветки могут дать два прогона. Отчёты хранятся 7 дней, пакет Windows 14 дней, промежуточный образ 1 день. Проверяйте изменения в тестовых ветках потребителей до принятия PR. Для проверки публикации используйте изолированный пакет. Не создавайте тестовые релизы в рабочих репозиториях.

## Проверка публикации

В Linux или WSL с .NET 11, Bash и jq запустите из корня репозитория:

```sh
dotnet test tests/Workflows.Tests/Workflows.Tests.csproj -c Release
```

Тесты xUnit читают шаги из docker-publish.yml через YamlDotNet и выполняют их в Bash с подменой команд docker и skopeo. Проверяются формат версии, ревизия, повторная публикация и продвижение latest. Доступ к GHCR и запущенный Docker не нужны. В CI эти тесты выполняет локальный dotnet-test.yml.
