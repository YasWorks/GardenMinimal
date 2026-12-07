using System;
using System.Collections.Generic;
using System.Numerics;
using GardenMinimal.Models;

namespace GardenMinimal.Services;

/// <summary>Simulated in-memory data. Resets when the plugin is reloaded.</summary>
public sealed class MockGardenService : IGardenService
{
    // Made-up values for the mock-up, not the real in-game timers
    private static readonly TimeSpan MockWateringInterval = TimeSpan.FromHours(24);
    private static readonly TimeSpan MockGrowthTime = TimeSpan.FromDays(5);

    private readonly Configuration configuration;
    private readonly List<GardenPatchModel> patches;

    public MockGardenService(Configuration configuration)
    {
        this.configuration = configuration;
        patches = CreatePatches();

        foreach (var patch in patches)
        {
            patch.Source = GardenDataSource.Simulated;
            patch.LastSeenUtc = DateTime.UtcNow;
        }
    }

    public GardenDataSource DataSource => GardenDataSource.Simulated;

    public string StatusText => "Showing simulated data.";

    public bool IsAutomationRunning => false;
    public void StopAutomation() { }

    public string Rescan() => "Rescan is not available for simulated data.";

    public bool IsNavigationAvailable => configuration.MockNavmeshAvailable;

    public IReadOnlyList<GardenPatchModel> Patches => patches;

    public string NavigateTo(GardenPatchModel patch)
    {
        if (!IsNavigationAvailable)
            return "Navigation unavailable.";

        var p = patch.Position;
        return $"Simulated: route to {patch.Name} ({p.X:F1}, {p.Y:F1}, {p.Z:F1}).";
    }

    public string TendAllPatches(IReadOnlyList<GardenPatchModel> patches)
    {
        foreach (var patch in patches)
            TendAll(patch);

        return $"Tended {patches.Count} simulated patch(es).";
    }

    public bool IsTending(GardenPatchModel patch) => false;
    public string? ActivityLabel(GardenPatchModel patch) => null;
    public bool IsWatering(GardenPatchModel patch) => false;
    public string Fertilize(GardenPatchModel patch) => "Simulated: fertilizing is not simulated.";
    public string Harvest(GardenPatchModel patch) => "Simulated: harvesting is not simulated.";
    public string Restock(IReadOnlyDictionary<uint, int> missing) => "Simulated: restocking is not simulated.";

    public string TendAll(GardenPatchModel patch)
    {
        var count = 0;
        foreach (var slot in patch.Slots)
        {
            if (slot.HealthState == PlantHealthState.Empty)
                continue;

            slot.Hydration = 1.0f;

            // A plant ready to harvest keeps its state
            if (slot.HealthState != PlantHealthState.ReadyToHarvest)
            {
                slot.HealthState = PlantHealthState.Healthy;
                slot.TimeUntilNextWatering = MockWateringInterval;
            }

            count++;
        }

        return $"Simulated: watered {count} plants in {patch.Name}.";
    }

    public string Plant(GardenPatchModel patch, BedPlan?[] plan, bool replace)
    {
        var count = 0;
        for (var i = 0; i < patch.Slots.Count && i < plan.Length; i++)
        {
            var slot = patch.Slots[i];
            var bed = plan[i];
            if (bed == null || (!replace && slot.HealthState != PlantHealthState.Empty))
                continue;

            slot.SeedName = bed.Seed;
            slot.SoilName = bed.Soil;
            slot.HealthState = PlantHealthState.Healthy;
            slot.Hydration = 1.0f;
            slot.TimeUntilNextWatering = MockWateringInterval;
            slot.TimeUntilHarvest = MockGrowthTime;
            count++;
        }

        return count == 0
            ? $"Nothing to plant in {patch.Name}."
            : $"Simulated: planted {count} bed(s) in {patch.Name}.";
    }

