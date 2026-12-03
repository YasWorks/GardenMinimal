using System;
using System.Collections.Generic;

namespace GardenMinimal.Models;

/// <summary>How a patch is planted.</summary>
public enum PlantMode
{
    /// <summary>One seed in every bed (growing in bulk).</summary>
    Same,

    /// <summary>Seed A in beds 1, 3, 5, 7 and seed B in beds 2, 4, 6, 8: every bed touches the other seed (crossing).</summary>
    Alternating,

    /// <summary>A saved preset with its own seed and soil per bed.</summary>
    Preset
}

/// <summary>What goes into one bed. Item names, as shown in the game.</summary>
[Serializable]
public sealed class BedPlan
{
    public string Seed { get; set; } = string.Empty;
    public string Soil { get; set; } = string.Empty;

    public BedPlan Clone() => new() { Seed = Seed, Soil = Soil };
}

/// <summary>A named layout of the 8 beds. A null bed is left as it is.</summary>
[Serializable]
public sealed class PlantingPreset
{
    public string Name { get; set; } = "New preset";

    /// <summary>
    /// The seed the crossbreeding layout is meant to obtain (optional). Kept while the preset is in same-seed mode,
    /// so switching back restores it; use <see cref="EffectiveGoal"/> for what currently applies.
    /// </summary>
    public string Goal { get; set; } = string.Empty;

    /// <summary>
    /// Which layout is active. True: <see cref="SameSeedBeds"/> (one seed in all 8 beds, bulk growing).
    /// False: <see cref="Beds"/> (crossbreeding). Both layouts are kept, so switching never loses either one.
    /// </summary>
    public bool SameSeed { get; set; }

    /// <summary>The crossbreeding layout. Always <see cref="GardenPatchModel.SlotCount"/> entries, bed 1 first.</summary>
    public List<BedPlan?> Beds { get; set; } = NewBeds();

    /// <summary>The same-seed layout (same seed everywhere, soil per bed). Same shape as <see cref="Beds"/>.</summary>
    public List<BedPlan?> SameSeedBeds { get; set; } = NewBeds();

    /// <summary>The layout that is planted and edited right now.</summary>
    public List<BedPlan?> GetActiveBeds()
    {
        var beds = SameSeed ? SameSeedBeds : Beds;
        while (beds.Count < GardenPatchModel.SlotCount)
            beds.Add(null);

        return beds;
    }

    /// <summary>Empties the active layout only.</summary>
    public void ClearActiveBeds()
    {
        if (SameSeed)
            SameSeedBeds = NewBeds();
        else
            Beds = NewBeds();
    }

    /// <summary>The goal that applies now: none for a same-seed layout (nothing crosses).</summary>
    public string EffectiveGoal() => SameSeed ? string.Empty : Goal;

    public string DisplayName => EffectiveGoal().Length > 0 ? $"{Name} (→ {Goal})" : Name;

    public static List<BedPlan?> NewBeds()
    {
        var beds = new List<BedPlan?>(GardenPatchModel.SlotCount);
        for (var i = 0; i < GardenPatchModel.SlotCount; i++)
            beds.Add(null);

        return beds;
    }

    public PlantingPreset Clone()
    {
        var copy = new PlantingPreset
        {
            Name = Name,
            Goal = Goal,
            SameSeed = SameSeed,
            Beds = new List<BedPlan?>(),
            SameSeedBeds = new List<BedPlan?>()
        };

        foreach (var bed in Beds)
            copy.Beds.Add(bed?.Clone());
        foreach (var bed in SameSeedBeds)
            copy.SameSeedBeds.Add(bed?.Clone());

        return copy;
    }
}

/// <summary>The planting choice remembered for one patch.</summary>
[Serializable]
public sealed class PatchPlantSettings
{
    public PlantMode Mode { get; set; } = PlantMode.Same;
    public string SeedA { get; set; } = string.Empty;
    public string SeedB { get; set; } = string.Empty;
    public string Soil { get; set; } = string.Empty;
    public string PresetName { get; set; } = string.Empty;

    /// <summary>The seed to obtain by crossing. Limits the A/B seed choices and the preset list. Empty = any.</summary>
    public string Goal { get; set; } = string.Empty;
}
