using System.ComponentModel;
using Lupira.Identity.Marten.AspNetCore;
using Lupira.Mcp;
using LupiraGeoApi.Core.Application.Geocoding;
using LupiraGeoApi.Core.Application.Places;
using LupiraGeoApi.Core.Domain;
using LupiraGeoApi.Core.Dtos.Curation;
using LupiraGeoApi.Core.Dtos.Geocoding;
using LupiraGeoApi.Core.Dtos.Places;
using LupiraGeoApi.Core.Dtos.SavedPlaces;
using LupiraGeoApi.Core.Mappers;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace LupiraGeoApi.Mcp;

/// <summary>Geo tools for the agent — the same Core services the REST handlers use, scoped to the caller. Reads cover
/// search/lookup/reverse-geocode; writes cover the import + curation path (forward-geocode, resolve, create, save,
/// alias, curate). LAN/WireGuard-only (see <see cref="LupiraGeoApi.Endpoints.LanOnlyExposure"/>), so no public write surface.</summary>
[McpServerToolType]
public sealed class GeoTools(CurrentUser user, PlaceQueryService places, GeocodingService geocoder, ReverseGeocodeService reverse, PlaceMergeService merges, SavedPlaceService saved, PlaceOrphanService orphans, PlaceDuplicateService duplicates, PlaceAreaSweepService areas)
{
    [McpServerTool(Name = "search_places", UseStructuredContent = true)]
    [Description("Search the gazetteer by text and/or proximity; returns matching places with coordinates.")]
    public async Task<List<PlaceDto>> SearchPlaces(
        [Description("Free-text query (place name).")] string? q = null,
        [Description("Latitude for a proximity search.")] double? nearLat = null,
        [Description("Longitude for a proximity search.")] double? nearLon = null,
        [Description("Search radius in metres (default 5000).")] double? radiusM = null,
        [Description("Max results (default 20).")] int? limit = null,
        CancellationToken ct = default) =>
        (await places.SearchAsync(q, null, null, null, null, null, null, nearLat, nearLon, radiusM, null, limit ?? 20, ct)).Require();

    [McpServerTool(Name = "suggest_places", UseStructuredContent = true)]
    [Description("Typeahead: ranked suggestions over gazetteer places (names + aliases) and seeded localities. Prefix matches rank first, then trigram similarity. q must be at least 2 characters; Locality suggestions are admin-area ids, not place ids.")]
    public async Task<List<PlaceSuggestionDto>> SuggestPlaces(
        [Description("Partial name being typed.")] string q,
        [Description("Max suggestions (default 10).")] int? limit = null,
        CancellationToken ct = default) =>
        (await places.SuggestAsync(q, limit, ct)).Require();

    [McpServerTool(Name = "get_place", UseStructuredContent = true)]
    [Description("Fetch a single place by id, with its containment chain.")]
    public async Task<PlaceDto> GetPlace([Description("Place id.")] Guid id, CancellationToken ct = default) =>
        (await places.GetAsync(id, ct)).Require();

    [McpServerTool(Name = "reverse_geocode", UseStructuredContent = true)]
    [Description("Resolve a coordinate to a coarse place label + structured address. placeId/placeName name the nearest verified gazetteer place within 50 m, when there is one; displayName stays the geocoder's address.")]
    public async Task<GeocodeResultDto> ReverseGeocode(
        [Description("Latitude.")] double lat, [Description("Longitude.")] double lon, CancellationToken ct = default) =>
        (await reverse.ReverseAsync(lat, lon, ct: ct))?.ToDto()
            ?? throw new McpException("No address found at that coordinate. A geocoder outage looks the same; retry before treating it as unknown.");

    [McpServerTool(Name = "forward_geocode", UseStructuredContent = true)]
    [Description("Resolve free text (address/place) to candidate coordinates + structured address. Does NOT persist a place. Returns an empty list on both a genuine no-hit and a transient geocoder outage; retry an empty result before treating it as 'not found'.")]
    public async Task<List<GeocodeResultDto>> ForwardGeocode(
        [Description("Text to geocode (e.g. a street address).")] string q,
        [Description("Max candidates (default 5).")] int? limit = null,
        CancellationToken ct = default) =>
        (await geocoder.ForwardAsync(q, limit ?? 5, ct: ct)).Hits.Select(h => h.ToDto()).ToList();

