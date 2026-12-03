using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Plugin.Services;
using GardenMinimal.Models;

namespace GardenMinimal.Services;

/// <summary>
/// Owns the patch list. Loads the saved state, scans the housing area on a throttled
/// IFramework tick, advances timers while away and saves changes back to disk.
/// All work happens on the framework thread, which is also the thread that draws the UI.
/// </summary>
public sealed class GardenTracker : IDisposable
{
    private static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan AdvanceInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(10);

    private readonly IFramework framework;
    private readonly IClientState clientState;
    private readonly IPluginLog log;
    private readonly HousingContextReader contextReader;
    private readonly GardenScanner scanner;
    private readonly IPlantSlotReader slotReader;
    private readonly GardenStateStorage storage;

    // The list is replaced, never modified in place, so the UI can iterate it safely
    private IReadOnlyList<GardenPatchModel> patches;

    private DateTime lastScanUtc;
    private DateTime lastAdvanceUtc;
    private DateTime lastSaveUtc;
    private bool dirty;
    private bool rescanRequested;
    private bool wasLive;

    /// <summary>Supplies the player's position and facing, used only to annotate the "/garden watch" log.</summary>
    public Func<(Vector3 Position, float Rotation)?>? PlayerProvider { get; set; }

    /// <summary>The garden objects of the current plot as of the last scan, empty when not on your own estate.</summary>
    public IReadOnlyList<GardenObjectInfo> LiveGardenObjects { get; private set; } = Array.Empty<GardenObjectInfo>();

    // Decoding aid for "/garden watch": last raw slot values per patch, logged whenever they change
    private bool watchEnabled;
    private readonly Dictionary<int, RawSlotValues[]> lastWatch = new();

    public GardenTracker(
        IFramework framework,
        IClientState clientState,
        IPluginLog log,
        HousingContextReader contextReader,
        GardenScanner scanner,
        IPlantSlotReader slotReader,
        GardenStateStorage storage)
    {
        this.framework = framework;
        this.clientState = clientState;
        this.log = log;
        this.contextReader = contextReader;
        this.scanner = scanner;
        this.slotReader = slotReader;
        this.storage = storage;

        patches = storage.Load();
        AdvanceTimers(DateTime.UtcNow);

        StatusText = patches.Count == 0
            ? "No saved garden data yet. Visit your garden to scan it."
            : $"Showing saved data ({patches.Count} patches).";

        framework.Update += OnUpdate;
    }

    public IReadOnlyList<GardenPatchModel> Patches => patches;

    /// <summary>True while the player is inside one of their own estates and scans are running.</summary>
    public bool IsLive { get; private set; }

    /// <summary>True while the player is inside one of their own houses or apartments (the garden is outside).</summary>
    public bool IsIndoors { get; private set; }

    /// <summary>The estate the player is in (house and yard share it), or empty when not in one of their own.</summary>
    public string CurrentEstateKey { get; private set; } = string.Empty;

    public string StatusText { get; private set; }

    public void RequestRescan() => rescanRequested = true;

    public void Dispose()
    {
        framework.Update -= OnUpdate;
        SaveIfDue(DateTime.UtcNow, force: true);
    }

    /// <summary>Logs the raw housing state. Call from the framework thread (chat commands already are).</summary>
    public void DumpDiagnostics()
    {
        log.Information("[Dump] --- GardenMinimal diagnostics ---");
        contextReader.Describe(log);
        scanner.Dump(log);
        log.Information($"[Dump] tracked patches={patches.Count}, plant slot reader available={slotReader.IsAvailable}");
        log.Information("[Dump] --- end ---");
    }

    /// <summary>Starts or stops logging every change of the raw slot values of the current plot's patches.</summary>
    public void ToggleWatch()
    {
        watchEnabled = !watchEnabled;
        lastWatch.Clear();
        log.Information($"[Watch] {(watchEnabled ? "ON: changes are logged while you stand on your plot" : "OFF")}.");
    }

    /// <summary>Writes a marker line to the log so actions can be matched with the changes that follow.</summary>
    public void Mark(string text) => log.Information($"[Watch] MARK {text}");