    public string RemoveCrops(GardenPatchModel patch, IReadOnlyList<int> slots)
    {
        var count = 0;
        foreach (var index in slots)
        {
            if (index < 0 || index >= patch.Slots.Count || patch.Slots[index].HealthState == PlantHealthState.Empty)
                continue;

            var slot = patch.Slots[index];
            slot.SeedName = string.Empty;
            slot.SoilName = string.Empty;
            slot.HealthState = PlantHealthState.Empty;
            slot.Hydration = 0f;
            count++;
        }

        return $"Simulated: removed {count} crop(s).";
    }

    private static List<GardenPatchModel> CreatePatches() => new()
    {
        new GardenPatchModel
        {
            Id = "fc-1",
            Name = "Deluxe Garden Patch #1",
            LocationType = GardenLocationType.FreeCompany,
            Position = new Vector3(12.4f, 0.0f, -8.7f),
            Slots = new List<PlantSlotModel>
            {
                Healthy(1, "Jute Seeds", 0.85f, 20, 72),
                Healthy(2, "Jute Seeds", 0.70f, 16, 72),
                NeedsWater(3, "Glazenut Seeds", 0.20f, 50),
                Ready(4, "Thavnairian Onion Seeds"),
                Empty(5),
                Healthy(6, "Blood Pepper Seeds", 0.95f, 23, 96),
                Wilted(7, "Glazenut Seeds", 60),
                Empty(8)
            }
        },
        new GardenPatchModel
        {
            Id = "fc-2",
            Name = "Deluxe Garden Patch #2",
            LocationType = GardenLocationType.FreeCompany,
            Position = new Vector3(16.9f, 0.0f, -8.7f),
            Slots = new List<PlantSlotModel>
            {
                Ready(1, "Thavnairian Onion Seeds"),
                Ready(2, "Thavnairian Onion Seeds"),
                NeedsWater(3, "Jute Seeds", 0.15f, 30),
                NeedsWater(4, "Jute Seeds", 0.25f, 30),
                Healthy(5, "Blood Pepper Seeds", 0.60f, 12, 40),
                Empty(6),
                Empty(7),
                Empty(8)
            }
        },
        new GardenPatchModel
        {
            Id = "home-1",
            Name = "Personal Planter #1",
            LocationType = GardenLocationType.PersonalHouse,
            Position = new Vector3(-3.2f, 0.0f, 5.1f),
            Slots = new List<PlantSlotModel>
            {
                Healthy(1, "Glazenut Seeds", 0.90f, 21, 110),
                NeedsWater(2, "Blood Pepper Seeds", 0.10f, 24),
                Ready(3, "Jute Seeds"),
                Empty(4),
                Healthy(5, "Jute Seeds", 0.55f, 10, 55),
                Wilted(6, "Thavnairian Onion Seeds", 80),
                Empty(7),
                Empty(8)
            }
        }
    };

    private static PlantSlotModel Empty(int index) => new() { Index = index };

    private static PlantSlotModel Healthy(int index, string seed, float hydration, int waterHours, int harvestHours)
        => Planted(index, seed, PlantHealthState.Healthy, hydration, waterHours, harvestHours);

    private static PlantSlotModel NeedsWater(int index, string seed, float hydration, int harvestHours)
        => Planted(index, seed, PlantHealthState.NeedsWater, hydration, 0, harvestHours);

    private static PlantSlotModel Wilted(int index, string seed, int harvestHours)
        => Planted(index, seed, PlantHealthState.Wilted, 0.0f, 0, harvestHours);

    private static PlantSlotModel Ready(int index, string seed)
        => Planted(index, seed, PlantHealthState.ReadyToHarvest, 0.50f, 0, 0);

    private static PlantSlotModel Planted(
        int index, string seed, PlantHealthState state, float hydration, int waterHours, int harvestHours)
        => new()
        {
            Index = index,
            SeedName = seed,
            SoilName = GardenCatalog.Soils[0],
            HealthState = state,
            Hydration = hydration,
            TimeUntilNextWatering = TimeSpan.FromHours(waterHours),
            TimeUntilHarvest = TimeSpan.FromHours(harvestHours)
        };
}
