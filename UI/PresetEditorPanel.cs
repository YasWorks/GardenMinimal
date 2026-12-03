using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using GardenMinimal.Models;

namespace GardenMinimal.UI;

/// <summary>
/// The "Presets" tab of the main window. On the left, the list of presets. On the right, the editor: the name with
/// duplicate and delete buttons (delete needs Shift or Ctrl), the type (crossbreeding or same seed), the goal seed with
/// a quick A/B fill from a cross recipe, and the 8 beds in the patch's ring order (1 2 3 / 8 - 4 / 7 6 5).
/// Changes are saved as they are made.
/// </summary>
public sealed class PresetEditorPanel
{
    private static readonly int[] RingOrder = { 0, 1, 2, 7, -1, 3, 6, 5, 4 };
    private static readonly Regex DefaultName = new(@"^New preset( \d+)?$", RegexOptions.CultureInvariant);

    /// <summary>Width of a bed cell. The ring keeps this size whatever the window width.</summary>
    private const float CellWidth = 150f;

    private readonly Configuration configuration;
    private int selected = -1;
    private string nameDraft = string.Empty;
    private string soilForAll = string.Empty;
    private string fillA = string.Empty;
    private string fillB = string.Empty;

    public PresetEditorPanel(Configuration configuration)
    {
        this.configuration = configuration;
    }

    /// <summary>Selects the preset with this name, or the first preset made for the goal.</summary>
    public void Open(string presetName, string goal = "")
    {
        var index = configuration.Presets.FindIndex(p => p.Name == presetName);
        if (index < 0 && goal.Length > 0)
            index = configuration.Presets.FindIndex(p => string.Equals(p.EffectiveGoal(), goal, StringComparison.OrdinalIgnoreCase));

        if (index >= 0 || selected < 0 || selected >= configuration.Presets.Count)
            Select(index >= 0 ? index : configuration.Presets.Count > 0 ? 0 : -1);
    }

    public void Draw()
    {
        // Both panels are bordered and scroll on their own
        var scale = ImGuiHelpers.GlobalScale;
        try
        {
            if (GardenWidgets.BeginScrollArea("PresetList", new Vector2(200f * scale, 0), true, ThemeManager.Card))
                DrawList();
        }
        finally
        {
            GardenWidgets.EndScrollArea();
        }

        ImGui.SameLine();
        try
        {
            if (!GardenWidgets.BeginScrollArea("PresetEditor", Vector2.Zero, true, ThemeManager.Card))
                return;

            if (selected < 0 || selected >= configuration.Presets.Count)
            {
                ImGui.TextDisabled("Create a preset, or pick one on the left.");
                return;
            }

            DrawEditor(configuration.Presets[selected]);
        }
        finally
        {
            GardenWidgets.EndScrollArea();
        }
    }

    private void DrawList()
    {
        if (ImGui.Button("New preset", new Vector2(-1, 0)))
        {
            configuration.Presets.Add(new PlantingPreset { Name = UniqueName("New preset") });
            configuration.Save();
            Select(configuration.Presets.Count - 1);
        }

        ImGui.Spacing();

        // Names only, one full-width row each (like Glamourer's design list); actions live in the editor's header
        // ImGui draws a Selectable's highlight square, so its own colors are made transparent and a rounded
        // highlight is drawn behind each row instead: filled when selected, lighter on hover.
        var rowHeight = ImGui.GetFrameHeight();
        var rounding = ImGui.GetStyle().FrameRounding;
        var drawList = ImGui.GetWindowDrawList();
        ImGui.PushStyleVar(ImGuiStyleVar.SelectableTextAlign, new Vector2(0.06f, 0.5f));
        ImGui.PushStyleColor(ImGuiCol.Header, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.HeaderActive, Vector4.Zero);
        try
        {
            for (var i = 0; i < configuration.Presets.Count; i++)
            {
                using var id = ImRaii.PushId(i);
                var min = ImGui.GetCursorScreenPos();
                var max = min + new Vector2(ImGui.GetContentRegionAvail().X, rowHeight);
                var isSelected = i == selected;
                var hovered = ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(min, max);

                if (isSelected)
                    drawList.AddRectFilled(min, max, ImGui.GetColorU32(ThemeManager.SecondaryContainer), rounding);
                else if (hovered)
                    drawList.AddRectFilled(min, max, ImGui.GetColorU32(ThemeManager.WithAlpha(ThemeManager.Text, 0.07f)), rounding);

                ImGui.PushStyleColor(ImGuiCol.Text, isSelected ? ThemeManager.Primary : ThemeManager.Text);
                if (ImGui.Selectable($"{configuration.Presets[i].Name}##row", isSelected, ImGuiSelectableFlags.None, max - min))
                    Select(i);
                ImGui.PopStyleColor();
            }
        }
        finally
        {
            ImGui.PopStyleColor(3);
            ImGui.PopStyleVar();
        }
    }

