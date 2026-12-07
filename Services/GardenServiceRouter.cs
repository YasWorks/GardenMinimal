using System.Collections.Generic;
using GardenMinimal.Models;

namespace GardenMinimal.Services;

/// <summary>Switches between real and simulated data at runtime, based on the configuration.</summary>
public sealed class GardenServiceRouter : IGardenService
{
    private readonly Configuration configuration;
    private readonly IGardenService real;
    private readonly IGardenService mock;

    public GardenServiceRouter(Configuration configuration, IGardenService real, IGardenService mock)
    {
        this.configuration = configuration;
        this.real = real;
        this.mock = mock;
    }

    private IGardenService Active => configuration.UseSimulatedData ? mock : real;

    public bool IsNavigationAvailable => Active.IsNavigationAvailable;
    public GardenDataSource DataSource => Active.DataSource;
    public string StatusText => Active.StatusText;
    public IReadOnlyList<GardenPatchModel> Patches => Active.Patches;

    public bool IsAutomationRunning => Active.IsAutomationRunning;
    public void StopAutomation() => Active.StopAutomation();

    public string Rescan() => Active.Rescan();
    public string NavigateTo(GardenPatchModel patch) => Active.NavigateTo(patch);
    public string TendAll(GardenPatchModel patch) => Active.TendAll(patch);
    public string Fertilize(GardenPatchModel patch) => Active.Fertilize(patch);
    public string Harvest(GardenPatchModel patch) => Active.Harvest(patch);
    public string TendAllPatches(IReadOnlyList<GardenPatchModel> patches) => Active.TendAllPatches(patches);
    public bool IsTending(GardenPatchModel patch) => Active.IsTending(patch);
    public string? ActivityLabel(GardenPatchModel patch) => Active.ActivityLabel(patch);
    public bool IsWatering(GardenPatchModel patch) => Active.IsWatering(patch);

    public string Plant(GardenPatchModel patch, BedPlan?[] plan, bool replace) => Active.Plant(patch, plan, replace);
    public string RemoveCrops(GardenPatchModel patch, IReadOnlyList<int> slots) => Active.RemoveCrops(patch, slots);
    public string Restock(IReadOnlyDictionary<uint, int> missing) => Active.Restock(missing);
}
