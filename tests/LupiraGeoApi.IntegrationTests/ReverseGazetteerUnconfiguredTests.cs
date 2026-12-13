using System.Net;
using System.Net.Http.Json;
using Lupira.Testing.Postgres;
using LupiraGeoApi.Core.Data;
using LupiraGeoApi.Core.Domain;
using LupiraGeoApi.Core.Dtos.Geocoding;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LupiraGeoApi.IntegrationTests;

/// <summary>Against the shared factory (Nominatim unset): a verified place nearby answers reverse on its own.</summary>
public sealed class ReverseGazetteerUnconfiguredTests(GeoApiTestFactory factory) : IntegrationTest(factory)
{
    [Fact]
    public async Task With_no_geocoder_a_nearby_verified_place_answers_alone()
    {
        var api = Factory.ApiClient("alice@x.test");
        Assert.Equal(HttpStatusCode.NotFound, (await ReverseGazetteerTests.GetReverseAsync(api)).StatusCode);

        var bergshamra = await SeedLocalityAsync("Bergshamra");
        var placeLat = ReverseGazetteerTests.NorthOf(ReverseGazetteerTests.Lat, 25);
        var home = await ReverseGazetteerTests.CreatePlaceAsync(
            api, "Kungshamra 64a", placeLat, verified: true,
            formattedAddress: "Kungshamra 64A, 170 70 Solna, Sverige", withinAreaId: bergshamra);

        var resp = await ReverseGazetteerTests.GetReverseAsync(api);
        var hit = (await resp.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<GeocodeResultDto>())!;

        Assert.Equal<(Guid?, string?)>((home.Id, "Kungshamra 64a"), ReverseGazetteerTests.Pair(hit));
        Assert.Equal("Kungshamra 64A, 170 70 Solna, Sverige", hit.DisplayName);
        Assert.Equal("Bergshamra", hit.Locality);
        Assert.Equal(PlaceCategory.Home, hit.Category);
        Assert.Equal((placeLat, ReverseGazetteerTests.Lon), (hit.Latitude, hit.Longitude));
        Assert.Null(hit.OsmId);
    }

    private async Task<Guid> SeedLocalityAsync(string name)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GeoDbContext>();
        var locality = new AdminArea { Id = Guid.NewGuid(), Level = AdminLevel.Locality, Name = name };
        db.AdminAreas.Add(locality);
        await db.SaveChangesAsync();
        return locality.Id;
    }
}
