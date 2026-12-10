# Подключение Expo к API СоставОК

Для новых подключений используйте маршруты /api/v1/… из примеров. Адрес сервера в `EXPO_PUBLIC_API_URL` остаётся без префикса API. Старые маршруты /api/… доступны для совместимости.

Инструкция рассчитана на [версию фронтенда a3c486a](https://github.com/RudeAnt/sostavok/tree/a3c486a378adf0badb1203bf75d1699a6502d78f). Почти все изменения находятся в `App.js`. Камера, сканирование из галереи, ручной ввод, навигация и оформление экранов используют существующий код. Добавьте один файл `src/api.js` для сетевых запросов.

## 1. Настройте адрес сервера

1. Запустите API и PostgreSQL по [README.md](README.md).
2. На телефоне откройте `http://IP_НОУТБУКА:5080/health`. Должен вернуться JSON `{"status":"ok"}`.
3. В корне клиента создайте `.env.local`, например:

   ```dotenv
   EXPO_PUBLIC_API_URL=http://192.168.1.50:5080
   ```

   Подставьте адрес ноутбука в вашей сети. `localhost` на телефоне указывает на сам телефон. Если запрос с телефона не проходит, проверьте доступ к порту 5080 из локальной сети и привязку API к `0.0.0.0`. Перезапустите Expo после настройки.
4. Для сохранения сессии на Android и iOS установите `npx expo install expo-secure-store`. Этот модуль доступен в Expo Go. Для браузерной отладки можно хранить сессию в памяти. При Expo Web задайте при запуске API `Cors__Origins__0` равным origin страницы Expo, например `http://localhost:8081`.

[Переменные Expo](https://docs.expo.dev/guides/environment-variables/) · [SecureStore для Expo SDK 58](https://docs.expo.dev/versions/v58.0.0/sdk/securestore/)

## 2. Добавьте `src/api.js`

Скопируйте этот файл. Клиент принимает JSON, обрабатывает пустой ответ `204` и после `401` обновляет сессию и повторяет запрос один раз. При нескольких запросах одновременно используется один вызов обновления.

```javascript
export class ApiError extends Error {
  constructor(status, details) {
    super(details?.title || (status ? 'Ошибка API ' + status : 'Сервер недоступен'));
    this.status = status;
    this.details = details;
  }
}

const apiUrl = process.env.EXPO_PUBLIC_API_URL?.replace(/\/+$/, '');

async function send(path, { method = 'GET', body, accessToken } = {}) {
  if (!apiUrl) throw new Error('Заполните EXPO_PUBLIC_API_URL в .env.local');
  const headers = { Accept: 'application/json' };
  if (body !== undefined) headers['Content-Type'] = 'application/json';
  if (accessToken) headers.Authorization = 'Bearer ' + accessToken;
  const controller = new AbortController();
  const timeout = setTimeout(() => controller.abort(), 12000);
  try {
    const response = await fetch(apiUrl + path, {
      method, headers, signal: controller.signal,
      body: body === undefined ? undefined : JSON.stringify(body),
    });
    const details = response.headers.get('content-type')?.includes('json')
      ? await response.json()
      : null;
    if (!response.ok) throw new ApiError(response.status, details);
    return details;
  } catch (error) {
    if (error instanceof ApiError) throw error;
    throw new ApiError(0);
  } finally {
    clearTimeout(timeout);
  }
}

export function createSostavokApi(writeRefreshToken) {
  let session = null;
  let generation = 0;
  let refreshing = null;
  let storage = Promise.resolve();

  function persist(refreshToken) {
    storage = storage.catch(() => {}).then(() => writeRefreshToken(refreshToken));
    return storage;
  }

  async function setSession(tokens) {
    generation += 1;
    session = tokens;
    await persist(tokens?.refreshToken ?? null);
  }

  function requireCurrent(expected) {
    if (expected !== generation) throw new Error('Сессия изменилась');
  }

  async function refresh(expected) {
    requireCurrent(expected);
    if (!session?.refreshToken) throw new ApiError(401);
    if (refreshing?.generation === generation) return refreshing.promise;

    const promise = (async () => {
      const next = await send('/api/v1/auth/refresh', {
        method: 'POST', body: { refreshToken: session.refreshToken },
      });
      requireCurrent(expected);
      session = next;
      await persist(next.refreshToken);
    })();
    refreshing = { generation, promise };
    const clear = () => { if (refreshing?.promise === promise) refreshing = null; };
    promise.then(clear, clear);
    return promise;
  }

  async function restoreSession(refreshToken) {
    if (!refreshToken) return false;
    generation += 1;
    session = { refreshToken };
    await refresh(generation);
    return true;
  }

  async function request(path, options = {}) {
    if (options.auth === false) return send(path, options);
    const expected = generation;
    const accessToken = session?.accessToken;
    try {
      const data = await send(path, { ...options, accessToken });
      requireCurrent(expected);
      return data;
    } catch (error) {
      requireCurrent(expected);
      if (error.status !== 401) throw error;
    }

    if (accessToken === session?.accessToken) await refresh(expected);
    requireCurrent(expected);
    const data = await send(path, { ...options, accessToken: session?.accessToken });
    requireCurrent(expected);
    return data;
  }

  return { request, setSession, restoreSession };
}
```

В `App.js` импортируйте `createSostavokApi`, `Platform` из `react-native` и `* as SecureStore` из `expo-secure-store`. Создайте экземпляр API один раз на уровне модуля, рядом с `STORE_KEY`:

```javascript
const SESSION_KEY = 'sostavok_refresh_v1';
const api = createSostavokApi(async (refreshToken) => {
  if (Platform.OS === 'web') return;
  if (refreshToken) await SecureStore.setItemAsync(SESSION_KEY, refreshToken);
  else await SecureStore.deleteItemAsync(SESSION_KEY);
});
```

Значение `accessToken` живёт в памяти. Для восстановления сессии при старте прочитайте `SecureStore.getItemAsync(SESSION_KEY)` на мобильной платформе и вызовите `await api.restoreSession(refreshToken)`. `401` от обновления означает, что нужно очистить сессию через `api.setSession(null)` и показать вход. При сетевой ошибке предложите повторить подключение, сохранив в SecureStore последний refresh-токен.

## 3. Подключите вход и профиль

| Место в `App.js` | Изменение |
| --- | --- |
| `Root`, загрузка состояния | Держите React-состояние `user` и `ud` для рендера. После входа или восстановления сессии загрузите через `Promise.all` `GET /api/v1/me`, `GET /api/v1/lists`, `GET /api/v1/history`. Сохраните профиль в `user`, а списки и историю — в `ud.lists` и `ud.history`. После загрузки откройте `home`. Отдельно отображайте загрузку и ошибку сервера. |
| `Auth1`, `Root.app.login` | Вызовите `POST /api/v1/auth/login` с `{email, password}` и `auth: false`. Передайте ответ в `await api.setSession(tokens)`. Затем загрузите данные аккаунта. Для `401` покажите «Неверный e-mail или пароль». |
| `Auth2.register` | Оставьте проверку одинаковых паролей и требуйте от 8 до 128 символов. Вызовите `POST /api/v1/auth/register` с `{name, surname, email, password}`, `auth: false`. Ответ `201` содержит профиль, access- и refresh-токены; передайте его в `await api.setSession(tokens)` и загрузите аккаунт. Отдельный вход после регистрации не нужен. Для `409` покажите, что e-mail уже занят. |
| `Root.app.logout` | Вызовите `POST /api/v1/auth/logout` с текущей авторизацией. По `204` вызовите `api.setSession(null)`, очистите `user` и серверные поля `ud`, верните навигацию на `auth1`. Учётная запись и серверные списки остаются в базе; при повторном входе загрузите их заново. |
| `EditProfileScreen.save` | Вызовите `PATCH /api/v1/me` с `{name, surname}`. При изменении e-mail добавьте `email` и запросите у пользователя `currentPassword`. Сохраните профиль из ответа. Если оставляете аватар, храните его URI только на устройстве по `user.id`. |
| `PasswordScreen.save` | Вызовите `PUT /api/v1/me/password` с `{currentPassword: oldP, newPassword: newP}`. По `204` выйдите из приложения и предложите войти с новым паролем. |
| Удаление аккаунта в настройках профиля | После явного подтверждения и ввода текущего пароля отправьте `DELETE /api/v1/me` с JSON `{currentPassword}`. В подтверждении укажите, что списки и история будут удалены без возможности восстановления. После `204` очистите токены, локальные данные этого аккаунта и откройте экран входа. Для `400` покажите ошибку пароля, для `409` предложите обновить профиль и повторить запрос. |

Уберите сохранение `state.users`, паролей и серверных данных в `sostavok_v1`. Старый ключ содержит демонстрационные пароли. Первую проверку проводите с новой серверной учётной записью. Если нужны локальные демо-функции, храните в отдельном ключе только их данные, с привязкой по `user.id`. После регистрации пользователь создаёт нужные списки самостоятельно; историю он заполняет сканированием.

Уберите обработчик сброса пароля на `1234`. Для входа в этой версии используются e-mail и пароль. Кнопки входа через Яндекс/VK и восстановления по почте скройте в режиме API. Данные для локальных заявок, наград и отключения рекламы можно сохранить с видимой меткой «Демо».

## 4. Подключите списки и историю

Текущие поля списка `{id, name, items}` сохраняются. В `items` остаётся массив строк. Сервер выдаёт UUID для `id`.

| Место в `App.js` | Вызов и обновление состояния |
| --- | --- |
| `ListsScreen.add` | `POST /api/v1/lists` с `{name}`. Добавьте объект из ответа в `ud.lists` и закройте форму. |
| Переименование списка | `PUT /api/v1/lists/{id}` с `{name}`. Сохраните обновлённый объект из ответа. Для совместимости доступен также `PATCH`. |
| `ListsScreen`, удаление в долгом нажатии | `DELETE /api/v1/lists/{id}`. Удалите объект из `ud.lists` по `id` после `204`. |
| `ListScreen.add` | `POST /api/v1/lists/{id}/items` с `{name}`. Замените соответствующий список объектом из ответа. |
| `ListScreen`, кнопка удаления ингредиента | `DELETE /api/v1/lists/{id}/items?name=` + `encodeURIComponent(it)`. Замените список объектом из ответа. |
| `HistoryScreen`, открытие | Загрузите свежий `GET /api/v1/history`, чтобы совпадения отражали актуальные списки. Сохраните в `ud.history`. При необходимости передавайте `page` и `pageSize` для страниц истории. Текущий локальный поиск по `q` можно сохранить, либо запрашивать `GET /api/v1/history?q=…` с кодированием запроса и задержкой ввода. |
| `HistoryScreen`, удаление записи | `DELETE /api/v1/history/{id}`. Удалите запись из `ud.history` после `204`. |
| `HistoryScreen.clear` | `DELETE /api/v1/history`. Установите `history: []` после `204`. |

Для любой мутации применяйте результат после успешного ответа. На время запроса блокируйте повторное нажатие. `409` для списка или ингредиента означает дубль. После `404` для изменённого списка обновите `GET /api/v1/lists` и объясните, что данные могли измениться. Сервер ограничивает вход десятью попытками в минуту с одного IP-адреса и сканирование — 30 запросами в минуту на пользователя. При `429` повторите запрос после интервала из `Retry-After`.

## 5. Подключите сканер, карточку и рекомендации

1. В `ScannerScreen.handleCode` замените `fetchProduct` на запрос ниже. Передавайте ровно строку из камеры, галереи или ручного поля. При успехе обновите запись в `ud.history` по серверному `id` или загрузите `GET /api/v1/history`. Уберите создание локальной записи из `app.addHistory`.

   ```javascript
   const entry = await api.request('/api/v1/scans', {
     method: 'POST', body: { barcode: String(code).trim() },
   });
   nav.replace('product', { product: entry.product, assessment: entry.assessment });
   ```

   Сохраните `lock` и сбрасывайте `busy` в `finally`. Для `404` используйте экран «Товар не найден», для `503` или сетевого сбоя — «Повторить». Для `400` покажите «Проверьте штрихкод» и разрешите новый ввод. Ошибку `401` после попытки обновить сессию обработайте на уровне аккаунта. Если форма заявки осталась локальной, текст обещания добавить товар в каталог замените явным указанием на демо-режим.
2. В `ProductScreen` вместо `checkProduct` используйте `params.assessment.lists`. Показывайте `found` внутри каждого списка и используйте `listId` как ключ. При открытии из истории передайте `{product: h.product, assessment: h.assessment}`. Чтобы обновить результат после изменения списков, при открытии карточки запросите `GET /api/v1/products?barcode=` + `encodeURIComponent(p.barcode)`. Этот запрос не создаёт запись истории.
3. В карточке и истории выводите `assessment.message` и показывайте `assessment.lists[].directMatches` и `traceMatches` отдельно: «Указано в составе или аллергенах» и «Возможные следы». `found` содержит объединение для совместимости. При `compositionData === 'missing'` или `'partial'` отметьте, что данные о составе неполные, в том числе если уже есть совпадения. Для `noMatches` показывайте «В доступных данных совпадений нет. Это не подтверждает безопасность продукта. Проверьте упаковку». Для `insufficientData` показывайте «Данных о составе недостаточно». Укажите источник Open Food Facts при `source === 'openFoodFacts'`.
4. Замените `getRecommendations` в карточке и на экране рекомендаций запросом `GET /api/v1/products/recommendations?barcode=` + `encodeURIComponent(p.barcode)`. Каждый элемент содержит `{product, assessment}`. Карточка берёт первые два элемента, полный экран — до десяти. При нажатии передайте оба поля в `nav.push('product', view)`. Показывайте пустое состояние при `[]`.
5. Оставьте `DEMO_PRODUCTS` в `src/data.js` для списка кнопок выбора демонстрационного кода. Эти кнопки проходят тот же `POST /api/v1/scans`. Удалите прямой вызов Open Food Facts из пути сканирования и локальную оценку `isProductOk` из карточки и истории. Бэкенд сохраняет поля карточки. `image` и отдельные значения внутри `nutrition` могут быть `null`.

## Контракт HTTP

Для защищённых маршрутов передавайте `Authorization: Bearer <accessToken>`. Сервер также устанавливает HttpOnly cookies `access_token` и `refresh_token`; refresh cookie ограничена путём `/api/v1/auth`. Для мобильного клиента используйте токены из JSON-ответа и храните refresh-токен в SecureStore. Токен доступа действует 15 минут, refresh-токен — 7 дней. При повторном использовании refresh-токена сервер отзывает семейство токенов. Для тела запроса используйте `Content-Type: application/json`.

| Метод и адрес | Тело / параметры | Успешный ответ |
| --- | --- | --- |
| `POST /api/v1/auth/register` | `name, surname, email, password` | `201`, профиль и токены |
| `POST /api/v1/auth/login` | `email, password` | `200`, `{tokenType, accessToken, expiresIn, refreshToken}` |
| `POST /api/v1/auth/refresh` | `refreshToken` | `200`, новый набор токенов |
| `POST /api/v1/auth/logout` | — | `204`; токены отозваны, профиль и списки сохранены |
| `GET /api/v1/me` | — | `200`, `{id, name, surname, email}` |
| `PATCH /api/v1/me` | `name, surname`, для смены e-mail также `email, currentPassword` | `200`, профиль |
| `DELETE /api/v1/me` | `currentPassword` | `204`, аккаунт, его списки, история и токены удалены |
| `PUT /api/v1/me/password` | `currentPassword, newPassword` | `204` |
| `GET /api/v1/lists` | — | `200`, массив списков |
| `POST /api/v1/lists` | `name` | `201`, список |
| `GET /api/v1/lists/{id}` | — | `200`, список |
| `PUT/PATCH /api/v1/lists/{id}` | `name` | `200`, переименованный список |
| `DELETE /api/v1/lists/{id}` | — | `204` |
| `POST /api/v1/lists/{id}/items` | `name` | `200`, обновлённый список |
| `DELETE /api/v1/lists/{id}/items?name=…` | Имя в URL | `200`, обновлённый список |
| `POST /api/v1/scans` | `barcode` | `200`, запись истории с карточкой и оценкой |
| `GET /api/v1/products?barcode=…` | Штрихкод сохранённого товара в URL | `200`, `{product, assessment}` |
| `GET /api/v1/products/recommendations?barcode=…` | Штрихкод сохранённого товара в URL | `200`, массив `{product, assessment}` |
| `GET /api/v1/history` | `q`, `page`, `pageSize` или `limit`, `offset` | `200`, массив записей; по умолчанию до 200 строк |
| `DELETE /api/v1/history/{id}` | — | `204` |
| `DELETE /api/v1/history` | — | `204` |

Запись истории включает `scanCount`: число успешных сканирований этого товара пользователем.

Пример ответа `POST /api/v1/scans`:

```json
{
  "id": "5a46f017-053d-43b9-8602-397c43866d33",
  "date": "2026-11-27T18:05:26.123+00:00",
  "product": {
    "barcode": "4600000000011",
    "name": "Молоко 3,2%",
    "brand": "Простое",
    "image": null,
    "category": "dairy",
    "emoji": "🥛",
    "ingredients": "молоко нормализованное",
    "allergens": "",
    "traces": "",
    "nutrition": {"kcal": 58, "proteins": 2.9, "fat": 3.2, "carbs": 4.7},
    "source": "demo",
    "updatedAt": null
  },
  "assessment": {
    "status": "matches",
    "compositionData": "available",
    "message": "Найдены совпадения в составе или списке аллергенов. Проверьте упаковку.",
    "lists": [
      {"listId": "9afedae7-f148-44fa-8648-ed9852cb3ca5", "name": "Мой список",
       "found": ["Молоко"], "directMatches": ["Молоко"], "traceMatches": []}
    ]
  }
}
```

`date` содержит ISO 8601. Текущий `fmtDate` в `App.js` уже передаёт значение в `new Date(ts)`. Поля БЖУ и калорийности могут быть `null`. `source` принимает `demo` или `openFoodFacts`. При ошибке валидации сервер обычно возвращает `400` с объектом `errors`, при конфликте `409` с `title`. Ошибка авторизации может иметь пустое тело.

## Приёмка на телефоне

1. Зарегистрируйте тестовый аккаунт. Создайте список «Я» и добавьте «Молоко».
2. Выберите демо-код `4600000000011` или введите его вручную. Совпадение должно появиться в карточке и истории. Выберите `4600000000042` для проверки состояния без совпадений.
3. Отсканируйте первый код снова. История должна содержать две записи, а молоко — быть сверху. Откройте его из истории и проверьте, что количество записей сохранилось.
4. Перезапустите Expo. Проверьте восстановление сессии, списка и истории. Войдите под другим аккаунтом и проверьте изоляцию данных.
5. Удалите «Молоко» из списка. При следующем открытии истории совпадение должно исчезнуть. Затем проверьте удаление отдельной записи и очистку всей истории.
6. Проверьте обработку неизвестного кода при работающем внешнем каталоге и сетевой ошибки при остановленном API. Демо-сканирование проверяйте при запущенных API и PostgreSQL.
