using System.Globalization;
using System.Net.Http.Json;
using Lupira.Testing.Postgres;
using LupiraGeoApi.Core.Domain;
using LupiraGeoApi.Core.Dtos.Geocoding;
using LupiraGeoApi.Core.Dtos.Places;
using Xunit;

namespace LupiraGeoApi.IntegrationTests;

/// <summary>GET /geocode/reverse names the nearest verified gazetteer place within 50 m of the queried point, on top of
/// the geocoder's frozen answer.</summary>
[Collection("geocoding")]
public sealed class ReverseGazetteerTests(GeocodingFixture fx) : IAsyncLifetime
{
    const string Email = "alice@x.test";
    public const double Lat = 59.38276;
    public const double Lon = 18.02522;

    public Task InitializeAsync() => fx.Factory.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task A_verified_place_within_50_m_names_the_point_and_the_address_stays_the_geocoders()
    {
        var api = fx.Factory.ApiClient(Email);
        var home = await CreatePlaceAsync(api, "Kungshamra 64a", NorthOf(Lat, 20), verified: true);

        var hit = await ReverseAsync(api);

        Assert.Equal<(Guid?, string?)>((home.Id, "Kungshamra 64a"), Pair(hit));
        Assert.Contains("Shibuya", hit.DisplayName);
    }

    [Fact]
    public async Task The_nearest_of_two_verified_places_wins()
    {
        var api = fx.Factory.ApiClient(Email);
        await CreatePlaceAsync(api, "Kungshamra 64b", NorthOf(Lat, 40), verified: true);
        var nearer = await CreatePlaceAsync(api, "Kungshamra 64a", NorthOf(Lat, 15), verified: true);

        Assert.Equal(nearer.Id, (await ReverseAsync(api)).PlaceId);
    }

    [Fact]
    public async Task Unverified_distant_and_area_places_are_ignored()
    {
        var api = fx.Factory.ApiClient(Email);
        await CreatePlaceAsync(api, "Unverified pin", NorthOf(Lat, 5), verified: false);
        await CreatePlaceAsync(api, "Sixty metres away", NorthOf(Lat, 60), verified: true);
        await CreatePlaceAsync(api, "Bergshamra", NorthOf(Lat, 5), verified: true, kind: PlaceKind.Area);

        var hit = await ReverseAsync(api);

        Assert.Equal<(Guid?, string?)>((null, null), Pair(hit));
        Assert.Contains("Shibuya", hit.DisplayName);
    }

    [Fact]
    public async Task Verifying_or_renaming_after_a_frozen_answer_applies_with_no_new_geocoder_call()
    {
        var api = fx.Factory.ApiClient(Email);
        var place = await CreatePlaceAsync(api, "Kungshamra 64a", NorthOf(Lat, 10), verified: false);
        Assert.Null((await ReverseAsync(api)).PlaceId);
        var calls = (fx.Primary.ReverseCalls, fx.Fallback.ReverseCalls);

        await PatchAsync(api, place.Id, new UpdatePlaceRequest { Verified = true });
        Assert.Equal<(Guid?, string?)>((place.Id, "Kungshamra 64a"), Pair(await ReverseAsync(api)));

        await PatchAsync(api, place.Id, new UpdatePlaceRequest { Name = "Hemma" });
        Assert.Equal<(Guid?, string?)>((place.Id, "Hemma"), Pair(await ReverseAsync(api)));

        Assert.Equal(calls, (fx.Primary.ReverseCalls, fx.Fallback.ReverseCalls));
    }

    public static double NorthOf(double lat, double meters) => lat + (meters / 111_400);

    public static async Task<PlaceDto> CreatePlaceAsync(
        HttpClient api, string name, double lat, bool verified, PlaceKind kind = PlaceKind.Poi,
        string? formattedAddress = null, Guid? withinAreaId = null)
    {
        var created = (await (await api.PostAsJsonAsync("/places", new CreatePlaceRequest
        {
            Name = name, Kind = kind, Category = PlaceCategory.Home, Latitude = lat, Longitude = Lon,
            FormattedAddress = formattedAddress, WithinAreaId = withinAreaId,
        })).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<PlaceDto>())!;
        if (verified) await PatchAsync(api, created.Id, new UpdatePlaceRequest { Verified = true });
        return created;
    }

    public static Task<HttpResponseMessage> GetReverseAsync(HttpClient api) =>
        api.GetAsync(string.Create(CultureInfo.InvariantCulture, $"/geocode/reverse?lat={Lat}&lon={Lon}"));

    private static async Task<GeocodeResultDto> ReverseAsync(HttpClient api) =>
        (await (await GetReverseAsync(api)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<GeocodeResultDto>())!;

    private static async Task PatchAsync(HttpClient api, Guid id, UpdatePlaceRequest r) =>
        (await api.PatchAsJsonAsync($"/places/{id}", r)).EnsureSuccessStatusCode();

    public static (Guid?, string?) Pair(GeocodeResultDto hit) => (hit.PlaceId, hit.PlaceName);
}