    private void Watch(List<GardenObjectInfo> gardenObjects)
    {
        foreach (var o in gardenObjects)
        {
            var current = scanner.ReadSlotValues(o.FurnitureIndex);
            if (current == null)
                continue;

            if (!lastWatch.TryGetValue(o.FurnitureIndex, out var previous))
            {
                lastWatch[o.FurnitureIndex] = current;
                var table = string.Join(" ", current.Select((v, i) => $"{i}:{v}"));
                log.Information($"[Watch] baseline furnIdx={o.FurnitureIndex} pos=({o.Position.X:F1}, {o.Position.Z:F1}) rot={o.Rotation:F2} {table}");
                continue;
            }

            for (var i = 0; i < current.Length && i < previous.Length; i++)
            {
                if (current[i] == previous[i])
                    continue;

                // Where the player stood when the plant changed: used to learn which plant the game tends
                var player = PlayerProvider?.Invoke();
                var where = player == null
                    ? string.Empty
                    : $" player=({player.Value.Position.X:F1}, {player.Value.Position.Z:F1}) facing={player.Value.Rotation:F2} " +
                      $"offset=({player.Value.Position.X - o.Position.X:F1}, {player.Value.Position.Z - o.Position.Z:F1}) patchRot={o.Rotation:F2}";
                log.Information($"[Watch] furnIdx={o.FurnitureIndex} slot {i}: {previous[i]} -> {current[i]}{where}");
            }

            lastWatch[o.FurnitureIndex] = current;
        }
    }

    private void OnUpdate(IFramework _)
    {
        var now = DateTime.UtcNow;

        try
        {
            if (now - lastAdvanceUtc >= AdvanceInterval)
            {
                lastAdvanceUtc = now;
                AdvanceTimers(now);
            }

            if (rescanRequested || now - lastScanUtc >= ScanInterval)
            {
                rescanRequested = false;
                lastScanUtc = now;
                Scan(now);
            }

            SaveIfDue(now, force: false);
        }
        catch (Exception ex)
        {
            log.Error(ex, "Garden update failed.");
            StatusText = "Scan error. See /xllog for details.";
        }
    }

    private void Scan(DateTime now)
    {
        if (!clientState.IsLoggedIn)
        {
            GoOffline("Not logged in.");
            return;
        }

        var context = contextReader.Read(out var reason);
        if (context == null)
        {
            GoOffline(reason);
            return;
        }

        IsLive = true;
        IsIndoors = context.IsInside;
        CurrentEstateKey = context.EstateKey;
        wasLive = true;

        var objects = scanner.ReadAllObjects(out var scanReason);
        var candidates = objects.Where(GardenScanner.LooksLikeGardenObject).ToList();

        // Outdoors, the territory also holds the objects of neighboring plots, so keep only this plot's
        var hasRange = false;
        var rangeStart = 0;
        var rangeEnd = 0;
        if (!context.IsInside)
            hasRange = scanner.TryGetPlotSlotRange(context.Plot, out rangeStart, out rangeEnd);

        var gardenObjects = candidates
            .Where(o => context.IsInside || (hasRange && o.FurnitureIndex >= rangeStart && o.FurnitureIndex < rangeEnd))
            // Numbered like the game ("3rd Patch"): by housing furniture slot, which follows the order the patches
            // were placed. The position only breaks ties. The bed menu's title is checked against this number
            // before every action, so a wrong number stops the run instead of touching another patch.
            .OrderBy(o => o.FurnitureIndex < 0 ? int.MaxValue : o.FurnitureIndex)
            .ThenBy(o => o.Position.X)
            .ThenBy(o => o.Position.Z)
            .ToList();

        LogNumberingIfChanged(gardenObjects);

        LiveGardenObjects = gardenObjects;

        if (watchEnabled)
            Watch(gardenObjects);

        var place = LocationLabel(context.LocationType);
        if (gardenObjects.Count == 0)
        {
            // Keep the saved patches: objects may simply not be loaded yet
            StatusText = candidates.Count == 0
                ? $"In your {place}, but no gardening objects were recognized. {scanReason}".TrimEnd()
                : $"In your {place}: {candidates.Count} gardening objects nearby, none attributed to plot {context.Plot}"
                  + (hasRange || context.IsInside ? "." : " (plot size data unavailable).") + " Run /garden dump.";
            return;
        }

        var scanned = BuildPatches(context, gardenObjects, now, out var changed);

        var others = patches.Where(p => p.EstateKey != context.EstateKey).ToList();
        foreach (var other in others)
            other.Source = GardenDataSource.Persisted;

        patches = others.Concat(scanned).ToList();
        if (changed)
            dirty = true;

        StatusText = $"Live: scanning your {place} ({scanned.Count} patches)."
                     + (slotReader.IsAvailable ? string.Empty : " Plant slot data is not available yet.");
    }

    private string lastNumbering = string.Empty;

    /// <summary>Logs which furniture slot got which patch number, once per change, so it can be checked in game.</summary>
    private void LogNumberingIfChanged(List<GardenObjectInfo> ordered)
    {
        var numbering = string.Join(", ", ordered.Select((o, i) =>
            $"#{i + 1} = furnIdx {o.FurnitureIndex} at ({o.Position.X:F1}, {o.Position.Z:F1})"));
        if (numbering == lastNumbering)
            return;

        lastNumbering = numbering;
        log.Information($"Patch numbering (by furniture slot): {numbering}");
    }