    [McpServerTool(Name = "list_saved_places", UseStructuredContent = true)]
    [Description("List the caller's saved places / personal labels.")]
    public async Task<List<SavedPlaceDto>> ListSavedPlaces(CancellationToken ct = default)
    {
        var u = await user.GetAsync(ct);
        return (await saved.ListAsync(u.Id, ct)).Require();
    }

    [McpServerTool(Name = "resolve_place", UseStructuredContent = true)]
    [Description("Resolve free text to a gazetteer place id — matches an existing entry, else forward-geocodes and creates one, else provisionally creates an unverified place with no coordinates. Use for shared POIs (schools, workplaces, parks). The 'resolution' field says which happened (Matched/Geocoded/Provisional/GeocodeUnavailable); GeocodeUnavailable means the geocoder was unreachable and NOTHING was created (placeId null) — retry it, don't treat it as not-found. Heal a Provisional stub later with regeocode_place.")]
    public async Task<ResolvePlaceResponse> ResolvePlace(
        [Description("Free-text place/address to resolve.")] string text, CancellationToken ct = default)
    {
        var u = await user.GetAsync(ct);
        return (await places.ResolveAsync(text, u.Id, ct)).Require();
    }

    [McpServerTool(Name = "resolve_places", UseStructuredContent = true)]
    [Description("Bulk resolve (max 50 texts) for imports; responses align index-for-index with the input. Aborts only on invalid input (blank text); a per-item geocoder outage comes back as resolution=GeocodeUnavailable (placeId null) so the batch still completes — re-run just those items, spaced out.")]
    public async Task<List<ResolvePlaceResponse>> ResolvePlaces(
        [Description("Texts to resolve (max 50).")] List<string> texts, CancellationToken ct = default)
    {
        var u = await user.GetAsync(ct);
        return (await places.ResolveBatchAsync(texts, u.Id, ct)).Require();
    }

    [McpServerTool(Name = "create_place", UseStructuredContent = true)]
    [Description("Create a gazetteer place directly with a known name/category and optional coordinates. Prefer when you already know the semantics (e.g. a school); use resolve_place when you only have free text.")]
    public async Task<PlaceDto> CreatePlace(
        [Description("Canonical place name.")] string name,
        [Description("Poi (a named venue), Address, or Area (a whole city/municipality/region/country).")] PlaceKind kind = PlaceKind.Poi,
        [Description("Semantic category (Home/Office/School/…).")] PlaceCategory category = PlaceCategory.Unknown,
        [Description("Latitude (optional; omit for a coordinate-less provisional place).")] double? latitude = null,
        [Description("Longitude (optional).")] double? longitude = null,
        [Description("Formatted address (optional).")] string? formattedAddress = null,
        [Description("Containing AdminArea id (optional).")] Guid? withinAreaId = null,
        CancellationToken ct = default)
    {
        var u = await user.GetAsync(ct);
        return (await places.CreateAsync(
            new CreatePlaceRequest
            {
                Name = name,
                Kind = kind,
                Category = category,
                Latitude = latitude,
                Longitude = longitude,
                FormattedAddress = formattedAddress,
                WithinAreaId = withinAreaId,
            }, u.Id, ct)).Require();
    }

    [McpServerTool(Name = "update_place", UseStructuredContent = true)]
    [Description("Curate a place: rename, recategorize, reclassify its kind, verify, or correct its location by hand. Omitted fields are left unchanged. latitude+longitude (both together) move the point — use to fix a wrong geocode; pass withinAreaId to re-anchor its containment to match. To auto-heal a coordinate-less place from its address, prefer regeocode_place.")]
    public async Task<PlaceDto> UpdatePlace(
        [Description("Place id.")] Guid id,
        [Description("New canonical name (optional).")] string? name = null,
        [Description("New category (optional).")] PlaceCategory? category = null,
        [Description("New kind (optional): Poi, Address, or Area for a whole city/municipality/region/country.")] PlaceKind? kind = null,
        [Description("Verified flag (optional).")] bool? verified = null,
        [Description("Corrected latitude (optional; must accompany longitude).")] double? latitude = null,
        [Description("Corrected longitude (optional; must accompany latitude).")] double? longitude = null,
        [Description("Formatted address (optional).")] string? formattedAddress = null,
        [Description("Containing AdminArea id to re-anchor containment (optional).")] Guid? withinAreaId = null,
        CancellationToken ct = default)
    {
        var u = await user.GetAsync(ct);
        return (await places.UpdateAsync(id, new UpdatePlaceRequest
        {
            Name = name,
            Category = category,
            Kind = kind,
            Verified = verified,
            Latitude = latitude,
            Longitude = longitude,
            FormattedAddress = formattedAddress,
            WithinAreaId = withinAreaId,
        }, u.Id, ct)).Require();
    }

