# Бэкенд СоставОК

Сервер для Expo-приложения [RudeAnt/sostavok](https://github.com/RudeAnt/sostavok). Один проект ASP.NET Core Web API на .NET 10 с EF Core и PostgreSQL. Инструкция с изменениями по экранам, примерами запросов и готовым HTTP-клиентом находится в [INTEGRATION.md](INTEGRATION.md).

Сервер поддерживает регистрацию и вход по e-mail, обновление сессии, редактирование имени, фамилии, e-mail и пароля, списки ингредиентов, поиск товара, проверку состава, рекомендации и историю. Фото заявок, модерация, награды, оплата, аватары, восстановление пароля по почте и вход через Яндекс/VK относятся к отдельным этапам. В клиенте можно сохранить демонстрационные функции со статусом «Демо». Подключение к этому API рассчитано на локальную защиту с тестовыми аккаунтами.

## Запуск для демонстрации

Понадобятся .NET SDK 10 и Docker Compose. Из папки `sostavok_backend` выполните:

```bash
docker compose up -d --wait db
dotnet run --project src/Sostavok.Api --no-launch-profile -- --environment Development --urls http://0.0.0.0:5080
```

В режиме Development при старте применяются миграции EF Core и в БД появляются восемь демонстрационных товаров. API слушает порт 5080, а PostgreSQL доступен только с ноутбука. На ноутбуке проверьте `http://localhost:5080/health`. Swagger UI доступен по адресу `http://localhost:5080/swagger`, OpenAPI JSON — по адресу `http://localhost:5080/openapi/v1.json`.

Чтобы проверить работу четырёх экземпляров API за Nginx, выполните вместо запуска `dotnet run`:

```bash
docker compose up --build -d --wait db
docker compose up --build -d --scale api=4 gateway
```

В этом режиме телефон использует тот же `http://IP_НОУТБУКА:5080`. Реплики применяют миграции под PostgreSQL advisory lock и используют общий том ключей Data Protection.

Если у вас Podman без Compose, вместо первой команды можно выполнить:

```bash
podman run -d --name sostavok-db -p 127.0.0.1:5432:5432 \
  -e POSTGRES_DB=sostavok -e POSTGRES_USER=sostavok -e POSTGRES_PASSWORD=sostavok_dev \
  -v sostavok-db:/var/lib/postgresql/data docker.io/library/postgres:17-alpine
podman exec sostavok-db pg_isready -U sostavok -d sostavok
```

Для повторного использования существующего контейнера выполните `podman start sostavok-db`. В ожидании готовности БД повторите команду `pg_isready`.

На телефоне откройте `http://IP_НОУТБУКА:5080/health` в браузере. Используйте тот же адрес для `EXPO_PUBLIC_API_URL`. Телефон и ноутбук должны быть в одной сети. Для HTTP в локальной сети используйте тестовые e-mail и пароли. Для внешней эксплуатации потребуется HTTPS.

При нестандартном порте или пароле базы задайте `ConnectionStrings__Sostavok` для процесса API. Пользователь и пароль из примера предназначены для локального запуска. Identity шифрует токены ключами Data Protection. Ключи Development сохраняются в `src/Sostavok.Api/.local/keys` и исключены из Git.

## Проверка сценария без фронтенда

Выполните первые два запроса. Возьмите `accessToken` из ответа входа и подставьте его в последующие команды.

```bash
curl -sS http://localhost:5080/api/v1/auth/register -H 'Content-Type: application/json' \
  -d '{"name":"Анна","surname":"Иванова","email":"demo@example.test","password":"demo-password-123"}'

curl -sS http://localhost:5080/api/v1/auth/login -H 'Content-Type: application/json' \
  -d '{"email":"demo@example.test","password":"demo-password-123"}'

curl -sS http://localhost:5080/api/v1/lists -H 'Authorization: Bearer ACCESS_TOKEN' \
  -H 'Content-Type: application/json' -d '{"name":"Я"}'

curl -sS http://localhost:5080/api/v1/lists/LIST_ID/items -H 'Authorization: Bearer ACCESS_TOKEN' \
  -H 'Content-Type: application/json' -d '{"name":"Молоко"}'

curl -sS http://localhost:5080/api/v1/scans -H 'Authorization: Bearer ACCESS_TOKEN' \
  -H 'Content-Type: application/json' -d '{"barcode":"4600000000011"}'

curl -sS http://localhost:5080/api/v1/history -H 'Authorization: Bearer ACCESS_TOKEN'
```

Для `LIST_ID` используйте `id` из ответа создания списка. Сканирование должно вернуть `assessment.status = "matches"` и совпадение «Молоко» в списке «Я». Для сценария без совпадений возьмите `4600000000042` (Хлебцы гречневые).

## Тесты и миграции

```bash
docker compose --profile test up -d --wait test-db
dotnet test
```

Тесты запускают API через ASP.NET Core TestServer и применяют реальные миграции к отдельной временной схеме PostgreSQL. Open Food Facts подменяется HTTP-заглушкой, поэтому прогон воспроизводится без интернета после восстановления NuGet-пакетов. Для другой тестовой базы задайте `SOSTAVOK_TEST_DB`. У пользователя БД должно быть право создавать схемы в этой отдельной тестовой базе.

В автоматическом наборе предусмотрено 37 проверок: интеграционные сценарии API и проверки сопоставления ингредиентов. Они проверяют регистрацию без начальных списков, cookie и bearer-сессии, отзыв токенов с сохранением профиля и списков, лимиты входа и сканирования, ротацию refresh-токенов, профиль, кэш каталога, историю и время ответа основных запросов. Чек-лист приёмки на Expo Go приведён в [INTEGRATION.md](INTEGRATION.md#приёмка-на-телефоне).

Без Compose можно запустить временный контейнер:

```bash
podman run -d --rm --name sostavok-test-db -p 127.0.0.1:55432:5432 \
  -e POSTGRES_DB=sostavok_test -e POSTGRES_PASSWORD=sostavok_test docker.io/library/postgres:17-alpine
podman exec sostavok-test-db pg_isready -U postgres -d sostavok_test
dotnet test
```

Проверки для изменений модели:

```bash
dotnet tool restore
dotnet ef migrations has-pending-model-changes --project src/Sostavok.Api -- --environment Development
```

Для новой миграции выполните `dotnet ef migrations add ИмяМиграции --project src/Sostavok.Api --output-dir Data/Migrations -- --environment Development`. Чтобы применить миграции вручную, используйте `dotnet ef database update --project src/Sostavok.Api -- --environment Development`.

## Данные и поведение

```text
Expo ──HTTP/JSON──► ASP.NET Core API ──EF Core / Npgsql──► PostgreSQL
                           └──HTTP──► Open Food Facts
```

- У пользователя Identity есть списки и история. У списка есть элементы. Запись истории указывает на товар. Для пары «пользователь и штрихкод» хранится одна запись. Новый успешный скан обновляет её дату. История ограничена 200 товарами на пользователя.
- Каталог содержит тестовые товары и карточки Open Food Facts. При повторном сканировании внешняя карточка используется до 24 часов с момента получения, затем запрашивается снова. История показывает последнее сохранённое описание со временем получения, если оно известно.
- Проверка сравнивает введённые термины с текстом состава и тегами аллергенов и следов. Для распространённых терминов есть небольшой словарь русских форм и англоязычных тегов. Совпадения зависят от данных источника и словаря. При аллергии приложение должно предложить сверить этикетку.
- Рекомендации используют локальный каталог, поднимают товары той же категории и исключают товары с совпадениями или без текста состава.
- Внешние данные помечены `source: "openFoodFacts"`. Показывайте источник карточки. Лимиты, требования к User-Agent и условия повторного использования опубликованы в [документации Open Food Facts](https://openfoodfacts.github.io/documentation/docs/Product-Opener/api/v1/).
