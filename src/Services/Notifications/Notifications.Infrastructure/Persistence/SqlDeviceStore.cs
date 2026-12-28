using System.Data.Common;
using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Notifications.Application.Devices;
using Notifications.Application.Devices.RegisterDevice;
using Notifications.Application.Devices.SignOutDevice;

namespace Notifications.Infrastructure.Persistence;

/// <summary>ADR-117's registration and sign-out, each one batch deciding against the row it holds locked.</summary>
/// <remarks>
/// UPDLOCK and HOLDLOCK take the installation's row, or its key range when it has none yet, so two requests for one
/// installation run one after the other, as do two that name one token (ADR-118).
/// </remarks>
internal sealed class SqlDeviceStore(NotificationsDbContext db, DeviceTokenOptions options) : IDeviceStore
{
    // What a sign-out leaves of a row: its id and sequence (ADR-117), last-seen time (ADR-118) and key hash (ADR-225).
    // The requests go with the subject, since one joined to an open request names it (ADR-138).
    private const string Cleared =
        "SubjectId = NULL, Platform = NULL, AppId = NULL, Token = NULL, RegisteredAt = NULL, ErasedUnder = N'[]'";

    private const string RegisterSql =
        $"""
        DECLARE @Row TABLE (SubjectId uniqueidentifier NULL, Platform varchar(8) NULL, AppId varchar(255) NULL,
            Token varchar(1024) NULL, Sequence bigint NOT NULL, KeyHash binary(32) NULL);
        INSERT @Row
        SELECT SubjectId, Platform, AppId, Token, Sequence, KeyHash
        FROM notifications.DeviceInstallations WITH (UPDLOCK, HOLDLOCK)
        WHERE InstallationId = @InstallationId;

        -- Only the installation's key moves its row, live or cleared, so a caller knowing the id alone is refused and
        -- told no sequence (ADR-225). A row from before keys holds none and takes the key of the next write applied.
        IF EXISTS (SELECT 1 FROM @Row WHERE KeyHash IS NOT NULL AND KeyHash <> @KeyHash)
        BEGIN
            SELECT Outcome = 'Refused', Sequence = CAST(0 AS bigint);
            RETURN;
        END;

        -- Then ordered by sequence, so the key's holder moves the row to a second subject (ADR-117).
        DECLARE @Current bigint = (SELECT Sequence FROM @Row);
        IF @Current IS NOT NULL
        BEGIN
            IF @Sequence = @Current
            BEGIN
                IF EXISTS (
                    SELECT 1 FROM @Row
                    WHERE SubjectId = @SubjectId
                        AND Platform = @Platform
                        AND AppId = @AppId
                        AND Token = @Token)
                    SELECT Outcome = 'Repeated', Sequence = @Current;
                ELSE
                    SELECT Outcome = 'Stale', Sequence = @Current;
                RETURN;
            END;
            IF @Sequence < @Current OR @Sequence - @Current > @MaxSequenceStep
            BEGIN
                SELECT Outcome = 'Stale', Sequence = @Current;
                RETURN;
            END;
        END;

        -- A new row spends the subject's allowance, which a row cleared since still counts against (ADR-426). The
        -- held key orders two first registrations of one subject.
        IF @Current IS NULL
        BEGIN
            UPDATE notifications.DeviceAllowances WITH (UPDLOCK, HOLDLOCK)
            SET Installations = CASE WHEN WindowStartedAt > @WindowFloor THEN Installations + 1 ELSE 1 END,
                WindowStartedAt = CASE WHEN WindowStartedAt > @WindowFloor THEN WindowStartedAt ELSE @Now END
            WHERE SubjectId = @SubjectId
                AND (WindowStartedAt <= @WindowFloor OR Installations < @MaxNewInstallations);

            IF @@ROWCOUNT = 0
            BEGIN
                IF EXISTS (SELECT 1 FROM notifications.DeviceAllowances WHERE SubjectId = @SubjectId)
                BEGIN
                    SELECT Outcome = 'Limited', Sequence = CAST(0 AS bigint);
                    RETURN;
                END;

                INSERT notifications.DeviceAllowances (SubjectId, WindowStartedAt, Installations)
                VALUES (@SubjectId, @Now, 1);
            END;
        END;

        UPDATE notifications.DeviceInstallations WITH (UPDLOCK, HOLDLOCK)
        SET {Cleared}
        WHERE Platform = @Platform
            AND AppId = @AppId
            AND Token = @Token
            AND InstallationId <> @InstallationId;

        IF @Current IS NULL
            INSERT notifications.DeviceInstallations
                (InstallationId, SubjectId, Platform, AppId, Token, Sequence, KeyHash, RegisteredAt, LastSeenAt,
                    ErasedUnder)
            VALUES (@InstallationId, @SubjectId, @Platform, @AppId, @Token, @Sequence, @KeyHash, @Now, @Now,
                @ErasedUnder);
        ELSE
            UPDATE notifications.DeviceInstallations
            SET RegisteredAt = CASE
                    WHEN RegisteredAt IS NOT NULL
                        AND SubjectId = @SubjectId
                        AND Platform = @Platform
                        AND AppId = @AppId
                        AND Token = @Token
                        THEN RegisteredAt
                    ELSE @Now
                END,
                SubjectId = @SubjectId, Platform = @Platform, AppId = @AppId, Token = @Token,
                Sequence = @Sequence, KeyHash = @KeyHash, LastSeenAt = @Now, ErasedUnder = @ErasedUnder
            WHERE InstallationId = @InstallationId;

        UPDATE notifications.DeviceInstallations
        SET {Cleared}
        WHERE InstallationId IN (
            SELECT InstallationId
            FROM notifications.DeviceInstallations WITH (UPDLOCK, HOLDLOCK)
            WHERE SubjectId = @SubjectId
            ORDER BY LastSeenAt DESC, InstallationId
            OFFSET @MaxPerSubject ROWS);

        SELECT Outcome = 'Applied', Sequence = @Sequence;
        """;

