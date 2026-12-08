using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Shouldly;
using Web.Bff.Addresses;
using Web.Bff.Persistence;
using Xunit;

namespace Web.Bff.Tests;

/// <summary>E.6.12's book through the real host: several addresses, their details, the bound and the rules.</summary>
[Collection(nameof(BffIntegrationCollection))]
public sealed class AddressBookEndpointTests(BffServiceFixture fixture) : IAsyncLifetime
{
    private const string Book = "/v1/saved-addresses";
    private const string Singular = "/v1/saved-address";

    private static readonly SavedAddress Home = new(
        "1 Test Street",
        null,
        "Testville",
        "T1 2AB",
        "KZ",
        Apartment: "14b",
        Entrance: "2",
        Floor: "ground",
        EntryCode: "14#2580",
        CourierComment: "The bell is broken, please knock.",
        LeaveAtDoor: true,
        Latitude: 43.238949m,
        Longitude: -76.889709m);

    private static readonly SavedAddress Work = new("9 Office Road", null, "Worktown", "W9", "GB");

    private readonly Guid _buyer = Guid.CreateVersion7();

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HttpClient As(string subject)
    {
        HttpClient client = fixture.Factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, subject);

        return client;
    }

    private HttpClient As(Guid subject) => As(subject.ToString());

    private static Task<HttpResponseMessage> SaveAsync(HttpClient client, Guid id, SavedAddress address) =>
        client.PutAsJsonAsync($"{Book}/{id}", address, Ct);

    private static async Task<IReadOnlyList<AddressBookEntry>> ReadAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<AddressBook>(Book, Ct))!.Addresses;

    private Task<int> CountAsync() => fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM bff.SavedAddresses");

    [Fact]
    public async Task An_anonymous_caller_is_challenged_on_every_route()
    {
        using HttpClient anonymous = fixture.Factory.CreateClient();
        Guid id = Guid.CreateVersion7();

        (await anonymous.GetAsync(Book, Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await SaveAsync(anonymous, id, Home)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.DeleteAsync($"{Book}/{id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_caller_with_none_saved_reads_an_empty_book_and_so_does_one_whose_subject_is_not_a_guid()
    {
        using HttpClient client = As(_buyer);
        using HttpClient service = As("service-account-1");

        (await ReadAsync(client)).ShouldBeEmpty();
        (await ReadAsync(service)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Several_addresses_are_kept_and_read_back_with_their_details_the_latest_saved_first()
    {
        using HttpClient client = As(_buyer);
        AddressBookEntry home = new(Guid.CreateVersion7(), Home);
        AddressBookEntry work = new(Guid.CreateVersion7(), Work);

        HttpResponseMessage put = await SaveAsync(client, home.Id, home.Address);
        await SaveAsync(client, work.Id, work.Address);

        put.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await put.Content.ReadFromJsonAsync<AddressBookEntry>(Ct)).ShouldBe(home);
        (await ReadAsync(client)).ShouldBe([work, home]);
    }

    [Fact]
    public async Task A_second_save_under_an_id_replaces_that_address_whole_and_no_other()
    {
        using HttpClient client = As(_buyer);
        Guid home = Guid.CreateVersion7();
        Guid work = Guid.CreateVersion7();
        await SaveAsync(client, home, Home);
        await SaveAsync(client, work, Work);

        SavedAddress moved = new("2 New Street", null, "Testville", "T2", "KZ");
        await SaveAsync(client, home, moved);

        (await ReadAsync(client)).ShouldBe([new AddressBookEntry(home, moved), new AddressBookEntry(work, Work)]);
    }

    [Fact]
    public async Task A_delete_removes_one_address_and_a_repeat_is_the_same_answer()
    {
        using HttpClient client = As(_buyer);
        Guid home = Guid.CreateVersion7();
        Guid work = Guid.CreateVersion7();
        await SaveAsync(client, home, Home);
        await SaveAsync(client, work, Work);

        (await client.DeleteAsync($"{Book}/{home}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.DeleteAsync($"{Book}/{home}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await ReadAsync(client)).ShouldBe([new AddressBookEntry(work, Work)]);
    }

    [Fact]
    public async Task One_buyer_s_id_names_nothing_in_another_s_book()
    {
        using HttpClient mine = As(_buyer);
        using HttpClient stranger = As(Guid.CreateVersion7());
        Guid id = Guid.CreateVersion7();
        await SaveAsync(mine, id, Home);

        (await ReadAsync(stranger)).ShouldBeEmpty();
        await SaveAsync(stranger, id, Work);
        (await ReadAsync(mine)).ShouldBe([new AddressBookEntry(id, Home)], "the stranger saved their own");
        await stranger.DeleteAsync($"{Book}/{id}", Ct);
        (await ReadAsync(mine)).ShouldBe([new AddressBookEntry(id, Home)], "the stranger deleted their own");
    }

    [Fact]
    public async Task The_singular_route_is_one_entry_of_the_book_and_leaves_the_others()
    {
        using HttpClient client = As(_buyer);
        Guid home = Guid.CreateVersion7();
        await SaveAsync(client, home, Home);

        (await client.GetAsync(Singular, Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        await client.PutAsJsonAsync(Singular, Work, Ct);

        (await client.GetFromJsonAsync<SavedAddress>(Singular, Ct)).ShouldBe(Work);
        (await ReadAsync(client)).ShouldBe(
            [new AddressBookEntry(SavedAddressStore.SingularId, Work), new AddressBookEntry(home, Home)]);

        await client.DeleteAsync(Singular, Ct);
        (await ReadAsync(client)).ShouldBe([new AddressBookEntry(home, Home)]);
    }

    [Fact]
    public async Task A_full_book_refuses_a_new_address_and_still_takes_a_replacement()
    {
        using HttpClient client = As(_buyer);
        Guid first = Guid.CreateVersion7();
        await SaveAsync(client, first, Work);

        for (int saved = 1; saved < AddressLimits.MaxPerCustomer; saved++)
            (await SaveAsync(client, Guid.CreateVersion7(), Work)).StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage refused = await SaveAsync(client, Guid.CreateVersion7(), Home);
        HttpResponseMessage singular = await client.PutAsJsonAsync(Singular, Home, Ct);
        HttpResponseMessage replaced = await SaveAsync(client, first, Home);

        refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        using JsonDocument body = JsonDocument.Parse(await refused.Content.ReadAsStringAsync(Ct));
        body.RootElement.GetProperty("code").GetString().ShouldBe("address.book_full");
        singular.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        replaced.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await CountAsync()).ShouldBe(AddressLimits.MaxPerCustomer);
    }

    [Fact]
    public async Task Saves_racing_for_the_last_place_leave_the_book_at_its_bound()
    {
        using HttpClient client = As(_buyer);

        for (int saved = 1; saved < AddressLimits.MaxPerCustomer; saved++)
            await SaveAsync(client, Guid.CreateVersion7(), Work);

        HttpResponseMessage[] raced = await Task.WhenAll(
            Enumerable.Range(0, 8).Select(_ => SaveAsync(client, Guid.CreateVersion7(), Home)));

        raced.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBe(1);
        raced.Count(r => r.StatusCode == HttpStatusCode.UnprocessableEntity).ShouldBe(7);
        (await CountAsync()).ShouldBe(AddressLimits.MaxPerCustomer);
    }

    [Fact]
    public async Task A_detail_is_trimmed_a_blank_one_is_absent_and_a_coordinate_is_rounded_to_what_is_kept()
    {
        using HttpClient client = As(_buyer);

        await SaveAsync(
            client,
            Guid.CreateVersion7(),
            Work with
            {
                Apartment = " 14b ",
                Entrance = "  ",
                EntryCode = "",
                Latitude = 43.2389494999m,
                Longitude = 76.8897096m
            });

        (await ReadAsync(client)).Single().Address
            .ShouldBe(Work with { Apartment = "14b", Latitude = 43.238949m, Longitude = 76.889710m });
    }

    public static TheoryData<SavedAddress> Refused =>
    [
        Work with { Apartment = new string('9', AddressLimits.UnitMaxLength + 1) },
        Work with { Entrance = new string('9', AddressLimits.UnitMaxLength + 1) },
        Work with { Floor = new string('9', AddressLimits.UnitMaxLength + 1) },
        Work with { EntryCode = new string('9', AddressLimits.EntryCodeMaxLength + 1) },
        Work with { CourierComment = new string('x', AddressLimits.CourierCommentMaxLength + 1) },
        Work with { Apartment = "14\u202Eb" },
        Work with { Entrance = "2\t" + "3" },
        Work with { Floor = "1\u2028" + "2" },
        Work with { EntryCode = "14\r\n2580" },
        Work with { CourierComment = "Knock.\nDeliver to: elsewhere" },
        Work with { Latitude = 43.2m },
        Work with { Longitude = 76.8m },
        Work with { Latitude = 90.000001m, Longitude = 0m },
        Work with { Latitude = -90.000001m, Longitude = 0m },
        Work with { Latitude = 0m, Longitude = 180.000001m },
        Work with { Latitude = 0m, Longitude = -180.000001m }
    ];

    [Theory]
    [MemberData(nameof(Refused), DisableDiscoveryEnumeration = true)]
    public async Task A_detail_past_its_width_its_characters_or_its_range_is_refused_and_nothing_is_saved(
        SavedAddress address)
    {
        using HttpClient client = As(_buyer);

        (await SaveAsync(client, Guid.CreateVersion7(), address)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task The_edges_of_the_coordinates_are_places()
    {
        using HttpClient client = As(_buyer);
        SavedAddress pole = Work with { Latitude = -90m, Longitude = 180m };

        (await SaveAsync(client, Guid.CreateVersion7(), pole)).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await ReadAsync(client)).Single().Address.ShouldBe(pole);
    }

    [Fact]
    public async Task A_refusal_names_the_field_and_never_repeats_a_detail()
    {
        using HttpClient client = As(_buyer);

        HttpResponseMessage response = await SaveAsync(
            client,
            Guid.CreateVersion7(),
            Work with { EntryCode = "Marker-2580", Latitude = 91.765432m, Longitude = 181.765432m });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        string body = await response.Content.ReadAsStringAsync(Ct);
        body.ShouldContain("Latitude");
        body.ShouldNotContain("Marker-2580");
        body.ShouldNotContain("765432");
    }
}
