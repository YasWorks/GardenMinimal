using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace GardenMinimal.Services;

/// <summary>
/// Diagnostic for "/garden sheets": logs what the game data exposes about gardening, so that the seed and soil
/// catalog and the Value1 -> crop mapping can be built from real column layouts instead of guesses.
///
/// Part 1 groups every seed/soil/fertilizer-looking item by its ItemUICategory and ItemSearchCategory ids.
/// Those ids are language independent, so they can later replace name matching.
/// Part 2 prints every row of the requested sheets (default: GardeningSeed) using reflection, so it works
/// whatever columns the installed Lumina.Excel version defines and reports plainly when a sheet does not exist.
/// Item names in the output follow the game client language; the keyword filter in part 1 assumes English.
/// </summary>
public static class GardenSheetProbe
{
    private const int MaxRows = 300;
    private const int MaxListItems = 8;
    private static readonly string[] Keywords = { "Seeds", "Topsoil", "Soil", "Fertilizer", "Fertiliser", "Potting" };
    private const uint GardeningUiCategory = 82;

    public static void Run(IDataManager data, IPluginLog log, string argument)
    {
        var names = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (names.Length == 0)
            names = new[] { "GardeningSeed" };

        log.Information("[Sheets] --- gardening data probe ---");
        Safe(log, "item categories", () => LogItemCategories(data, log));
        Safe(log, "gardening items", () => LogGardeningItems(data, log));

        foreach (var name in names)
            Safe(log, name, () => LogSheet(data, log, name));

        log.Information("[Sheets] --- end ---");
    }

    /// <summary>Logs every column of the given Item rows ("/garden item 7715 7761"), to compare seeds, soils and fertilizers.</summary>
    public static void LogItems(IDataManager data, IPluginLog log, string argument)
    {
        var sheet = data.GetExcelSheet<Item>();
        var items = new ItemNameResolver(data);

        foreach (var token in argument.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!uint.TryParse(token, out var id) || !sheet.TryGetRow(id, out var row))
            {
                log.Information($"[Sheets] item {token}: not found.");
                continue;
            }

            object boxed = row;
            var type = boxed.GetType();
            var parts = new List<string>();
            foreach (var p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!p.CanRead || p.GetIndexParameters().Length != 0 || p.DeclaringType != type
                    || p.Name is "ExcelPage" or "RowOffset")
                    continue;

                try
                {
                    parts.Add($"{p.Name}={Format(p.GetValue(boxed), items)}");
                }
                catch (Exception)
                {
                    parts.Add($"{p.Name}=<error>");
                }
            }