    [McpServerTool(Name = "list_unlocated", UseStructuredContent = true)]
    [Description("Places without coordinates (unhealed provisional stubs and hand-created entries) — the healing worklist. Optionally filter by source (User/Geocoded/Imported) and verified.")]
    public async Task<List<PlaceDto>> ListUnlocated(
        [Description("Filter by provenance (optional).")] PlaceSource? source = null,
        [Description("Filter by verified flag (optional).")] bool? verified = null,
        [Description("Max results (default 50).")] int? limit = null,
        CancellationToken ct = default) =>
        (await places.SearchAsync(null, null, null, null, false, source, verified, null, null, null, null, limit, ct)).Require();

    [McpServerTool(Name = "list_duplicate_candidates", UseStructuredContent = true)]
    [Description("Duplicate candidates for a curation pass: places sharing a match key (reason=SameName), plus co-located places with similar names (reason=CoLocated). Read-only — review each cluster and merge_places the losers into the best survivor (the one with coordinates). Loosen with radiusM/minSimilarity to catch pairs whose labels differ more.")]
    public async Task<List<DuplicateClusterDto>> ListDuplicateCandidates(
        [Description("Co-location radius in metres (default 25, max 500).")] double? radiusM = null,
        [Description("Trigram name-similarity floor for co-located pairs, 0-1 (default 0.3).")] double? minSimilarity = null,
        [Description("Max clusters (default 50).")] int? limit = null,
        CancellationToken ct = default) =>
        (await duplicates.FindAsync(radiusM, minSimilarity, limit, ct)).Require();

    [McpServerTool(Name = "list_orphans", UseStructuredContent = true)]
    [Description("Live places nothing references — cross-checked against contact addresses, calendar items (live + soft-deleted counted separately), and saved places. Prunable=false means only soft-deleted calendar items still reference it. Fails when a reference source is unreachable rather than declaring orphans on partial data.")]
    public async Task<List<OrphanCandidateDto>> ListOrphans(CancellationToken ct = default) =>
        (await orphans.FindOrphansAsync(ct)).Require();

    [McpServerTool(Name = "prune_places", UseStructuredContent = true)]
    [Description("SOFT-DELETE orphan places (max 100). References are re-checked per id at prune time; anything still referenced (or referenced only by soft-deleted calendar items) is skipped with status Referenced. Not reversible via the API — confirm the ids with list_orphans first.")]
    public async Task<List<PrunePlaceResultDto>> PrunePlaces(
        [Description("Place ids to prune (from list_orphans).")] List<Guid> placeIds, CancellationToken ct = default)
    {
        var u = await user.GetAsync(ct);
        return (await orphans.PruneAsync(placeIds, u.Id, ct)).Require();
    }

    [McpServerTool(Name = "classify_area_places", UseStructuredContent = true)]
    [Description("Find uncategorized geocoded places whose cached geocode matched a whole settlement or administrative area (city, municipality, region, country) and reclassify them from Poi to Area. Dry run by default — review the list, then call again with apply=true. Reads the geocode cache only (no geocoder calls).")]
    public async Task<List<AreaReclassificationDto>> ClassifyAreaPlaces(
        [Description("Apply the reclassification (default false: report only).")] bool apply = false, CancellationToken ct = default)
    {
        var u = await user.GetAsync(ct);
        return (await areas.SweepAsync(apply, u.Id, ct)).Require();
    }

    [McpServerTool(Name = "get_place_history", UseStructuredContent = true)]
    [Description("The append-only curation log for a place, oldest first (created/renamed/verified/merged/regeocoded/deleted, with actor and detail). Readable for tombstoned/merged places too.")]
    public async Task<List<CurationEventDto>> GetPlaceHistory([Description("Place id.")] Guid id, CancellationToken ct = default) =>
        (await places.HistoryAsync(id, ct)).Require();

    [McpServerTool(Name = "regeocode_place", UseStructuredContent = true)]
    [Description("Re-run geocoding for an existing place from its address/name and attach the coordinates, containment chain, and OSM id — heals a coordinate-less provisional stub (or refreshes a stale fix). Leaves the place unchanged on a no-hit or a transient geocoder outage.")]
    public async Task<PlaceDto> RegeocodePlace(
        [Description("Place id.")] Guid id,
        [Description("Also bypass and overwrite a frozen non-empty geocode answer for this place's query — use to refresh a stale fix. Frozen empty answers are always re-asked.")] bool force = false,
        CancellationToken ct = default)
    {
        var u = await user.GetAsync(ct);
        return (await places.RegeocodeAsync(id, u.Id, force, ct)).Require();
    }

