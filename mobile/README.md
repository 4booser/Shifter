# Shifter для телефона

Приложение на Expo (SDK 57, Expo Router, CNG: каталогов `ios/` и `android/` в гите нет,
их собирает `expo prebuild` из `app.json` и `app.config.ts`). Говорит с тем же API,
что и сайт.

## Before changing the app

The app is on Expo SDK 57, and Expo's APIs change between SDK versions. Check
every Expo API you use against the documentation for this exact version,
https://docs.expo.dev/versions/v57.0.0/, rather than the latest docs or memory.

## Запуск

```bash
npm ci
npx expo run:ios        # или run:android: debug-сборка на симуляторе или телефоне
npx expo start          # только Metro, если сборка уже стоит
```

Проверки: `npx tsc --noEmit` и `TZ=UTC npm test` (vitest, только чистые модули —
всё, что рисуется, проверяется на устройстве).

## Адрес API

Порядок такой: `EXPO_PUBLIC_API_BASE` → `expo.extra.apiBase` в `app.json`
(`https://shifter.ink`) → `https://shifter.ink`. Сборка, в которой ничего не задали,
ходит на прод, а не в localhost самого телефона.

Для своего сервера на ноутбуке положите рядом с `app.json` файл
`.env.development.local` (он в `.gitignore`):

```bash
EXPO_PUBLIC_API_BASE=http://192.168.1.20:5208   # адрес ноутбука в той же сети
```

Именно `.env.development.local`, а не `.env.local`: `.env.local` читается и при
сборке релизного бандла, то есть и в `eas update`, и адрес ноутбука уехал бы на все
телефоны. Такой бандл `app.config.ts` собрать не даст.

Выпущенная сборка (`!__DEV__`) принимает только публичный адрес по https. С любым
другим она показывает экран «Эта сборка не может работать» и ничего никуда не
отправляет: от этого адреса строятся и ссылки, которые человек отдаёт наружу,
календарный фид и публичный график.

Внизу настроек написаны версия, номер сборки и адрес, с которым собрано приложение.

## Версия приложения

Каждый запрос несёт `X-Shifter-Client: mobile/<версия>+<сборка> (ios|android)`.
При старте и при возвращении в приложение оно спрашивает
`GET /shifter/v1/client-policy`. Ниже `min_supported` вместо приложения стоит экран
«Нужна новая версия», ниже `latest` в настройках появляется строка про обновление.
Правило для веток совместимости на сервере — в корневом README, раздел «Версия
приложения и ветки совместимости».

## Пуши

`registerForPush` просит токен у Expo с явным `projectId` из
`expo.extra.eas.projectId` и отдаёт его серверу (`POST /shifter/v1/push/device`).
Чем это кончилось, видно на экране «Уведомления»:

- симулятор — «переключатели появятся на настоящем телефоне»;
- сборка без EAS-проекта — «уведомления в этой версии ещё не настроены»;
- уведомления выключены в системе — кнопки «Открыть настройки телефона» и «Повторить»;
- система или сервер отказали — «Пуши не подключены» с причиной и «Повторить».

Отказ, который никто не выбирал, уходит на сервер тем же путём, что ошибки сайта
(`POST /shifter/v1/status/client-error`), с версией сборки.

Нажатие на пуш при выгруженном приложении читается через
`getLastNotificationResponse()` один раз и очищается, поэтому открывается нужный
экран, а кнопка «Начать смену» запускает смену.

## Ссылки-приглашения

`https://shifter.ink/join?code=…` и то же на `www` открывают приложение, если оно
установлено (`ios.associatedDomains`, Android `intentFilters` с `autoVerify`).
`src/app/+native-intent.tsx` до выбора экрана переписывает такую ссылку на вкладку
графика, где открывается вступление в команду с подставленным кодом. Кто не вошёл,
сначала входит, код ждёт. `src/app/join.tsx` делает то же для перехода внутри
приложения.
Остальные ссылки (`/g/…`, `/r/…`, `/reset`) остаются браузеру.

Файлы для телефонов отдаёт сервер: `/.well-known/apple-app-site-association` и
`/.well-known/assetlinks.json`, настройки `AppLinks` в `server/appsettings.json`.

## Виджеты

Цель `targets/widget` собирает `@bacons/apple-targets`; каждый файл папки входит в
цель, `PrivacyInfo.xcprivacy` тоже. Виджет читает снимок из App Group
`group.ink.shifter.app`, приложение пишет его через `ExtensionStorage`
(`src/lib/widget-publish.ts`).

