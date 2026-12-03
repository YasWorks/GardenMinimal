using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace GardenMinimal.Models;

/// <summary>
/// Seeds and soils shown in the dropdowns, loaded from the game data in the client language.
/// The category and filter group numbers below were read from the game data with "/garden sheets" and "/garden item".
/// </summary>
public static class GardenCatalog
{
    /// <summary>ItemUICategory "Gardening": seeds, soils and fertilizers all live here.</summary>
    private const uint GardeningUiCategory = 82;

    /// <summary>Item.FilterGroup of seeds (checked on Paprika Seeds and Old World Fig Seeds).</summary>
    private const int SeedFilterGroup = 20;

    /// <summary>Item.FilterGroup of soils (checked on Grade 1 Shroud Topsoil and Potting Soil). Fertilizers use 22.</summary>
    private const int SoilFilterGroup = 21;

    /// <summary>Item.FilterGroup of fertilizers (Fish Meal). Read from the game data like seeds and soils.</summary>
    private const int FertilizerFilterGroup = 22;

    // Used only when the game data cannot be read
    private static readonly string[] FallbackSoils =
    {
        "Grade 3 Thanalan Topsoil",
        "Grade 3 Shroud Topsoil",
        "Grade 3 La Noscean Topsoil"
    };

    private static readonly string[] FallbackSeeds = { "Jute Seeds" };

    private static readonly Dictionary<string, uint> SeedItemIds = new();
    private static readonly Dictionary<string, uint> SoilItemIds = new();
    private static readonly Dictionary<string, uint> FertilizerItemIds = new();

    public static IReadOnlyList<string> Soils { get; private set; } = FallbackSoils;

    /// <summary>Fertilizers found in the game data (Fish Meal and any other item of that group).</summary>
    public static IReadOnlyList<string> Fertilizers { get; private set; } = new[] { "Fishmeal" };

    public static IReadOnlyList<string> Seeds { get; private set; } = FallbackSeeds;

    /// <summary>The Item row id of a seed shown in the dropdown (used to plant it).</summary>
    public static bool TryGetSeedItemId(string name, out uint itemId) => SeedItemIds.TryGetValue(name, out itemId);

    /// <summary>The Item row id of a soil shown in the dropdown.</summary>
    public static bool TryGetSoilItemId(string name, out uint itemId) => SoilItemIds.TryGetValue(name, out itemId);

    /// <summary>The Item row id of a fertilizer.</summary>
    public static bool TryGetFertilizerItemId(string name, out uint itemId) => FertilizerItemIds.TryGetValue(name, out itemId);

    // Seed item id -> GardeningSeed row, the value the game stores in Value1 of a planted bed
    private static readonly Dictionary<uint, uint> SeedRowsByItem = new();

    /// <summary>The GardeningSeed row (the bed's Value1 once planted) of a seed item.</summary>
    public static bool TryGetSeedRow(uint seedItemId, out uint seedRow) => SeedRowsByItem.TryGetValue(seedItemId, out seedRow);

