using System.Text.Json;

using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using Npgsql;

using Serilog.Events;
using Serilog.Parsing;

using Shifter.Api.Middlewares;

using Xunit;

namespace Shifter.Tests;

/// <summary>A write the database turned down because another got there first is a conflict to reload, not a server failure, and the log does not page anybody over it.</summary>
public class ConcurrentWriteAnswerTests
{
    private sealed class Kept : ILogger<GlobalExceptionMiddleware>
    {
        public readonly List<LogLevel> Levels = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Levels.Add(logLevel);
    }

    private static async Task<(int Status, JsonElement Body, LogLevel Logged)> AnswerAsync(Exception thrown)
    {
        var log = new Kept();
        var middleware = new GlobalExceptionMiddleware(_ => throw thrown, log);
        var context = new DefaultHttpContext();

        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        context.Response.Body.Position = 0;

        var body = await JsonDocument.ParseAsync(context.Response.Body);

        return (context.Response.StatusCode, body.RootElement.Clone(), Assert.Single(log.Levels));
    }

    private static DbUpdateException Refused(string sqlState)
        => new("An error occurred while saving the entity changes.", new PostgresException(
            "duplicate key value violates unique constraint \"IX_Days_UserId_Date\"", "ERROR", "ERROR", sqlState));

    [Theory]
    [InlineData(PostgresErrorCodes.UniqueViolation)]
    [InlineData(PostgresErrorCodes.ForeignKeyViolation)]
    public async Task A_key_another_write_took_first_answers_409_and_logs_a_warning(string sqlState)
    {
        var (status, body, logged) = await AnswerAsync(Refused(sqlState));

        Assert.Equal(StatusCodes.Status409Conflict, status);
        Assert.Equal(GlobalExceptionMiddleware.Concurrent, body.GetProperty("code").GetString());
        Assert.Equal(LogLevel.Warning, logged);

        // Not the constraint's name: that says more about the schema than
        // about what happened.
        Assert.DoesNotContain("IX_", body.GetProperty("message").GetString());
    }

    [Fact]
    public async Task A_row_that_moved_under_a_write_answers_409()
    {
        var (status, body, logged) = await AnswerAsync(new DbUpdateConcurrencyException("The row moved."));

        Assert.Equal(StatusCodes.Status409Conflict, status);
        Assert.Equal(GlobalExceptionMiddleware.Concurrent, body.GetProperty("code").GetString());
        Assert.Equal(LogLevel.Warning, logged);
    }

    [Fact]
    public async Task Any_other_database_failure_stays_a_500()
    {
        // A check constraint is the code's own mistake, not a race.
        var (status, _, logged) = await AnswerAsync(Refused(PostgresErrorCodes.CheckViolation));

        Assert.Equal(StatusCodes.Status500InternalServerError, status);
        Assert.Equal(LogLevel.Error, logged);
    }

    [Fact]
    public async Task A_failure_of_the_server_s_own_carries_a_code_the_client_can_say_in_its_language()
    {
        // The message is English and stays so for the log; the reader gets
        // the code, which the dictionary turns into their language.
        var (status, body, _) = await AnswerAsync(new InvalidOperationException("Something nobody expected."));

        Assert.Equal(StatusCodes.Status500InternalServerError, status);
        Assert.Equal(GlobalExceptionMiddleware.ServerError, body.GetProperty("code").GetString());
        Assert.Equal("Internal server error.", body.GetProperty("message").GetString());
        // Absent rather than null: every other refusal reads as it did.
        Assert.False(body.TryGetProperty("count", out _));
    }

    [Fact]
    public async Task A_refusal_about_a_number_sends_the_number_beside_its_code()
    {
        var (status, body, _) = await AnswerAsync(new Shifter.Application.Common.Exceptions.ConflictException(
            "3 shifts still use this place.", "location.in_use", 3));

        Assert.Equal(StatusCodes.Status409Conflict, status);
        Assert.Equal("location.in_use", body.GetProperty("code").GetString());
        Assert.Equal(3, body.GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task A_key_a_bulk_write_met_answers_409_as_well()
    {
        // A bulk update or delete is not wrapped in a save's exception.
        var (status, body, _) = await AnswerAsync(new PostgresException(
            "insert or update violates foreign key constraint", "ERROR", "ERROR", PostgresErrorCodes.ForeignKeyViolation));

        Assert.Equal(StatusCodes.Status409Conflict, status);
        Assert.Equal(GlobalExceptionMiddleware.Concurrent, body.GetProperty("code").GetString());
    }

    private static LogEvent Line(string source, Exception exception)
        => new(
            DateTimeOffset.UtcNow,
            LogEventLevel.Error,
            exception,
            new MessageTemplateParser().Parse("Failed executing DbCommand"),
            [new LogEventProperty("SourceContext", new ScalarValue(source))]);

    [Fact]
    public void EF_reporting_a_write_another_beat_is_left_out_of_the_log_and_nothing_else_is()
    {
        Assert.True(GlobalExceptionMiddleware.IsEfReportingAnotherWrite(
            Line("Microsoft.EntityFrameworkCore.Database.Command", Refused(PostgresErrorCodes.UniqueViolation).InnerException!)));
        Assert.True(GlobalExceptionMiddleware.IsEfReportingAnotherWrite(
            Line("Microsoft.EntityFrameworkCore.Update", Refused(PostgresErrorCodes.UniqueViolation))));

        // A real failure from EF stays, and so does the same race told by
        // anybody else.
        Assert.False(GlobalExceptionMiddleware.IsEfReportingAnotherWrite(
            Line("Microsoft.EntityFrameworkCore.Update", Refused(PostgresErrorCodes.CheckViolation))));
        Assert.False(GlobalExceptionMiddleware.IsEfReportingAnotherWrite(
            Line("Shifter.Api.Middlewares.GlobalExceptionMiddleware", Refused(PostgresErrorCodes.UniqueViolation))));
    }
}
