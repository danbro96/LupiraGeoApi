using System.Text.Json.Serialization;
using LupiraGeoApi.Core.Domain;

namespace LupiraGeoApi.Core.Dtos.Geocoding;

/// <summary>A geocoding hit — a coordinate + display label + best-effort structured address and category.</summary>
public sealed class GeocodeResultDto
{
    public required string DisplayName { get; set; }

    public required double Latitude { get; set; }

    public required double Longitude { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter<PlaceCategory>))]
    public required PlaceCategory Category { get; set; }

    public required string? CountryCode { get; set; }

    public required string? Country { get; set; }

    public required string? Region { get; set; }

    public required string? Locality { get; set; }

    public required string? Street { get; set; }

    public required string? HouseNumber { get; set; }

    public required string? Postcode { get; set; }

    /// <summary>A settlement or administrative area rather than a venue or address.</summary>
    public required bool IsArea { get; set; }

    /// <summary>OSM identity of the hit (e.g. "way" + 175761024) — the key for <c>POST /places/from-geocode</c>.</summary>
    public required string? OsmType { get; set; }

    public required long? OsmId { get; set; }

    /// <summary>Reverse only: the nearest verified gazetteer place within 50 m of the queried point.</summary>
    public required Guid? PlaceId { get; set; }

    public required string? PlaceName { get; set; }
}