    private const string SignOutSql =
        $"""
        DECLARE @Current bigint, @Owner uniqueidentifier;
        SELECT @Current = Sequence, @Owner = SubjectId
        FROM notifications.DeviceInstallations WITH (UPDLOCK, HOLDLOCK)
        WHERE InstallationId = @InstallationId;

        -- No row, or another subject's live one: a DELETE clears only the caller's (ADR-117), so nothing is written.
        -- A null caller owns no row (§11.4), and <> alone is unknown for it.
        IF @Current IS NULL OR @Owner <> @SubjectId OR (@Owner IS NOT NULL AND @SubjectId IS NULL)
        BEGIN
            SELECT Outcome = 'Applied', Sequence = @Sequence;
            RETURN;
        END;

        -- A cleared row is ordered as any row is, and its equal sequence is the repeat.
        IF @Owner IS NULL AND @Sequence = @Current
        BEGIN
            SELECT Outcome = 'Repeated', Sequence = @Current;
            RETURN;
        END;

        IF @Sequence <= @Current OR @Sequence - @Current > @MaxSequenceStep
        BEGIN
            SELECT Outcome = 'Stale', Sequence = @Current;
            RETURN;
        END;

        -- A cleared row has no subject, so any caller's sign-out above it moves its sequence and nothing else
        -- (ADR-121): a registration delayed past the sign-out is then stale, and the unchanged last-seen time lets no
        -- caller keep the row past the stale window.
        IF @Owner IS NULL
            UPDATE notifications.DeviceInstallations
            SET Sequence = @Sequence
            WHERE InstallationId = @InstallationId;
        ELSE
            UPDATE notifications.DeviceInstallations
            SET {Cleared}, Sequence = @Sequence, LastSeenAt = @Now
            WHERE InstallationId = @InstallationId;

        SELECT Outcome = 'Applied', Sequence = @Sequence;
        """;

    // Each kept sequence still refuses a retry from before it, and the window runs from here, as a sign-out's does.
    private const string SignOutAllSql =
        $"""
        UPDATE notifications.DeviceInstallations WITH (UPDLOCK, HOLDLOCK)
        SET {Cleared}, LastSeenAt = @Now
        WHERE SubjectId = @SubjectId;
        """;

    public Task<DeviceWrite> RegisterAsync(
        RegisterDeviceCommand command,
        IReadOnlyList<Guid> erasedUnder,
        DateTimeOffset now,
        CancellationToken ct) =>
        DecideAsync(
            RegisterSql,
            new
            {
                command.InstallationId,
                command.SubjectId,
                Platform = Ansi(command.Platform, DeviceLimits.MaxPlatformLength),
                AppId = Ansi(command.AppId, DeviceLimits.MaxAppIdLength),
                Token = Ansi(command.Token, DeviceLimits.MaxTokenLength),
                command.Sequence,
                KeyHash = SHA256.HashData(command.Key),
                Now = now,
                options.MaxSequenceStep,
                options.MaxPerSubject,
                WindowFloor = now - options.NewInstallationWindow,
                options.MaxNewInstallations,
                ErasedUnder = JsonSerializer.Serialize(erasedUnder)
            },
            ct);

    public Task<DeviceWrite> SignOutAsync(SignOutDeviceCommand command, DateTimeOffset now, CancellationToken ct) =>
        DecideAsync(
            SignOutSql,
            new
            {
                command.InstallationId,
                command.SubjectId,
                command.Sequence,
                Now = now,
                options.MaxSequenceStep
            },
            ct);

    public async Task SignOutAllAsync(Guid subjectId, DateTimeOffset now, CancellationToken ct)
    {
        DbTransaction transaction = Transaction();

        await db.Database.GetDbConnection().ExecuteAsync(
            new CommandDefinition(
                SignOutAllSql,
                new { SubjectId = subjectId, Now = now },
                transaction,
                cancellationToken: ct));
    }

    // varchar at the column's width: an nvarchar parameter converts the column, and the unique key's seek with it.
    private static DbString Ansi(string value, int length) => new() { Value = value, IsAnsi = true, Length = length };

    private DbTransaction Transaction()
    {
        IDbContextTransaction? current = db.Database.CurrentTransaction;

        // As in SqlNotificationsPersonalDataStore: with no transaction, the batch would commit outside the unit.
        if (current is null)
        {
            throw new InvalidOperationException(
                "A device row is written only inside the unit of work's transaction (§6.3).");
        }

        return current.GetDbTransaction();
    }

    private async Task<DeviceWrite> DecideAsync(string sql, object parameters, CancellationToken ct)
    {
        DbTransaction transaction = Transaction();

        (string outcome, long sequence) = await db.Database.GetDbConnection().QuerySingleAsync<(string, long)>(
            new CommandDefinition(sql, parameters, transaction, cancellationToken: ct));

        return new DeviceWrite(Enum.Parse<DeviceWriteOutcome>(outcome), sequence);
    }
}
