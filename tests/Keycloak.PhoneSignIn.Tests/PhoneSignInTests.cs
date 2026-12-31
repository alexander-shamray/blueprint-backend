using System.Globalization;
using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;

namespace Keycloak.PhoneSignIn.Tests;

/// <summary>ADR-303's two pages, driven as a browser drives them, against the shipped realm.</summary>
/// <remarks>
/// Each test has a number of its own under +9997, accepted by the simulator unless the test refuses it and given to
/// nobody by E.164, and the class sends fewer codes than ADR-303's address limit, as all come from one address.
/// </remarks>
[Collection(nameof(PhoneSignInCollection))]
public sealed class PhoneSignInTests(PhoneSignInFixture keycloak)
{
    private const string NumberForm = "kc-phone-sign-in-number";
    private const string CodeForm = "kc-phone-sign-in-code";
    private const string BackToFormsLink = "kc-phone-sign-in-password";
    private const string ResendForm = "kc-phone-sign-in-resend";

    /// <summary>Compose sets none, so the authenticator's own default holds, plus a second's margin.</summary>
    private static readonly TimeSpan PastResendInterval = TimeSpan.FromSeconds(61);

    /// <summary>The authenticator's own default too (ADR-408).</summary>
    private static readonly TimeSpan ProofLifespan = TimeSpan.FromDays(90);

    /// <summary>Keycloak's own password form, which a request without the parameter reaches as before.</summary>
    private const string LoginForm = "kc-form-login";

    [Fact]
    public async Task A_new_number_signs_up_and_its_token_names_the_account_made()
    {
        const string number = "+99970000101";

        JsonElement token = await SignInAsync(number);

        JsonElement user = (await keycloak.UsersHoldingAsync(number)).ShouldHaveSingleItem();
        token.GetProperty("sub").GetString().ShouldBe(user.GetProperty("id").GetString());

        string username = user.GetProperty("username").GetString()!;
        username.ShouldStartWith("phone-");
        username.ShouldNotContain("9997");
        token.GetProperty("preferred_username").GetString()!.ShouldNotContain("9997");
        user.TryGetProperty("email", out _).ShouldBeFalse("a telephone sign-up asks for no mailbox");

        JsonElement attributes = user.GetProperty("attributes");
        attributes.GetProperty("phoneNumber")[0].GetString().ShouldBe(number);
        attributes.GetProperty("phoneNumberVerified")[0].GetString().ShouldBe("true");
        ProvedUntil(user).ShouldBe(DateTimeOffset.UtcNow + ProofLifespan, TimeSpan.FromMinutes(5));
    }

    /// <summary>One test and not three, since the address they all come from is sent twenty codes an hour.</summary>
    [Fact]
    public async Task Strangers_spend_a_numbers_codes_and_attempts_and_its_owners_browser_still_signs_in()
    {
        const string number = "+99970000103";
        await KeepClearOfTheHourAsync();

        using Browser owner = keycloak.NewBrowser();
        Browser.Page page = await AskForCodeAsync(owner, number);
        JsonElement first = await CompleteSignInAsync(owner, page, (await keycloak.CodesSentToAsync(number))[0]);

        List<(Browser Browser, Browser.Page Page, string Code)> strangers = [];
        for (int sent = 2; sent <= 5; sent++)
        {
            Browser stranger = keycloak.NewBrowser();
            page = await AskForCodeAsync(stranger, number);
            page.Has(CodeForm).ShouldBeTrue($"code {sent} of the hour was refused");
            strangers.Add((stranger, page, (await keycloak.CodesSentToAsync(number))[0]));
        }

        using Browser sixth = keycloak.NewBrowser();
        Browser.Page refused = await AskForCodeAsync(sixth, number);
        refused.Has(NumberForm).ShouldBeTrue();
        refused.Html.ShouldContain("Too many codes have been asked for");
        (await keycloak.CodesSentToAsync(number)).Count.ShouldBe(5);

        // The owner typed one of the day's twenty codes, so the strangers' twentieth is the twenty-first.
        foreach ((Browser stranger, Browser.Page codePage, string code) in strangers)
        {
            page = codePage;
            for (int attempt = 1; attempt <= 5; attempt++)
                page = await stranger.PostAsync(page.Action(CodeForm), Form("code", Wrong(code)));
        }

        page.Has(CodeForm).ShouldBeFalse("the number's day of codes is spent");
        page.Html.ShouldContain("Too many codes have been typed for this number today");
        refused = await AskForCodeAsync(sixth, number);
        refused.Html.ShouldContain("Too many codes have been typed for this number today");

        owner.EndSession();
        page = await AskForCodeAsync(owner, number);
        page.Has(CodeForm).ShouldBeTrue(page.Text());
        JsonElement second = await CompleteSignInAsync(owner, page, (await keycloak.CodesSentToAsync(number))[0]);

        second.GetProperty("sub").GetString().ShouldBe(first.GetProperty("sub").GetString());
        (await keycloak.UsersHoldingAsync(number)).Length.ShouldBe(1);
    }

