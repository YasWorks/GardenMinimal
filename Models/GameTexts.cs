using System;
using Dalamud.Game;
using Dalamud.Plugin.Services;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace GardenMinimal.Models;

/// <summary>
/// The texts the automation matches, read from the game data in the client's language, so every client language works
/// without configuration. Rows found with "/garden findtexts" on the English client (sheet # row, column):
///   custom/001/CmnDefHousingGardeningPlant_00151  #2 "Plant Seeds", #3 "Fertilize Crop", #4 "Tend Crop",
///                                                 #5 "Remove Crop", #11 "Are you certain you wish to remove this crop?" (col 1),
///                                                 and "Harvest Crop" (row looked up by its English text)
///   custom/000/CmnDefRetainerCall_00010           #155 "Entrust or withdraw items.", #160 "Quit." (col 1)
///   Addon #98 "Retrieve from Retainer", #773 "Retrieve Quantity", #914 "Select amount to withdraw.", #6417 "Fertilize"
///   LogMessage #4012 "This crop has already been sufficiently fertilized."
///   Warp #131149 col 11 "Leave the estate hall?"
///   Item #7064 "Summoning Bell" (housing bell); EObjName #2002738 = the estate's exit door
///   PlaceName #1145 "Estate Hall (Free Company)", #1160 "Estate Hall (Private)" (matched by row id, see Plugin)
/// A text that cannot be read keeps the English default from the configuration. The values are set in memory at
/// startup; nothing depends on them being saved.
/// </summary>
public static class GameTexts
{
    public const uint FcEstatePlaceName = 1145;
    public const uint PrivateEstatePlaceName = 1160;

    private const string GardeningSheet = "custom/001/CmnDefHousingGardeningPlant_00151";
    private const string RetainerSheet = "custom/000/CmnDefRetainerCall_00010";

    public static void Apply(IDataManager data, Configuration configuration, IPluginLog log)
    {
        var found = 0;
        var missing = 0;

        void Set(string name, string? text, System.Action<string> assign)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                missing++;
                log.Warning($"[Texts] {name}: not found in the game data, keeping the English default.");
                return;
            }

            assign(text.Trim());
            found++;
        }

        Set("Plant menu", Custom(data, GardeningSheet, 2), t => configuration.PlantMenuLabel = t);
        Set("Fertilize menu", Custom(data, GardeningSheet, 3), t => configuration.FertilizeMenuLabel = t);
        Set("Tend menu", Custom(data, GardeningSheet, 4), t => configuration.TendMenuLabel = t);
        Set("Remove menu", Custom(data, GardeningSheet, 5), t => configuration.RemoveMenuLabel = t);
        Set("Remove question", Custom(data, GardeningSheet, 11), t => configuration.RemoveConfirmText = t);

        // Its row is not known yet, so it is looked up by its English text and read from the same row
        Set("Harvest menu", CustomByEnglish(data, GardeningSheet, "Harvest Crop"), t => configuration.HarvestMenuLabel = t);

        Set("Retainer items menu", Custom(data, RetainerSheet, 155), t => configuration.RetainerItemsMenuLabel = t);
        Set("Retainer quit", Custom(data, RetainerSheet, 160), t => configuration.RetainerQuitLabel = t);

        Set("Retrieve all", AddonText(data, 98), t => configuration.RetrieveAllLabel = t);
        Set("Retrieve quantity", AddonText(data, 773), t => configuration.RetrieveQuantityLabel = t);
        Set("Withdraw amount", AddonText(data, 914), t => configuration.WithdrawAmountText = t);
        Set("Fertilize item entry", AddonText(data, 6417), t => configuration.FertilizeContextLabel = t);

        Set("Already fertilized", LogText(data, 4012), t => configuration.FertilizeRefusedText = t);
        Set("Summoning bell", ItemName(data, 7064), t => configuration.SummoningBellName = t);
        Set("House exit", ObjectName(data, 2002738), t => configuration.HouseExitName = t);

        // English keeps the short "Leave the", so the private house's question (whose exact wording is not known yet)
        // also matches; other languages use the full estate hall question
        if (data.Language != ClientLanguage.English)
            Set("Leave question", Raw(data, "Warp", 131149, 11), t => configuration.LeaveHouseQuestionStart = t);

        log.Information($"[Texts] Client language {data.Language}: {found} automation texts read from the game data" +
                        (missing > 0 ? $", {missing} kept in English." : "."));
    }

    private static string? Custom(IDataManager data, string sheet, uint row) => Raw(data, sheet, row, 1);

    /// <summary>The client-language text of the row whose English text (column 1) is <paramref name="english"/>.</summary>
    private static string? CustomByEnglish(IDataManager data, string sheet, string english)
    {
        try
        {
            var englishRows = data.Excel.GetSheet<RawRow>(Lumina.Data.Language.English, sheet);
            foreach (var row in englishRows)
            {
                if (string.Equals(row.ReadStringColumn(1).ExtractText().Trim(), english, StringComparison.OrdinalIgnoreCase))
                    return Custom(data, sheet, row.RowId);
            }
        }
        catch (Exception)
        {
            // Falls through to the English default
        }

        return null;
    }

    private static string? Raw(IDataManager data, string sheet, uint row, int column)
    {
        try
        {
            var rows = data.Excel.GetSheet<RawRow>(name: sheet);
            return rows.TryGetRow(row, out var raw) ? raw.ReadStringColumn(column).ExtractText() : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? AddonText(IDataManager data, uint row)
        => Try(() => data.GetExcelSheet<Addon>().TryGetRow(row, out var addon) ? addon.Text.ExtractText() : null);

    private static string? LogText(IDataManager data, uint row)
        => Try(() => data.GetExcelSheet<LogMessage>().TryGetRow(row, out var message) ? message.Text.ExtractText() : null);

    private static string? ItemName(IDataManager data, uint row)
        => Try(() => data.GetExcelSheet<Item>().TryGetRow(row, out var item) ? item.Name.ExtractText() : null);

    private static string? ObjectName(IDataManager data, uint row)
        => Try(() => data.GetExcelSheet<EObjName>().TryGetRow(row, out var name) ? name.Singular.ExtractText() : null);

    private static string? Try(Func<string?> read)
    {
        try
        {
            return read();
        }
        catch (Exception)
        {
            return null;
        }
    }
}
