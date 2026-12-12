# ADR 0001. Как устроена фича на сервере

Статус: принято, декабрь 2026.

## Контекст

Сервер — один проект `server/Shifter.csproj`. Слои `Api`, `Application`, `Domain`, `Infrastructure` в нём —
папки, и компилятор договорённость о них не проверяет. Серверную логику писали четырьмя способами сразу:

1. обработчики MediatR — только вход, аккаунт и команды;
2. сервисы на репозиториях `IShifterQuery`/`IShifterCommand` — денежное ядро (`Business/Services/*Handler.cs`);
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
- в одном классе — один способ из двух. Что классу нужно с другой стороны, он просит у сервиса, у которого это
  есть, а не берёт второй способ себе. Так приведены все классы, где оба были смешаны:
  - вход и сессии ходят в токены только через `ITokenQuery`/`ITokenCommand` — команда заодно сбрасывает кэш
    сессий (`SessionGate`). `AccountSessions` перешёл на них целиком; `PasswordResetService` работает со своими
    таблицами через контекст, а все входы аккаунта завершает через `AccountSessions`; `SessionService` снимает
    телефоны и браузеры через `PushDevices` и `BrowserSubscriptions`; `SignInService` выдаёт билет второго шага
    через `TwoFactorService`, а пригласившего ищет через `IUserQuery`;
  - фоновые проходы: `DemoSweeper` и `MonthlyLetterService` читают и помечают аккаунты через `IUserQuery`/
    `IUserCommand`, `SignInSweeper` чистит ссылки сброса через `PasswordResetService`, `PushScheduler` читает место
    работы через контекст, как всё остальное в нём;
  - деньги по календарю (`PapersService`, `ChronicleService`, `TaxService`) читаются через `IShifterQuery` —
    дни там приводятся к поясу человека; выплаты по дню получения — `GetPayoutsReceivedAsync`. Налоговые профили
    без расчётов вынесены в `TaxProfiles` на контексте;
  - команды: заявки на вход, привязка к месту и проверка своего места — методы `ITeamRepository`, потому что на
    нём уже стоят команда, подмены и их юнит-тесты; «сегодня» уходящего участника считает `UserToday`;
    выходы на подработки команды (`GigOutings`) — сервис на контексте;
  - смена, поставленная в день извне календаря (бот, принятое назначение планировщика), идёт через
    `ShiftPlacer`: он сливает её в день через `IShifterCommand` и пишет строку истории, так что `PlannerService` и
    бот остаются на контексте.

От репозиториев не отказываемся: без них денежное ядро тестируется только через HTTP на Postgres. Если когда-нибудь
отказываться, сначала нужен план переноса этих тестов (SQLite или `Shifter.Api.Tests`).

**Интерфейсы репозиториев живут в Application** (`Application/Common/Repositories`), реализации — в
`Infrastructure/Repositories`. Application зависит от Infrastructure только через контекст EF
(`ShifterDbContext`), и это принято сознательно: модель EF живёт в Infrastructure, а порт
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
Так же разделены и остальные контроллеры больше пятнадцати действий:

- `GigsController` (26) → `GigsController` (объявления), `GigMarketController`, `GigRepliesController`,
  `GigReviewsController`, `GigSeekersController`, `GigReportsController`;
- `PlannerController` (25) → `PlannerController` (неделя), `PlannerAssignmentsController`, `PlannerPoolController`,
  `PlannerHandoverController`, `PlannerLeaveController`;
- `TeamsController` (22) → `TeamsController` (команда), `TeamJoinRequestsController`, `TeamMembersController`,
  `TeamRotaController`;
- `AuthController` (20) → `AuthController` (вход и выход), `PasswordResetController`, `TwoFactorController`,
  `AuthSettingsController`;
- `RosterController` (18) → `RosterController` (графики), `RosterMonthController`, `RosterStaffController`.

Тег в описании API остаётся тем, каким был у области, пока она была одним контроллером (`ApiTags`: `Business`,
`Gigs`, `Planner`, `Teams`, `Auth`, `Roster`), поэтому `shared/api` и сгенерированные для клиентов типы не
изменились.

## Что держат тесты

`tests/Shifter.Tests/ServerShapeTests.cs`:

- сервер не ссылается на MediatR, и ни один тип не реализует `IRequestHandler`;
- `ClaimTypes.NameIdentifier` в `Api` читает только `ClaimsPrincipalExtensions`;
- `Domain` не ссылается на `Application`, `Infrastructure` и `Api` ни в исходниках, ни в типах членов;
- в `Infrastructure` нет интерфейсов: швы объявляет Application;
- ни один контроллер не принимает контекст EF ни в конструкторе, ни через `[FromServices]`;
- ни в одном файле `Application` и `Api` контекст EF не встречается вместе с интерфейсом репозитория из
  `Application/Common/Repositories` (комментарии не в счёт): класс, статический помощник и фоновый проход,
  достающий зависимости из своего scope, ходят в базу одним способом;
- ни у одного контроллера нет больше пятнадцати действий.

`tests/Shifter.Tests/TeamRolesTests.cs` — правило ролей команды.

## Что ещё не приведено к решению

- Четыре контроллера берут репозиторий сами, мимо сервиса: `AuthSettingsController` (`IUserQuery`/`IUserCommand`
  для цели, копилки, цветов и отдыха), `PayoutsController` (`IShifterCommand`), `WorkHistoryController` и
  `ShareController` (`IShifterQuery`). Контекст EF они не берут, поэтому тест контроллеров их не ловит; вынести
  это в сервисы фич — отдельной правкой.

## Отвергнутые варианты

- **Оставить MediatR с бесплатной лицензией Community.** Код остаётся в двух стилях, а каждое обновление пакета снова
  поднимает вопрос лицензии.
- **Разнести слои по отдельным проектам.** Проверка зависимостей компилятором, но правка всего сервера сразу; пока
  то же держат архитектурные тесты.
- **Убрать репозитории и писать всё на `DbContext`.** Тогда расчёты денег проверяются только на настоящей базе.
