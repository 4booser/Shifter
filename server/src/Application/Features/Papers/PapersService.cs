using System.Globalization;
using System.Text;

using Microsoft.EntityFrameworkCore;

using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Common.Look;
using Shifter.Application.Common.Time;
using Shifter.Domain.Entities;
using Shifter.Domain.Payroll;
using Shifter.Infrastructure.Persistence.DbContexts;
using Shifter.Application.Common.Repositories;

namespace Shifter.Application.Features.Papers;

/// <summary>The papers: an income statement as a PDF, and a CSV an accountant can take without a conversation.</summary>
public sealed class PapersService
{
    private readonly ShifterDbContext _db;
    private readonly IShifterQuery _query;
    private readonly UserToday _today;

    static PapersService() => QuestPDF.Settings.License = LicenseType.Community;

    public PapersService(ShifterDbContext db, IShifterQuery query, UserToday today)
    {
        _db = db;
        _query = query;
        _today = today;
    }

    /// <summary>One month in one currency: the places paid in it, and what arrived in it.</summary>
    private sealed record MonthRow(
        string Month, string Currency, int Days, double Hours, decimal Earned, decimal Tips, decimal Paid);

    /// <summary>The months of the period, one row per month and currency. Money in two currencies is never one number.</summary>
    private async Task<(User Who, MonthRow[] Months)> GatherAsync(
        int userId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var who = await _db.Users.AsNoTracking()
            .FirstOrDefaultAsync(user => user.Id == userId, ct)
            ?? throw new NotFoundException("No such account.", ErrorCodes.AuthNoAccount);

        // Read the way the calendar reads them, and each month added up the
        // way the calendar adds that month up: the statement and the CSV say
        // what the screen says, a currency at a time. Shifts with their night
        // and holiday premium, overtime, sales, tips and the share of weekly
        // and monthly wages, less tip-out and deductions.
        //
        // A monthly wage is shared between every day worked in its calendar
        // month, so the first and the last month of the statement are read
        // whole even when the statement opens or closes inside them.
        var (contextFrom, contextTo) = PeriodSalary.ContextOf(from, to);

        var days = await _query.GetDaysInRangeAsync(userId, contextFrom, contextTo, ct);

        // Archived places too: the money earned at a place since left is
        // still in the period.
        var places = (await _query.GetLocationsAsync(userId, true, ct)).ToDictionary(place => place.Id);

        // A running month's wage is shared out to the person's own date, as
        // the calendar shares it, or the paper and the screen disagree for
        // the hours their evening and Kyiv's are on different days.
        var today = await _today.OfAsync(userId, ct);

        var rows = Earnings.ByMonth(days, places, from, to, today)
            .Select(month => new MonthRow(
                month.Month, month.Currency, month.Days, month.Hours, month.Earned, month.Tips, 0m))
            .ToList();

        // What arrived, in the currency it arrived in. Money often arrives in
        // a month with no work in it — the last settlement after leaving a
        // place, December's wage paid in January — or in a currency nothing
        // was earned in that month; such a row has nothing earned, or what
        // came in would vanish from the paper that is meant to show it.
        var paid = (await _db.Payouts.AsNoTracking()
                .Where(payout => payout.UserId == userId
                    && payout.ReceivedOn >= from && payout.ReceivedOn <= to)
                .ToArrayAsync(ct))
            .GroupBy(payout => (Month: payout.ReceivedOn.ToString("yyyy-MM"), Currency: Earnings.CurrencyOf(payout.Currency)))
            .ToDictionary(group => group.Key, group => group.Sum(payout => payout.Amount));

        foreach (var ((month, currency), amount) in paid)
        {
            var at = rows.FindIndex(row => row.Month == month && row.Currency == currency);

            if (at >= 0)
                rows[at] = rows[at] with { Paid = amount };
            else
                rows.Add(new MonthRow(month, currency, 0, 0, 0m, 0m, amount));
        }

        return (who, rows
            .OrderBy(row => row.Month, StringComparer.Ordinal)
            .ThenBy(row => row.Currency, StringComparer.Ordinal)
            .ToArray());
    }

    /// <summary>The CSV an accountant takes without a conversation: the most boring spreadsheet money can be written in.</summary>
    public async Task<string> AccountantCsvAsync(
        int userId, DateOnly from, DateOnly to, string lang, CancellationToken ct)
    {
        var (_, months) = await GatherAsync(userId, from, to, ct);

        var uk = lang == "uk";
        string T(string ru, string ua) => uk ? ua : ru;

        /* The separator and the decimal mark have to agree. */
        var culture = CultureInfo.GetCultureInfo(uk ? "uk-UA" : "ru-RU");
        string Number(decimal value) => value.ToString("0.##", culture);

        // A row per month and currency, the currency in a column of its own:
        // a column added up by an accountant must not add zlotys to hryvnia.
        var sheet = new StringBuilder(
            T("Месяц;Валюта;Дней;Часов;Начислено;Из них чаевые;Поступило\r\n",
              "Місяць;Валюта;Днів;Годин;Нараховано;З них чайові;Надійшло\r\n"));

        foreach (var row in months)
        {
            sheet
                .Append(row.Month).Append(';')
                .Append(row.Currency).Append(';')
                .Append(row.Days).Append(';')
                .Append(Number((decimal)row.Hours)).Append(';')
                .Append(Number(row.Earned)).Append(';')
                .Append(Number(row.Tips)).Append(';')
                .Append(Number(row.Paid))
                .Append("\r\n");
        }

        return "\uFEFF" + sheet;
    }

