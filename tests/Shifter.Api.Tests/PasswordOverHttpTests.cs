using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Application.Features.Auth.Services;
using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>A password over real HTTP. Whatever registration, a reset or a change takes, sign-in takes too — and sign-in still takes what they took before they shared one rule.</summary>
[Collection("api")]
public sealed class PasswordOverHttpTests(Api api)
{
    private const string Register = "/shifter/v1/auth/user/register";
    private const string SignIn = "/shifter/v1/auth/user/login";
    private const string Reset = "/shifter/v1/auth/password/reset";
    private const string Change = "/shifter/v1/account/password";

    /// <summary>What <see cref="Api.SignInAsync"/> registers an account with.</summary>
    private const string First = "Integration1@x";

    private static readonly string TooShort = new('a', PasswordRules.MinLength - 1);
    private static readonly string TooLongInLatin = new('a', PasswordRules.MaxBytes + 1);
    private static readonly string TooLongInCyrillic = new('я', PasswordRules.MaxBytes / 2 + 1);

    /// <summary>Passwords on the edges of the rule, each ending in a letter of its own, so that a comparison which stopped short of the end would be seen.</summary>
    public static TheoryData<string, string> OnTheBounds => new()
    {
        { "the shortest", new string('a', PasswordRules.MinLength - 1) + "Z" },
        { "the longest in Latin letters", new string('a', PasswordRules.MaxBytes - 1) + "Z" },
        { "the longest in Cyrillic letters", new string('я', PasswordRules.MaxBytes / 2 - 1) + "Ж" },
        { "words, spaces and punctuation", "Мой новый пароль 2026!" },
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<HttpResponseMessage> EnterAsync(string login, string password)
        => api.CreateClient().PostAsJsonAsync(SignIn, new { login, password }, Ct);

    /// <summary>The same password with its last letter changed.</summary>
    private static string Near(string password) => password[..^1] + (password[^1] == 'x' ? 'y' : 'x');

    private async Task SignsInAsync(string login, string password)
    {
        var entered = await EnterAsync(login, password);

        Assert.True(
            entered.StatusCode == HttpStatusCode.OK,
            $"{(int)entered.StatusCode}: {await entered.Content.ReadAsStringAsync(Ct)}");

        // Every letter of it counts, the last one too.
        Assert.Equal(HttpStatusCode.Unauthorized, (await EnterAsync(login, Near(password))).StatusCode);
    }

    private static async Task RefusedAsync(HttpResponseMessage response, string code)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(code, body.GetProperty("code").GetString());
    }

    /// <summary>Asks for a reset letter and reads its token out of the answer, where the development host puts it.</summary>
    private async Task<string> ResetTokenAsync(Api.Signed signed)
    {
        var email = $"{signed.Login}@example.test";

        // The address has to be on the account before the form can find it.
        var attach = await signed.Client.PutAsJsonAsync("/shifter/v1/account/avatar/email", new { email }, Ct);

        Assert.Equal(HttpStatusCode.OK, attach.StatusCode);

        var asked = await api.CreateClient().PostAsJsonAsync("/shifter/v1/auth/password/forgot", new { email }, Ct);
        var body = await asked.Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.True(
            body.TryGetProperty("dev_token", out var token),
            "dev reveals the token; without it this test cannot see the letter");

        return token.GetString()!;
    }

    // ==== What is set is what signs in ====

    [Theory]
    [MemberData(nameof(OnTheBounds))]
    public async Task A_password_a_reset_took_signs_in(string which, string password)
    {
        var signed = await api.SignInAsync("resetpw");
        var token = await ResetTokenAsync(signed);

        var reset = await api.CreateClient().PostAsJsonAsync(Reset, new { token, password }, Ct);

        Assert.True(reset.StatusCode == HttpStatusCode.NoContent, $"{which}: {(int)reset.StatusCode}");

        await SignsInAsync(signed.Login, password);

        Assert.Equal(HttpStatusCode.Unauthorized, (await EnterAsync(signed.Login, First)).StatusCode);
    }

