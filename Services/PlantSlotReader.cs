using System.Collections.Generic;
using GardenMinimal.Models;

namespace GardenMinimal.Services;

/// <summary>
/// Reads the plant state of a patch from the raw per-slot values the game keeps in the housing object data map.
///
/// What the values mean (worked out by watching them change in game with /garden watch):
///   Value1 == 0 and Value2 == 0  -> the slot is empty.
///   Value1 = the plant: the RowId of the GardeningSeed sheet, see <see cref="PlantCodeResolver"/>.
///   Value2 = the growth stage: 1 right after planting, 2 while growing, 4 when ready to harvest.
///   Value4 == 1 -> the plant needs water (the purple glow). Watering sets it back to 0.
///   Value3 and Value5 carry no plant information.
///
/// Still unknown: whether a stage 3 exists (only 1, 2 and 4 have been seen). The game keeps no timers here,
/// so the slots are marked with HasTimers = false.
/// </summary>
public sealed class PlantSlotReader : IPlantSlotReader
{
    /// <summary>The growth stage at which a plant can be harvested.</summary>
    public const int ReadyStage = 4;

    private readonly GardenScanner scanner;
    private readonly PlantCodeResolver resolver;

    public PlantSlotReader(GardenScanner scanner, PlantCodeResolver resolver)
    {
        this.scanner = scanner;
        this.resolver = resolver;
    }

    /// <summary>A planted, still growing plant whose Value4 flag (the purple glow) is set.</summary>
    public static bool IsThirsty(RawSlotValues raw)
        => (raw.Value1 != 0 || raw.Value2 != 0) && raw.Value4 == 1 && raw.Value2 < ReadyStage;

    public bool IsAvailable => true;

    public IReadOnlyList<PlantSlotModel>? TryReadSlots(GardenObjectInfo patchObject)
    {
        var values = scanner.ReadSlotValues(patchObject.FurnitureIndex);
        if (values == null)
            return null;

        var slots = new List<PlantSlotModel>(GardenPatchModel.SlotCount);
        for (var i = 0; i < GardenPatchModel.SlotCount; i++)
        {
            // A shorter value list than expected leaves the remaining slots unknown instead of guessing
            slots.Add(i < values.Length
                ? Decode(i + 1, values[i])
                : new PlantSlotModel { Index = i + 1, IsKnown = false });
        }

        return slots;
    }

    public PlantSlotModel Decode(int index, RawSlotValues raw)
    {
        if (raw.Value1 == 0 && raw.Value2 == 0)
        {
            return new PlantSlotModel
            {
                Index = index,
                IsKnown = true,
                HealthState = PlantHealthState.Empty
            };
        }

        var thirsty = IsThirsty(raw);
        var state = raw.Value2 >= ReadyStage
            ? PlantHealthState.ReadyToHarvest
            : thirsty
                ? PlantHealthState.NeedsWater
                : PlantHealthState.Healthy;

        return new PlantSlotModel
        {
            Index = index,
            IsKnown = true,
            HealthState = state,
            SeedName = resolver.Resolve(raw.Value1) ?? $"Plant (code {raw.Value1})",
            SoilName = string.Empty,
            PlantCode = raw.Value1,
            GrowthStage = raw.Value2,
            // Only a thirsty/not-thirsty flag exists, so the bar is full or empty rather than a percentage
            Hydration = thirsty ? 0f : 1f,
            HasTimers = false
        };
    }
}