    /// <summary>The seed's exact catalog name, matched without regard to case.</summary>
    public static string? FindSeed(string name) => Seeds.FirstOrDefault(s => string.Equals(s, name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The soil's exact catalog name, matched without regard to case.</summary>
    public static string? FindSoil(string name) => Soils.FirstOrDefault(s => string.Equals(s, name.Trim(), StringComparison.OrdinalIgnoreCase));

    // English names of the catalog's items (the client ships every language), for the community data keyed by English
    // names: seed times, cross recipes and soil effects. Item id -> English name, and English name -> item id.
    private static readonly Dictionary<uint, string> EnglishNames = new();
    private static readonly Dictionary<string, uint> ItemsByEnglishName = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The English name of a seed, soil or fertilizer (whatever the client language), or null.</summary>
    public static string? EnglishName(uint itemId) => EnglishNames.TryGetValue(itemId, out var name) ? name : null;

    /// <summary>The English name of a catalog item given by its client-language name, or the name itself.</summary>
    public static string ToEnglish(string clientName)
    {
        var id = SeedItemIds.TryGetValue(clientName, out var seed) ? seed
            : SoilItemIds.TryGetValue(clientName, out var soil) ? soil
            : FertilizerItemIds.TryGetValue(clientName, out var fertilizer) ? fertilizer : 0u;
        return id != 0 && EnglishNames.TryGetValue(id, out var english) ? english : clientName;
    }

    /// <summary>The client-language catalog name of an English item name, or null when it is not a catalog item.</summary>
    public static string? FromEnglish(string englishName)
        => ItemsByEnglishName.TryGetValue(englishName.Trim(), out var id) && TryGetName(id, out var name) ? name : null;

    /// <summary>The English name of the seed item planted as this GardeningSeed row (a bed's Value1), or null.</summary>
    public static string? EnglishSeedNameForRow(uint seedRow)
    {
        foreach (var (itemId, row) in SeedRowsByItem)
        {
            if (row == seedRow)
                return EnglishName(itemId);
        }

        return null;
    }

    /// <summary>Name of a seed or soil item id, when it is one of the catalog's items.</summary>
    public static bool TryGetName(uint itemId, out string name)
    {
        foreach (var pair in SeedItemIds.Concat(SoilItemIds).Concat(FertilizerItemIds))
        {
            if (pair.Value == itemId)
            {
                name = pair.Key;
                return true;
            }
        }

        name = string.Empty;
        return false;
    }

    /// <summary>Loads the seed and soil lists from the game data. Safe to call once at startup.</summary>
    public static void Initialize(IDataManager dataManager, IPluginLog log)
    {
        try
        {
            var itemSheet = dataManager.GetExcelSheet<Item>();
            var gardeningSeeds = dataManager.GetExcelSheet<GardeningSeed>();

            var seeds = new Dictionary<string, uint>();
            var seedRows = new Dictionary<uint, uint>();
            var soils = new List<(uint Id, string Name)>();
            var fertilizers = new List<(uint Id, string Name)>();

            foreach (var item in itemSheet)
            {
                if (item.ItemUICategory.RowId != GardeningUiCategory)
                    continue;

                var name = item.Name.ToString();
                if (name.Length == 0)
                    continue;

                if (item.FilterGroup == FertilizerFilterGroup)
                {
                    fertilizers.Add((item.RowId, name));
                }
                else if (item.FilterGroup == SoilFilterGroup)
                {
                    soils.Add((item.RowId, name));
                }
                else if (item.FilterGroup == SeedFilterGroup)
                {
                    // AdditionalData is the GardeningSeed row of the seed. Seeds meant for flower pots are left out
                    // because the dropdown is for garden patches.
                    var seedRowId = item.AdditionalData.RowId;
                    if (seedRowId != 0 && gardeningSeeds.TryGetRow(seedRowId, out var seedRow) && !seedRow.IsPlantPotFlowerSeed)
                    {
                        seeds[name] = item.RowId;
                        seedRows[item.RowId] = seedRowId;
                    }
                }
            }

            if (seeds.Count > 0)
            {
                SeedItemIds.Clear();
                foreach (var pair in seeds)
                    SeedItemIds[pair.Key] = pair.Value;

                SeedRowsByItem.Clear();
                foreach (var pair in seedRows)
                    SeedRowsByItem[pair.Key] = pair.Value;

                Seeds = seeds.Keys.OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToArray();
            }

            if (soils.Count > 0)
            {
                SoilItemIds.Clear();
                foreach (var soil in soils)
                    SoilItemIds[soil.Name] = soil.Id;

                // Item id order keeps the grades together (Grade 1, 2, 3 per region), unlike alphabetical order
                Soils = soils.OrderBy(s => s.Id).Select(s => s.Name).ToArray();
            }

            if (fertilizers.Count > 0)
            {
                FertilizerItemIds.Clear();
                foreach (var fertilizer in fertilizers)
                    FertilizerItemIds[fertilizer.Name] = fertilizer.Id;

                Fertilizers = fertilizers.OrderBy(f => f.Id).Select(f => f.Name).ToArray();
            }

            log.Information($"[Catalog] Loaded {Seeds.Count} seeds, {Soils.Count} soils and {Fertilizers.Count} fertilizer(s) ({string.Join(", ", Fertilizers)}) from the game data.");
            LoadEnglishNames(dataManager, log);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[Catalog] Could not load seeds and soils from the game data, using the fallback lists.");
        }
    }

    /// <summary>
    /// Reads the English names of the catalog's items from the English game data (shipped with every client), so the
    /// community data keyed by English names works on any client language.
    /// </summary>
    private static void LoadEnglishNames(IDataManager dataManager, IPluginLog log)
    {
        try
        {
            var english = dataManager.GetExcelSheet<Item>(Dalamud.Game.ClientLanguage.English);
            EnglishNames.Clear();
            ItemsByEnglishName.Clear();
            foreach (var id in SeedItemIds.Values.Concat(SoilItemIds.Values).Concat(FertilizerItemIds.Values))
            {
                if (!english.TryGetRow(id, out var row))
                    continue;

                var name = row.Name.ExtractText();
                if (name.Length == 0)
                    continue;

                EnglishNames[id] = name;
                ItemsByEnglishName[name] = id;
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[Catalog] Could not read the English item names; community data will only match an English client.");
        }
    }
}
