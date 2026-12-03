using System;
using System.Collections.Generic;

namespace GardenMinimal.Models;

/// <summary>
/// Grow and wilt times per plant, taken from the community seed list at https://www.ffxivgardening.com/seed-list
/// (the plugin does not measure them itself). Keys are the English plant names ("Old World Fig"); a null wilt time
/// means the site lists none ("--").
///
/// Wilt time: hours without tending before the plant turns purple. It dies 24 hours after that.
/// Tending resets the count; planting counts as the first tend (that is how the site's tending analysis counts).
/// </summary>
public static class SeedTimes
{
    /// <summary>Hours a wilted (purple) plant survives without tending.</summary>
    public const int HoursFromWiltToDeath = 24;

    private static readonly Dictionary<string, (double GrowDays, int? WiltHours)> Times = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Ala Mhigan Mustard"] = (5, 48), ["Allagan Melon"] = (7, 24), ["Almond"] = (5, 48), ["Althyk Lavender"] = (0.92, null),
        ["Apricot"] = (6, 36), ["Arum"] = (1, null), ["Azeyma Rose"] = (6, 36), ["Black Pepper"] = (5, 48),
        ["Blood Currant"] = (5, 48), ["Blood Pepper"] = (7, 24), ["Brightlily"] = (1, null), ["Broombush"] = (7, 24),
        ["Byregotia"] = (1, null), ["Campanula"] = (1, null), ["Carnation"] = (1, null), ["Cattleya"] = (1, null),
        ["Chamomile"] = (5, 48), ["Champa"] = (1, null), ["Chive"] = (5, 48), ["Chrysanthemum"] = (1, null),
        ["Cieldalaes Pineapple"] = (2, null), ["Cloud Acorn"] = (1, null), ["Cloudsbreath"] = (5, 48), ["Coerthan Carrot"] = (5, 48),
        ["Coerthan Tea"] = (5, 48), ["Cosmos"] = (1, null), ["Curiel Root"] = (5, 48), ["Dahlia"] = (1, null),
        ["Daisy"] = (1, null), ["Dalamud Popoto Set"] = (6, 36), ["Doman Plum"] = (2, null), ["Dzemael Tomato"] = (5, 48),
        ["Earthlight"] = (0.75, null), ["Eggplant Knight"] = (7, 24), ["Faerie Apple"] = (5, 48), ["Firelight"] = (0.75, null),
        ["Garlic Cloves"] = (5, 48), ["Garlic Jester"] = (7, 24), ["Glazenut"] = (7, 24), ["Gysahl Greens"] = (3, 24),
        ["Halone Gerbera"] = (6, 36), ["Han Lemon"] = (2, null), ["Honey Lemon"] = (5, 48), ["Hyacinth"] = (1, null),
        ["Hydrangea"] = (1, null), ["Icelight"] = (0.75, null), ["Jute"] = (7, 24), ["Krakka Root"] = (3, 24),
        ["La Noscean Leek"] = (6, 36), ["La Noscean Lettuce"] = (5, 48), ["La Noscean Orange"] = (5, 48), ["Lavender"] = (5, 48),
        ["Levinlight"] = (0.75, null), ["Lily of the Valley"] = (1, null), ["Linseed"] = (5, 48), ["Lowland Grape"] = (5, 48),
        ["Lupin"] = (1, null), ["Mamook Pear"] = (2, null), ["Mandragora Queen"] = (7, 24), ["Mandrake"] = (5, 48),
        ["Midland Basil"] = (5, 48), ["Midland Cabbage"] = (5, 48), ["Millioncorn"] = (5, 48), ["Mimett Gourd"] = (5, 48),
        ["Mirror Apple"] = (5, 48), ["Morning Glory"] = (1, null), ["Moth Orchid"] = (1, null), ["Nymeia Lily"] = (6, 36),
        ["O'Ghomoro Berry"] = (2, null), ["Old World Fig"] = (5, 48), ["Oldrose"] = (1, null), ["Olive"] = (5, 48),
        ["Onion Prince"] = (7, 24), ["Pahsana Fruit"] = (5, 48), ["Paperflower"] = (1, null), ["Paprika"] = (5, 48),
        ["Pearl Ginger Root"] = (5, 48), ["Pearl Roselle"] = (6, 36), ["Pearl Sprout"] = (5, 48), ["Pixie Plum"] = (5, 48),
        ["Popoto Set"] = (5, 48), ["Prickly Pineapple"] = (5, 48), ["Rolanberry"] = (5, 48), ["Royal Fern"] = (5, 24),
        ["Royal Kukuru"] = (6, 36), ["Shroud Cherry"] = (1, null), ["Shroud Tea"] = (6, 36), ["Star Anise"] = (6, 36),
        ["Sun Lemon"] = (5, 48), ["Sunflower"] = (1, null), ["Sweet Pea"] = (1, null), ["Sylkis Bud"] = (5, 48),
        ["Tantalplant"] = (5, 48), ["Tea Flower"] = (1, null), ["Thavnairian Onion"] = (10, 24), ["Tomato King"] = (7, 24),
        ["Triteleia"] = (1, null), ["Tulip"] = (1, null), ["Umbrella Fig"] = (7, 24), ["Valfruit"] = (2, null),
        ["Viola"] = (1, null), ["Voidrake"] = (0.5, null), ["Waterlight"] = (0.75, null), ["Wild Onion Set"] = (5, 48),
        ["Windlight"] = (0.75, null), ["Wizard Eggplant"] = (5, 48), ["Xelphatol Apple"] = (2, null),
    };

    /// <summary>Hours without tending before this plant wilts, or null when unknown.</summary>
    public static int? WiltHours(string plantName) => Lookup(plantName)?.WiltHours;

    /// <summary>Days from planting to harvest, or null when unknown.</summary>
    public static double? GrowDays(string plantName) => Lookup(plantName)?.GrowDays;

    private static (double GrowDays, int? WiltHours)? Lookup(string plantName)
    {
        if (string.IsNullOrWhiteSpace(plantName))
            return null;

        if (Times.TryGetValue(plantName.Trim(), out var times))
            return times;

        // Item-style names ("Old World Fig Seeds") map to the plant name
        foreach (var suffix in new[] { " Seeds", " Seed", " Kernels", " Pits", " Sapling", " Sori" })
        {
            if (plantName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                && Times.TryGetValue(plantName[..^suffix.Length].Trim(), out times))
                return times;
        }

        return null;
    }

    /// <summary>
    /// Wilt hours of the plant in a bed. The table is keyed by English names, so the bed's seed row is turned into the
    /// English seed name first (works on any client language); the shown name is the fallback.
    /// </summary>
    public static int? WiltHoursFor(PlantSlotModel slot)
        => WiltHours(GardenCatalog.EnglishSeedNameForRow((uint)Math.Max(0, slot.PlantCode)) ?? slot.SeedName);

    /// <summary>When this plant wilts if nobody tends it, or null when that cannot be known.</summary>
    public static DateTime? WiltAtUtc(PlantSlotModel slot)
    {
        if (!slot.IsKnown || slot.LastTendedUtc == default)
            return null;

        // Plants ready to harvest no longer wither (patch 4.0), and empty beds have nothing to wilt
        if (slot.HealthState is PlantHealthState.Empty or PlantHealthState.ReadyToHarvest)
            return null;

        var hours = WiltHoursFor(slot);
        return hours == null ? null : slot.LastTendedUtc.AddHours(hours.Value);
    }
}
