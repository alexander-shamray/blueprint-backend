using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Domain;
using Ordering.Application.Carts.Sharing;
using Ordering.Application.Carts.Sharing.AdoptSharedCart;
using Ordering.Application.Carts.Sharing.ReturnSharedCart;
using Ordering.Application.Carts.Sharing.SettleDifference;
using Ordering.Application.Carts.Sharing.ShareCart;
using Ordering.Application.Privacy;
using Ordering.Domain.Carts;
using Ordering.Domain.Orders;
using Shouldly;
using Xunit;

namespace Ordering.Application.Tests;

/// <summary>An exchange of copies between two customers, over the ports (ADR-355).</summary>
public class SharedCartTests
{
    private static readonly ProductId Cheese = new(Guid.CreateVersion7());

    private static readonly ProductId Lamp = new(Guid.CreateVersion7());

    private static readonly TestUser Sender = new(Guid.CreateVersion7());

    private static readonly TestUser Recipient = new(Guid.CreateVersion7());

    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private readonly Store _store = new();

    private readonly Erasures _erasures = new();

    private readonly SharedCartOptions _options = new();

    private readonly Clock _clock = new();

    [Fact]
    public async Task An_unchanged_cart_keeps_its_link_and_a_changed_one_gets_another()
    {
        Cart cart = Fill(Sender, (Cheese, 1m));
        CartShared first = (await ShareAsync()).Value;

        _clock.Now += TimeSpan.FromDays(1);
        CartShared again = (await ShareAsync()).Value;

        again.Key.ShouldBe(first.Key);
        again.ExpiresAt.ShouldBe(_clock.Now + _options.Window, "sharing it again starts its time over");

        cart.Set(Cheese, 2m, "EUR", _clock.Now);
        (await ShareAsync()).Value.Key.ShouldNotBe(first.Key);
        _store.Shared.Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_link_that_expired_is_not_brought_back()
    {
        Fill(Sender, (Cheese, 1m));
        CartShared first = (await ShareAsync()).Value;

        _clock.Now += _options.Window;

        (await ShareAsync()).Value.Key.ShouldNotBe(first.Key);
    }

    [Fact]
    public async Task Past_the_most_a_customer_keeps_the_link_nearest_its_end_goes()
    {
        Cart cart = Fill(Sender, (Cheese, 1m));
        SharedCartKey first = (await ShareAsync()).Value.Key;
        for (int i = 0; i < ShareCartHandler.MaxLinks; i++)
        {
            _clock.Now += TimeSpan.FromMinutes(1);
            cart.Set(Cheese, i + 2m, "EUR", _clock.Now);
            await ShareAsync();
        }

        _store.Shared.Count.ShouldBe(ShareCartHandler.MaxLinks);
        _store.Shared.ShouldNotContain(s => s.Key == first);
    }

    [Fact]
    public async Task There_is_nothing_to_share_in_an_empty_cart_or_none()
    {
        (await ShareAsync()).Error.Code.ShouldBe("cart.empty");

        Fill(Sender);
        (await ShareAsync()).Error.Code.ShouldBe("cart.empty");
    }

    [Fact]
    public async Task A_link_is_refused_by_what_is_wrong_with_it()
    {
        Fill(Sender, (Cheese, 1m));
        SharedCartKey key = (await ShareAsync()).Value.Key;

        (await AdoptAsync(Recipient, null)).Error.Code.ShouldBe("shared_cart.not_found");
        (await AdoptAsync(Recipient, SharedCartToken.Mint())).Error.Code.ShouldBe("shared_cart.not_found");
        (await AdoptAsync(Sender, key)).Error.Code.ShouldBe("shared_cart.own");
        (await AdoptAsync(Recipient, key)).IsSuccess.ShouldBeTrue();

        _clock.Now += _options.Window;
        (await AdoptAsync(Recipient, key)).Error.Code.ShouldBe("shared_cart.expired");
        (await ReturnAsync()).Error.Code.ShouldBe("shared_cart.expired");
    }

    [Fact]
    public async Task A_copy_takes_the_place_of_a_filled_cart_only_when_told_to()
    {
        Fill(Sender, (Cheese, 1m));
        Cart own = Fill(Recipient, (Lamp, 1m));
        SharedCartKey key = (await ShareAsync()).Value.Key;

        (await AdoptAsync(Recipient, key)).Error.Code.ShouldBe("cart.not_empty");
        own.Lines.ShouldHaveSingleItem().Product.ShouldBe(Lamp);

        (await AdoptAsync(Recipient, key, replace: true)).IsSuccess.ShouldBeTrue();
        own.Lines.ShouldHaveSingleItem().Product.ShouldBe(Cheese);
    }

    [Fact]
    public async Task A_copy_taken_again_keeps_its_edits_until_nothing_is_left_of_it()
    {
        Fill(Sender, (Cheese, 1m));
        SharedCartKey key = (await ShareAsync()).Value.Key;
        await AdoptAsync(Recipient, key);
        Cart copy = _store.Carts[Recipient.Id];
        copy.Set(Cheese, 3m, "EUR", _clock.Now);

        (await AdoptAsync(Recipient, key, replace: true)).IsSuccess.ShouldBeTrue();
        copy.Lines.ShouldBe([new CartLine(Cheese, 3m)]);

        copy.Remove(Cheese, _clock.Now);
        await AdoptAsync(Recipient, key);
        copy.Lines.ShouldBe([new CartLine(Cheese, 1m)]);
    }

    [Fact]
    public async Task Only_a_copy_is_returned()
    {
        (await ReturnAsync()).Error.Code.ShouldBe("cart.not_a_copy");

        Fill(Recipient, (Lamp, 1m));
        (await ReturnAsync()).Error.Code.ShouldBe("cart.not_a_copy");
        _store.Returned.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_return_that_names_another_link_than_the_copys_sends_nothing_back()
    {
        Cart cart = Fill(Sender, (Cheese, 1m));
        SharedCartKey first = (await ShareAsync()).Value.Key;
        cart.Set(Cheese, 2m, "EUR", _clock.Now);
        SharedCartKey second = (await ShareAsync()).Value.Key;
        await AdoptAsync(Recipient, first);
        await AdoptAsync(Recipient, second, replace: true);

        foreach (string named in new[] { first.Token, "no such token", "" })
            (await ReturnAsync(named)).Error.Code.ShouldBe("cart.other_copy");
        _store.Returned.ShouldBeEmpty();

        (await ReturnAsync(second.Token)).IsSuccess.ShouldBeTrue();
        _store.Returned.ShouldHaveSingleItem().Shared.ShouldBe(second);
    }

    [Fact]
    public async Task The_sender_applies_one_difference_and_ignores_another()
    {
        Cart cart = Fill(Sender, (Cheese, 1m), (Lamp, 1m));
        ReturnedCart returned = await ExchangeAsync(copy =>
        {
            copy.Set(Cheese, 2m, "EUR", _clock.Now);
            copy.Remove(Lamp, _clock.Now);
        });

        (await SettleAsync(Sender, returned.Id, Cheese, apply: true)).IsSuccess.ShouldBeTrue();
        (await SettleAsync(Sender, returned.Id, Lamp, apply: false)).IsSuccess.ShouldBeTrue();

        cart.Lines.ShouldBe([new CartLine(Cheese, 2m), new CartLine(Lamp, 1m)]);
        returned.Differences.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_product_taken_out_or_added_is_taken_out_or_added_when_applied()
    {
        Cart cart = Fill(Sender, (Cheese, 1m));
        ReturnedCart returned = await ExchangeAsync(copy =>
        {
            copy.Set(Lamp, 4m, "EUR", _clock.Now);
            copy.Remove(Cheese, _clock.Now);
        });

        await SettleAsync(Sender, returned.Id, Cheese, apply: true);
        await SettleAsync(Sender, returned.Id, Lamp, apply: true);

        cart.Lines.ShouldBe([new CartLine(Lamp, 4m)]);
    }

    [Fact]
    public async Task A_sender_whose_cart_is_gone_is_given_one_in_the_currency_they_shared_in()
    {
        Fill(Sender, (Cheese, 1m));
        ReturnedCart returned = await ExchangeAsync(copy => copy.Set(Cheese, 2m, "KZT", _clock.Now));
        _store.Carts.Remove(Sender.Id);

        (await SettleAsync(Sender, returned.Id, Cheese, apply: true)).IsSuccess.ShouldBeTrue();

        Cart opened = _store.Carts[Sender.Id];
        opened.Currency.ShouldBe("EUR");
        opened.Lines.ShouldBe([new CartLine(Cheese, 2m)]);
    }

    [Fact]
    public async Task A_difference_settled_twice_undoes_nothing_the_sender_did_since()
    {
        Cart cart = Fill(Sender, (Cheese, 1m));
        ReturnedCart returned = await ExchangeAsync(copy => copy.Set(Cheese, 2m, "EUR", _clock.Now));
        await SettleAsync(Sender, returned.Id, Cheese, apply: true);
        cart.Set(Cheese, 5m, "EUR", _clock.Now);

        (await SettleAsync(Sender, returned.Id, Cheese, apply: true)).IsSuccess.ShouldBeTrue();
        (await ReturnAsync()).Value.ShouldBe(1, "the copy still differs from what was shared");

        cart.Lines.ShouldBe([new CartLine(Cheese, 5m)]);
        returned.Differences.ShouldBeEmpty("a repeated return brings back nothing settled");
    }

    [Fact]
    public async Task A_full_cart_refuses_an_addition_and_keeps_the_difference_to_settle()
    {
        Cart cart = Fill(Sender, (Cheese, 1m));
        ReturnedCart returned = await ExchangeAsync(copy => copy.Set(Lamp, 1m, "EUR", _clock.Now));
        while (cart.Lines.Count < OrderLimits.MaxLines)
            cart.Set(new ProductId(Guid.CreateVersion7()), 1m, "EUR", _clock.Now);

        (await SettleAsync(Sender, returned.Id, Lamp, apply: true)).Error.Code.ShouldBe("cart.full");

        returned.Find(Lamp).ShouldNotBeNull();
    }

    [Fact]
    public async Task A_returned_copy_is_its_senders_alone()
    {
        Fill(Sender, (Cheese, 1m));
        ReturnedCart returned = await ExchangeAsync(copy => copy.Set(Cheese, 2m, "EUR", _clock.Now));

        (await SettleAsync(Recipient, returned.Id, Cheese, apply: true)).Error.Code
            .ShouldBe("returned_cart.not_found");
    }

    [Fact]
    public async Task Every_step_waits_for_the_callers_own_lock()
    {
        Fill(Sender, (Cheese, 1m));
        ReturnedCart returned = await ExchangeAsync(copy => copy.Set(Cheese, 2m, "EUR", _clock.Now));
        await SettleAsync(Sender, returned.Id, Cheese, apply: true);

        _erasures.Locked.ShouldBe([Sender.Id, Recipient.Id, Recipient.Id, Sender.Id]);
    }

    [Fact]
    public void A_settlement_says_whether_to_apply()
    {
        SettleDifferenceValidator validator = new();

        validator.Validate(new SettleDifferenceCommand(Guid.Empty, Guid.Empty, null)).IsValid.ShouldBeFalse();
        validator.Validate(new SettleDifferenceCommand(Guid.Empty, Guid.Empty, false)).IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("no such token")]
    [InlineData("AAAA")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public void What_no_link_could_carry_names_none(string? token) => SharedCartToken.Read(token).ShouldBeNull();

    [Fact]
    public void A_token_read_back_names_what_was_minted()
    {
        SharedCartKey key = SharedCartToken.Mint();

        SharedCartToken.Read(key.Token).ShouldBe(key);
        SharedCartToken.Mint().ShouldNotBe(key);
    }

    private async Task<ReturnedCart> ExchangeAsync(Action<Cart> edit)
    {
        SharedCartKey key = (await ShareAsync()).Value.Key;
        (await AdoptAsync(Recipient, key)).IsSuccess.ShouldBeTrue();
        edit(_store.Carts[Recipient.Id]);
        (await ReturnAsync()).IsSuccess.ShouldBeTrue();

        return _store.Returned.ShouldHaveSingleItem();
    }

    private Cart Fill(TestUser customer, params (ProductId Product, decimal Quantity)[] lines)
    {
        Cart cart = Cart.Open(new CustomerId(customer.Id), "EUR", _clock.Now);
        foreach ((ProductId product, decimal quantity) in lines)
            cart.Set(product, quantity, "EUR", _clock.Now);
        _store.Add(cart);

        return cart;
    }

    private Task<Result<CartShared>> ShareAsync() =>
        new ShareCartHandler(_store, _store, _erasures, _options, Sender, _clock)
            .HandleAsync(new ShareCartCommand(), Ct);

    private Task<Result> AdoptAsync(TestUser caller, SharedCartKey? key, bool replace = false) =>
        new AdoptSharedCartHandler(_store, _store, _erasures, caller, _clock)
            .HandleAsync(new AdoptSharedCartCommand(key, replace), Ct);

    private Task<Result<int>> ReturnAsync(string? named = null) =>
        new ReturnSharedCartHandler(_store, _store, _store, _erasures, Recipient, _clock)
            .HandleAsync(new ReturnSharedCartCommand(named), Ct);

    private Task<Result> SettleAsync(TestUser caller, Guid returned, ProductId product, bool apply) =>
        new SettleDifferenceHandler(_store, _store, _erasures, caller, _clock)
            .HandleAsync(new SettleDifferenceCommand(returned, product.Value, apply), Ct);

    private sealed class Store : ICartRepository, ISharedCartRepository, IReturnedCartRepository
    {
        public Dictionary<Guid, Cart> Carts { get; } = [];

        public List<SharedCart> Shared { get; } = [];

        public List<ReturnedCart> Returned { get; } = [];

        public Task<Cart?> GetAsync(CustomerId customer, CancellationToken ct) =>
            Task.FromResult(Carts.GetValueOrDefault(customer.Value));

        public void Add(Cart cart) => Carts[cart.CustomerId.Value] = cart;

        public Task<SharedCart?> GetAsync(SharedCartKey key, CancellationToken ct) =>
            Task.FromResult(Shared.SingleOrDefault(s => s.Key == key));

        public Task<IReadOnlyList<SharedCart>> OfAsync(CustomerId sender, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SharedCart>>([.. Shared.Where(s => s.Sender == sender)]);

        public void Add(SharedCart cart) => Shared.Add(cart);

        public void Remove(SharedCart cart) => Shared.Remove(cart);

        public Task<ReturnedCart?> GetAsync(Guid id, CustomerId sender, CancellationToken ct) =>
            Task.FromResult(Returned.SingleOrDefault(r => r.Id == id && r.Sender == sender));

        public Task<ReturnedCart?> GetAsync(SharedCartKey shared, CustomerId recipient, CancellationToken ct) =>
            Task.FromResult(Returned.SingleOrDefault(r => r.Shared == shared && r.Recipient == recipient));

        public void Add(ReturnedCart cart) => Returned.Add(cart);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Erasures : IPersonalDataErasureRepository
    {
        public List<Guid> Locked { get; } = [];

        public Task LockSubjectAsync(Guid subjectId, CancellationToken ct)
        {
            Locked.Add(subjectId);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<Guid>> RequestsErasingAsync(
            Guid subjectId,
            DateTimeOffset sourcedAt,
            CancellationToken ct) => throw new NotSupportedException();

        public Task<PersonalDataErasure?> GetAsync(Guid requestId, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<bool> IsClosedAsync(Guid requestId, CancellationToken ct) => throw new NotSupportedException();

        public void Add(PersonalDataErasure erasure) => throw new NotSupportedException();

        public Task KeySubjectAsync(PersonalDataErasure erasure, Guid subjectId, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
