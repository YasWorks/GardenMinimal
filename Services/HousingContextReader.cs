using System.Text;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using GardenMinimal.Models;

namespace GardenMinimal.Services;

public sealed record HousingContext(
    GardenLocationType LocationType,
    string EstateKey,
    bool IsInside,
    int Ward,
    int Plot,
    int Room);

/// <summary>
/// Works out which of the player's own estates they are currently in, using HousingManager.
/// How the current house id compares with the owned house ids (especially indoors) is inferred from the field
/// names. If an estate is not recognized, "/garden dump" inside it logs the ids to compare.
/// </summary>
public sealed unsafe class HousingContextReader
{
    // Careful: HousingManager.GetOwnedHouseId is a native call that does not validate its arguments.
    // SharedEstate needs a valid shared estate index (passing -1 crashes the game), so it is not queried.
    // Personal chambers are left out for now as well.
    private static readonly (EstateType Type, GardenLocationType Location)[] OwnedEstates =
    {
        (EstateType.FreeCompanyEstate, GardenLocationType.FreeCompany),
        (EstateType.PersonalEstate, GardenLocationType.PersonalHouse),
        (EstateType.ApartmentRoom, GardenLocationType.Apartment)
    };

    /// <returns>The estate context, or null with a reason when the player is not in one of their own estates.</returns>
    public HousingContext? Read(out string reason)
    {
        reason = string.Empty;

        var manager = HousingManager.Instance();
        if (manager == null)
        {
            reason = "Housing data is not available.";
            return null;
        }

        var territoryType = manager->GetCurrentHousingTerritoryType();
        if (territoryType is not (HousingTerritoryType.Outdoor or HousingTerritoryType.Indoor))
        {
            reason = "Not in a housing area.";
            return null;
        }

        var inside = manager->IsInside();
        var ward = manager->GetCurrentWard();
        var plot = manager->GetCurrentPlot();
        var room = manager->GetCurrentRoom();

        // Outdoors, the plot is only reported while standing inside its boundary
        if (!inside && plot < 0)
        {
            reason = "Not standing on a plot.";
            return null;
        }

        var current = inside ? manager->GetCurrentIndoorHouseId() : manager->GetCurrentHouseId();
        if (current.Id == 0)
        {
            reason = "Current estate id is unavailable.";
            return null;
        }

        foreach (var (type, location) in OwnedEstates)
        {
            var owned = HousingManager.GetOwnedHouseId(type);
            if (owned.Id == 0 || !Matches(owned, current, inside))
                continue;

            return new HousingContext(location, $"{location}:{owned.Id:X}", inside, ward, plot, room);
        }

        reason = "This is not one of your own estates.";
        return null;
    }

    /// <summary>
    /// Logs the raw housing state for "/garden dump". Every line is logged before the next native
    /// call is made, so if the game crashes the log still shows the last call that was attempted.
    /// </summary>
    public void Describe(IPluginLog log)
    {
        var manager = HousingManager.Instance();
        if (manager == null)
        {
            log.Information("[Dump] HousingManager.Instance() is null.");
            return;
        }

        var territoryType = manager->GetCurrentHousingTerritoryType();
        log.Information(
            $"[Dump] territoryType={territoryType} inside={manager->IsInside()} " +
            $"ward={manager->GetCurrentWard()} plot={manager->GetCurrentPlot()} " +
            $"room={manager->GetCurrentRoom()} division={manager->GetCurrentDivision()}");

        // GetOwnedHouseId crashed the game when called outside a housing area (access violation),
        // so the owned ids are only queried while HousingManager reports an outdoor or indoor territory.
        if (territoryType is not (HousingTerritoryType.Outdoor or HousingTerritoryType.Indoor))
        {
            log.Information("[Dump] Not in a housing area: skipping house id queries. Run the dump inside your estate.");
            return;
        }

        log.Information($"[Dump] originalHouseTerritoryTypeId={HousingManager.GetOriginalHouseTerritoryTypeId()}");
        log.Information($"[Dump] currentHouseId: {Format(manager->GetCurrentHouseId())}");
        log.Information($"[Dump] currentIndoorHouseId: {Format(manager->GetCurrentIndoorHouseId())}");

        foreach (var (type, _) in OwnedEstates)
        {
            log.Information($"[Dump] calling GetOwnedHouseId({type})...");
            log.Information($"[Dump] owned {type}: {Format(HousingManager.GetOwnedHouseId(type))}");
        }
    }

    private static bool Matches(HouseId owned, HouseId current, bool inside)
    {
        if (owned == current)
            return true;

        if (owned.WardIndex != current.WardIndex
            || owned.PlotIndex != current.PlotIndex
            || owned.RoomNumber != current.RoomNumber
            || owned.IsApartment != current.IsApartment
            || owned.WorldId != current.WorldId)
        {
            return false;
        }

        // Indoor ids may carry the interior territory, so compare the exterior district instead
        var district = inside ? (ushort)HousingManager.GetOriginalHouseTerritoryTypeId() : current.TerritoryTypeId;
        return owned.TerritoryTypeId == district;
    }

    private static string Format(HouseId id)
    {
        var sb = new StringBuilder();
        sb.Append($"id={id.Id:X} territory={id.TerritoryTypeId} world={id.WorldId} ");
        sb.Append($"ward={id.WardIndex} plot={id.PlotIndex} room={id.RoomNumber} apartment={id.IsApartment}");
        return sb.ToString();
    }
}
