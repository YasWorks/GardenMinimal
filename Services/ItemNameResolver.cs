using System.Collections.Generic;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace GardenMinimal.Services;

/// <summary>Resolves item names (seeds, soils) from the game data.</summary>
public sealed class ItemNameResolver
{
    private readonly IDataManager dataManager;
    private readonly Dictionary<uint, string> cache = new();

    public ItemNameResolver(IDataManager dataManager)
    {
        this.dataManager = dataManager;
    }

    public string Resolve(uint itemId)
    {
        if (itemId == 0)
            return string.Empty;

        if (cache.TryGetValue(itemId, out var cached))
            return cached;

        var sheet = dataManager.GetExcelSheet<Item>();
        var name = sheet.TryGetRow(itemId, out var row) ? row.Name.ToString() : $"Item #{itemId}";
        cache[itemId] = name;
        return name;
    }
}
