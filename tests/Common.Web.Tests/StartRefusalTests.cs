using Common.TestSupport;
using Shouldly;
using Xunit;

namespace Common.Web.Tests;

/// <summary>What <see cref="StartRefusal"/> returns as a refusal, and what it fails on.</summary>
public class StartRefusalTests
{
    private sealed class Host : IDisposable
    {
        public bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;
    }

    private static ObjectDisposedException Race() => new(nameof(IServiceProvider));

    [Fact]
    public void A_refusal_is_returned_from_the_one_host_asked_which_is_disposed()
    {
        List<Host> hosts = [];
        InvalidOperationException reason = new("the pair is outside the vocabulary");

        Exception refusal = StartRefusal.Ask(
            () =>
            {
                Host host = new();
                hosts.Add(host);
                return host;
            },
            _ => throw reason);

        refusal.ShouldBeSameAs(reason);
        hosts.ShouldHaveSingleItem().Disposed.ShouldBeTrue();
    }

    [Fact]
    public void A_refusal_naming_another_disposed_object_is_returned()
    {
        ObjectDisposedException other = new("HttpClient");

        Exception refusal = StartRefusal.Ask(() => new Host(), _ => throw other);

        refusal.ShouldBeSameAs(other);
    }

    [Fact]
    public void A_disposed_provider_is_not_asked_again_and_fails_naming_the_held_start()
    {
        int starts = 0;

        InvalidOperationException thrown = Should.Throw<InvalidOperationException>(
            () => StartRefusal.Ask(
                () => new Host(),
                _ =>
                {
                    starts++;
                    throw Race();
                }));

        starts.ShouldBe(1);
        thrown.Message.ShouldContain("HeldStart.Create");
        thrown.InnerException.ShouldBeOfType<ObjectDisposedException>();
    }

    [Fact]
    public void A_host_that_starts_is_not_a_refusal()
    {
        Should.Throw<InvalidOperationException>(() => StartRefusal.Ask(() => new Host(), _ => { }))
            .Message.ShouldContain("refused nothing");
    }

    [Fact]
    public async Task An_awaited_refusal_is_returned_from_the_one_host_asked_which_is_disposed()
    {
        List<Host> hosts = [];
        InvalidOperationException reason = new("a duplicate persisted name");

        Exception refusal = await StartRefusal.AskAsync(
            () =>
            {
                Host host = new();
                hosts.Add(host);
                return host;
            },
            _ => Task.FromException(reason));

        refusal.ShouldBeSameAs(reason);
        hosts.ShouldHaveSingleItem().Disposed.ShouldBeTrue();
    }

    [Fact]
    public async Task An_awaited_disposed_provider_is_not_asked_again_and_fails_naming_the_held_start()
    {
        int starts = 0;

        InvalidOperationException thrown = await Should.ThrowAsync<InvalidOperationException>(
            () => StartRefusal.AskAsync(
                () => new Host(),
                _ =>
                {
                    starts++;
                    return Task.FromException(Race());
                }));

        starts.ShouldBe(1);
        thrown.Message.ShouldContain("HeldStart.Create");
        thrown.InnerException.ShouldBeOfType<ObjectDisposedException>();
    }

    [Fact]
    public async Task An_awaited_start_that_succeeds_is_not_a_refusal()
    {
        InvalidOperationException thrown = await Should.ThrowAsync<InvalidOperationException>(
            () => StartRefusal.AskAsync(() => new Host(), _ => Task.CompletedTask));

        thrown.Message.ShouldContain("refused nothing");
    }
}
