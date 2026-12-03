using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace GardenMinimal.Services;

/// <summary>
/// Optional link to Allagan Tools (InternalName "InventoryTools") through its public IPC, to know how many of an item
/// sit outside the bags: on retainers and in the saddlebag. When the plugin is missing or not ready every call answers
/// "unknown", so nothing depends on it.
///
/// IPC used (read from its source, v15.1.1):
///   AllaganTools.IsInitialized  () -> bool
///   AllaganTools.ItemCountOwned (uint itemId, bool currentCharacterOnly, uint[] inventoryTypes) -> uint  (NQ + HQ)
/// Inventory type numbers (CriticalCommonLib): retainer bags 10000-10006, saddlebag 4000/4001, premium saddlebag 4100/4101.
/// </summary>
public static class AllaganTools
{
    private const string InternalName = "InventoryTools";
    private static readonly TimeSpan CacheTime = TimeSpan.FromSeconds(5);

    private static readonly uint[] RetainerBags = { 10000, 10001, 10002, 10003, 10004, 10005, 10006 };
    private static readonly uint[] Saddlebags = { 4000, 4001, 4100, 4101 };

    private static IDalamudPluginInterface? pluginInterface;
    private static IPluginLog? log;
    private static ICallGateSubscriber<bool>? isInitialized;
    private static ICallGateSubscriber<uint, bool, uint[], uint>? itemCountOwned;
    private static ICallGateSubscriber<uint, bool, uint[], bool, Dictionary<ulong, uint>>? countsByCharacter;

    private static readonly Dictionary<uint, (DateTime At, int Retainers, int Saddlebag)> Cache = new();
    private static DateTime availableCheckedAt;
    private static bool available;
    private static bool failureLogged;

    public static void Initialize(IDalamudPluginInterface plugin, IPluginLog pluginLog)
    {
        pluginInterface = plugin;
        log = pluginLog;
        isInitialized = plugin.GetIpcSubscriber<bool>("AllaganTools.IsInitialized");
        itemCountOwned = plugin.GetIpcSubscriber<uint, bool, uint[], uint>("AllaganTools.ItemCountOwned");
        countsByCharacter = plugin.GetIpcSubscriber<uint, bool, uint[], bool, Dictionary<ulong, uint>>("AllaganTools.GetItemCountsByCharacter");
    }

    /// <summary>
    /// How many of the item each owner holds (owner id -> count), for this character and its retainers; retainer ids
    /// match RetainerManager's. Empty categories = every category; shared storage (FC chest, housing) left out.
    /// Null when Allagan Tools is unavailable. Not cached: called once when a restock is planned.
    /// </summary>
    public static IReadOnlyDictionary<ulong, uint>? CountsByRetainer(uint itemId)
    {
        if (itemId == 0 || !IsAvailable || countsByCharacter == null)
            return null;

        try
        {
            return countsByCharacter.InvokeFunc(itemId, true, Array.Empty<uint>(), false);
        }
        catch (Exception ex)
        {
            log?.Warning(ex, "[Allagan] Per-retainer count call failed.");
            return null;
        }
    }

    /// <summary>True while Allagan Tools is loaded and answers. Checked at most every few seconds.</summary>
    public static bool IsAvailable
    {
        get
        {
            var now = DateTime.UtcNow;
            if (now - availableCheckedAt < CacheTime)
                return available;

            availableCheckedAt = now;
            available = CheckAvailable();
            if (!available)
                Cache.Clear();

            return available;
        }
    }

    /// <summary>How many of the item this character has on retainers and in the saddlebag, or null when unknown.</summary>
    public static (int Retainers, int Saddlebag)? CountOutsideBags(uint itemId)
    {
        if (itemId == 0 || !IsAvailable || itemCountOwned == null)
            return null;

        var now = DateTime.UtcNow;
        if (Cache.TryGetValue(itemId, out var cached) && now - cached.At < CacheTime)
            return (cached.Retainers, cached.Saddlebag);

        try
        {
            var retainers = (int)itemCountOwned.InvokeFunc(itemId, true, RetainerBags);
            var saddlebag = (int)itemCountOwned.InvokeFunc(itemId, true, Saddlebags);
            Cache[itemId] = (now, retainers, saddlebag);
            return (retainers, saddlebag);
        }
        catch (Exception ex)
        {
            if (!failureLogged)
            {
                failureLogged = true;
                log?.Warning(ex, "[Allagan] Item count call failed; counts outside the bags are off until it answers again.");
            }

            available = false;
            return null;
        }
    }

    /// <summary>"30 on retainers, 4 in the saddlebag", or an empty string when there are none or it is unknown.</summary>
    public static string DescribeOutsideBags(uint itemId)
    {
        var counts = CountOutsideBags(itemId);
        if (counts == null)
            return string.Empty;

        var parts = new List<string>();
        if (counts.Value.Retainers > 0)
            parts.Add($"{counts.Value.Retainers} on retainers");
        if (counts.Value.Saddlebag > 0)
            parts.Add($"{counts.Value.Saddlebag} in the saddlebag");

        return string.Join(", ", parts);
    }

    private static bool CheckAvailable()
    {
        if (pluginInterface == null || isInitialized == null)
            return false;

        try
        {
            var loaded = pluginInterface.InstalledPlugins.Any(p =>
                p.IsLoaded && string.Equals(p.InternalName, InternalName, StringComparison.OrdinalIgnoreCase));
            if (!loaded)
                return false;

            var ready = isInitialized.InvokeFunc();
            if (ready)
                failureLogged = false;

            return ready;
        }
        catch (Exception)
        {
            // Not registered yet (still loading) or not installed: treated as unavailable
            return false;
        }
    }
}