    private List<GardenPatchModel> BuildPatches(
        HousingContext context, List<GardenObjectInfo> gardenObjects, DateTime now, out bool changed)
    {
        var previous = patches.Where(p => p.EstateKey == context.EstateKey).ToList();
        var prefix = context.LocationType switch
        {
            GardenLocationType.FreeCompany => "FC",
            GardenLocationType.PersonalHouse => "PH",
            _ => "AP"
        };

        var nameCounts = new Dictionary<string, int>();
        var scanned = new List<GardenPatchModel>();
        changed = previous.Count != gardenObjects.Count;

        for (var i = 0; i < gardenObjects.Count; i++)
        {
            var o = gardenObjects[i];
            var id = $"{context.EstateKey}:{Quantize(o.Position.X)}_{Quantize(o.Position.Y)}_{Quantize(o.Position.Z)}";
            var existing = previous.FirstOrDefault(p => p.Id == id);

            var read = slotReader.TryReadSlots(o);
            var slots = read != null
                ? MergeTendTimes(read.ToList(), existing, now, $"{prefix}-{i + 1}")
                : existing?.Slots ?? CreateUnknownSlots();
            if (existing == null || read != null)
                changed = true;

            var baseName = string.IsNullOrWhiteSpace(o.Name) ? "Garden Patch" : o.Name;
            nameCounts[baseName] = nameCounts.GetValueOrDefault(baseName) + 1;

            scanned.Add(new GardenPatchModel
            {
                Id = id,
                ShortId = $"{prefix}-{i + 1}",
                Name = $"{baseName} #{nameCounts[baseName]}",
                EstateKey = context.EstateKey,
                LocationType = context.LocationType,
                Slots = slots,
                Position = o.Position,
                Source = GardenDataSource.Live,
                LastSeenUtc = now,
                TimersUpdatedUtc = read != null || existing == null ? now : existing.TimersUpdatedUtc
            });
        }

        return scanned;
    }

    /// <summary>
    /// Freshly read slots carry no history, so the last tend time is copied from the previous scan of the same plant.
    /// A plant whose thirsty flag cleared since the previous scan was tended just now (by hand or by the automation).
    /// </summary>
    private List<PlantSlotModel> MergeTendTimes(List<PlantSlotModel> fresh, GardenPatchModel? existing, DateTime now, string label)
    {
        if (existing == null)
            return fresh;

        foreach (var slot in fresh)
        {
            var old = existing.Slots.FirstOrDefault(s => s.Index == slot.Index);
            if (old == null || !old.IsKnown || slot.HealthState == PlantHealthState.Empty)
                continue;

            // Newly planted (or replaced by another plant): planting counts as the first tend, so the wilt countdown
            // starts now (that is how ffxivgardening's tending analysis counts)
            if (old.HealthState == PlantHealthState.Empty || old.PlantCode != slot.PlantCode)
            {
                slot.LastTendedUtc = now;
                log.Information($"Plant {slot.Index} of {label} was planted, its wilt countdown starts now.");
                continue;
            }

            slot.LastTendedUtc = old.LastTendedUtc;
            slot.LastFertilizedUtc = old.LastFertilizedUtc;

            if (old.HealthState == PlantHealthState.NeedsWater && slot.HealthState != PlantHealthState.NeedsWater)
            {
                slot.LastTendedUtc = now;
                log.Information($"Plant {slot.Index} of {label} is no longer thirsty, recorded as tended.");
            }
        }

        return fresh;
    }

    /// <summary>The game's patch number ("1st Patch" = 1) of a live patch, or 0 when it is not on the current plot.</summary>
    public int PatchNumberOf(GardenObjectInfo patch)
    {
        var objects = LiveGardenObjects;
        for (var i = 0; i < objects.Count; i++)
        {
            if (objects[i].FurnitureIndex == patch.FurnitureIndex)
                return i + 1;
        }

        return 0;
    }

    /// <summary>Records that the automation tended a plant. Called from the framework thread.</summary>
    public void MarkTended(Vector3 patchPosition, int slotIndex)
    {
        var patch = patches.FirstOrDefault(p => Vector3.Distance(p.Position, patchPosition) < 0.3f);
        if (patch == null || slotIndex < 0 || slotIndex >= patch.Slots.Count)
        {
            log.Warning($"Could not record a tend: no saved patch at {patchPosition.X:F1}, {patchPosition.Z:F1} with slot {slotIndex + 1}.");
            return;
        }

        patch.Slots[slotIndex].LastTendedUtc = DateTime.UtcNow;
        dirty = true;
    }

