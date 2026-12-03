using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using GardenMinimal.Models;

namespace GardenMinimal.Services;

/// <summary>
/// Diagnostic for "/garden items": logs where every seed and soil sits, both in memory (bag 0 to 3, slot) and on screen
/// (inventory page and slot as shown, from the game's ItemOrderModule sorter).
///
/// Why both: the planting window refers to items by their place on screen (code 48 + page, then the slot on that page),
/// while the item context menu takes the place in memory, and the two orders differ. Read-only.
/// </summary>
public static unsafe class InventoryProbe
{
    private static readonly InventoryType[] Bags =
    {
        InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4
    };

    public static void Run(IPluginLog log)
    {
        try
        {
            var manager = InventoryManager.Instance();
            if (manager == null)
            {
                log.Warning("[Items] The inventory is not available.");
                return;
            }

            var screen = ReadScreenPositions(log);

            var found = 0;
            for (var bag = 0; bag < Bags.Length; bag++)
            {
                var container = manager->GetInventoryContainer(Bags[bag]);
                if (container == null || !container->IsLoaded)
                    continue;

                for (var slot = 0; slot < container->Size; slot++)
                {
                    var item = container->GetInventorySlot(slot);
                    if (item == null || item->ItemId == 0 || !GardenCatalog.TryGetName(item->ItemId, out var name))
                        continue;

                    found++;
                    var shown = screen.TryGetValue((bag, slot), out var position)
                        ? $"on screen page {position.Page} slot {position.Slot} (code {48 + position.Page})"
                        : "screen position unknown";
                    log.Information($"[Items] {name} x{item->Quantity} (item {item->ItemId}): memory bag {bag} slot {slot}, {shown}");
                }
            }

            log.Information($"[Items] {found} seed or soil stack(s) found in the bags.");
        }
        catch (Exception ex)
        {
            log.Error(ex, "[Items] Could not read the inventory.");
        }
    }

    /// <summary>
    /// Maps memory (bag, slot) to the screen (page, slot). The sorter lists the screen positions in order, and each entry
    /// names the memory page and slot shown there.
    /// </summary>
    private static Dictionary<(int Bag, int Slot), (int Page, int Slot)> ReadScreenPositions(IPluginLog log)
    {
        var map = new Dictionary<(int, int), (int, int)>();
        try
        {
            var module = ItemOrderModule.Instance();
            if (module == null || module->InventorySorter == null)
            {
                log.Warning("[Items] The inventory sorter is not available, screen positions are unknown.");
                return map;
            }

            var sorter = module->InventorySorter;
            var perPage = sorter->ItemsPerPage;
            var count = (int)sorter->Items.LongCount;
            log.Information($"[Items] sorter: {count} positions, {perPage} per page.");
            if (perPage <= 0)
                return map;

            for (var i = 0; i < count; i++)
            {
                var entry = sorter->Items[i].Value;
                if (entry == null)
                    continue;

                map[(entry->Page, entry->Slot)] = (i / perPage, i % perPage);
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[Items] Could not read the inventory sorter.");
        }

        return map;
    }
}
