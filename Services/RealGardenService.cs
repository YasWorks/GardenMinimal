using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using GardenMinimal.Models;

namespace GardenMinimal.Services;

/// <summary>
/// The real game: scanned and saved patches, and the automation that walks, tends, plants, removes, fertilizes,
/// harvests and restocks. Every action on a patch first checks that the patch is loaded; from inside the same estate's house, it
/// leaves the house first and then runs the action outside.
/// </summary>
public sealed class RealGardenService : IGardenService
{
    private readonly Configuration configuration;
    private readonly GardenTracker tracker;
    private readonly GardenAutomation automation;
    private readonly RestockAutomation restock;

    public RealGardenService(Configuration configuration, GardenTracker tracker, GardenAutomation automation, RestockAutomation restock)
    {
        this.configuration = configuration;
        this.tracker = tracker;
        this.automation = automation;
        this.restock = restock;
    }

    // Real vnavmesh check. The test flag still lets the UI be tested without it.
    public bool IsNavigationAvailable => configuration.MockNavmeshAvailable || automation.Navigation.IsReady;

    public GardenDataSource DataSource => tracker.IsLive ? GardenDataSource.Live : GardenDataSource.Persisted;

    public string StatusText => automation.IsRunning ? $"{tracker.StatusText} Auto: {automation.Status}"
        : restock.IsRunning ? $"{tracker.StatusText} Restock: {restock.Status}"
        : tracker.StatusText;

    public IReadOnlyList<GardenPatchModel> Patches => tracker.Patches;

    public bool IsAutomationRunning => automation.IsRunning || restock.IsRunning;

    public void StopAutomation()
    {
        automation.Stop("Stopped from the window.");
        restock.Stop("Stopped from the window.");
    }

    public string Restock(IReadOnlyDictionary<uint, int> missing)
        => automation.IsRunning ? "Wait for the garden work to finish first." : restock.Start(missing);

    public string Rescan()
    {
        tracker.RequestRescan();
        return "Rescan requested.";
    }

    public string NavigateTo(GardenPatchModel patch)
        => WithPatch(patch, "walking to the patch", target => automation.StartMove(target));

    public string TendAll(GardenPatchModel patch)
        => WithPatch(patch, "tending the patch", target => automation.StartWater(new[] { target }, allowMove: true));

    public string Fertilize(GardenPatchModel patch)
        => WithPatch(patch, "fertilizing the patch", target => automation.StartFertilize(target));

    public string Harvest(GardenPatchModel patch)
        => WithPatch(patch, "harvesting the patch", target => automation.StartHarvest(target));

    public string RemoveCrops(GardenPatchModel patch, IReadOnlyList<int> slots)
        => WithPatch(patch, "removing the crops", target => automation.StartRemove(target, slots));

    public string Plant(GardenPatchModel patch, BedPlan?[] plan, bool replace)
        => WithPatch(patch, replace ? "replacing the patch" : "planting the empty beds", target =>
        {
            // Seed name per bed from the live data: "" = empty, null = unknown. Read when the action runs, so after
            // leaving the house it uses the fresh state of the beds.
            var current = new List<string?>();
            foreach (var slot in patch.Slots)
                current.Add(!slot.IsKnown ? null : slot.HealthState == PlantHealthState.Empty ? string.Empty : slot.SeedName);

            var tasks = PlantingPlanner.BuildTasks(plan, current, replace, out var problem);
            if (tasks == null || tasks.Count == 0)
                return problem;

            return automation.StartBeds(target, tasks);
        });

    public string TendAllPatches(IReadOnlyList<GardenPatchModel> patches)
    {
        var targets = patches.Select(FindLive).Where(t => t != null).Select(t => t!.Value).ToList();
        if (targets.Count > 0)
            return automation.StartWater(targets, allowMove: true);

        // From inside the house: leave, then tend this estate's patches of the list
        var here = patches.Where(p => p.EstateKey == tracker.CurrentEstateKey).ToList();
        if (tracker.IsIndoors && here.Count > 0)
        {
            return automation.StartLeavingHouse("tending the patches", here[0].Position,
                () => !tracker.IsIndoors && here.Any(p => FindLive(p) != null),
                () => TendLoaded(here));
        }

        // Elsewhere: teleport to the estate of the first patch of the list (a tab holds one estate's patches)
        var first = patches.FirstOrDefault(p => p.LocationType is GardenLocationType.FreeCompany or GardenLocationType.PersonalHouse);
        if (first == null)
            return NotLoadedMessage();

        var sameEstate = patches.Where(p => p.EstateKey == first.EstateKey).ToList();
        return automation.StartTeleportToEstate(first.LocationType, "tending the patches", first.Position,
            () => !tracker.IsIndoors && sameEstate.Any(p => FindLive(p) != null),
            () => TendLoaded(sameEstate));
    }

    /// <summary>Tends the patches of the list that are loaded now; never leaves or teleports (used after arriving).</summary>
    private string TendLoaded(IReadOnlyList<GardenPatchModel> patches)
    {
        var targets = patches.Select(FindLive).Where(t => t != null).Select(t => t!.Value).ToList();
        return targets.Count == 0 ? NotLoadedMessage() : automation.StartWater(targets, allowMove: true);
    }

    public bool IsTending(GardenPatchModel patch) => automation.IsTendingAt(patch.Position);

    public string? ActivityLabel(GardenPatchModel patch)
    {
        if (automation.IsPreparingFor(patch.Position))
            return automation.PreparingLabel;

        if (!automation.IsTendingAt(patch.Position))
            return null;

        return automation.CurrentAction switch
        {
            BedAction.Plant => "Planting...",
            BedAction.Remove => "Removing...",
            BedAction.Fertilize => "Fertilizing...",
            BedAction.Harvest => "Harvesting...",
            _ => "Tending..."
        };
    }

    public bool IsWatering(GardenPatchModel patch) => automation.IsWateringIncludes(patch.Position);

    /// <summary>
    /// Runs the action on the patch when it is loaded. From inside the same estate's house, the automation leaves the
    /// house first (the one zone change a run accepts) and runs the action once the patch shows up outside.
    /// </summary>
    private string WithPatch(GardenPatchModel patch, string purpose, Func<GardenObjectInfo, string> action)
    {
        var target = FindLive(patch);
        if (target != null)
            return action(target.Value);

        Func<bool> ready = () => !tracker.IsIndoors && FindLive(patch) != null;
        Func<string> resume = () =>
        {
            var loaded = FindLive(patch);
            return loaded == null ? NotLoadedMessage() : action(loaded.Value);
        };

        // Inside this patch's own house: walk out through the door
        if (tracker.IsIndoors && patch.EstateKey == tracker.CurrentEstateKey)
            return automation.StartLeavingHouse(purpose, patch.Position, ready, resume);

        // Anywhere else: teleport to the patch's estate (Free Company or private house)
        if (patch.LocationType is GardenLocationType.FreeCompany or GardenLocationType.PersonalHouse)
            return automation.StartTeleportToEstate(patch.LocationType, purpose, patch.Position, ready, resume);

        return NotLoadedMessage();
    }

    private string NotLoadedMessage() => tracker.IsIndoors
        ? "You are inside the house: the garden is outside. Step out to the garden, then click again."
        : "This patch is not loaded right now. Go to its plot first.";

    private GardenObjectInfo? FindLive(GardenPatchModel patch)
    {
        foreach (var info in tracker.LiveGardenObjects)
        {
            if (Vector3.Distance(info.Position, patch.Position) < 0.3f)
                return info;
        }

        return null;
    }
}
