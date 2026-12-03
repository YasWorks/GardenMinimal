using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Object;

namespace GardenMinimal.Services;

/// <summary>
/// Lists the housing objects of the current area and picks out the gardening ones.
/// FFXIVClientStructs has no dedicated struct for garden patches, so they are recognized by name ("Garden Patch",
/// "Flowerpot", plus the same names in the client's language). If a patch type is ever missed, "/garden dump" next
/// to it logs the real object names and base ids, so <see cref="GardenNameTokens"/> can be extended.
/// </summary>
public sealed unsafe class GardenScanner
{
    // English tokens, plus the client-language names of every gardening furnishing (see AddLocalizedNames)
    private static readonly List<string> GardenNameTokens = new() { "garden patch", "flowerpot", "flower pot" };

    /// <summary>
    /// Adds the client-language names of every item whose English name is a garden patch or a flowerpot, so gardening
    /// objects are recognized on any client language (object names follow the client language). Call once at startup.
    /// </summary>
    public static void AddLocalizedNames(Dalamud.Plugin.Services.IDataManager data, IPluginLog log)
    {
        try
        {
            if (data.Language == Dalamud.Game.ClientLanguage.English)
                return;

            var english = data.GetExcelSheet<Lumina.Excel.Sheets.Item>(Dalamud.Game.ClientLanguage.English);
            var client = data.GetExcelSheet<Lumina.Excel.Sheets.Item>();
            var added = new List<string>();
            foreach (var item in english)
            {
                var name = item.Name.ExtractText();
                if (!name.Contains("Garden Patch", StringComparison.OrdinalIgnoreCase)
                    && !name.Contains("Flowerpot", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!client.TryGetRow(item.RowId, out var localized))
                    continue;

                var localName = localized.Name.ExtractText().Trim();
                if (localName.Length > 0 && !GardenNameTokens.Contains(localName, StringComparer.OrdinalIgnoreCase))
                {
                    GardenNameTokens.Add(localName);
                    added.Add(localName);
                }
            }

            log.Information($"[Scan] Recognizing gardening objects by {added.Count} {data.Language} name(s): {string.Join(", ", added)}.");
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[Scan] Could not read the localized gardening names; only English names are recognized.");
        }
    }

    private const int MaxDumpObjects = 600;

    /// <summary>ObjectKind value of housing furniture objects.</summary>
    private const byte HousingObjectKind = 12;

    // FurnitureMemory holds one block of slots per plot, in plot order, and the block size follows the plot size:
    // 40 for a small plot, 60 for a medium one and 80 for a large one. Adding them up tells which plot a patch
    // belongs to. "/garden dump" prints the sizes and the resulting ranges. A plot of unknown size stops the
    // calculation instead of guessing.
    private const int SlotsSmall = 40;
    private const int SlotsMedium = 60;
    private const int SlotsLarge = 80;

    /// <returns>The FurnitureMemory slot range of every plot in order; empty when it cannot be worked out.</returns>
    public List<(int Start, int End)> ReadPlotSlotRanges()
    {
        var ranges = new List<(int Start, int End)>();

        var manager = HousingManager.Instance();
        if (manager == null || manager->OutdoorTerritory == null)
            return ranges;

        var plots = manager->OutdoorTerritory->Plots;
        var start = 0;
        for (var i = 0; i < plots.Length; i++)
        {
            var capacity = plots[i].Size switch
            {
                PlotSize.Small => SlotsSmall,
                PlotSize.Medium => SlotsMedium,
                PlotSize.Large => SlotsLarge,
                _ => 0
            };

            if (capacity == 0)
            {
                ranges.Clear();
                return ranges;
            }

            ranges.Add((start, start + capacity));
            start += capacity;
        }

        return ranges;
    }

    /// <returns>True with the slot range of the given zero-based plot.</returns>
    public bool TryGetPlotSlotRange(int plot, out int start, out int end)
    {
        start = 0;
        end = 0;

        var ranges = ReadPlotSlotRanges();
        if (plot < 0 || plot >= ranges.Count)
            return false;

        (start, end) = ranges[plot];
        return true;
    }

    private static int PlotOf(List<(int Start, int End)> ranges, int slot)
    {
        for (var i = 0; i < ranges.Count; i++)
        {
            if (slot >= ranges[i].Start && slot < ranges[i].End)
                return i;
        }

        return -1;
    }

    public static bool LooksLikeGardenObject(GardenObjectInfo info)
    {
        if (info.Name.Length == 0)
            return false;

        foreach (var token in GardenNameTokens)
        {
            if (info.Name.Contains(token, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <returns>Every housing object in the current territory; empty with a reason when unavailable.</returns>
    public List<GardenObjectInfo> ReadAllObjects(out string reason)
    {
        reason = string.Empty;
        var result = new List<GardenObjectInfo>();

        var manager = HousingManager.Instance();
        if (manager == null)
        {
            reason = "Housing data is not available.";
            return result;
        }

        var furniture = manager->GetFurnitureManager();
        if (furniture == null)
        {
            reason = "Furniture manager is not available.";
            return result;
        }

        var objects = furniture->ObjectManager.ObjectArray.Objects;
        for (var i = 0; i < objects.Length; i++)
        {
            var obj = objects[i].Value;
            if (obj == null)
                continue;

            result.Add(Describe(i, obj));
        }

        return result;
    }

    /// <summary>Logs the raw housing object data, to check the layout in game.</summary>
    public void Dump(IPluginLog log)
    {
        var manager = HousingManager.Instance();
        if (manager == null)
        {
            log.Information("[Dump] HousingManager is null.");
            return;
        }

        var furniture = manager->GetFurnitureManager();
        if (furniture == null)
        {
            log.Information("[Dump] Furniture manager is null.");
            return;
        }

        log.Information(
            $"[Dump] FurnitureMemory length={furniture->FurnitureMemory.Length}, " +
            $"ObjectCount={furniture->ObjectManager.ObjectArray.ObjectCount}");

        var ranges = ReadPlotSlotRanges();
        log.Information($"[Dump] plot slot ranges available={ranges.Count > 0} (plots={ranges.Count})");
        if (manager->OutdoorTerritory != null)
        {
            var plots = manager->OutdoorTerritory->Plots;
            for (var i = 0; i < plots.Length && i < 8; i++)
            {
                var range = i < ranges.Count ? $"[{ranges[i].Start}, {ranges[i].End})" : "unknown";
                log.Information($"[Dump] plot {i}: size={plots[i].Size} owner={plots[i].OwnerType} state={plots[i].State} slots={range}");
            }
        }

        var objects = ReadAllObjects(out var reason);
        log.Information($"[Dump] {objects.Count} housing objects. {reason}");
        for (var i = 0; i < objects.Count && i < MaxDumpObjects; i++)
        {
            var o = objects[i];
            if (!LooksLikeGardenObject(o))
                continue; // only gardening objects are listed to keep the log short

            log.Information(
                $"[Dump] garden object #{o.ArrayIndex} kind={o.ObjectKind} baseId={o.BaseId} " +
                $"furnIdx={o.FurnitureIndex} entryId={o.EntryId} housingType={o.HousingType} plot={PlotOf(ranges, o.FurnitureIndex)} eventState={o.EventState} gimmick={o.GimmickId} " +
                $"pos=({o.Position.X:F1}, {o.Position.Y:F1}, {o.Position.Z:F1}) name='{o.Name}'");
        }

        // The per-object data map holds the plant state of each patch (see PlantSlotReader). Its raw values are
        // logged too, so dumps taken before and after planting or watering can be compared.
        var mapCount = furniture->ObjectManager.DataMap.Count;
        log.Information($"[Dump] DataMap count={mapCount}");
        if (mapCount > 0 && mapCount < 100000)
        {
            foreach (var o in objects.Where(LooksLikeGardenObject))
            {
                LogDataEntry(log, furniture, "entryId", o.EntryId, o);
                LogDataEntry(log, furniture, "furnIdx", o.FurnitureIndex, o);
            }
        }

        // A few non-garden objects with their slots help to check the plot boundaries
        foreach (var o in objects.Where(o => !LooksLikeGardenObject(o)).OrderBy(o => o.FurnitureIndex).Take(60))
        {
            log.Information($"[Dump] other furnIdx={o.FurnitureIndex} plot={PlotOf(ranges, o.FurnitureIndex)} y={o.Position.Y:F1} name='{o.Name}'");
        }
    }

    /// <summary>
    /// Reads the raw per-slot values of one patch from the object data map, keyed by its furniture index.
    /// </summary>
    /// <returns>One entry per slot, or null when the patch has no entry.</returns>
    public RawSlotValues[]? ReadSlotValues(int furnitureIndex)
    {
        if (furnitureIndex < 0 || furnitureIndex > ushort.MaxValue)
            return null;

        var manager = HousingManager.Instance();
        if (manager == null)
            return null;

        var furniture = manager->GetFurnitureManager();
        if (furniture == null)
            return null;

        var count = furniture->ObjectManager.DataMap.Count;
        if (count <= 0 || count >= 100000)
            return null;

        var key = (ushort)furnitureIndex;
        HousingObjectManager.HousingObjectData* data;
        if (!furniture->ObjectManager.DataMap.TryGetValuePointer(key, out data) || data == null)
            return null;

        var sets = data->ValueSets;
        var result = new RawSlotValues[sets.Length];
        for (var i = 0; i < sets.Length; i++)
            result[i] = new RawSlotValues(sets[i].Value1, sets[i].Value2, sets[i].Value3, sets[i].Value4, sets[i].Value5);

        return result;
    }

    private static void LogDataEntry(
        IPluginLog log, HousingFurnitureManager* furniture, string keyName, int key, GardenObjectInfo o)
    {
        if (key < 0 || key > ushort.MaxValue)
            return;

        var mapKey = (ushort)key;
        HousingObjectManager.HousingObjectData* data;
        if (!furniture->ObjectManager.DataMap.TryGetValuePointer(mapKey, out data) || data == null)
        {
            log.Information($"[Dump] data by {keyName}={key} (object #{o.ArrayIndex}, furnIdx={o.FurnitureIndex}): no entry");
            return;
        }

        var sb = new StringBuilder();
        foreach (var set in data->ValueSets)
            sb.Append($"[{set.Value1},{set.Value2},{set.Value3},{set.Value4},{set.Value5}] ");

        log.Information($"[Dump] data by {keyName}={key} (object #{o.ArrayIndex}, furnIdx={o.FurnitureIndex}): {sb}");
    }

    private static GardenObjectInfo Describe(int index, GameObject* obj)
    {
        // HousingObject derives from GameObject, so housing objects can be reinterpreted safely
        var furnitureIndex = -1;
        var entryId = -1;
        byte housingType = 0;
        if ((byte)obj->ObjectKind == HousingObjectKind)
        {
            var housing = (HousingObject*)obj;
            furnitureIndex = housing->HousingFurnitureIndex;
            entryId = housing->HousingObjectId.EntryId;
            housingType = (byte)housing->HousingObjectId.Type;
        }

        return new GardenObjectInfo(
            index,
            (byte)obj->ObjectKind,
            obj->BaseId,
            obj->EntityId,
            obj->Position,
            ReadName(obj),
            furnitureIndex,
            obj->EventState,
            obj->GimmickId,
            entryId,
            housingType,
            obj->Rotation);
    }

    private static string ReadName(GameObject* obj)
    {
        var span = obj->Name;
        var length = span.IndexOf((byte)0);
        if (length < 0)
            length = span.Length;

        return length == 0 ? string.Empty : Encoding.UTF8.GetString(span[..length]);
    }
}
