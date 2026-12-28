using System.Security.Cryptography;
using Common.Application;
using Common.Domain;
using Microsoft.Extensions.DependencyInjection;
using Notifications.Application.Devices;
using Notifications.Application.Devices.RegisterDevice;
using Notifications.Application.Devices.SignOutAllDevices;
using Notifications.Application.Devices.SignOutDevice;
using Notifications.Application.Privacy.ErasePersonalData;
using Notifications.TestSupport;
using Shouldly;
using Xunit;

namespace Notifications.Worker.Tests;

/// <summary>
/// ADR-117's device rows against a real database, through the shared store both hosts compose; the API host's own
/// suite holds the transport above it. The worker's suite has the migrated database, so the rows are proved here.
/// </summary>
[Collection(nameof(IntegrationCollection))]
public sealed class DeviceRegistrationTests(ServiceFixture fixture) : IAsyncLifetime
{
    private const string Platform = "fcm";
    private const string App = "com.example.shop";

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<DeviceWrite> SendAsync(ICommand<Result<DeviceWrite>> command)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        IDispatcher dispatcher = scope.ServiceProvider.GetRequiredService<IDispatcher>();

        Result<DeviceWrite> written = await dispatcher.SendAsync(command, TestContext.Current.CancellationToken);

        return written.Value;
    }

    // The secret each installation's app minted beside its id (ADR-225), derived so that a test names only the id.
    private static byte[] KeyOf(Guid installation) => SHA256.HashData(installation.ToByteArray());

    private Task<DeviceWrite> RegisterAsync(Guid subject, Guid installation, string token, long sequence) =>
        RegisterAsync(subject, installation, token, sequence, KeyOf(installation));

    private Task<DeviceWrite> RegisterAsync(Guid subject, Guid installation, string token, long sequence, byte[] key) =>
        SendAsync(new RegisterDeviceCommand(subject, installation, Platform, App, token, sequence, key));

    private Task<DeviceWrite> SignOutAsync(Guid? subject, Guid installation, long sequence) =>
        SendAsync(new SignOutDeviceCommand(subject, installation, sequence));

    private async Task SignOutAllAsync(Guid? subject)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        Result signedOut = await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(
            new SignOutAllDevicesCommand(subject),
            TestContext.Current.CancellationToken);

        signedOut.IsSuccess.ShouldBeTrue();
    }

    private Task<int> InstallationsCountedAsync(Guid subject) =>
        fixture.ScalarAsync<int>(
            "SELECT Value = COALESCE(SUM(Installations), 0) FROM notifications.DeviceAllowances WHERE SubjectId = {0}",
            subject);

    // Spends the subject's allowance but for `left`, without a registration for each installation.
    private Task SpendAllowanceAsync(Guid subject, int left) =>
        fixture.ExecuteAsync(
            "UPDATE notifications.DeviceAllowances SET Installations = {0} WHERE SubjectId = {1}",
            new DeviceTokenOptions().MaxNewInstallations - left,
            subject);

    private Task<string?> TokenAsync(Guid installation) =>
        fixture.ScalarAsync<string?>(
            "SELECT Value = Token FROM notifications.DeviceInstallations WHERE InstallationId = {0}",
            installation);

    private Task<Guid?> SubjectAsync(Guid installation) =>
        fixture.ScalarAsync<Guid?>(
            "SELECT Value = SubjectId FROM notifications.DeviceInstallations WHERE InstallationId = {0}",
            installation);

    private Task<long> SequenceAsync(Guid installation) =>
        fixture.ScalarAsync<long>(
            "SELECT Value = Sequence FROM notifications.DeviceInstallations WHERE InstallationId = {0}",
            installation);

    private Task<DateTimeOffset> LastSeenAsync(Guid installation) =>
        fixture.ScalarAsync<DateTimeOffset>(
            "SELECT Value = LastSeenAt FROM notifications.DeviceInstallations WHERE InstallationId = {0}",
            installation);

    [Fact]
    public async Task A_first_registration_writes_the_row_and_its_repeat_is_answered_as_it_was()
    {
        Guid subject = Guid.CreateVersion7();
        Guid installation = Guid.CreateVersion7();

        (await RegisterAsync(subject, installation, "token-a", 1))
            .ShouldBe(new DeviceWrite(DeviceWriteOutcome.Applied, 1));
        (await RegisterAsync(subject, installation, "token-a", 1))
            .ShouldBe(new DeviceWrite(DeviceWriteOutcome.Repeated, 1), "a repeat asks for what the row holds");

        (await TokenAsync(installation)).ShouldBe("token-a");
        (await SubjectAsync(installation)).ShouldBe(subject);
    }

    [Fact]
    public async Task A_rotation_replaces_the_token_in_the_same_row()
    {
        Guid subject = Guid.CreateVersion7();
        Guid installation = Guid.CreateVersion7();
        await RegisterAsync(subject, installation, "token-a", 1);

        (await RegisterAsync(subject, installation, "token-b", 2)).Outcome.ShouldBe(DeviceWriteOutcome.Applied);

        (await TokenAsync(installation)).ShouldBe("token-b");
        (await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM notifications.DeviceInstallations"))
            .ShouldBe(1, "keyed by the installation, so a rotation leaves no row sending the old token");
    }

    [Theory]
    [InlineData(4, "token-a", "below the row's")]
    [InlineData(5, "token-b", "equal to the row's but asking for something else")]
    [InlineData(1006, "token-b", "past the step above the row's")]
    public async Task A_stale_registration_changes_nothing_and_is_told_the_rows_sequence(
        long sequence,
        string token,
        string because)
    {
        Guid subject = Guid.CreateVersion7();
        Guid installation = Guid.CreateVersion7();
        await RegisterAsync(subject, installation, "token-a", 5);

        (await RegisterAsync(subject, installation, token, sequence))
            .ShouldBe(new DeviceWrite(DeviceWriteOutcome.Stale, 5), because);

        (await TokenAsync(installation)).ShouldBe("token-a");
        (await SequenceAsync(installation)).ShouldBe(5);
    }

    [Fact]
    public async Task A_second_subject_signing_in_takes_the_device()
    {
        // The device shows whoever signed in last and must never show the one before (ADR-117), also when the first
        // subject's sign-out never reached the service: the app presents the installation's key (ADR-225).
        Guid before = Guid.CreateVersion7();
        Guid after = Guid.CreateVersion7();
        Guid installation = Guid.CreateVersion7();
        await RegisterAsync(before, installation, "token-a", 1);

        (await RegisterAsync(after, installation, "token-a", 2)).Outcome.ShouldBe(DeviceWriteOutcome.Applied);

        (await SubjectAsync(installation)).ShouldBe(after);
    }

    [Theory]
    [InlineData(false, false, 6, "another subject's live row")]
    [InlineData(false, false, 3, "below the row's sequence, which is not told")]
    [InlineData(true, false, 6, "the caller's own live row")]
    [InlineData(false, true, 7, "a row a sign-out cleared, which keeps its key")]
    public async Task A_registration_under_another_key_is_refused_and_told_no_sequence(
        bool callerHoldsIt,
        bool signedOut,
        long sequence,
        string because)
    {
        Guid holder = Guid.CreateVersion7();
        Guid installation = Guid.CreateVersion7();
        await RegisterAsync(holder, installation, "token-a", 5);
        if (signedOut)
            await SignOutAsync(holder, installation, 6);

        Guid? subject = await SubjectAsync(installation);
        long current = await SequenceAsync(installation);
        Guid caller = callerHoldsIt ? holder : Guid.CreateVersion7();

        (await RegisterAsync(caller, installation, "token-m", sequence, KeyOf(Guid.CreateVersion7())))
            .ShouldBe(new DeviceWrite(DeviceWriteOutcome.Refused, 0), because);

        (await SubjectAsync(installation)).ShouldBe(subject);
        (await SequenceAsync(installation)).ShouldBe(current);
        (await TokenAsync(installation)).ShouldNotBe("token-m");
    }

    [Fact]
    public async Task A_row_written_before_keys_takes_the_key_of_the_first_registration_applied_to_it()
    {
        Guid subject = Guid.CreateVersion7();
        Guid installation = Guid.CreateVersion7();
        byte[] first = KeyOf(Guid.CreateVersion7());
        await RegisterAsync(subject, installation, "token-a", 1);
        await fixture.ExecuteAsync(
            "UPDATE notifications.DeviceInstallations SET KeyHash = NULL WHERE InstallationId = {0}",
            installation);

        (await RegisterAsync(subject, installation, "token-a", 2, first)).Outcome.ShouldBe(DeviceWriteOutcome.Applied);

        (await RegisterAsync(subject, installation, "token-a", 3))
            .ShouldBe(new DeviceWrite(DeviceWriteOutcome.Refused, 0), "the row now holds the first key it was given");
        (await RegisterAsync(subject, installation, "token-a", 3, first)).Outcome.ShouldBe(DeviceWriteOutcome.Applied);
    }

    [Fact]
    public async Task A_token_that_reappears_under_a_new_installation_leaves_the_old_one()
    {
        Guid subject = Guid.CreateVersion7();
        Guid reinstalled = Guid.CreateVersion7();
        Guid old = Guid.CreateVersion7();
        await RegisterAsync(subject, old, "token-a", 3);

        (await RegisterAsync(subject, reinstalled, "token-a", 1)).Outcome.ShouldBe(DeviceWriteOutcome.Applied);

        (await TokenAsync(old)).ShouldBeNull("the platform, app id and token are unique across the table");
        (await SequenceAsync(old)).ShouldBe(3, "cleared as a sign-out clears, so a stale retry is still refused");
        (await TokenAsync(reinstalled)).ShouldBe("token-a");
    }

    [Fact]
    public async Task A_registration_past_the_cap_clears_the_row_seen_least_recently()
    {
        Guid subject = Guid.CreateVersion7();
        Guid[] installations = [.. Enumerable.Range(0, 10).Select(_ => Guid.CreateVersion7())];
        for (int i = 0; i < installations.Length; i++)
        {
            await RegisterAsync(subject, installations[i], $"token-{i}", 1);

            // Spread, so least recently seen is one row and not a tie: the first is the oldest by i hours.
            await fixture.ExecuteAsync(
                """
                UPDATE notifications.DeviceInstallations
                SET LastSeenAt = DATEADD(hour, {0}, LastSeenAt)
                WHERE InstallationId = {1}
                """,
                i - installations.Length,
                installations[i]);
        }

        await RegisterAsync(subject, Guid.CreateVersion7(), "token-10", 1);

        (await TokenAsync(installations[0])).ShouldBeNull("ten is DeviceTokenOptions.MaxPerSubject's default");
        (await TokenAsync(installations[1])).ShouldBe("token-1");
        (await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM notifications.DeviceInstallations WHERE SubjectId = {0}",
            subject))
            .ShouldBe(10);
    }

    [Fact]
    public async Task A_client_that_signs_each_new_installation_out_is_still_refused_past_the_days_allowance()
    {
        Guid subject = Guid.CreateVersion7();
        int allowed = new DeviceTokenOptions().MaxNewInstallations;
        for (int i = 0; i < allowed; i++)
        {
            Guid added = Guid.CreateVersion7();
            (await RegisterAsync(subject, added, "token-a", 1)).Outcome.ShouldBe(DeviceWriteOutcome.Applied);
            await SignOutAsync(subject, added, 2);
        }

        (await RegisterAsync(subject, Guid.CreateVersion7(), "token-a", 1))
            .ShouldBe(new DeviceWrite(DeviceWriteOutcome.Limited, 0), "no live row counts against the cap here");

        (await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM notifications.DeviceInstallations"))
            .ShouldBe(allowed, "the refusal writes no row");
        (await RegisterAsync(Guid.CreateVersion7(), Guid.CreateVersion7(), "token-b", 1))
            .Outcome.ShouldBe(DeviceWriteOutcome.Applied, "the allowance is each subject's own");
    }

    [Fact]
    public async Task A_refused_installation_leaves_the_token_where_it_was_and_a_known_one_still_registers()
    {
        Guid subject = Guid.CreateVersion7();
        Guid known = Guid.CreateVersion7();
        await RegisterAsync(subject, known, "token-a", 1);
        await SpendAllowanceAsync(subject, left: 0);

        (await RegisterAsync(subject, Guid.CreateVersion7(), "token-a", 1))
            .Outcome.ShouldBe(DeviceWriteOutcome.Limited);
        (await TokenAsync(known)).ShouldBe("token-a", "refused before the token is taken from its row");

        (await RegisterAsync(subject, known, "token-b", 2))
            .Outcome.ShouldBe(DeviceWriteOutcome.Applied, "an app's start and a rotation add no row");
    }

    [Fact]
    public async Task An_allowance_starts_again_once_its_window_has_run()
    {
        Guid subject = Guid.CreateVersion7();
        await RegisterAsync(subject, Guid.CreateVersion7(), "token-a", 1);
        await SpendAllowanceAsync(subject, left: 0);
        await AgeAllowanceAsync(subject);

        (await RegisterAsync(subject, Guid.CreateVersion7(), "token-b", 1))
            .Outcome.ShouldBe(DeviceWriteOutcome.Applied);

        (await InstallationsCountedAsync(subject)).ShouldBe(1);
    }

    [Fact]
    public async Task The_retention_pass_deletes_an_allowance_whose_window_has_run_and_keeps_a_running_one()
    {
        Guid ended = Guid.CreateVersion7();
        Guid running = Guid.CreateVersion7();
        await RegisterAsync(ended, Guid.CreateVersion7(), "token-a", 1);
        await RegisterAsync(running, Guid.CreateVersion7(), "token-b", 1);
        await AgeAllowanceAsync(ended);

        await fixture.PurgeNotificationsRetentionAsync();

        (await InstallationsCountedAsync(ended)).ShouldBe(0);
        (await InstallationsCountedAsync(running)).ShouldBe(1);
    }

    private Task AgeAllowanceAsync(Guid subject) =>
        fixture.ExecuteAsync(
            """
            UPDATE notifications.DeviceAllowances
            SET WindowStartedAt = DATEADD(hour, -25, WindowStartedAt)
            WHERE SubjectId = {0}
            """,
            subject);

    [Fact]
    public async Task Signing_every_device_out_clears_the_subjects_rows_alone_and_keeps_their_sequences()
    {
        Guid subject = Guid.CreateVersion7();
        Guid other = Guid.CreateVersion7();
        Guid phone = Guid.CreateVersion7();
        Guid tablet = Guid.CreateVersion7();
        Guid others = Guid.CreateVersion7();
        await RegisterAsync(subject, phone, "token-a", 3);
        await RegisterAsync(subject, tablet, "token-b", 5);
        await RegisterAsync(other, others, "token-c", 1);

        await SignOutAllAsync(subject);
        await SignOutAllAsync(subject);

        (await TokenAsync(phone)).ShouldBeNull();
        (await SubjectAsync(phone)).ShouldBeNull();
        (await TokenAsync(tablet)).ShouldBeNull();
        (await TokenAsync(others)).ShouldBe("token-c");
        (await RegisterAsync(subject, tablet, "token-b", 5))
            .ShouldBe(new DeviceWrite(DeviceWriteOutcome.Stale, 5), "a retry from before it changes nothing");
        (await RegisterAsync(subject, phone, "token-a", 4))
            .Outcome.ShouldBe(DeviceWriteOutcome.Applied, "a device still signed in registers at its next start");
    }

    [Fact]
    public async Task Signing_every_device_out_for_a_caller_whose_subject_is_not_a_guid_clears_nothing()
    {
        Guid installation = Guid.CreateVersion7();
        await RegisterAsync(Guid.CreateVersion7(), installation, "token-a", 1);

        await SignOutAllAsync(null);

        (await TokenAsync(installation)).ShouldBe("token-a");
    }

    [Fact]
    public async Task A_sign_out_clears_the_row_to_its_id_and_sequence_and_its_repeat_is_answered_as_it_was()
    {
        Guid subject = Guid.CreateVersion7();
        Guid installation = Guid.CreateVersion7();
        await RegisterAsync(subject, installation, "token-a", 1);

        (await SignOutAsync(subject, installation, 2)).ShouldBe(new DeviceWrite(DeviceWriteOutcome.Applied, 2));
        (await SignOutAsync(subject, installation, 2)).ShouldBe(new DeviceWrite(DeviceWriteOutcome.Repeated, 2));

        (await TokenAsync(installation)).ShouldBeNull();
        (await SubjectAsync(installation)).ShouldBeNull();
        (await SequenceAsync(installation)).ShouldBe(2);

        // A registration retried from before the sign-out carries a lower sequence and cannot undo it (ADR-117).
        (await RegisterAsync(subject, installation, "token-a", 1)).Outcome.ShouldBe(DeviceWriteOutcome.Stale);
    }

    [Fact]
    public async Task A_sign_out_clears_only_a_live_row_of_the_callers_own()
    {
        Guid owner = Guid.CreateVersion7();
        Guid installation = Guid.CreateVersion7();
        await RegisterAsync(owner, installation, "token-a", 1);

        (await SignOutAsync(Guid.CreateVersion7(), installation, 2)).Outcome.ShouldBe(DeviceWriteOutcome.Applied);
        (await SignOutAsync(owner, Guid.CreateVersion7(), 1))
            .Outcome.ShouldBe(DeviceWriteOutcome.Applied, "a sign-out finding no row writes nothing");

        (await TokenAsync(installation)).ShouldBe("token-a");
        (await SequenceAsync(installation)).ShouldBe(1);
    }

    [Fact]
    public async Task A_sign_out_by_a_caller_whose_subject_is_not_a_guid_is_answered_as_any_strangers()
    {
        Guid owner = Guid.CreateVersion7();
        Guid installation = Guid.CreateVersion7();
        await RegisterAsync(owner, installation, "token-a", 1);

        (await SignOutAsync(null, installation, 2)).ShouldBe(new DeviceWrite(DeviceWriteOutcome.Applied, 2));

        (await TokenAsync(installation)).ShouldBe("token-a");
        (await SubjectAsync(installation)).ShouldBe(owner);
        (await SequenceAsync(installation)).ShouldBe(1);

        // A cleared row is ordered whoever asks (ADR-121).
        await SignOutAsync(owner, installation, 2);
        (await SignOutAsync(null, installation, 1)).ShouldBe(new DeviceWrite(DeviceWriteOutcome.Stale, 2));
        (await SignOutAsync(null, installation, 2)).ShouldBe(new DeviceWrite(DeviceWriteOutcome.Repeated, 2));
        (await SignOutAsync(null, installation, 3)).ShouldBe(new DeviceWrite(DeviceWriteOutcome.Applied, 3));
        (await SequenceAsync(installation)).ShouldBe(3);
    }

    [Fact]
    public async Task A_sign_out_is_ordered_against_a_cleared_row_as_against_any_other()
    {
        Guid subject = Guid.CreateVersion7();
        Guid installation = Guid.CreateVersion7();
        await RegisterAsync(subject, installation, "token-a", 1);
        await SignOutAsync(subject, installation, 5);

        (await SignOutAsync(subject, installation, 4)).ShouldBe(new DeviceWrite(DeviceWriteOutcome.Stale, 5));
        (await SignOutAsync(Guid.CreateVersion7(), installation, 4))
            .ShouldBe(new DeviceWrite(DeviceWriteOutcome.Stale, 5), "a cleared row is nobody's, so anyone is ordered");
        (await SignOutAsync(subject, installation, 5 + 1001)).ShouldBe(new DeviceWrite(DeviceWriteOutcome.Stale, 5));
        DateTimeOffset lastSeen = await LastSeenAsync(installation);
        (await SignOutAsync(Guid.CreateVersion7(), installation, 7))
            .ShouldBe(new DeviceWrite(DeviceWriteOutcome.Applied, 7));

        (await SequenceAsync(installation)).ShouldBe(7);
        (await LastSeenAsync(installation)).ShouldBe(lastSeen, "no sign-out keeps a cleared row past its window");
        (await SubjectAsync(installation)).ShouldBeNull();
    }

    [Fact]
    public async Task A_registration_delayed_past_a_sign_out_of_a_cleared_row_is_stale()
    {
        Guid subject = Guid.CreateVersion7();
        Guid installation = Guid.CreateVersion7();
        await RegisterAsync(subject, installation, "token-a", 1);
        await SignOutAsync(subject, installation, 2);

        // The app registers at 3 and signs out at 4, and the sign-out arrives first (ADR-117).
        (await SignOutAsync(subject, installation, 4)).ShouldBe(new DeviceWrite(DeviceWriteOutcome.Applied, 4));
        (await RegisterAsync(subject, installation, "token-a", 3))
            .ShouldBe(new DeviceWrite(DeviceWriteOutcome.Stale, 4));

        (await TokenAsync(installation)).ShouldBeNull();
    }

    [Fact]
    public async Task An_erasure_clears_the_subjects_rows_and_keeps_their_sequences()
    {
        Guid subject = Guid.CreateVersion7();
        Guid installation = Guid.CreateVersion7();
        await RegisterAsync(subject, installation, "token-a", 4);

        await using (AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope())
        {
            Result<int> erased = await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(
                new ErasePersonalDataCommand(Guid.CreateVersion7(), subject),
                TestContext.Current.CancellationToken);

            erased.Value.ShouldBe(2, "the device row and the count of new installations (ADR-426)");
        }

        (await InstallationsCountedAsync(subject)).ShouldBe(0);

        (await TokenAsync(installation)).ShouldBeNull();
        (await SubjectAsync(installation)).ShouldBeNull();
        (await SequenceAsync(installation))
            .ShouldBe(4, "so a retry of a registration applied before the erasure changes nothing");
        (await RegisterAsync(subject, installation, "token-a", 4)).Outcome.ShouldBe(DeviceWriteOutcome.Stale);
    }

    [Fact]
    public async Task A_reissue_keeps_a_device_registered_after_its_first_pass_and_a_later_request_clears_it()
    {
        Guid subject = Guid.CreateVersion7();
        Guid installation = Guid.CreateVersion7();
        Guid request = Guid.CreateVersion7();
        await EraseAsync(request, subject);

        await RegisterAsync(subject, installation, "token-a", 1);
        (await fixture.ScalarAsync<string>(
            "SELECT Value = ErasedUnder FROM notifications.DeviceInstallations WHERE InstallationId = {0}",
            installation)).ShouldBe($"[\"{request}\"]", "registered under the request it read");

        (await EraseAsync(request, subject)).ShouldBe(1, "the count alone, which names no act to keep (ADR-426)");
        (await TokenAsync(installation)).ShouldBe("token-a", "the subject's own act after the request (ADR-138)");

        (await EraseAsync(Guid.CreateVersion7(), subject)).ShouldBe(1);
        (await TokenAsync(installation)).ShouldBeNull();
        (await fixture.ScalarAsync<string>(
            "SELECT Value = ErasedUnder FROM notifications.DeviceInstallations WHERE InstallationId = {0}",
            installation)).ShouldBe("[]", "the requests go with the subject");
    }

    [Fact]
    public async Task A_request_that_closed_before_the_registration_is_not_stamped_on_it()
    {
        Guid subject = Guid.CreateVersion7();
        Guid installation = Guid.CreateVersion7();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await ErasedSubjectIntakeTests.RecordErasureAsync(
            fixture,
            subject,
            now.AddDays(-9),
            closedAt: now - PersonalDataErasure.ClockMargin - TimeSpan.FromHours(1));

        await RegisterAsync(subject, installation, "token-a", 1);

        (await fixture.ScalarAsync<string>(
            "SELECT Value = ErasedUnder FROM notifications.DeviceInstallations WHERE InstallationId = {0}",
            installation)).ShouldBe("[]", "the owner had anonymised the subject before the device existed (ADR-139)");
    }

    [Fact]
    public async Task A_request_that_closed_inside_the_margin_is_still_stamped_on_the_registration()
    {
        Guid subject = Guid.CreateVersion7();
        Guid installation = Guid.CreateVersion7();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid request = await ErasedSubjectIntakeTests.RecordErasureAsync(
            fixture,
            subject,
            now.AddDays(-9),
            closedAt: now - PersonalDataErasure.ClockMargin + TimeSpan.FromHours(1));

        await RegisterAsync(subject, installation, "token-a", 1);

        (await fixture.ScalarAsync<string>(
            "SELECT Value = ErasedUnder FROM notifications.DeviceInstallations WHERE InstallationId = {0}",
            installation)).ShouldBe($"[\"{request}\"]", "the margin covers the clocks disagreeing (ADR-139)");
    }

    private async Task<int> EraseAsync(Guid request, Guid subject)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        Result<int> erased = await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(
            new ErasePersonalDataCommand(request, subject),
            TestContext.Current.CancellationToken);

        return erased.Value;
    }

    [Fact]
    public async Task The_retention_pass_deletes_a_row_unseen_for_the_stale_window_and_keeps_a_fresher_one()
    {
        Guid stale = Guid.CreateVersion7();
        Guid fresher = Guid.CreateVersion7();
        await RegisterAsync(Guid.CreateVersion7(), stale, "token-a", 1);
        await RegisterAsync(Guid.CreateVersion7(), fresher, "token-b", 1);
        await fixture.ExecuteAsync(
            """
            UPDATE notifications.DeviceInstallations
            SET LastSeenAt = DATEADD(day, -31, LastSeenAt)
            WHERE InstallationId = {0}
            """,
            stale);
        await fixture.ExecuteAsync(
            """
            UPDATE notifications.DeviceInstallations
            SET LastSeenAt = DATEADD(day, -29, LastSeenAt)
            WHERE InstallationId = {0}
            """,
            fresher);

        (_, _, _, int devices, _) = await fixture.PurgeNotificationsRetentionAsync();

        devices.ShouldBe(1, "thirty days is DeviceTokenOptions.StaleAfter's default");
        (await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM notifications.DeviceInstallations WHERE InstallationId = {0}",
            stale))
            .ShouldBe(0);
        (await TokenAsync(fresher)).ShouldBe("token-b");
    }

    [Fact]
    public async Task No_log_line_holds_a_token()
    {
        const string marker = "value-that-must-never-be-logged";
        fixture.CapturedLogs.Clear();

        await RegisterAsync(Guid.CreateVersion7(), Guid.CreateVersion7(), marker, 1);

        fixture.CapturedLogs.Everything.ShouldNotContain(line => line.Contains(marker), "§13.4, ADR-117");
        fixture.CapturedLogs.Everything.ShouldContain(line => line.Contains(nameof(RegisterDeviceCommand)));
    }
}