    [McpServerTool(Name = "regeocode_places", UseStructuredContent = true)]
    [Description("Regeocode up to 50 places in one call — the bulk healing path for the list_unlocated worklist. Each item comes back with a status (Healed/NoHit/Unavailable/Conflict/NotFound); a per-item failure never aborts the rest. Unavailable means the geocoder was unreachable — re-run just those ids.")]
    public async Task<List<RegeocodePlaceResultDto>> RegeocodePlaces(
        [Description("Place ids to regeocode (max 50).")] List<Guid> placeIds,
        [Description("Also bypass and overwrite frozen non-empty geocode answers — use to refresh stale fixes. Frozen empty answers are always re-asked.")] bool force = false,
        CancellationToken ct = default)
    {
        var u = await user.GetAsync(ct);
        return (await places.RegeocodeBatchAsync(placeIds, u.Id, force, ct)).Require();
    }

    [McpServerTool(Name = "merge_places", UseStructuredContent = true)]
    [Description("Merge a duplicate place into the survivor (intoPlaceId): the duplicate's names become aliases, its saved places move over, and the duplicate id keeps resolving via a tombstone redirect. The survivor's own fields win: the duplicate only fills what the survivor lacks (its coordinates, address, containment and OSM id only when the survivor has no coordinates; other external ids only for schemes the survivor lacks). Use for genuine duplicates — for a WRONG entry with no correct survivor, use delete_place instead.")]
    public async Task<PlaceDto> MergePlaces(
        [Description("The duplicate to merge away.")] Guid sourceId,
        [Description("The survivor to merge into.")] Guid intoPlaceId,
        CancellationToken ct = default)
    {
        var u = await user.GetAsync(ct);
        return (await merges.MergeAsync(sourceId, intoPlaceId, u.Id, ct)).Require();
    }

    [McpServerTool(Name = "delete_place", UseStructuredContent = true)]
    [Description("Soft-delete a bad gazetteer entry (e.g. a wrong geocode) with no valid survivor to merge into. Tombstoned: reads 404 and search/resolve exclude it, but the row stays for the audit trail. Idempotent.")]
    public async Task<string> DeletePlace([Description("Place id.")] Guid id, CancellationToken ct = default)
    {
        var u = await user.GetAsync(ct);
        (await places.DeleteAsync(id, u.Id, ct)).Require();
        return $"Deleted {id}.";
    }

    [McpServerTool(Name = "add_place_alias", UseStructuredContent = true)]
    [Description("Add an alternate name (optional language tag) to a place — a translation, colloquialism, or former name.")]
    public async Task<PlaceDto> AddPlaceAlias(
        [Description("Place id.")] Guid id,
        [Description("Alternate name.")] string name,
        [Description("BCP-47 language tag (optional, e.g. 'sv').")] string? lang = null,
        CancellationToken ct = default)
    {
        var u = await user.GetAsync(ct);
        return (await places.AddAliasAsync(id, new AddAliasRequest { Name = name, Lang = lang }, u.Id, ct)).Require();
    }

    [McpServerTool(Name = "remove_place_alias", UseStructuredContent = true)]
    [Description("Remove an alternate name from a place — e.g. a wrong alias a merge carried over. Returns the updated place. Not-found if the place has no such alias.")]
    public async Task<PlaceDto> RemovePlaceAlias(
        [Description("Place id.")] Guid id,
        [Description("Alias id (from the place's aliases, via get_place).")] Guid aliasId,
        CancellationToken ct = default)
    {
        var u = await user.GetAsync(ct);
        (await places.RemoveAliasAsync(id, aliasId, u.Id, ct)).Require();
        return (await places.GetAsync(id, ct)).Require();
    }