    [Theory]
    [MemberData(nameof(OnTheBounds))]
    public async Task A_password_a_change_took_signs_in(string which, string password)
    {
        var signed = await api.SignInAsync("changepw");

        var changed = await signed.Client.PutAsJsonAsync(
            Change, new { current_password = First, new_password = password }, Ct);

        Assert.True(changed.StatusCode == HttpStatusCode.OK, $"{which}: {(int)changed.StatusCode}");

        await SignsInAsync(signed.Login, password);

        Assert.Equal(HttpStatusCode.Unauthorized, (await EnterAsync(signed.Login, First)).StatusCode);
    }

    [Theory]
    [MemberData(nameof(OnTheBounds))]
    public async Task A_password_registration_took_signs_in(string which, string password)
    {
        var login = $"regpw{Random.Shared.Next(100_000, 999_999)}";

        var registered = await api.CreateClient().PostAsJsonAsync(
            Register, new { login, password, first_name = "Тест", last_name = "Тестов" }, Ct);

        Assert.True(registered.IsSuccessStatusCode, $"{which}: {(int)registered.StatusCode}");

        await SignsInAsync(login, password);
    }

    // ==== What may not be set is refused in every place alike ====

    [Fact]
    public async Task Registration_refuses_a_password_outside_the_bounds()
    {
        var client = api.CreateClient();

        object Account(string password) => new
        {
            login = $"regno{Random.Shared.Next(100_000, 999_999)}",
            password,
            first_name = "Тест",
            last_name = "Тестов",
        };

        await RefusedAsync(await client.PostAsJsonAsync(Register, Account(TooShort), Ct), "auth.password.short");
        await RefusedAsync(await client.PostAsJsonAsync(Register, Account(TooLongInLatin), Ct), "auth.password.long");
        await RefusedAsync(await client.PostAsJsonAsync(Register, Account(TooLongInCyrillic), Ct), "auth.password.long");
    }

    [Fact]
    public async Task A_change_refuses_a_password_outside_the_bounds_and_changes_nothing()
    {
        var signed = await api.SignInAsync("changeno");

        Task<HttpResponseMessage> ChangeAsync(string password) => signed.Client.PutAsJsonAsync(
            Change, new { current_password = First, new_password = password }, Ct);

        await RefusedAsync(await ChangeAsync(TooShort), "auth.password.short");
        await RefusedAsync(await ChangeAsync(TooLongInLatin), "auth.password.long");
        await RefusedAsync(await ChangeAsync(TooLongInCyrillic), "auth.password.long");

        Assert.Equal(HttpStatusCode.OK, (await EnterAsync(signed.Login, First)).StatusCode);
    }

    [Fact]
    public async Task A_reset_refuses_a_password_outside_the_bounds_and_the_link_stays_good()
    {
        var signed = await api.SignInAsync("resetno");
        var token = await ResetTokenAsync(signed);
        var anonymous = api.CreateClient();

        Task<HttpResponseMessage> ResetAsync(string password)
            => anonymous.PostAsJsonAsync(Reset, new { token, password }, Ct);

        await RefusedAsync(await ResetAsync(TooShort), "auth.password.short");
        await RefusedAsync(await ResetAsync(TooLongInLatin), "auth.password.long");
        await RefusedAsync(await ResetAsync(TooLongInCyrillic), "auth.password.long");

        // Nothing was spent on the refusals: the same link takes a password
        // that may be set.
        Assert.Equal(HttpStatusCode.NoContent, (await ResetAsync("Fresh1@xxxx")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await EnterAsync(signed.Login, "Fresh1@xxxx")).StatusCode);
    }

    // ==== Sign-in asks less than any of them ====