    private static readonly string[] KindLabels = { "Crossbreeding", "Same seed" };

    /// <summary>Width of the labels on the left of each section row, so the controls line up.</summary>
    private static float LabelWidth() => 62f * ImGuiHelpers.GlobalScale;

    private void DrawEditor(PlantingPreset preset)
    {
        if (!DrawHeader(preset))
            return;

        ImGui.Spacing();
        DrawKind(preset);
        ImGui.Spacing();

        if (preset.SameSeed)
        {
            // One seed everywhere, but each bed can still take its own soil in the ring
            DrawSameSeed(preset);
            ImGui.Spacing();
            DrawBeds(preset);
            return;
        }

        DrawGoal(preset);
        ImGui.Spacing();
        DrawTools(preset);
        ImGui.Spacing();
        DrawBeds(preset);
    }

    /// <summary>Duplicate and delete on the left, then the name across the rest of the row.</summary>
    /// <returns>False when the preset was duplicated or deleted, so the rest must not be drawn this frame.</returns>
    private bool DrawHeader(PlantingPreset preset)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var open = GardenWidgets.BeginSection("Header");
        try
        {
            if (!open)
                return true;

            if (GardenWidgets.IconButton("Duplicate", FontAwesomeIcon.Copy, ThemeManager.Text, "Duplicate: a new preset with the same beds."))
            {
                Duplicate(selected);
                return false;
            }

            ImGui.SameLine(0, 4f * scale);
            var unlocked = GardenWidgets.DestructiveModifierHeld();
            var delete = GardenWidgets.IconButton("Delete", FontAwesomeIcon.Trash,
                unlocked ? ThemeManager.Wilted : ThemeManager.Empty,
                unlocked ? "Click to delete this preset." : "Delete: hold Shift or Ctrl and click.",
                unlocked, ThemeManager.Wilted);
            if (delete && unlocked)
            {
                Delete(selected);
                return false;
            }

            // The name: applied when the field loses focus, so patches using the preset follow the rename
            ImGui.SameLine(0, 8f * scale);
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##name", "Preset name", ref nameDraft, 48);
            if (ImGui.IsItemDeactivatedAfterEdit())
                Rename(preset, nameDraft);

            return true;
        }
        finally
        {
            GardenWidgets.EndFrame();
        }
    }

    /// <summary>Crossbreeding (a layout of two or more seeds, with a goal) or same seed (bulk growing).</summary>
    private void DrawKind(PlantingPreset preset)
    {
        var open = GardenWidgets.BeginSection("Kind");
        try
        {
            if (!open)
                return;

            GardenWidgets.RowLabel("Type", LabelWidth());
            // A switch with both options inside one capsule, so it is clear that one of the two is picked
            var kind = preset.SameSeed ? 1 : 0;
            var width = MathF.Min(ImGui.GetContentRegionAvail().X, 300f * ImGuiHelpers.GlobalScale);
            if (!GardenWidgets.SegmentedToggle("KindToggle", KindLabels, ref kind, width))
                return;

            // Switching only changes which layout is active. Each type keeps its own beds (and crossbreeding its goal),
            // so a click by mistake loses nothing: switching back shows everything as it was.
            preset.SameSeed = kind == 1;

            // The first time same seed is opened, start it from the crossbreeding layout's first seed and soil
            if (preset.SameSeed && preset.SameSeedBeds.All(b => b == null))
            {
                var first = preset.Beds.FirstOrDefault(b => b != null && b.Seed.Length > 0);
                if (first != null)
                    SetAllBeds(preset, first.Seed, first.Soil);
            }

            configuration.Save();
        }
        finally
        {
            GardenWidgets.EndFrame();
        }
    }

    /// <summary>Same seed: one seed and one soil, applied to all 8 beds.</summary>
    private void DrawSameSeed(PlantingPreset preset)
    {
        var open = GardenWidgets.BeginSection("SameSeed");
        try
        {
            if (!open)
                return;

            var seed = preset.SameSeedBeds.FirstOrDefault(b => b != null && b.Seed.Length > 0)?.Seed ?? string.Empty;
            var soils = preset.SameSeedBeds.Select(b => b?.Soil ?? string.Empty).Distinct().ToList();
            var commonSoil = soils.Count == 1 ? soils[0] : string.Empty;

            // The seed goes to all 8 beds; each bed keeps its own soil
            GardenWidgets.RowLabel("Seed", LabelWidth());
            if (GardenWidgets.ItemCombo("##sameSeed", seed, GardenCatalog.Seeds, ImGui.GetContentRegionAvail().X, "Choose a seed...", false, out var newSeed))
            {
                for (var i = 0; i < GardenPatchModel.SlotCount; i++)
                    preset.SameSeedBeds[i] = new BedPlan { Seed = newSeed, Soil = preset.SameSeedBeds[i]?.Soil ?? soilForAll };

                configuration.Save();
            }

            // A soil chosen here goes to every bed; the ring below changes single beds
            GardenWidgets.RowLabel("Soil", LabelWidth());
            if (GardenWidgets.ItemCombo("##sameSoil", commonSoil, GardenCatalog.Soils, ImGui.GetContentRegionAvail().X,
                    soils.Count > 1 ? "(different per bed)" : "Choose a soil...", false, out var newSoil))
            {
                SetAllBeds(preset, seed, newSoil);
                configuration.Save();
            }

            ImGui.TextDisabled(seed.Length == 0
                ? "Choose the seed for all 8 beds."
                : soils.Count > 1
                    ? $"All 8 beds get {seed}; their soils differ (see the ring)."
                    : $"All 8 beds get {seed}. Change a bed's soil in the ring if needed.");
        }
        finally
        {
            GardenWidgets.EndFrame();
        }
    }

    private static void SetAllBeds(PlantingPreset preset, string seed, string soil)
    {
        for (var i = 0; i < GardenPatchModel.SlotCount; i++)
            preset.SameSeedBeds[i] = seed.Length == 0 && soil.Length == 0 ? null : new BedPlan { Seed = seed, Soil = soil };
    }

    /// <summary>The goal seed, and (once chosen) a quick A/B fill from one of its parent pairs.</summary>
    private void DrawGoal(PlantingPreset preset)
    {
        var open = GardenWidgets.BeginSection("Goal");
        try
        {
            if (!open)
                return;

            GardenWidgets.RowLabel("Goal", LabelWidth());
            if (GardenWidgets.ItemCombo("##goal", preset.Goal, CrossbreedData.Results, ImGui.GetContentRegionAvail().X, "(none)", true, out var goal))
                SetGoal(preset, goal);

            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("The seed this layout is meant to obtain. Limits the seed choices to parents that can give it.");

            if (preset.Goal.Length > 0)
                DrawRecipeFill(preset);
        }
        finally
        {
            GardenWidgets.EndFrame();
        }
    }

    /// <summary>Choosing a goal names a preset that still has its default name after the goal seed.</summary>
    private void SetGoal(PlantingPreset preset, string goal)
    {
        preset.Goal = goal;
        fillA = string.Empty;
        fillB = string.Empty;
        if (goal.Length > 0 && (preset.Name.Trim().Length == 0 || DefaultName.IsMatch(preset.Name)))
            Rename(preset, ShortName(goal));

        configuration.Save();
    }

    /// <summary>Quick fill: a parent pair for the goal, alternated around the ring (A in 1,3,5,7 and B in 2,4,6,8).</summary>
    private void DrawRecipeFill(PlantingPreset preset)
    {
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        GardenWidgets.RowLabel("Parents", LabelWidth());
        var fillWidth = ImGui.CalcTextSize("Fill A/B").X + (ImGui.GetStyle().FramePadding.X * 2);
        var width = (ImGui.GetContentRegionAvail().X - fillWidth - (spacing * 2)) / 2f;
        GardenWidgets.ItemCombo("##fillA", fillA, SeedsAmong(CrossbreedData.ParentsOf(preset.Goal)), width, "Parent A...", false, out var a);
        if (a != fillA)
        {
            fillA = a;
            if (!CrossbreedData.PartnersOf(preset.Goal, fillA).Contains(fillB, StringComparer.OrdinalIgnoreCase))
                fillB = string.Empty;
        }

        ImGui.SameLine();
        var bOptions = fillA.Length > 0 ? SeedsAmong(CrossbreedData.PartnersOf(preset.Goal, fillA)) : Array.Empty<string>();
        ImGui.BeginDisabled(fillA.Length == 0);
        GardenWidgets.ItemCombo("##fillB", fillB, bOptions, width, "Parent B...", false, out fillB);
        ImGui.EndDisabled();

        ImGui.SameLine();
        ImGui.BeginDisabled(fillA.Length == 0 || fillB.Length == 0);
        if (ImGui.Button("Fill A/B"))
        {
            for (var i = 0; i < GardenPatchModel.SlotCount; i++)
            {
                var soil = preset.Beds[i]?.Soil is { Length: > 0 } existing ? existing : soilForAll;
                preset.Beds[i] = new BedPlan { Seed = i % 2 == 0 ? fillA : fillB, Soil = soil };
            }

            configuration.Save();
        }

        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Puts parent A in beds 1, 3, 5, 7 and parent B in beds 2, 4, 6, 8, keeping each bed's soil.");
    }

    /// <summary>Soil for every bed, and clearing the layout.</summary>
    private void DrawTools(PlantingPreset preset)
    {
        var open = GardenWidgets.BeginSection("Tools");
        try
        {
            if (open)
                DrawToolsRow(preset);
        }
        finally
        {
            GardenWidgets.EndFrame();
        }
    }

    private void DrawToolsRow(PlantingPreset preset)
    {
        var style = ImGui.GetStyle();
        GardenWidgets.RowLabel("Soil", LabelWidth());
        var buttons = ImGui.CalcTextSize("Apply soil").X + ImGui.CalcTextSize("Clear beds").X + (style.FramePadding.X * 4) + (style.ItemSpacing.X * 2);
        GardenWidgets.ItemCombo("##soilForAll", soilForAll, GardenCatalog.Soils, ImGui.GetContentRegionAvail().X - buttons,
            "Soil for every bed...", false, out soilForAll);
        ImGui.SameLine();
        ImGui.BeginDisabled(soilForAll.Length == 0);
        if (ImGui.Button("Apply soil"))
        {
            for (var i = 0; i < preset.Beds.Count; i++)
            {
                if (preset.Beds[i] != null)
                    preset.Beds[i]!.Soil = soilForAll;
            }

            configuration.Save();
        }

        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Sets this soil on every bed that has a seed.");

        ImGui.SameLine();
        var unlocked = GardenWidgets.DestructiveModifierHeld();
        ImGui.PushStyleColor(ImGuiCol.Text, unlocked ? ThemeManager.Wilted : ThemeManager.TextMuted);
        if (ImGui.Button("Clear beds") && unlocked)
        {
            preset.ClearActiveBeds();
            configuration.Save();
        }

        ImGui.PopStyleColor();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Hold Shift or Ctrl and click to empty every bed of this preset.");
    }

    /// <summary>The ring of beds inside a rounded frame, kept on the left at a fixed size.</summary>
    private void DrawBeds(PlantingPreset preset)
    {
        while (preset.GetActiveBeds().Count < GardenPatchModel.SlotCount)
            preset.GetActiveBeds().Add(null);

        var scale = ImGuiHelpers.GlobalScale;
        var tableWidth = MathF.Min(ImGui.GetContentRegionAvail().X - (ImGui.GetStyle().WindowPadding.X * 2), CellWidth * 3 * scale);
        var open = GardenWidgets.BeginFrame("BedsFrame", tableWidth);
        try
        {
            if (!open || !ImGui.BeginTable("Beds", 3, ImGuiTableFlags.SizingStretchSame, new Vector2(tableWidth, 0)))
                return;

            try
            {
                var seedOptions = preset.EffectiveGoal().Length > 0 ? SeedsAmong(CrossbreedData.ParentsOf(preset.EffectiveGoal())) : GardenCatalog.Seeds;
                for (var position = 0; position < 9; position++)
                {
                    ImGui.TableNextColumn();
                    using var id = ImRaii.PushId(position);

                    var slot = RingOrder[position];
                    if (slot < 0)
                        DrawCenter(preset);
                    else
                        DrawBed(preset, slot, seedOptions);
                }
            }
            finally
            {
                ImGui.EndTable();
            }
        }
        finally
        {
            GardenWidgets.EndFrame();
        }
    }

    private static float CellHeight() => (ImGui.GetFrameHeightWithSpacing() * 3) + (10f * ImGuiHelpers.GlobalScale);

    private void DrawBed(PlantingPreset preset, int slot, IReadOnlyList<string> seedOptions)
    {
        var bed = preset.GetActiveBeds()[slot];
        ImGui.PushStyleColor(ImGuiCol.ChildBg, ThemeManager.Cell);
        using var cell = ImRaii.Child("Bed", new Vector2(0, CellHeight()), true, ImGuiWindowFlags.NoScrollbar);
        ImGui.PopStyleColor();
        if (!cell.Success)
            return;

        var width = ImGui.GetContentRegionAvail().X;
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(bed == null || bed.Seed.Length == 0 ? ThemeManager.Empty : ThemeManager.Primary, $"Bed {slot + 1}");

        // In a same-seed preset the seed is set for all beds above, so here it is shown but locked
        ImGui.BeginDisabled(preset.SameSeed);
        var seedChanged = GardenWidgets.ItemCombo("##seed", bed?.Seed ?? string.Empty, seedOptions, width, "(leave as is)", true, out var seed);
        ImGui.EndDisabled();
        if (seedChanged)
        {
            if (seed.Length == 0)
            {
                preset.GetActiveBeds()[slot] = null;
            }
            else
            {
                preset.GetActiveBeds()[slot] ??= new BedPlan { Soil = soilForAll };
                preset.GetActiveBeds()[slot]!.Seed = seed;
            }

            configuration.Save();
        }

        ImGui.BeginDisabled(preset.GetActiveBeds()[slot] == null);
        if (GardenWidgets.ItemCombo("##soil", preset.GetActiveBeds()[slot]?.Soil ?? string.Empty, GardenCatalog.Soils, width, "Soil...", false, out var soil)
            && preset.GetActiveBeds()[slot] != null)
        {
            preset.GetActiveBeds()[slot]!.Soil = soil;
            configuration.Save();
        }

        ImGui.EndDisabled();
    }

    /// <summary>The middle of the ring: the goal and what this preset uses in total.</summary>
    private static void DrawCenter(PlantingPreset preset)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
        using var cell = ImRaii.Child("Center", new Vector2(0, CellHeight()), false, ImGuiWindowFlags.NoScrollbar);
        ImGui.PopStyleColor();
        if (!cell.Success)
            return;

        if (preset.EffectiveGoal().Length > 0)
            ImGui.TextColored(ThemeManager.Primary, $"→ {ShortName(preset.EffectiveGoal())}");

        var groups = preset.GetActiveBeds().Where(b => b != null && b.Seed.Length > 0)
            .GroupBy(b => b!.Seed)
            .Select(g => $"{g.Count()}x {ShortName(g.Key)}")
            .ToList();

        if (groups.Count == 0)
            ImGui.TextDisabled("No seeds yet");

        foreach (var line in groups)
            ImGui.TextDisabled(line);
    }

    private void Select(int index)
    {
        selected = index;
        nameDraft = index >= 0 && index < configuration.Presets.Count ? configuration.Presets[index].Name : string.Empty;
        fillA = string.Empty;
        fillB = string.Empty;
    }

    private void Duplicate(int index)
    {
        var copy = configuration.Presets[index].Clone();
        copy.Name = UniqueName(copy.Name + " copy");
        configuration.Presets.Insert(index + 1, copy);
        configuration.Save();
        Select(index + 1);
    }

    private void Delete(int index)
    {
        var name = configuration.Presets[index].Name;
        foreach (var settings in configuration.PatchPlanting.Values)
        {
            if (settings.PresetName == name)
                settings.PresetName = string.Empty;
        }

        configuration.Presets.RemoveAt(index);
        configuration.Save();

        if (selected == index)
            Select(Math.Min(index, configuration.Presets.Count - 1));
        else if (selected > index)
            Select(selected - 1);
    }

    private void Rename(PlantingPreset preset, string newName)
    {
        newName = newName.Trim();
        if (newName.Length == 0 || newName == preset.Name)
        {
            nameDraft = preset.Name;
            return;
        }

        if (configuration.Presets.Any(p => p != preset && p.Name == newName))
            newName = UniqueName(newName);

        // Patches that use this preset keep using it under the new name
        foreach (var settings in configuration.PatchPlanting.Values)
        {
            if (settings.PresetName == preset.Name)
                settings.PresetName = newName;
        }

        preset.Name = newName;
        nameDraft = newName;
        configuration.Save();
    }

    private string UniqueName(string baseName)
    {
        var name = baseName;
        var n = 2;
        while (configuration.Presets.Any(p => p.Name == name))
            name = $"{baseName} {n++}";

        return name;
    }

    private static string ShortName(string seed)
        => seed.Replace(" Seeds", string.Empty).Replace(" Kernels", string.Empty).Replace(" Pits", string.Empty).Trim();

    /// <summary>The catalog's seed names that are in the given list, in catalog order.</summary>
    private static IReadOnlyList<string> SeedsAmong(IReadOnlyList<string> names)
    {
        var set = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        return GardenCatalog.Seeds.Where(set.Contains).ToList();
    }
}
