using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.Json.Serialization;

namespace GardenMinimal.Models;

public sealed class GardenPatchModel
{
    public const int SlotCount = 8;

    public string Id { get; init; } = string.Empty;

    /// <summary>Short label for the grid center, such as "FC-1". Empty for simulated patches.</summary>
    public string ShortId { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    /// <summary>Identifies the estate that owns this patch. Empty for simulated patches.</summary>
    public string EstateKey { get; init; } = string.Empty;

    public GardenLocationType LocationType { get; init; }

    /// <summary>Always contains <see cref="SlotCount"/> elements, ordered by index.</summary>
    public List<PlantSlotModel> Slots { get; init; } = new();

    /// <summary>World position of the patch object.</summary>
    public Vector3 Position { get; set; }

    public GardenDataSource Source { get; set; } = GardenDataSource.Persisted;

    /// <summary>Last time the patch was seen in the game, in UTC.</summary>
    public DateTime LastSeenUtc { get; set; }

    /// <summary>Moment the slot timers were last advanced, in UTC. Used to count down while away.</summary>
    public DateTime TimersUpdatedUtc { get; set; }

    [JsonIgnore]
    public string DisplayId => ShortId.Length > 0 ? ShortId : Id.ToUpperInvariant();
}
