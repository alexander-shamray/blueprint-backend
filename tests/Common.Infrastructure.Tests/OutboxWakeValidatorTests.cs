using Common.Infrastructure.Messaging;
using Common.Infrastructure.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;
using Xunit;

namespace Common.Infrastructure.Tests;

/// <summary>A host that runs the dispatcher without what wakes it refuses to start and says what is missing
/// (ADR-228).</summary>
public class OutboxWakeValidatorTests
{
    // Never opened: the options are read and no command is sent.
    private const string Unreachable =
        "Server=sql.invalid,1433;Database=Wake;User Id=sa;Password=not-a-real-password;Connect Timeout=1";

    private sealed class WakeContext(DbContextOptions<WakeContext> options) : DbContext(options);

    private static ServiceCollection WithContext()
    {
        ServiceCollection services = new();
        services.AddDbContext<WakeContext>(o => o.UseSqlServer(Unreachable));
        return services;
    }

    private static async Task StartAsync(ServiceProvider provider)
    {
        foreach (IHostedService hosted in provider.GetServices<IHostedService>())
            await hosted.StartAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_context_registered_with_the_wake_starts()
    {
        // The other direction, so the refusals below cannot pass on a validator that refuses everything.
        ServiceCollection services = WithContext();
        services.AddOutboxWake<WakeContext>();
        await using ServiceProvider provider = services.BuildServiceProvider();

        await Should.NotThrowAsync(() => StartAsync(provider));
    }

    [Fact]
    public async Task A_context_configured_before_the_wake_was_registered_still_carries_it()
    {
        ServiceCollection services = new();
        services.AddOutboxWake<WakeContext>();
        services.AddDbContext<WakeContext>(o => o.UseSqlServer(Unreachable));
        await using ServiceProvider provider = services.BuildServiceProvider();

        await Should.NotThrowAsync(() => StartAsync(provider));
    }

    [Fact]
    public async Task A_context_without_the_interceptor_is_refused_by_name()
    {
        ServiceCollection services = WithContext();
        services.AddSingleton<OutboxSignal>();
        services.AddSingleton<OutboxCommitInterceptor>();
        services.AddHostedService<OutboxWakeValidator<WakeContext>>();
        await using ServiceProvider provider = services.BuildServiceProvider();

        InvalidOperationException refusal =
            await Should.ThrowAsync<InvalidOperationException>(() => StartAsync(provider));

        refusal.Message.ShouldContain(nameof(WakeContext));
        refusal.Message.ShouldContain(nameof(OutboxCommitInterceptor));
        refusal.Message.ShouldContain(nameof(OutboxWakeExtensions.AddOutboxWake));
    }

    [Fact]
    public async Task A_context_carrying_an_interceptor_over_another_signal_is_refused()
    {
        // The right type on the context and the wrong instance: its raises reach a signal no dispatcher waits on.
        ServiceCollection services = new();
        services.AddDbContext<WakeContext>(o =>
            o.UseSqlServer(Unreachable).AddInterceptors(new OutboxCommitInterceptor(new OutboxSignal())));
        services.AddSingleton<OutboxSignal>();
        services.AddSingleton<OutboxCommitInterceptor>();
        services.AddHostedService<OutboxWakeValidator<WakeContext>>();
        await using ServiceProvider provider = services.BuildServiceProvider();

        await Should.ThrowAsync<InvalidOperationException>(() => StartAsync(provider));
    }

    [Fact]
    public void A_dispatcher_registered_without_the_wake_cannot_be_built_and_the_refusal_names_the_signal()
    {
        ServiceCollection services = WithContext();
        services.AddLogging();
        services.AddMetrics();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(new OutboxTable("wake"));
        services.AddSingleton<MessagingMetrics>();
        services.AddHostedService<OutboxDispatcher>();
        using ServiceProvider provider = services.BuildServiceProvider();

        InvalidOperationException refusal =
            Should.Throw<InvalidOperationException>(() => provider.GetServices<IHostedService>().ToList());

        refusal.Message.ShouldContain(nameof(OutboxSignal));
    }

    [Fact]
    public void A_dispatcher_registered_with_the_wake_is_built()
    {
        ServiceCollection services = WithContext();
        services.AddLogging();
        services.AddMetrics();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(new OutboxTable("wake"));
        services.AddSingleton<MessagingMetrics>();
        services.AddOutboxWake<WakeContext>();
        services.AddHostedService<OutboxDispatcher>();
        using ServiceProvider provider = services.BuildServiceProvider();

        provider.GetServices<IHostedService>().OfType<OutboxDispatcher>().ShouldHaveSingleItem();
    }
}