            log.Information($"[Sheets] item {id}: {string.Join(" ", parts)}");
        }
    }

    private static void Safe(IPluginLog log, string what, System.Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            log.Warning(ex, $"[Sheets] {what} failed.");
        }
    }

    private static void LogItemCategories(IDataManager data, IPluginLog log)
    {
        var sheet = data.GetExcelSheet<Item>();
        var groups = new Dictionary<(uint Ui, uint Search), (int Count, string? Sample)>();

        foreach (var item in sheet)
        {
            var name = item.Name.ToString();
            if (name.Length == 0 || !Keywords.Any(k => name.Contains(k, StringComparison.Ordinal)))
                continue;

            var key = (item.ItemUICategory.RowId, item.ItemSearchCategory.RowId);
            groups.TryGetValue(key, out var group);
            groups[key] = (group.Count + 1, group.Sample ?? name);
        }

        // Everything outside the seed category, so soils and fertilizers can be identified
        foreach (var item in sheet)
        {
            var name = item.Name.ToString();
            if (name.Length == 0 || item.ItemUICategory.RowId == GardeningUiCategory
                || !Keywords.Any(k => name.Contains(k, StringComparison.Ordinal)))
                continue;

            log.Information(
                $"[Sheets] candidate item id={item.RowId} uiCategory={item.ItemUICategory.RowId} " +
                $"searchCategory={item.ItemSearchCategory.RowId} '{name}'");
        }

        foreach (var entry in groups.OrderByDescending(g => g.Value.Count))
        {
            log.Information(
                $"[Sheets] items with seed/soil keywords: uiCategory={entry.Key.Ui} searchCategory={entry.Key.Search} " +
                $"count={entry.Value.Count} e.g. '{entry.Value.Sample}'");
        }
    }

    /// <summary>
    /// Lists every item of the "Gardening" category (seeds, soils, fertilizers) with its ItemAction and AdditionalData,
    /// to find out how the game links a seed or soil item to its gardening data.
    /// </summary>
    private static void LogGardeningItems(IDataManager data, IPluginLog log)
    {
        var sheet = data.GetExcelSheet<Item>();
        var items = new ItemNameResolver(data);
        var additional = typeof(Item).GetProperty("AdditionalData");
        var count = 0;

        foreach (var item in sheet)
        {
            if (item.ItemUICategory.RowId != GardeningUiCategory)
                continue;

            if (count++ >= MaxRows)
            {
                log.Information($"[Sheets] gardening items: stopped after {MaxRows}.");
                break;
            }

            var action = item.ItemAction;
            var actionText = $"ItemAction#{action.RowId}";
            if (action.RowId != 0)
            {
                // Read through reflection so the exact ItemAction layout of this Lumina version does not matter
                var value = action.GetType().GetProperty("ValueNullable")?.GetValue(action);
                if (value != null)
                {
                    var valueType = value.GetType();
                    var parts = valueType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                        .Where(p => p.CanRead && p.GetIndexParameters().Length == 0 && p.DeclaringType == valueType
                                    && p.Name is not ("ExcelPage" or "RowOffset" or "RowId"))
                        .Select(p => $"{p.Name}={Format(p.GetValue(value), items)}");
                    actionText += " " + string.Join(" ", parts);
                }
            }

            var extra = additional != null ? Format(additional.GetValue(item), items) : "n/a";
            log.Information(
                $"[Sheets] gardening item id={item.RowId} search={item.ItemSearchCategory.RowId} " +
                $"'{item.Name}' {actionText} additionalData={extra}");
        }

        log.Information($"[Sheets] gardening items: {Math.Min(count, MaxRows)} listed.");
    }

    private static void LogSheet(IDataManager data, IPluginLog log, string sheetName)
    {
        var rowType = typeof(Item).Assembly.GetType($"Lumina.Excel.Sheets.{sheetName}");
        if (rowType == null)
        {
            log.Information($"[Sheets] {sheetName}: no such sheet type in this Lumina.Excel version.");
            return;
        }

        var method = typeof(IDataManager).GetMethods()
            .FirstOrDefault(m => m.Name == "GetExcelSheet" && m.IsGenericMethodDefinition && m.GetParameters().Length == 2);
        if (method == null)
        {
            log.Information("[Sheets] IDataManager.GetExcelSheet<T>(language, name) was not found.");
            return;
        }

        // Both parameters are optional, so null selects the client language and the default sheet name
        var sheet = method.MakeGenericMethod(rowType).Invoke(data, new object?[] { null, null });
        if (sheet is not IEnumerable rows)
        {
            log.Information($"[Sheets] {sheetName}: the sheet could not be enumerated.");
            return;
        }

        var props = rowType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.GetIndexParameters().Length == 0 && p.DeclaringType == rowType)
            .ToArray();
        log.Information($"[Sheets] {sheetName} columns: {string.Join(", ", props.Select(p => $"{p.Name}:{p.PropertyType.Name}"))}");

        var items = new ItemNameResolver(data);
        var count = 0;
        foreach (var row in rows)
        {
            if (count++ >= MaxRows)
            {
                log.Information($"[Sheets] {sheetName}: stopped after {MaxRows} rows.");
                break;
            }

            try
            {
                var parts = props.Select(p => $"{p.Name}={Format(p.GetValue(row), items)}");
                log.Information($"[Sheets] {sheetName} {string.Join(" ", parts)}");
            }
            catch (Exception ex)
            {
                log.Warning(ex, $"[Sheets] {sheetName}: row {count} could not be read.");
            }
        }

        log.Information($"[Sheets] {sheetName}: {Math.Min(count, MaxRows)} rows printed.");
    }

    private static string Format(object? value, ItemNameResolver items)
    {
        if (value == null)
            return "null";

        if (value is string text)
            return $"'{text}'";

        var type = value.GetType();

        // Strings from the game data enumerate as byte arrays, so they are printed as text instead
        if (type.Name == "ReadOnlySeString")
            return $"'{value}'";

        if (type.Name.StartsWith("RowRef", StringComparison.Ordinal))
        {
            var id = type.GetProperty("RowId")?.GetValue(value);
            var target = type.IsGenericType ? type.GetGenericArguments()[0] : null;
            var result = $"{target?.Name ?? "Row"}#{id}";
            if (target == typeof(Item) && id is uint itemId && itemId != 0)
                result += $" '{items.Resolve(itemId)}'";

            return result;
        }

        if (value is IEnumerable list)
        {
            var shown = new List<string>();
            var total = 0;
            foreach (var element in list)
            {
                total++;
                if (shown.Count < MaxListItems)
                    shown.Add(Format(element, items));
            }

            return $"[{string.Join(", ", shown)}{(total > shown.Count ? $", +{total - shown.Count} more" : string.Empty)}]";
        }

        return value.ToString() ?? "null";
    }
}
