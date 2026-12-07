using Dalamud.Configuration;
using System;
using System.Collections.Generic;

namespace GardenMinimal.Models;

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 0;

    /// <summary>Ids of the patch cards that are folded in the main window.</summary>
    public HashSet<string> CollapsedPatches { get; set; } = new();

    /// <summary>Shows simulated patches instead of scanned or saved ones.</summary>
    public bool UseSimulatedData { get; set; } = false;

    /// <summary>Testing only: simulates vnavmesh being available.</summary>
    public bool MockNavmeshAvailable { get; set; } = false;

    /// <summary>Enables the diagnostic /garden subcommands (record, dump, findtexts, test plant/remove...).</summary>
    public bool DiagnosticCommands { get; set; } = false;

    /// <summary>Pause between automation steps (targeting, interacting, choosing), in milliseconds.</summary>
    public int ActionDelayMs { get; set; } = 750;

    /// <summary>
    /// Exact text of the menu entry that waters a plant. The automation only chooses an entry whose text matches this.
    /// GameTexts replaces this English default with the client's own text at startup.
    /// </summary>
    public string TendMenuLabel { get; set; } = "Tend Crop";

    /// <summary>Exact text of the menu entry of an empty bed that opens the planting window.</summary>
    public string PlantMenuLabel { get; set; } = "Plant Seeds";

    /// <summary>
    /// Exact text of the menu entry that destroys a crop. Only the explicit remove action may choose it,
    /// and only after the confirmation below matches.
    /// </summary>
    public string RemoveMenuLabel { get; set; } = "Remove Crop";

    /// <summary>Exact question the game asks before removing a crop. "Yes" is pressed only when it matches.</summary>
    public string RemoveConfirmText { get; set; } = "Are you certain you wish to remove this crop?";

    // ---- Planting ----

    /// <summary>Saved bed layouts, edited in the preset editor.</summary>
    public List<PlantingPreset> Presets { get; set; } = new();

    /// <summary>Planting choice per patch id (mode, seeds, soil, preset).</summary>
    public Dictionary<string, PatchPlantSettings> PatchPlanting { get; set; } = new();

    // ---- Restocking from retainers (English defaults; GameTexts swaps in the client's language) ----

    /// <summary>Name of the object that opens the retainer list.</summary>
    public string SummoningBellName { get; set; } = "Summoning Bell";

    /// <summary>Start of the retainer menu entry that opens its inventory ("Entrust or withdraw items. (Slots filled: N)").</summary>
    public string RetainerItemsMenuLabel { get; set; } = "Entrust or withdraw items.";

    /// <summary>Exact retainer menu entry that dismisses the retainer.</summary>
    public string RetainerQuitLabel { get; set; } = "Quit.";

    /// <summary>Item menu entry that takes a whole stack from the retainer.</summary>
    public string RetrieveAllLabel { get; set; } = "Retrieve from Retainer";

    /// <summary>Item menu entry that asks how many to take.</summary>
    public string RetrieveQuantityLabel { get; set; } = "Retrieve Quantity";

    /// <summary>Name of the house's exit door (fallback when its object id differs).</summary>
    public string HouseExitName { get; set; } = "Exit";

    /// <summary>Start of the question asked at the exit ("Leave the estate hall?"). Only that question gets a Yes.</summary>
    public string LeaveHouseQuestionStart { get; set; } = "Leave the";

    /// <summary>Teleport destination name of the Free Company estate (Teleport list, Residential Areas).</summary>
    public string FcEstateTeleportName { get; set; } = "Estate Hall (Free Company)";

    /// <summary>Teleport destination name of the private house. Only a fallback: the estate is normally found by its place id.</summary>
    public string PrivateEstateTeleportName { get; set; } = "Estate Hall (Private)";

    /// <summary>Part of the amount window prompt ("Select amount to withdraw.").</summary>
    public string WithdrawAmountText { get; set; } = "amount to withdraw";

    // ---- Watch and alerts ----

    /// <summary>Ids of the patches shown in the overlay and checked for chat notices.</summary>
    public HashSet<string> WatchedPatches { get; set; } = new();

    /// <summary>Shows the small in-game overlay with the watched patches.</summary>
    public bool OverlayEnabled { get; set; } = true;

    /// <summary>Locks the overlay in place (its buttons still work).</summary>
    public bool OverlayLocked { get; set; } = false;

    /// <summary>Lets clicks pass through the overlay; its buttons are hidden then.</summary>
    public bool OverlayClickThrough { get; set; } = false;

    /// <summary>Only lists watched patches that have thirsty or ready plants, or are overdue for tending.</summary>
    public bool OverlayOnlyAttention { get; set; } = false;

    public bool OverlayHideInCombat { get; set; } = true;

    /// <summary>Colors the overlay dots of plants that can take fertilizer now (muted yellow early in the growth, a thin yellow ring later).</summary>
    public bool OverlayShowFertilize { get; set; } = true;

    /// <summary>Background opacity of the overlay, from 0 (transparent) to 1.</summary>
    public float OverlayOpacity { get; set; } = 0.85f;

    /// <summary>Chat notice when a plant of a watched patch becomes thirsty.</summary>
    public bool ChatAlertThirsty { get; set; } = true;

    /// <summary>Chat notice when a plant of a watched patch becomes ready to harvest.</summary>
    public bool ChatAlertReady { get; set; } = true;

    /// <summary>
    /// Chat reminder and overlay highlight this many hours before a plant of a watched patch wilts (last tend + the
    /// seed's wilt time from the community seed list). 0 turns it off.
    /// </summary>
    public int TendReminderHours { get; set; } = 0;

    // ---- Fertilizing ----

    /// <summary>Exact text of the menu entry of a planted bed that opens fertilizer selection.</summary>
    public string FertilizeMenuLabel { get; set; } = "Fertilize Crop";

    /// <summary>Exact text of the item context menu entry that applies the fertilizer.</summary>
    public string FertilizeContextLabel { get; set; } = "Fertilize";

    /// <summary>The fertilizer item to use (name as in the game).</summary>
    public string Fertilizer { get; set; } = "Fish Meal";

    /// <summary>
    /// Part of the chat message the game prints when a plant cannot take more fertilizer yet. Seeing it while
    /// fertilizing skips that plant (it counts as fertilized now) instead of stopping.
    /// </summary>
    public string FertilizeRefusedText { get; set; } = "already been sufficiently fertilized";

    /// <summary>Also fertilize every growing plant while tending, when its hour has passed and fertilizer is in the bags.</summary>
    public bool FertilizeWhenTending { get; set; } = false;

    // ---- Harvesting ----

    /// <summary>Exact text of the menu entry of a ready bed that harvests it.</summary>
    public string HarvestMenuLabel { get; set; } = "Harvest Crop";

    /// <summary>Also harvest the ready plants of a patch while tending it (after the growing ones are tended).</summary>
    public bool HarvestWhenTending { get; set; } = false;

    /// <summary>
    /// Same-seed presets saved before each type had its own layout kept their beds in <see cref="PlantingPreset.Beds"/>.
    /// They are copied to <see cref="PlantingPreset.SameSeedBeds"/> once, so nothing looks empty after the update.
    /// </summary>
    /// <returns>True when something changed and should be saved.</returns>
    public bool MigratePresets()
    {
        var changed = false;
        foreach (var preset in Presets)
        {
            if (!preset.SameSeed || preset.SameSeedBeds.Exists(b => b != null) || !preset.Beds.Exists(b => b != null))
                continue;

            preset.SameSeedBeds = preset.Beds.ConvertAll(b => b?.Clone());
            changed = true;
        }

        return changed;
    }

    // Lets any part of the plugin save the settings in one call
    public void Save()
    {
        Plugin.PluginInterface.SavePluginConfig(this);
    }
}