    [Fact]
    public async Task A_password_set_before_there_was_one_rule_still_signs_in()
    {
        var signed = await api.SignInAsync("oldrule");

        string[] kept =
        [
            // Another alphabet, spaces, punctuation.
            "Мой новый пароль 2026!",
            // What a password manager makes, at a length of its choosing.
            "Xk3p-Zq9w_Lm4t!Rv7y@Nb2s",
            // Longer than can be set now, in either alphabet.
            new string('k', 99) + "Q",
            new string('я', 39) + "Ж",
        ];

        foreach (string password in kept)
        {
            // Stored as a reset or a change stored it then: hashed as it came.
            using (var scope = api.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ShifterDbContext>();
                var user = await db.Users.SingleAsync(row => row.Login == signed.Login, Ct);

                user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(password);

                await db.SaveChangesAsync(Ct);
            }

            var entered = await EnterAsync(signed.Login, password);

            Assert.True(
                entered.StatusCode == HttpStatusCode.OK,
                $"{(int)entered.StatusCode} for a password of {password.Length} characters: "
                + await entered.Content.ReadAsStringAsync(Ct));
        }
    }

    [Fact]
    public async Task A_wrong_password_is_a_wrong_password_whatever_it_is_made_of()
    {
        var signed = await api.SignInAsync("anyshape");

        foreach (string password in new[] { "Не тот пароль!", new string('n', 40) })
        {
            var miss = await EnterAsync(signed.Login, password);
            var body = await miss.Content.ReadFromJsonAsync<JsonElement>(Ct);

            Assert.Equal(HttpStatusCode.Unauthorized, miss.StatusCode);
            Assert.Equal("auth.invalid", body.GetProperty("code").GetString());
        }

        // The one bound sign-in has of its own is on what it is willing to
        // read, far above anything that was ever set.
        var endless = await EnterAsync(signed.Login, new string('a', PasswordRules.MaxSignInLength + 1));

        Assert.Equal(HttpStatusCode.BadRequest, endless.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await EnterAsync(signed.Login, "")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await EnterAsync(signed.Login, First)).StatusCode);
    }

    // ==== One letter, two ways to type it ====

    /// <summary>«й» and «ё» as one character each, the way most keyboards type them.</summary>
    private const string Composed = "Пароль йод ёж 2026";

    /// <summary>The same letters as a letter and a mark after it, the way some systems hand them over.</summary>
    private static readonly string Decomposed = Composed.Normalize(System.Text.NormalizationForm.FormD);

    [Fact]
    public async Task A_password_signs_in_however_its_letters_were_typed_when_it_was_set()
    {
        Assert.NotEqual(Composed, Decomposed);

        foreach (string typedAtRegistration in new[] { Composed, Decomposed })
        {
            var login = $"nfcpw{Random.Shared.Next(100_000, 999_999)}";

            var registered = await api.CreateClient().PostAsJsonAsync(
                Register, new { login, password = typedAtRegistration, first_name = "Тест" }, Ct);

            Assert.True(registered.IsSuccessStatusCode, $"{(int)registered.StatusCode}");

            await SignsInAsync(login, Composed);
            await SignsInAsync(login, Decomposed);
        }
    }

    [Fact]
    public async Task A_change_takes_the_current_password_in_either_form_and_keeps_the_new_one_in_both()
    {
        var signed = await api.SignInAsync("nfcchange");

        var changed = await signed.Client.PutAsJsonAsync(
            Change, new { current_password = First, new_password = Decomposed }, Ct);

        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);

        await SignsInAsync(signed.Login, Composed);

        var again = await signed.Client.PutAsJsonAsync(
            Change, new { current_password = Composed, new_password = First }, Ct);

        Assert.True(again.StatusCode == HttpStatusCode.OK, $"{(int)again.StatusCode}");
    }

    [Fact]
    public async Task A_password_hashed_as_it_was_typed_before_still_signs_in_in_the_other_form()
    {
        var signed = await api.SignInAsync("nfcold");

        foreach (var (stored, typed) in new[] { (Decomposed, Composed), (Composed, Decomposed) })
        {
            // As every password was stored before: hashed as it came, in
            // whatever form the keyboard of the day sent it.
            using (var scope = api.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ShifterDbContext>();
                var user = await db.Users.SingleAsync(row => row.Login == signed.Login, Ct);

                user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(stored);

                await db.SaveChangesAsync(Ct);
            }

            await SignsInAsync(signed.Login, typed);
            await SignsInAsync(signed.Login, stored);
        }
    }
}
