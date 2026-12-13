using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shifter.Api.Extensions;
using Shifter.Application.Common.Time;
using Shifter.Application.Features.Business.DTOs;
using Shifter.Application.Features.Business.Services.Interfaces;

namespace Shifter.Api.Controllers;

// Every route works on the caller's own data; nothing opts out. The routes and
// the Business tag the clients' types are generated under are the ones these
// had when they were one controller.
/// <summary>What the work cost, once or every month.</summary>
[Authorize]
[Route("shifter/v1")]
[Tags(ApiTags.Business)]
public class ExpensesController : ControllerBase
{
    private readonly IExpenseHandler _expenses;
    private readonly UserToday _today;

    public ExpensesController(
        IExpenseHandler expenses,
        UserToday today)
    {
        _expenses = expenses;
        _today = today;
    }

    [HttpGet]
    [Route("expenses")]
    public async Task<ActionResult<ExpenseDto[]>> Expenses(
        [FromQuery] DateOnly from,
        [FromQuery] DateOnly to,
        CancellationToken ct)
        => Ok(await _expenses.ListAsync(User.UserId(), from, to, ct));

    /// <summary>What the work cost: the taxi home, the shoes, the shirt with the logo.</summary>
    [HttpPost]
    [Route("expenses")]
    public async Task<ActionResult<ExpenseDto>> AddExpense(
        [FromBody] ExpenseCreateDto request,
        CancellationToken ct)
        => Ok(await _expenses.CreateAsync(request, User.UserId(), ct));

    /// <summary>Costs that come round: a travel pass, a locker, the whip-round for the staff room.</summary>
    [HttpGet]
    [Route("expenses/rules")]
    public async Task<ActionResult<ExpenseRuleDto[]>> ExpenseRules(CancellationToken ct)
        => Ok(await _expenses.RulesAsync(User.UserId(), await TodayAsync(ct), ct));

    [HttpPost]
    [Route("expenses/rules")]
    public async Task<ActionResult<ExpenseRuleDto>> AddExpenseRule(
        [FromBody] ExpenseRuleSaveDto request,
        CancellationToken ct)
        => Ok(await _expenses.CreateRuleAsync(request, User.UserId(), await TodayAsync(ct), ct));

    [HttpPut]
    [Route("expenses/rules/{id:int}")]
    public async Task<ActionResult<ExpenseRuleDto>> UpdateExpenseRule(
        int id,
        [FromBody] ExpenseRuleSaveDto request,
        CancellationToken ct)
        => Ok(await _expenses.UpdateRuleAsync(request, User.UserId(), id, await TodayAsync(ct), ct));

    /// <summary>One month off, one button.</summary>
    [HttpPut]
    [Route("expenses/rules/{id:int}/skip")]
    public async Task<ActionResult<ExpenseRuleDto>> SkipExpense(
        int id,
        [FromQuery] DateOnly day,
        [FromQuery] bool skipped,
        CancellationToken ct)
        => Ok(await _expenses.SkipAsync(User.UserId(), id, day, skipped, await TodayAsync(ct), ct));

    [HttpDelete]
    [Route("expenses/rules/{id:int}")]
    public async Task<ActionResult> DeleteExpenseRule(
        int id,
        CancellationToken ct)
    {
        await _expenses.DeleteRuleAsync(User.UserId(), id, ct);

        return NoContent();
    }

    [HttpDelete]
    [Route("expenses/{id:int}")]
    public async Task<ActionResult> DeleteExpense(
        int id,
        CancellationToken ct)
    {
        await _expenses.DeleteAsync(User.UserId(), id, ct);

        return NoContent();
    }

    /// <summary>The day where the person asking is, rather than in UTC or in Kyiv.</summary>
    private Task<DateOnly> TodayAsync(CancellationToken ct) => _today.OfAsync(User.UserId(), ct);
}
