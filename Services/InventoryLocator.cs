using System;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;

namespace GardenMinimal.Services;

/// <summary>
/// Finds items in the four inventory bags, by their position as shown on screen.
///
/// How the planting window refers to an item: it takes it as
/// (container code, slot) where code = 48 + screen page (0 to 3) and slot = slot on that page, counted from 0.
/// The screen order is not the memory order; ItemOrderModule.InventorySorter maps screen position i
/// (page = i / ItemsPerPage) to the memory bag (Page) and slot (Slot) shown there.
/// </summary>
public static unsafe class InventoryLocator
{
    public const uint ScreenPageCodeBase = 48;

    private static readonly InventoryType[] Bags =
    {
        InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4
    };

    /// <summary>Total quantity of the item in the four bags.</summary>
    public static int Count(uint itemId)
    {
        var manager = InventoryManager.Instance();
        if (manager == null || itemId == 0)
            return 0;

        var total = 0;
        foreach (var bag in Bags)
        {
            var container = manager->GetInventoryContainer(bag);
            if (container == null || !container->IsLoaded)
                continue;

            for (var slot = 0; slot < container->Size; slot++)
            {
                var item = container->GetInventorySlot(slot);
                if (item != null && item->ItemId == itemId)
                    total += item->Quantity;
            }
        }

        return total;
    }

    /// <summary>
    /// The first memory position (bag type and slot) holding the item, or null when it is not in the bags.
    /// The item context menu (AgentInventoryContext.OpenForItemSlot) takes this, not the screen position.
    /// </summary>
    public static (InventoryType Bag, int Slot)? FindInMemory(uint itemId)
    {
        var manager = InventoryManager.Instance();
        if (manager == null || itemId == 0)
            return null;

        foreach (var bag in Bags)
        {
            var container = manager->GetInventoryContainer(bag);
            if (container == null || !container->IsLoaded)
                continue;

            for (var slot = 0; slot < container->Size; slot++)
            {
                var item = container->GetInventorySlot(slot);
                if (item != null && item->ItemId == itemId && item->Quantity > 0)
                    return (bag, slot);
            }
        }

        return null;
    }

    /// <summary>The first screen position (page 0 to 3, slot from 0) holding the item, or null when it is not in the bags.</summary>
    public static (uint Page, uint Slot)? FindOnScreen(uint itemId)
    {
        var manager = InventoryManager.Instance();
        var module = ItemOrderModule.Instance();
        if (manager == null || module == null || module->InventorySorter == null || itemId == 0)
            return null;

        var sorter = module->InventorySorter;
        var perPage = sorter->ItemsPerPage;
        if (perPage <= 0)
            return null;

        var count = (int)sorter->Items.LongCount;
        for (var i = 0; i < count; i++)
        {
            var entry = sorter->Items[i].Value;
            if (entry == null || entry->Page < 0 || entry->Page >= Bags.Length)
                continue;

            var container = manager->GetInventoryContainer(Bags[entry->Page]);
            if (container == null || !container->IsLoaded || entry->Slot < 0 || entry->Slot >= container->Size)
                continue;

            var item = container->GetInventorySlot(entry->Slot);
            if (item != null && item->ItemId == itemId && item->Quantity > 0)
                return ((uint)(i / perPage), (uint)(i % perPage));
        }

        return null;
    }
}
