using System;

namespace GardenMinimal.Models;

public sealed class PlantSlotModel
{
    /// <summary>Position within the patch, 1 to 8.</summary>
    public int Index { get; init; }

    /// <summary>
    /// False when the slot has never been read from the game, so the state below is meaningless.
    /// </summary>
    public bool IsKnown { get; set; } = true;

    public string SeedName { get; set; } = string.Empty;
    public string SoilName { get; set; } = string.Empty;
    public PlantHealthState HealthState { get; set; } = PlantHealthState.Empty;

    /// <summary>Hydration from 0.0 to 1.0.</summary>
    public float Hydration { get; set; }

    /// <summary>Raw plant code the game stores for this slot (0 when unknown or empty).</summary>
    public int PlantCode { get; set; }

    /// <summary>Raw growth stage the game stores for this slot (0 when unknown or empty).</summary>
    public int GrowthStage { get; set; }

    /// <summary>
    /// True when the timers below hold real values that may be counted down while offline.
    /// Live data from the game only provides flags, so this is false for it.
    /// </summary>
    public bool HasTimers { get; set; }

    /// <summary>
    /// Last time this plant was seen being tended, in UTC. Default when unknown. Set when the automation tends it,
    /// or when a scan sees its thirsty flag clear. Watering a plant that is not thirsty by hand leaves no trace,
    /// so that case is not detected.
    /// </summary>
    public DateTime LastTendedUtc { get; set; }

    /// <summary>
    /// Last time the plugin fertilized this plant, in UTC. Default when unknown. Fertilizing by hand is not detected
    /// (it leaves no trace in the bed data). A plant can be fertilized once per Earth hour.
    /// </summary>
    public DateTime LastFertilizedUtc { get; set; }

    public TimeSpan TimeUntilNextWatering { get; set; }
    public TimeSpan TimeUntilHarvest { get; set; }
}