    /// <summary>The statement, as a file a landlord or a consulate will accept looking at.</summary>
    public async Task<byte[]> IncomeStatementAsync(
        int userId, DateOnly from, DateOnly to, string lang, CancellationToken ct)
    {
        var (who, months) = await GatherAsync(userId, from, to, ct);

        // Only a period with neither work nor money in it has nothing to show.
        if (months.Length == 0)
            throw new ValidationException("Nothing recorded in that period.");

        var uk = lang == "uk";

        string T(string ru, string ua) => uk ? ua : ru;

        // Each currency is totalled on its own. A single figure across them
        // would add zlotys to hryvnia as if they were the same money; the
        // paper says what came to what, in what.
        var currencies = months.Select(row => row.Currency).Distinct().Order(StringComparer.Ordinal).ToArray();
        var culture = CultureInfo.GetCultureInfo(uk ? "uk-UA" : "ru-RU");

        string Money(decimal value, string currency) => $"{value.ToString("#,##0.00", culture)} {currency}";

        string MonthName(string key)
        {
            var date = DateOnly.Parse($"{key}-01");

            return date.ToString("MMMM yyyy", culture);
        }

        var document = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(46);
                page.DefaultTextStyle(style => style.FontSize(10.5f).FontColor(Paper.Text));

                page.Header().Column(column =>
                {
                    column.Item().Text(T("Выписка о доходах", "Виписка про доходи"))
                        .FontSize(20).Bold();
                    column.Item().PaddingTop(2).Text(
                            $"{who.FirstName} {who.LastName}".Trim()
                            + $" · {from:dd.MM.yyyy} — {to:dd.MM.yyyy}")
                        .FontSize(11).FontColor(Paper.Muted);

                    // The honesty line, at the top rather than the bottom:
                    // this paper works because of what it admits, not despite.
                    column.Item().PaddingTop(6).Text(T(
                            "Составлено по записям владельца аккаунта в приложении Shifter. "
                            + "Начислено — как в календаре приложения: смены с надбавками и переработкой, оклад, "
                            + "продажи и чаевые за вычетом отчислений с чаевых и удержаний, до удержания налога.",
                            "Складено за записами власника акаунта в застосунку Shifter. "
                            + "Нараховано — як у календарі застосунку: зміни з надбавками й понаднормовими, оклад, "
                            + "продажі й чайові за вирахуванням відрахувань із чайових і утримань, до утримання податку."))
                        .FontSize(9).FontColor(Paper.Faint);

                    if (currencies.Length > 1)
                    {
                        column.Item().PaddingTop(2).Text(T(
                                "Суммы в разных валютах указаны отдельно и не складываются.",
                                "Суми в різних валютах наведено окремо, вони не додаються."))
                            .FontSize(9).FontColor(Paper.Faint);
                    }

                    column.Item().PaddingTop(10).LineHorizontal(0.8f).LineColor(Paper.Border);
                });

                page.Content().PaddingVertical(14).Column(column =>
                {
                    column.Item().Table(table =>
                    {
                        table.ColumnsDefinition(columns =>
                        {
                            columns.RelativeColumn(3);
                            columns.RelativeColumn(1.2f);
                            columns.RelativeColumn(1.2f);
                            columns.RelativeColumn(2.6f);
                            columns.RelativeColumn(2.6f);
                        });

                        void Head(string text) => table.Cell()
                            .BorderBottom(0.8f).BorderColor(Paper.BorderStrong).PaddingBottom(4)
                            .Text(text).FontSize(9).Bold().FontColor(Paper.Muted);

                        Head(T("Месяц", "Місяць"));
                        Head(T("Дней", "Днів"));
                        Head(T("Часов", "Годин"));
                        Head(T("Начислено", "Нараховано"));
                        Head(T("Поступило", "Надійшло"));

                        foreach (var row in months)
                        {
                            table.Cell().PaddingVertical(4).Text(MonthName(row.Month));
                            table.Cell().PaddingVertical(4).Text($"{row.Days}");
                            table.Cell().PaddingVertical(4).Text(
                                row.Hours.ToString("0.#", culture));
                            table.Cell().PaddingVertical(4).Text(Money(row.Earned, row.Currency));
                            table.Cell().PaddingVertical(4).Text(
                                row.Paid != 0m ? Money(row.Paid, row.Currency) : "—");
                        }
                    });

                    var first = true;

                    foreach (var currency in currencies)
                    {
                        column.Item().PaddingTop(first ? 12 : 4).AlignRight().Text(text =>
                        {
                            text.Span(T("Итого начислено: ", "Разом нараховано: "))
                                .FontSize(11);
                            text.Span(Money(months.Where(row => row.Currency == currency).Sum(row => row.Earned), currency))
                                .FontSize(13).Bold();
                        });

                        first = false;
                    }

                    foreach (var currency in currencies)
                    {
                        column.Item().PaddingTop(4).AlignRight().Text(text =>
                        {
                            text.Span(T("Итого поступило: ", "Разом надійшло: "))
                                .FontSize(11);
                            text.Span(Money(months.Where(row => row.Currency == currency).Sum(row => row.Paid), currency))
                                .FontSize(13).Bold();
                        });
                    }
                });

                page.Footer().Column(column =>
                {
                    column.Item().LineHorizontal(0.5f).LineColor(Paper.Border);
                    column.Item().PaddingTop(6).Text(T(
                            $"Сформировано {DateTime.UtcNow:dd.MM.yyyy} · shifter.ink · Документ не является справкой работодателя.",
                            $"Сформовано {DateTime.UtcNow:dd.MM.yyyy} · shifter.ink · Документ не є довідкою роботодавця."))
                        .FontSize(8).FontColor(Paper.Faint);
                });
            });
        });

        return document.GeneratePdf();
    }
}
