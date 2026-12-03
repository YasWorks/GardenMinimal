using System.Collections.Generic;
using GardenMinimal.Models;

namespace GardenMinimal.Services;

/// <summary>
/// Reads the plant state of one patch: what grows in each bed, its growth stage and whether it needs water.
/// <see cref="PlantSlotReader"/> is the implementation that reads it from the game.
/// </summary>
public interface IPlantSlotReader
{
    bool IsAvailable { get; }

    /// <returns>Exactly <see cref="GardenPatchModel.SlotCount"/> slots, or null when nothing could be read.</returns>
    IReadOnlyList<PlantSlotModel>? TryReadSlots(GardenObjectInfo patchObject);
}
