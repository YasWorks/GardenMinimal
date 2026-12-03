using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using Lumina.Data.Structs.Excel;
using Lumina.Excel;

namespace GardenMinimal.Services;

/// <summary>
/// Diagnostic for "/garden findtexts": finds where the game data keeps every English text the automation matches
/// ("Tend Crop", "Retrieve Quantity", "Leave the estate hall?"...), as sheet / row / column. Those row references
/// are language independent, so GameTexts can read the same rows in the client's language instead of
/// hard-coded English. Runs in the background (it reads every text sheet) and only writes to the log. Read-only.
/// </summary>
public static class TextFinder
{
    private const int MaxHitsPerText = 12;

    /// <summary>The texts to find. Exact = the whole cell must match; otherwise the cell only has to contain it.</summary>
    private static readonly (string Text, bool Exact)[] Targets =
    {
        ("Tend Crop", true), ("Fertilize Crop", true), ("Remove Crop", true), ("Plant Seeds", true), ("Quit", true),
        ("Fertilize", true), ("Retrieve from Retainer", true), ("Retrieve Quantity", true), ("Quit.", true),
        ("Summoning Bell", true), ("Exit", true), ("Entrance", true),
        ("Estate Hall (Free Company)", true), ("Estate Hall (Private)", true),
        ("Entrust or withdraw items", false), ("Leave the estate hall", false), ("Enter the estate hall", false),
        ("Prepare the bed with", false), ("wish to remove this crop", false), ("sufficiently fertilized", false),
        ("Select amount to withdraw", false), ("Select fertilizer to apply", false), ("There is nothing in this bed", false),
        ("This crop is doing well", false), (" Bed, ", false)
    };

    private static bool running;

    public static void Run(IDataManager data, IPluginLog log)
    {
        if (running)
        {
            log.Information("[Texts] Already searching, wait for it to finish.");
            return;
        }

        running = true;
        log.Information("[Texts] Searching every text sheet of the game data. This takes a while; results follow.");
        Task.Run(() =>
        {
            try
            {
                Search(data, log);
            }
            catch (Exception ex)
            {
                log.Error(ex, "[Texts] The search failed.");
            }
            finally
            {
                running = false;
            }
        });
    }

    private static void Search(IDataManager data, IPluginLog log)
    {
        var hits = Targets.ToDictionary(t => t.Text, _ => new List<string>());
        var sheets = 0;

        foreach (var name in data.Excel.SheetNames.OrderBy(n => n, StringComparer.Ordinal))
        {
            ExcelSheet<RawRow> sheet;
            try
            {
                sheet = data.Excel.GetSheet<RawRow>(name: name);
            }
            catch (Exception)
            {
                continue; // sub-row sheets and sheets without a language variant are skipped
            }

            var stringColumns = sheet.Columns
                .Select((column, index) => (column, index))
                .Where(c => c.column.Type == ExcelColumnDataType.String)
                .Select(c => c.index)
                .ToList();
            if (stringColumns.Count == 0)
                continue;

            sheets++;
            foreach (var row in sheet)
            {
                foreach (var column in stringColumns)
                {
                    string text;
                    try
                    {
                        text = row.ReadStringColumn(column).ExtractText();
                    }
                    catch (Exception)
                    {
                        continue;
                    }

                    if (text.Length == 0)
                        continue;

                    foreach (var (target, exact) in Targets)
                    {
                        var list = hits[target];
                        if (list.Count >= MaxHitsPerText)
                            continue;

                        var match = exact
                            ? string.Equals(text.Trim(), target, StringComparison.Ordinal)
                            : text.Contains(target, StringComparison.Ordinal);
                        if (match)
                            list.Add($"{name}#{row.RowId} col {column}: \"{Shorten(text)}\"");
                    }
                }
            }
        }

        log.Information($"[Texts] Searched {sheets} sheets.");
        foreach (var (target, _) in Targets)
        {
            var list = hits[target];
            log.Information(list.Count == 0
                ? $"[Texts] \"{target}\": not found"
                : $"[Texts] \"{target}\": {string.Join(" | ", list)}");
        }

        log.Information("[Texts] Done.");
    }

    private static string Shorten(string text)
    {
        var single = text.Replace('\n', ' ').Replace('\r', ' ');
        return single.Length > 90 ? single[..90] + "..." : single;
    }
}