    /// <summary>Records that the automation fertilized a plant. Called from the framework thread.</summary>
    public void MarkFertilized(Vector3 patchPosition, int slotIndex)
    {
        var slot = FindSlot(patchPosition, slotIndex);
        if (slot == null)
        {
            log.Warning($"Could not record a fertilize: no saved patch at {patchPosition.X:F1}, {patchPosition.Z:F1} with slot {slotIndex + 1}.");
            return;
        }

        slot.LastFertilizedUtc = DateTime.UtcNow;
        dirty = true;
    }

    /// <summary>When the plugin last fertilized this plant, or null when it never did (or the plant is unknown).</summary>
    public DateTime? LastFertilized(Vector3 patchPosition, int slotIndex)
    {
        var slot = FindSlot(patchPosition, slotIndex);
        return slot == null || slot.LastFertilizedUtc == default ? null : slot.LastFertilizedUtc;
    }

    private PlantSlotModel? FindSlot(Vector3 patchPosition, int slotIndex)
    {
        var patch = patches.FirstOrDefault(p => Vector3.Distance(p.Position, patchPosition) < 0.3f);
        return patch == null || slotIndex < 0 || slotIndex >= patch.Slots.Count ? null : patch.Slots[slotIndex];
    }

    private void GoOffline(string reason)
    {
        IsIndoors = false;
        CurrentEstateKey = string.Empty;
        if (wasLive)
        {
            // Persist the final state when leaving an estate
            foreach (var patch in patches)
                patch.Source = GardenDataSource.Persisted;

            dirty = true;
            SaveIfDue(DateTime.UtcNow, force: true);
        }

        IsLive = false;
        wasLive = false;
        LiveGardenObjects = Array.Empty<GardenObjectInfo>();
        StatusText = patches.Count == 0
            ? $"No saved garden data yet. {reason}"
            : $"Showing saved data ({patches.Count} patches). {reason}";
    }

    /// <summary>Counts timers down for the time that passed since they were last advanced.</summary>
    private void AdvanceTimers(DateTime now)
    {
        foreach (var patch in patches)
        {
            if (patch.TimersUpdatedUtc == default)
            {
                patch.TimersUpdatedUtc = now;
                continue;
            }

            var elapsed = now - patch.TimersUpdatedUtc;
            if (elapsed < TimeSpan.Zero)
            {
                // The clock moved backwards: restart from now instead of freezing
                patch.TimersUpdatedUtc = now;
                continue;
            }

            patch.TimersUpdatedUtc = now;
            foreach (var slot in patch.Slots)
            {
                // Without real timers (HasTimers = false) a zero timer means "unknown", not "elapsed"
                if (!slot.IsKnown || !slot.HasTimers || slot.HealthState == PlantHealthState.Empty)
                    continue;

                if (AdvanceSlot(slot, elapsed))
                    dirty = true;
            }
        }
    }

    /// <returns>True when the slot changed state.</returns>
    private static bool AdvanceSlot(PlantSlotModel slot, TimeSpan elapsed)
    {
        slot.TimeUntilHarvest = ClampPositive(slot.TimeUntilHarvest - elapsed);
        slot.TimeUntilNextWatering = ClampPositive(slot.TimeUntilNextWatering - elapsed);

        // Only a healthy plant is advanced. Wilting is not simulated here; the wilt countdown comes from SeedTimes.
        if (slot.HealthState != PlantHealthState.Healthy)
            return false;

        if (slot.TimeUntilHarvest == TimeSpan.Zero)
        {
            slot.HealthState = PlantHealthState.ReadyToHarvest;
            return true;
        }

        if (slot.TimeUntilNextWatering == TimeSpan.Zero)
        {
            slot.HealthState = PlantHealthState.NeedsWater;
            return true;
        }

        return false;
    }

    private void SaveIfDue(DateTime now, bool force)
    {
        if (!dirty)
            return;

        if (!force && now - lastSaveUtc < SaveInterval)
            return;

        lastSaveUtc = now;
        if (storage.Save(patches))
            dirty = false;
    }

    private static List<PlantSlotModel> CreateUnknownSlots()
    {
        var slots = new List<PlantSlotModel>(GardenPatchModel.SlotCount);
        for (var i = 1; i <= GardenPatchModel.SlotCount; i++)
            slots.Add(new PlantSlotModel { Index = i, IsKnown = false });

        return slots;
    }

    private static TimeSpan ClampPositive(TimeSpan value) => value < TimeSpan.Zero ? TimeSpan.Zero : value;

    private static int Quantize(float value) => (int)MathF.Round(value * 10f);

    private static string LocationLabel(GardenLocationType type) => type switch
    {
        GardenLocationType.FreeCompany => "Free Company estate",
        GardenLocationType.PersonalHouse => "personal house",
        _ => "apartment"
    };
}