    [McpServerTool(Name = "add_place_external_id", UseStructuredContent = true)]
    [Description("Attach an external gazetteer id (OSM way/node/relation, Wikidata Q-id, Google place id, GeoNames id) to a place so imports/dedup reconcile against it. Multiple ids per scheme are allowed. 409 if that id already belongs to another place (merge those instead) or is already on this place.")]
    public async Task<PlaceDto> AddPlaceExternalId(
        [Description("Place id.")] Guid id,
        [Description("External scheme: Osm, Wikidata, Google, or Geonames.")] ExternalScheme scheme,
        [Description("External id value, e.g. 'way/54739745', 'node/123', 'Q42'.")] string value,
        CancellationToken ct = default)
    {
        var u = await user.GetAsync(ct);
        return (await places.AddExternalIdAsync(id, new AddExternalIdRequest { Scheme = scheme, Value = value }, u.Id, ct)).Require();
    }

    [McpServerTool(Name = "remove_place_external_id", UseStructuredContent = true)]
    [Description("Detach an external id (scheme+value) from a place — e.g. clear a stale OSM id before attaching the correct one. Returns the updated place. Not-found if the place has no such id.")]
    public async Task<PlaceDto> RemovePlaceExternalId(
        [Description("Place id.")] Guid id,
        [Description("External scheme: Osm, Wikidata, Google, or Geonames.")] ExternalScheme scheme,
        [Description("External id value to remove, e.g. 'way/6601741'.")] string value,
        CancellationToken ct = default)
    {
        var u = await user.GetAsync(ct);
        (await places.RemoveExternalIdAsync(id, scheme, value, u.Id, ct)).Require();
        return (await places.GetAsync(id, ct)).Require();
    }

    [McpServerTool(Name = "save_place", UseStructuredContent = true)]
    [Description("Save a personal label (private, owner-scoped) over a gazetteer place id, or over a raw coordinate. The label ('Home', 'Work') is personal; the address itself is a catalog place — resolve it first and label its id.")]
    public async Task<SavedPlaceDto> SavePlace(
        [Description("Personal label, e.g. 'Home' or 'Mormor & morfar'.")] string label,
        [Description("Gazetteer place id to label (optional if lat/lon given).")] Guid? placeId = null,
        [Description("Raw latitude (optional; for a spot with no catalog place).")] double? latitude = null,
        [Description("Raw longitude (optional).")] double? longitude = null,
        [Description("Free-text note (optional), e.g. 'longest childhood home'.")] string? notes = null,
        [Description("Mark as favorite (default false).")] bool isFavorite = false,
        CancellationToken ct = default)
    {
        var u = await user.GetAsync(ct);
        return (await saved.CreateAsync(u.Id, new CreateSavedPlaceRequest
        {
            Label = label,
            PlaceId = placeId,
            Latitude = latitude,
            Longitude = longitude,
            Notes = notes,
            IsFavorite = isFavorite,
        }, ct)).Require();
    }

    [McpServerTool(Name = "update_saved_place", UseStructuredContent = true)]
    [Description("Update one of the caller's saved places (owner-scoped): rename, annotate, (un)favorite, or re-point it. Omitted fields are left unchanged. Re-point by passing EITHER placeId (link a gazetteer place; clears any raw coordinate) OR latitude+longitude together (set a raw coordinate; clears any link) — not both. Not-found if the id isn't yours.")]
    public async Task<SavedPlaceDto> UpdateSavedPlace(
        [Description("Saved place id (from list_saved_places).")] Guid id,
        [Description("New label (optional).")] string? label = null,
        [Description("Re-point to this gazetteer place id (optional; clears raw coordinate).")] Guid? placeId = null,
        [Description("New raw latitude (optional; must accompany longitude; clears place link).")] double? latitude = null,
        [Description("New raw longitude (optional; must accompany latitude).")] double? longitude = null,
        [Description("Free-text note (optional).")] string? notes = null,
        [Description("Favorite flag (optional).")] bool? isFavorite = null,
        CancellationToken ct = default)
    {
        var u = await user.GetAsync(ct);
        return (await saved.UpdateAsync(u.Id, id, new UpdateSavedPlaceRequest
        {
            Label = label,
            PlaceId = placeId,
            Latitude = latitude,
            Longitude = longitude,
            Notes = notes,
            IsFavorite = isFavorite,
        }, ct)).Require();
    }

    [McpServerTool(Name = "delete_saved_place", UseStructuredContent = true)]
    [Description("Delete one of the caller's saved places (owner-scoped). Not-found if the id isn't yours.")]
    public async Task<string> DeleteSavedPlace([Description("Saved place id (from list_saved_places).")] Guid id, CancellationToken ct = default)
    {
        var u = await user.GetAsync(ct);
        (await saved.DeleteAsync(u.Id, id, ct)).Require();
        return $"Deleted saved place {id}.";
    }
}
