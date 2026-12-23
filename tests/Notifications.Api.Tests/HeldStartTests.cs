using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Notifications.Api.Tests;

/// <summary><c>HeldStart</c> against the real factory, which is made to lose the race it exists to end.</summary>
public sealed class HeldStartTests
{
    [Fact]
    public void A_factory_slower_than_the_failed_start_is_still_told_why_the_host_refused()
    {
        using LateFactory factory = new();

        // Asked once and not through StartRefusal, whose second ask would hide a lost refusal.
        Exception refusal = Should.Throw<Exception>(() => factory.CreateClient());

        refusal.ShouldBeOfType<OptionsValidationException>().Message.ShouldContain("order-placed/fax");
    }

    private sealed class LateFactory : NotificationsApiFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Jurisdiction:Required:0", "order-placed/fax");
        }

        protected override IHost CreateHost(IHostBuilder builder) => base.CreateHost(new LateBuilder(builder));
    }

    /// <summary>Hands the host over once a start nothing held has failed and disposed it.</summary>
    private sealed class LateBuilder(IHostBuilder inner) : IHostBuilder
    {
        // Longer than an unheld start takes to fail; a held one never does, so the passing test waits it out.
        private static readonly TimeSpan _unheldStart = TimeSpan.FromSeconds(2);

        public IDictionary<object, object> Properties => inner.Properties;

        public IHost Build()
        {
            IHost host = inner.Build();
            SpinWait.SpinUntil(() => IsDisposed(host), _unheldStart);
            return host;
        }

        public IHostBuilder ConfigureHostConfiguration(Action<IConfigurationBuilder> configureDelegate)
        {
            inner.ConfigureHostConfiguration(configureDelegate);
            return this;
        }

        public IHostBuilder ConfigureAppConfiguration(
            Action<HostBuilderContext, IConfigurationBuilder> configureDelegate)
        {
            inner.ConfigureAppConfiguration(configureDelegate);
            return this;
        }

        public IHostBuilder ConfigureServices(Action<HostBuilderContext, IServiceCollection> configureDelegate)
        {
            inner.ConfigureServices(configureDelegate);
            return this;
        }

        public IHostBuilder UseServiceProviderFactory<TContainerBuilder>(
            IServiceProviderFactory<TContainerBuilder> factory)
            where TContainerBuilder : notnull
        {
            inner.UseServiceProviderFactory(factory);
            return this;
        }

        public IHostBuilder UseServiceProviderFactory<TContainerBuilder>(
            Func<HostBuilderContext, IServiceProviderFactory<TContainerBuilder>> factory)
            where TContainerBuilder : notnull
        {
            inner.UseServiceProviderFactory(factory);
            return this;
        }

        public IHostBuilder ConfigureContainer<TContainerBuilder>(
            Action<HostBuilderContext, TContainerBuilder> configureDelegate)
        {
            inner.ConfigureContainer(configureDelegate);
            return this;
        }

        private static bool IsDisposed(IHost host)
        {
            try
            {
                host.Services.GetService<IHostApplicationLifetime>();
                return false;
            }
            catch (ObjectDisposedException)
            {
                return true;
            }
        }
    }
}