## Сборка через EAS

Профили в `eas.json`:

| Профиль | Что это | Канал обновлений |
|---|---|---|
| `development` | debug-сборка для симулятора iOS и эмулятора Android, JS берёт из Metro на той же машине; на свой телефон — `npx expo run:ios --device` | — |
| `preview` | release-сборка для тестировщиков, раздаётся ссылкой | `preview` |
| `production` | сборка для сторов, номер сборки растёт сам | `production` |

Версию (`expo.version` в `app.json`) меняют руками. Номера сборок ведёт EAS
(`cli.appVersionSource: remote`, `autoIncrement` в production): в `app.json` их нет.

JS-исправления едут через EAS Update без стора:

```bash
npx eas-cli update --channel production --environment production --message "что исправлено"
```

`runtimeVersion` идёт по политике `appVersion`: обновление получают только сборки той
же версии. Нативное изменение (новый модуль, плагин, права) требует новой версии в
`app.json` и новой сборки.

```bash
npx eas-cli build --profile production --platform all
npx eas-cli submit --profile production --platform ios      # и android
```

Сборка `production` проверяет конфиг до начала (`app.config.ts`, метка
`SHIFTER_STORE_BUILD` из `eas.json`) и отказывается с понятным сообщением, если нет
`projectId` или адрес API не публичный https; Android-сборка на сервере EAS — ещё и
без `google-services.json`. Релизный бандл (и `eas update`) с адресом не https или из
локальной сети не собирается вовсе.

## Что нужно от владельца

Всё ниже делается в аккаунтах Apple Developer, Google Play и EAS и в коде за вас
не делается. По порядку:

1. **EAS-проект.** В `mobile/`: `npx eas-cli login`, затем `npx eas-cli init`.
   Конфиг динамический (`app.config.ts`), поэтому `eas init` может сказать, что не
   может записать его сам: тогда впишите напечатанный id в `app.json` как
   `"extra": { "apiBase": "https://shifter.ink", "eas": { "projectId": "<id>" } }`.
   После этого `npx expo config --type public` показывает `extra.eas.projectId`,
   а `updates.url` становится `https://u.expo.dev/<id>` сам.
2. **iOS-пуши.** `npx eas-cli credentials -p ios` → Push Notifications → создать или
   загрузить APNs Auth Key (Apple Developer → Keys).
3. **Android-пуши.** В Firebase завести Android-приложение `ink.shifter.app`, скачать
   `google-services.json` и загрузить его в EAS файлом:
   `npx eas-cli env:create --name GOOGLE_SERVICES_JSON --type file --value ./google-services.json --environment production --environment preview`.
   Ключ сервисного аккаунта FCM v1 загрузить через `npx eas-cli credentials -p android`
   → FCM V1.
4. **Приложение в сторах.** Создать запись в App Store Connect (bundle id
   `ink.shifter.app`) и в Play Console (пакет `ink.shifter.app`). Для `eas submit` на
   Android загрузить ключ сервисного аккаунта Play через `eas credentials`; на iOS
   `eas submit` спросит App Store Connect один раз, или впишите `ascAppId` в
   `submit.production.ios` в `eas.json`.
5. **Ссылки на сервере.** В `server/appsettings.json`:
   - `ClientPolicy:Ios:StoreUrl` — `https://apps.apple.com/app/id<номер>` из App Store Connect;
   - `AppLinks:AndroidFingerprints` — SHA-256 ключа, которым Play подписывает приложение
     (Play Console → Тестирование и выпуск → Подпись приложения), вида `AB:CD:…`.
     Если ставите и внутренние сборки через ссылку, добавьте отпечаток ключа EAS
     (`npx eas-cli credentials -p android`).
   После выката проверьте: `curl -i https://shifter.ink/.well-known/assetlinks.json`
   и то же для `www` и `apple-app-site-association` — 200 и `application/json`.
6. **Первая сборка и проверка на телефонах.** `eas build --profile production`,
   TestFlight и внутреннее тестирование Play: пуш-токен регистрируется (на сервере
   появляется устройство), `POST /shifter/v1/push/test` доставляет уведомление, иконка
   в шторке Android — календарь, ссылка `https://shifter.ink/join?code=…` открывает
   приложение.
7. **После публикации.** `ClientPolicy:*:MinSupported` поднимать по правилу из корневого
   README.
