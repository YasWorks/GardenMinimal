using System.Collections.Generic;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace GardenMinimal.Services;

/// <summary>
/// Turns the plant code the game stores per slot (Value1) into a crop name.
///
/// The code is the RowId of the GardeningSeed sheet (for example 17 Mirror Apple, 49 Krakka Root, 65 Old World Fig).
/// The sheet's Item column is the harvested crop, so names follow the client language and new seeds work without a
/// hand-written list.
/// </summary>
public sealed class PlantCodeResolver
{
    private readonly IDataManager dataManager;
    private readonly IPluginLog log;
    private readonly ItemNameResolver items;
    private readonly Dictionary<int, string?> cache = new();

    public PlantCodeResolver(IDataManager dataManager, IPluginLog log)
    {
        this.dataManager = dataManager;
        this.log = log;
        items = new ItemNameResolver(dataManager);
    }

    /// <returns>The crop name, or null when the code has no GardeningSeed row (reported once in the debug log).</returns>
    public string? Resolve(int code)
    {
        if (cache.TryGetValue(code, out var cached))
            return cached;

        string? name = null;
        if (code > 0)
        {
            var sheet = dataManager.GetExcelSheet<GardeningSeed>();
            if (sheet.TryGetRow((uint)code, out var row) && row.Item.RowId != 0)
                name = items.Resolve(row.Item.RowId);
        }

        cache[code] = name;
        if (name == null)
            log.Debug($"[Plant] Plant code {code} has no GardeningSeed row. The mapping may have changed in a game update.");

        return name;
    }
}