    [Fact]
    public async Task The_fifth_wrong_attempt_voids_the_code_and_the_right_one_then_signs_in_nobody()
    {
        const string number = "+99970000104";
        using Browser browser = keycloak.NewBrowser();

        Browser.Page page = await AskForCodeAsync(browser, number);
        string code = (await keycloak.CodesSentToAsync(number))[0];
        string wrong = Wrong(code);

        for (int attempt = 1; attempt <= 4; attempt++)
        {
            page = await browser.PostAsync(page.Action(CodeForm), Form("code", wrong));
            page.Html.ShouldContain("not the one we sent");
        }

        page = await browser.PostAsync(page.Action(CodeForm), Form("code", wrong));
        page.Has(CodeForm).ShouldBeFalse("the attempt that reaches the limit voids the code");
        page.Html.ShouldContain("can no longer be used");

        Browser.Page late = await browser.PostAsync(page.Action(BackToFormsLink), Form("code", code));
        late.Location.ShouldBeNull();
        (await keycloak.UsersHoldingAsync(number)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_code_sent_for_one_session_signs_in_nobody_through_another()
    {
        const string number = "+99970000105";
        using Browser first = keycloak.NewBrowser();
        using Browser second = keycloak.NewBrowser();

        await AskForCodeAsync(first, number);
        string firstCode = (await keycloak.CodesSentToAsync(number))[0];
        Browser.Page page = await AskForCodeAsync(second, number);
        (await keycloak.CodesSentToAsync(number))[0].ShouldNotBe(firstCode, "two draws of six digits coincided");

        Browser.Page answered = await second.PostAsync(page.Action(CodeForm), Form("code", firstCode));

        answered.Location.ShouldBeNull();
        answered.Html.ShouldContain("not the one we sent");
        (await keycloak.UsersHoldingAsync(number)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_request_without_the_parameter_reaches_the_password_form_unchanged()
    {
        using Browser browser = keycloak.NewBrowser();

        Browser.Page page = await browser.GetAsync(keycloak.Authorize(phone: false));

        page.Has(LoginForm).ShouldBeTrue();
        page.Has(NumberForm).ShouldBeFalse();
    }

    [Fact]
    public async Task The_number_page_hands_a_customer_who_asks_to_the_password_form()
    {
        using Browser browser = keycloak.NewBrowser();
        Browser.Page page = await browser.GetAsync(keycloak.Authorize(phone: true));

        page = await browser.PostAsync(page.Action(BackToFormsLink), Form("use-password", "x"));

        page.Has(LoginForm).ShouldBeTrue();
    }

    [Fact]
    public async Task A_number_an_administrator_wrote_and_nobody_verified_signs_in_nobody_and_makes_no_account()
    {
        const string number = "+99970000106";
        await keycloak.CreateUserAsync(number, verified: false);
        using Browser browser = keycloak.NewBrowser();

        Browser.Page page = await AskForCodeAsync(browser, number);
        string code = (await keycloak.CodesSentToAsync(number))[0];
        page = await browser.PostAsync(page.Action(CodeForm), Form("code", code));

        page.Location.ShouldBeNull();
        page.Has(NumberForm).ShouldBeTrue();
        page.Html.ShouldContain("Sign in with your password");
        (await keycloak.UsersHoldingAsync(number)).Length.ShouldBe(1);
    }

    [Fact]
    public async Task A_holder_whose_proof_has_lapsed_is_not_signed_in_and_the_code_does_not_renew_it()
    {
        const string number = "+99970000110";
        DateTimeOffset lapsed = DateTimeOffset.UtcNow.AddMinutes(-1);
        await keycloak.CreateUserAsync(number, verified: true, provedUntil: lapsed);
        using Browser browser = keycloak.NewBrowser();

        Browser.Page page = await AskForCodeAsync(browser, number);
        string code = (await keycloak.CodesSentToAsync(number))[0];
        page = await browser.PostAsync(page.Action(CodeForm), Form("code", code));

        page.Location.ShouldBeNull("the number may be somebody else's by now");
        page.Has(NumberForm).ShouldBeTrue();
        page.Html.ShouldContain("a long time since this number was used");
        JsonElement user = (await keycloak.UsersHoldingAsync(number)).ShouldHaveSingleItem();
        ProvedUntil(user).ShouldBe(lapsed, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task A_sign_in_before_the_proof_lapses_renews_it()
    {
        const string number = "+99970000111";
        await keycloak.CreateUserAsync(number, verified: true, provedUntil: DateTimeOffset.UtcNow.AddDays(1));

        await SignInAsync(number);

        JsonElement user = (await keycloak.UsersHoldingAsync(number)).ShouldHaveSingleItem();
        ProvedUntil(user).ShouldBe(DateTimeOffset.UtcNow + ProofLifespan, TimeSpan.FromMinutes(5));
    }

    [Fact]
    public async Task A_holder_with_a_second_factor_is_sent_to_the_password_form_rather_than_signed_in()
    {
        const string number = "+99970000107";
        await keycloak.CreateUserWithSecondFactorAsync(number);
        using Browser browser = keycloak.NewBrowser();

        Browser.Page page = await AskForCodeAsync(browser, number);
        string code = (await keycloak.CodesSentToAsync(number))[0];
        page = await browser.PostAsync(page.Action(CodeForm), Form("code", code));

        page.Location.ShouldBeNull("a code by SMS must not stand in for the holder's authenticator application");
        page.Has(NumberForm).ShouldBeTrue();
        page.Html.ShouldContain("second factor");
    }

    [Fact]
    public async Task A_holder_the_shop_gave_a_role_is_sent_to_the_password_form_rather_than_signed_in()
    {
        const string number = "+99970000112";
        string user = await keycloak.CreateUserAsync(number, verified: true);
        await keycloak.GrantRoleAsync(user, "realm-management", "view-users");
        using Browser browser = keycloak.NewBrowser();

        Browser.Page page = await AskForCodeAsync(browser, number);
        string code = (await keycloak.CodesSentToAsync(number))[0];
        page = await browser.PostAsync(page.Action(CodeForm), Form("code", code));

        page.Location.ShouldBeNull("whoever a carrier gives the number to must not hold the shop's roles");
        page.Has(NumberForm).ShouldBeTrue();
        page.Html.ShouldContain("signs in with its password");
    }

    [Fact]
    public async Task A_reload_of_the_step_does_not_restart_the_interval_between_two_codes()
    {
        const string number = "+99970000108";
        using Browser browser = keycloak.NewBrowser();
        Browser.Page page = await AskForCodeAsync(browser, number);
        page.Has(CodeForm).ShouldBeTrue(page.Html);

        // A GET of the step's own address runs it again, as a browser's reload does.
        page = await browser.GetAsync(page.Action(CodeForm));
        page.Has(NumberForm).ShouldBeTrue(page.Html);
        page = await browser.PostAsync(page.Action(NumberForm), Form("phoneNumber", number));

        page.Html.ShouldContain("Wait a minute");
        (await keycloak.CodesSentToAsync(number)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_refused_resend_keeps_the_first_code_which_then_signs_in()
    {
        const string number = "+99970000109";
        using Browser browser = keycloak.NewBrowser();
        Browser.Page page = await AskForCodeAsync(browser, number);
        string code = (await keycloak.CodesSentToAsync(number))[0];

        await keycloak.RefuseSendsToAsync(number);
        await Task.Delay(PastResendInterval, TestContext.Current.CancellationToken);
        page = await browser.PostAsync(page.Action(ResendForm), Form("resend", "x"));

        page.Has(CodeForm).ShouldBeTrue(page.Html);
        page.Html.ShouldContain("This number cannot receive a code");
        (await keycloak.CodesSentToAsync(number)).Count.ShouldBe(2, "the resend never reached the simulator");

        JsonElement token = await CompleteSignInAsync(browser, page, code);

        JsonElement user = (await keycloak.UsersHoldingAsync(number)).ShouldHaveSingleItem();
        token.GetProperty("sub").GetString().ShouldBe(user.GetProperty("id").GetString());
    }

    /// <summary>Waits the hour out where it is about to end, as the count starts again on it (ADR-303).</summary>
    private static async Task KeepClearOfTheHourAsync()
    {
        TimeSpan left = TimeSpan.FromHours(1) - TimeSpan.FromTicks(DateTime.UtcNow.Ticks % TimeSpan.TicksPerHour);
        if (left < TimeSpan.FromMinutes(1))
            await Task.Delay(left + TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
    }

    /// <summary>A whole sign-in by number: the code, the profile check a new account meets, the token.</summary>
    private async Task<JsonElement> SignInAsync(string number)
    {
        using Browser browser = keycloak.NewBrowser();
        Browser.Page page = await AskForCodeAsync(browser, number);
        string code = (await keycloak.CodesSentToAsync(number))[0];

        return await CompleteSignInAsync(browser, page, code);
    }

    /// <summary>The code typed on its page, and whatever follows it up to the token.</summary>
    private async Task<JsonElement> CompleteSignInAsync(Browser browser, Browser.Page page, string code)
    {
        page = await browser.PostAsync(page.Action(CodeForm), Form("code", code));
        page.Status.ShouldBe(HttpStatusCode.Found, page.Html);

        // Keycloak's own profile check: a telephone sign-up is asked its names once, and no mailbox (ADR-303).
        if (page.Location!.AbsolutePath.Contains("required-action", StringComparison.Ordinal))
        {
            page = await browser.GetAsync(page.Location);
            page = await browser.PostAsync(
                page.Action("kc-update-profile-form"),
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["firstName"] = "Айгерім",
                    ["lastName"] = "Сейітқызы"
                });
        }

        page.Location!.GetLeftPart(UriPartial.Path).ShouldBe(PhoneSignInFixture.RedirectUri, page.Html);

        return await keycloak.ExchangeAsync(page.Location);
    }

    private async Task<Browser.Page> AskForCodeAsync(Browser browser, string number)
    {
        Browser.Page page = await browser.GetAsync(keycloak.Authorize(phone: true));
        page.Has(NumberForm).ShouldBeTrue(page.Html);

        // Typed as a person types it: the page removes the spaces and the dashes.
        return await browser.PostAsync(
            page.Action(NumberForm),
            Form("phoneNumber", $"{number[..4]} {number[4..8]}-{number[8..]}"));
    }

    /// <summary>The code with its last digit moved on by one.</summary>
    private static string Wrong(string code) => code[..^1] + (char)('0' + ((code[^1] - '0' + 1) % 10));

    private static DateTimeOffset ProvedUntil(JsonElement user) =>
        DateTimeOffset.FromUnixTimeSeconds(long.Parse(
            user.GetProperty("attributes").GetProperty("phoneNumberVerifiedUntil")[0].GetString()!,
            CultureInfo.InvariantCulture));

    private static Dictionary<string, string> Form(string name, string value) =>
        new(StringComparer.Ordinal) { [name] = value };
}
