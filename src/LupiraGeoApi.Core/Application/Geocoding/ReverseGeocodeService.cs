using LupiraGeoApi.Core.Data;
using LupiraGeoApi.Core.Domain;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;

namespace LupiraGeoApi.Core.Application.Geocoding;

/// <summary>The geocoder's frozen answer plus the nearest verified place within <see cref="GazetteerSnapMeters"/> of the raw
/// point, looked up per read so curation applies at once; with no geocoder answer the place alone answers.</summary>
public sealed class ReverseGeocodeService(GeocodingService geocoder, GeoDbContext db)
{
    public const double GazetteerSnapMeters = 50;

    public async Task<GeocodeHit?> ReverseAsync(
        double lat, double lon, ReversePrecision precision = ReversePrecision.Area, CancellationToken ct = default)
    {
        var hit = await geocoder.ReverseAsync(lat, lon, precision, ct);
        var place = await NearestVerifiedAsync(lat, lon, ct);
        if (place is null) return hit;
        if (hit is not null) return hit with { PlaceId = place.Id, PlaceName = place.CanonicalName };

        return new GeocodeHit(
            DisplayName: place.FormattedAddress ?? place.CanonicalName,
            Lat: place.Location!.Y,
            Lon: place.Location.X,
            Category: place.Category,
            CountryCode: null,
            Country: null,
            Region: null,
            Locality: place.WithinArea is { Level: AdminLevel.Locality } area ? area.Name : null,
            OsmType: null,
            OsmId: null,
            PlaceId: place.Id,
            PlaceName: place.CanonicalName);
    }

    private Task<Place?> NearestVerifiedAsync(double lat, double lon, CancellationToken ct)
    {
        var point = new Point(lon, lat) { SRID = 4326 };
        return db.Places.AsNoTracking()
            .Include(p => p.WithinArea)
            .Where(p => p.Verified && p.Kind != PlaceKind.Area && p.MergedIntoId == null && p.DeletedAt == null)
            .Where(p => p.Location != null && p.Location.IsWithinDistance(point, GazetteerSnapMeters))
            .OrderBy(p => p.Location!.Distance(point))
            .FirstOrDefaultAsync(ct);
    }
}
