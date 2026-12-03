using System.Collections.Generic;
using System.Linq;
using GardenMinimal.Models;

namespace GardenMinimal.Services;

/// <summary>
/// Turns a patch's planting choice into the bed layout, and the layout into ordered automation tasks.
///
/// Planting order (from ffxivgardening.com): a seed crosses the moment it is planted, with a
/// neighbor that is already planted. On the Deluxe Garden Patch the neighbors are the ring neighbors (1-2, ..., 8-1).
/// So the beds that already have a different seed next to them are planted first; for A/B on an empty patch this gives
/// the ring order, where 7 of the 8 beds have a partner when planted.
/// </summary>
public static class PlantingPlanner
{
    private const int Beds = GardenPatchModel.SlotCount;

    /// <summary>The bed layout of a patch's settings (null bed = leave it), or null when something is missing.</summary>
    public static BedPlan?[]? ResolvePlan(PatchPlantSettings settings, IReadOnlyList<PlantingPreset> presets, out string problem)
    {
        problem = string.Empty;
        var plan = new BedPlan?[Beds];

        switch (settings.Mode)
        {
            case PlantMode.Preset:
            {
                var preset = presets.FirstOrDefault(p => p.Name == settings.PresetName);
                if (preset == null)
                {
                    problem = "Choose a preset.";
                    return null;
                }

                var presetBeds = preset.GetActiveBeds();
                for (var i = 0; i < Beds && i < presetBeds.Count; i++)
                {
                    var bed = presetBeds[i];
                    plan[i] = bed == null || bed.Seed.Length == 0 ? null : bed.Clone();
                }

                if (plan.All(b => b == null))
                {
                    problem = "This preset has no seeds.";
                    return null;
                }

                if (plan.Any(b => b != null && b.Soil.Length == 0))
                {
                    problem = "Every bed of the preset needs a soil.";
                    return null;
                }

                return plan;
            }

            case PlantMode.Alternating:
                if (settings.SeedA.Length == 0 || settings.SeedB.Length == 0 || settings.Soil.Length == 0)
                {
                    problem = "Choose seed A, seed B and the soil.";
                    return null;
                }

                for (var i = 0; i < Beds; i++)
                    plan[i] = new BedPlan { Seed = i % 2 == 0 ? settings.SeedA : settings.SeedB, Soil = settings.Soil };

                return plan;

            default:
                if (settings.SeedA.Length == 0 || settings.Soil.Length == 0)
                {
                    problem = "Choose the seed and the soil.";
                    return null;
                }

                for (var i = 0; i < Beds; i++)
                    plan[i] = new BedPlan { Seed = settings.SeedA, Soil = settings.Soil };

                return plan;
        }
    }

    /// <summary>
    /// Tasks for the automation: when replacing, first a removal of every planted bed the plan covers; then the plants,
    /// in crossing order. Without replacing, only empty beds are planted.
    /// </summary>
    /// <param name="current">The seed name in each bed now (empty string = empty bed, null = unknown).</param>
    public static List<BedTask>? BuildTasks(BedPlan?[] plan, IReadOnlyList<string?> current, bool replace, out string problem)
    {
        problem = string.Empty;
        var tasks = new List<BedTask>();
        var occupied = new string?[Beds];
        var toPlant = new List<int>();

        for (var i = 0; i < Beds; i++)
        {
            var now = i < current.Count ? current[i] : null;
            var bed = plan[i];
            if (bed == null)
            {
                occupied[i] = string.IsNullOrEmpty(now) ? null : now;
                continue;
            }

            if (now == null)
            {
                problem = $"Bed {i + 1} has no data yet. Stand on the plot and try again.";
                return null;
            }

            if (now.Length > 0)
            {
                if (!replace)
                {
                    occupied[i] = now;
                    continue;
                }

                tasks.Add(new BedTask(i, BedAction.Remove));
            }

            toPlant.Add(i);
        }

        foreach (var slot in CrossingOrder(toPlant, plan, occupied))
        {
            var bed = plan[slot]!;
            if (!GardenCatalog.TryGetSeedItemId(bed.Seed, out var seedId) || !GardenCatalog.TryGetSoilItemId(bed.Soil, out var soilId))
            {
                problem = $"Bed {slot + 1}: unknown seed or soil ({bed.Seed}, {bed.Soil}).";
                return null;
            }

            tasks.Add(new BedTask(slot, BedAction.Plant, soilId, seedId));
        }

        if (tasks.Count == 0)
            problem = replace ? "The plan does not cover any bed." : "There are no empty beds to plant.";

        return tasks;
    }

    /// <summary>
    /// Greedy order: next comes the lowest bed that already has a planted neighbor with a different seed;
    /// when none has, the lowest bed. Each planted bed then counts as a neighbor for the following ones.
    /// </summary>
    private static List<int> CrossingOrder(List<int> slots, BedPlan?[] plan, string?[] occupied)
    {
        var order = new List<int>();
        var remaining = new List<int>(slots);
        var state = (string?[])occupied.Clone();

        while (remaining.Count > 0)
        {
            var next = remaining.FirstOrDefault(s => HasCrossPartner(s, plan[s]!.Seed, state), -1);
            if (next < 0)
                next = remaining[0];

            order.Add(next);
            remaining.Remove(next);
            state[next] = plan[next]!.Seed;
        }

        return order;
    }

    private static bool HasCrossPartner(int slot, string seed, string?[] state)
    {
        var left = state[(slot + Beds - 1) % Beds];
        var right = state[(slot + 1) % Beds];
        return (left != null && left != seed) || (right != null && right != seed);
    }
}
