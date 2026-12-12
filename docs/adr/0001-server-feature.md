# ADR 0001. Как устроена фича на сервере

Статус: принято, декабрь 2026.

## Контекст

Сервер — один проект `server/Shifter.csproj`. Слои `Api`, `Application`, `Domain`, `Infrastructure` в нём —
папки, и компилятор договорённость о них не проверяет. Серверную логику писали четырьмя способами сразу:

1. обработчики MediatR — только вход, аккаунт и команды;
2. сервисы на репозиториях `IShifterQuery`/`IShifterCommand` — денежное ядро (`business/Services/*Handler.cs`);
3. сервисы прямо на `ShifterDbContext` — графики, биржа, обмены, планировщик;
4. контроллеры, которые сами ходят в базу.

Правила «куда класть новую функцию» нигде не было, и каждая фича выбирала стиль заново. Разбор id пользователя
из токена был скопирован в 25 контроллеров, а проверка «владелец или менеджер команды» — в каждый командный
сервис своя.

## Решение

**Фича — это сервис в `server/src/Application/Features/<Фича>` и тонкий контроллер.** Сервис зарегистрирован в
`Application/Features/DependencyInjection.cs` и принимает уже разобранный запрос: id вызывающего, тело, параметры.
Контроллер только читает id (`User.UserId()`), собирает запрос, зовёт сервис и выбирает код ответа. Своей логики и
доступа к базе в контроллере нет.

**MediatR нет.** Обработчики входа, аккаунта и команд стали методами сервисов (`SignInService`, `SessionService`,
`AccountService`, `TeamService`, `TeamAdminService`, `JoinRequestService`, `RotaService`, `CoverService`).
Поведений конвейера у медиатора не было, так что он был только вторым способом позвать сервис, а с версии 13 — ещё и
пакетом под RPL-1.5 или договором Lucky Penny. Общий шаг для всех запросов, если понадобится (журнал, транзакция),
делается middleware или фильтром ASP.NET.

**Доступ к данным выбирается по логике, а не по вкусу:**

- где считаются деньги и это нужно проверять без базы — через шов-репозиторий (`IShifterQuery`, `IShifterCommand`,
  `ITeamRepository` и другие). На нём держатся юнит-тесты расчётов на подменах (`tests/Shifter.Tests/Fakes.cs`);
- где логика — чтение и запись без расчётов, — `ShifterDbContext` прямо в сервисе. Отдельный репозиторий ради
  одного запроса — лишний слой;
- в новом классе — один способ из двух. Классы, где уже смешаны оба (`PlannerService`, `TeamService`,
  `SignInService` и другие), переписываются, когда их трогают по делу, а не отдельной правкой.

От репозиториев не отказываемся: без них денежное ядро тестируется только через HTTP на Postgres. Если когда-нибудь
отказываться, сначала нужен план переноса этих тестов (SQLite или `Shifter.Api.Tests`).

**Интерфейсы репозиториев живут в Application** (`Application/Common/Repositories`), реализации — в
`Infrastructure/Repositories`. Application зависит от Infrastructure только через контексты EF
(`ShifterDbContext`, `TokensDbContext`), и это принято сознательно: модель EF живёт в Infrastructure, а порт
поверх `DbContext` в одном проекте не окупается.

**Одно место на каждое общее правило:**

- кто вызывает — `ClaimsPrincipalExtensions.UserId()` и `FindUserId()` в `Api/Extensions`; ими же пользуются
  лимитер запросов и проверка сессии;
- кто ведёт команду — `TeamRoles` (`Owns`, `Manages`, `Leads`, `RequireOwner`, `RequireLead`): дверь, доска
  планировщика, код приглашения и список участников спрашивают его.

**Контроллер — на ресурс.** Маршрут задаёт атрибут действия, а не то, как действия разложены по классам, поэтому
контроллер делится без смены API. Бывший `BusinessController` (52 действия) разбит на `LocationsController`,
`ShiftsController`, `SalesController`, `DaysController`, `PayoutsController`, `ExpensesController`,
`DocumentsController`, `GoalsController`, `EventsController`, `EventTemplatesController`, `WorkHistoryController`.
У всех тег `Business` в описании API (`BusinessApi.Tag`), чтобы сгенерированные для клиентов типы в `shared/api`
не изменились.

## Что держат тесты

`tests/Shifter.Tests/ServerShapeTests.cs`:

- сервер не ссылается на MediatR, и ни один тип не реализует `IRequestHandler`;
- `ClaimTypes.NameIdentifier` в `Api` читает только `ClaimsPrincipalExtensions`;
- `Domain` не ссылается на `Application`, `Infrastructure` и `Api` ни в исходниках, ни в типах членов;
- в `Infrastructure` нет интерфейсов: швы объявляет Application;
- контроллеры, которые ещё принимают контекст EF, перечислены поимённо, и список только сокращается.

`tests/Shifter.Tests/TeamRolesTests.cs` — правило ролей команды.

## Что ещё не приведено к решению

- Десять контроллеров ещё ходят в базу сами: `Assistant`, `Avatar`, `Consents`, `Demo`, `Feed`, `Import`, `Push`,
  `Sessions`, `Share`, `Status` (список в `ServerShapeTests`).
- Действий больше пятнадцати у `GigsController` (26), `PlannerController` (25), `TeamsController` (22),
  `AuthController` (20), `RosterController` (18). Делить их — так же, как `BusinessController`, без смены маршрутов.
- Папка `Features/business` названа в нижнем регистре; переименование в `Business` — отдельной механической правкой.

## Отвергнутые варианты

- **Оставить MediatR с бесплатной лицензией Community.** Код остаётся в двух стилях, а каждое обновление пакета снова
  поднимает вопрос лицензии.
- **Разнести слои по отдельным проектам.** Проверка зависимостей компилятором, но правка всего сервера сразу; пока
  то же держат архитектурные тесты.
- **Убрать репозитории и писать всё на `DbContext`.** Тогда расчёты денег проверяются только на настоящей базе.
