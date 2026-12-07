using System.Collections.Generic;
using GardenMinimal.Models;

namespace GardenMinimal.Services;

/// <summary>Contract used by the UI. Implementations can be swapped without touching the UI.</summary>
public interface IGardenService
{
    bool IsNavigationAvailable { get; }

    /// <summary>Where the data returned by <see cref="Patches"/> mostly comes from right now.</summary>
    GardenDataSource DataSource { get; }

    /// <summary>One-line, human-readable description of the current data state.</summary>
    string StatusText { get; }

    IReadOnlyList<GardenPatchModel> Patches { get; }

    /// <summary>True while walking or watering is in progress.</summary>
    bool IsAutomationRunning { get; }

    /// <summary>Stops any walking or watering immediately.</summary>
    void StopAutomation();

    /// <returns>Result message to show in the UI.</returns>
    string Rescan();

    /// <returns>Result message to show in the UI.</returns>
    string NavigateTo(GardenPatchModel patch);

    /// <summary>Tends (waters) every growing plant of one patch, walking there if needed.</summary>
    /// <returns>Result message to show in the UI.</returns>
    string TendAll(GardenPatchModel patch);

    /// <summary>Fertilizes every growing plant of one patch whose hour has passed, walking there if needed.</summary>
    /// <returns>Result message to show in the UI.</returns>
    string Fertilize(GardenPatchModel patch);

    /// <summary>Harvests every ready plant of one patch, walking there if needed.</summary>
    /// <returns>Result message to show in the UI.</returns>
    string Harvest(GardenPatchModel patch);

    /// <summary>Tends every growing plant of several patches, one after the other.</summary>
    /// <returns>Result message to show in the UI.</returns>
    string TendAllPatches(IReadOnlyList<GardenPatchModel> patches);

    /// <summary>True while this patch is the one being tended right now.</summary>
    bool IsTending(GardenPatchModel patch);

    /// <summary>"Tending...", "Planting..." or "Removing..." while this patch is being worked on, otherwise null.</summary>
    string? ActivityLabel(GardenPatchModel patch);

    /// <summary>True while a watering run includes this patch: walking to it, tending it or waiting in the queue.</summary>
    bool IsWatering(GardenPatchModel patch);

    /// <summary>
    /// Plants a patch following the bed layout (null bed = leave it). Without replace, only empty beds are planted.
    /// With replace, every planted bed the layout covers is removed first.
    /// </summary>
    /// <returns>Result message to show in the UI.</returns>
    string Plant(GardenPatchModel patch, BedPlan?[] plan, bool replace);

    /// <summary>Removes (destroys) the crops of the given beds (slot 0 to 7).</summary>
    /// <returns>Result message to show in the UI.</returns>
    string RemoveCrops(GardenPatchModel patch, IReadOnlyList<int> slots);

    /// <summary>Withdraws missing items (item id -> amount) from the retainers that hold them, at a Summoning Bell.</summary>
    /// <returns>Result message to show in the UI.</returns>
    string Restock(IReadOnlyDictionary<uint, int> missing);
}
