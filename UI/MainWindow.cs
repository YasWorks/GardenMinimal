using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using GardenMinimal.Models;
using GardenMinimal.Services;

namespace GardenMinimal.UI;

public class MainWindow : Window, IDisposable
{
    private const string NavmeshWarning =
        "vnavmesh not detected: walk directly to the crops to interact.";

    private readonly Configuration configuration;
    private readonly IGardenService gardenService;
    private readonly PresetEditorPanel presetEditor;

    // Measured height of each card, used on the next frame
    private readonly Dictionary<string, float> cardHeights = new();

    private IDisposable? theme;
    private bool selectSettingsTab;
    private string statusMessage = string.Empty;

    public MainWindow(Configuration configuration, IGardenService gardenService, PresetEditorPanel presetEditor)
        : base("GardenMinimal###GardenMinimalMain")
    {
        // The width is capped: nothing gains from a wider window, and the ring and rows would only spread out.
        // 760 fits the Presets tab (list + a full-size ring); the height stays free.
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(540, 420),
            MaximumSize = new Vector2(760, float.MaxValue)
        };
        Size = new Vector2(600, 640);
        SizeCondition = ImGuiCond.FirstUseEver;

        // Only the list inside each tab scrolls; the Stop button, the tabs and the toolbar stay in place
        Flags = ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;

        this.configuration = configuration;
        this.gardenService = gardenService;
        this.presetEditor = presetEditor;
    }

    public void Dispose()
    {
        theme = null;
    }

    public void OpenSettings()
    {
        IsOpen = true;
        selectSettingsTab = true;
    }

    // The theme is applied before Begin() so it affects the background and title bar
    public override void PreDraw() => theme = ThemeManager.Apply();

    public override void PostDraw()
    {
        theme?.Dispose();
        theme = null;
    }

    private static readonly string[] TabLabels = { "Free Company", "Personal House", "Presets", "Settings & Plugins" };
    private const int PresetsTab = 2;
    private const int SettingsTab = 3;

    // The two estate tabs form one group; Presets and Settings each start their own
    private static readonly int[] TabGroupStarts = { PresetsTab, SettingsTab };
    private int selectedTab;

    /// <summary>Switches to the Presets tab on the given preset (or the first one made for the goal).</summary>
    private void OpenPresets(string presetName, string goal = "")
    {
        selectedTab = PresetsTab;
        presetEditor.Open(presetName, goal);
    }

    public override void Draw()
    {
        DrawStopButton();

        if (selectSettingsTab)
        {
            selectedTab = SettingsTab;
            selectSettingsTab = false;
        }

        // Tabs are pill buttons (Material style) instead of an ImGui tab bar
        GardenWidgets.PillTabs("GardenTabs", TabLabels, ref selectedTab, TabGroupStarts);
        ImGui.Spacing();

        switch (selectedTab)
        {
            case 0:
                DrawPatches(true);
                break;
            case 1:
                DrawPatches(false);
                break;
            case PresetsTab:
                presetEditor.Draw();
                break;
            default:
            {
                try
                {
                    if (GardenWidgets.BeginScrollArea("Settings", Vector2.Zero, false))
                        DrawSettings();
                }
                finally
                {
                    GardenWidgets.EndScrollArea();
                }

                break;
            }
        }
    }

    /// <summary>Above every tab. Active while the plugin is moving the character or tending, so it can be stopped at any moment.</summary>
    private void DrawStopButton()
    {
        var running = gardenService.IsAutomationRunning;

        // Red and active while something is running, dimmed and disabled otherwise. It is always in the same place.
        ImGui.BeginDisabled(!running);
        if (running)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.78f, 0.22f, 0.2f, 1f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.92f, 0.32f, 0.3f, 1f));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.62f, 0.16f, 0.15f, 1f));
        }

        if (ImGui.Button(running ? "STOP" : "Stop", new Vector2(-1, 0)))
        {
            gardenService.StopAutomation();
            statusMessage = "Stopped.";
        }

        if (running)
            ImGui.PopStyleColor(3);

        ImGui.EndDisabled();
        ImGui.Spacing();
    }

    /// <summary>
    /// One quiet row: a status dot with its label on the left (details in the tooltip), icon buttons on the right.
    /// It stays fixed above the scrolling list.
    /// </summary>
    private void DrawToolbar(bool freeCompany)
    {
        var source = gardenService.DataSource;
        ImGui.AlignTextToFramePadding();
        DrawStatusDot(DataSourceColor(source));
        ImGui.SameLine();
        ImGui.TextDisabled(DataSourceLabel(source));
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(gardenService.StatusText);

        var anyExpanded = false;
        foreach (var patch in gardenService.Patches)
        {
            if (MatchesTab(patch, freeCompany) && !configuration.CollapsedPatches.Contains(patch.Id))
                anyExpanded = true;
        }

        // The icons end where the cards below end, not over the scrollbar
        AlignRight(IconRowWidth(3) + GardenWidgets.ScrollReserve());

        if (IconButton("Rescan", FontAwesomeIcon.Sync, ThemeManager.TextMuted, "Rescan"))
            statusMessage = gardenService.Rescan();

        ImGui.SameLine(0, IconGap());
        // A toggle: starts watering the whole tab, and while anything is running a second click stops it
        var running = gardenService.IsAutomationRunning;
        if (IconButton("TendTab", FontAwesomeIcon.Tint, ThemeManager.Water,
                running ? "Stop" : "Tend every growing plant in this tab, even in collapsed cards", running, ThemeManager.Water))
        {
            if (running)
            {
                gardenService.StopAutomation();
                statusMessage = "Stopped.";
            }
            else
            {
                var tabPatches = new List<GardenPatchModel>();
                foreach (var candidate in gardenService.Patches)
                {
                    if (MatchesTab(candidate, freeCompany))
                        tabPatches.Add(candidate);
                }

                statusMessage = gardenService.TendAllPatches(tabPatches);
            }
        }

        ImGui.SameLine(0, IconGap());
        if (IconButton("Fold", anyExpanded ? FontAwesomeIcon.AngleDoubleUp : FontAwesomeIcon.AngleDoubleDown,
                ThemeManager.Text, anyExpanded ? "Collapse all" : "Expand all", anyExpanded))
            SetAllCollapsed(freeCompany, anyExpanded);
    }

    private void DrawPatches(bool freeCompany)
    {
        DrawToolbar(freeCompany);

        if (statusMessage.Length > 0)
            ImGui.TextDisabled(statusMessage);

        ImGui.Spacing();

        // The list scrolls under the fixed toolbar. Its scrollbar is always shown, so nothing shifts when a card expands.
        try
        {
            if (!GardenWidgets.BeginScrollArea("Patches", Vector2.Zero, false))
                return;

            var any = false;
            foreach (var patch in gardenService.Patches)
            {
                if (!MatchesTab(patch, freeCompany))
                    continue;

                any = true;
                DrawPatchCard(patch);
                ImGui.Spacing();
            }

            if (!any)
                ImGui.TextDisabled("No patches registered.");
        }
        finally
        {
            GardenWidgets.EndScrollArea();
        }
    }

    // The personal tab includes both house and apartment
    private static bool MatchesTab(GardenPatchModel patch, bool freeCompany)
        => (patch.LocationType == GardenLocationType.FreeCompany) == freeCompany;

    private void SetAllCollapsed(bool freeCompany, bool collapsed)
    {
        foreach (var patch in gardenService.Patches)
        {
            if (!MatchesTab(patch, freeCompany))
                continue;

            if (collapsed)
                configuration.CollapsedPatches.Add(patch.Id);
            else
                configuration.CollapsedPatches.Remove(patch.Id);
        }

        configuration.Save();
    }

    private void DrawPatchCard(GardenPatchModel patch)
    {
        using var id = ImRaii.PushId(patch.Id);

        var scale = ImGuiHelpers.GlobalScale;
        var collapsed = configuration.CollapsedPatches.Contains(patch.Id);

        // Expanded and collapsed cards have different heights, so each state keeps its own measurement
        var heightKey = collapsed ? patch.Id + "#collapsed" : patch.Id;
        var height = cardHeights.TryGetValue(heightKey, out var measured)
            ? measured
            : (collapsed ? 80f : 420f) * scale;

        // While this patch is being tended the card fades softly between its normal color and a moss tint.
        // The colors only matter while the child window starts, so they are popped right after BeginChild.
        var tending = gardenService.IsTending(patch);
        if (tending)
        {
            var pulse = 0.5f + (0.5f * MathF.Sin((float)ImGui.GetTime() * 2.2f));
            ImGui.PushStyleColor(ImGuiCol.ChildBg, ThemeManager.Mix(ThemeManager.Card, ThemeManager.Tending, 0.45f + (0.35f * pulse)));
            ImGui.PushStyleColor(ImGuiCol.Border, ThemeManager.Mix(ThemeManager.Card, ThemeManager.TendingBorder, 0.35f + (0.3f * pulse)));
        }

        // The card leaves the same gap before the scrollbar as the window leaves on the left
        using var card = ImRaii.Child("Card", new Vector2(ImGui.GetContentRegionAvail().X - GardenWidgets.ScrollContentGap(), height), true,
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        if (tending)
            ImGui.PopStyleColor(2);

        if (!card.Success)
            return;

        // What is happening to this patch: working on its beds, or leaving the house / teleporting on the way to it
        var activity = gardenService.ActivityLabel(patch);
        ImGui.Text(patch.Name);
        if (activity != null)
        {
            ImGui.SameLine();
            ImGui.TextColored(ThemeManager.Healthy, activity);
        }

        // Second line: details on the left, the six icons on the right (remove all, watch, fertilize, harvest, tend, fold)
        var status = PatchStatus.Of(patch);
        var now = DateTime.UtcNow;
        var tendedText = status.OldestTendUtc == null ? string.Empty : $" · tended {PatchStatus.FormatAge(now - status.OldestTendUtc.Value)}";
        var wiltText = status.NextWiltUtc == null ? string.Empty : $" · next wilt {PatchStatus.FormatLeft(status.NextWiltUtc.Value - now)}";
        var fertilizeText = status.CanFertilize > 0 ? " · fertilize now"
            : status.NextFertilizeUtc != null ? $" · fertilize in {PatchStatus.FormatLeft(status.NextFertilizeUtc.Value - now)}"
            : string.Empty;
        var details = $"{LocationLabel(patch.LocationType)} · {PatchSourceLabel(patch)}{tendedText}{wiltText}{fertilizeText}";

        var iconsWidth = IconRowWidth(6);
        ImGui.AlignTextToFramePadding();
        var room = ImGui.GetWindowContentRegionMax().X - ImGui.GetCursorPosX() - iconsWidth - (8f * scale);
        var shown = FitText(details, room);
        ImGui.TextDisabled(shown);
        if (shown != details && ImGui.IsItemHovered())
            ImGui.SetTooltip(details);

        AlignRight(iconsWidth);
        DrawRemoveAllButton(patch);

        ImGui.SameLine(0, IconGap());
        DrawWatchButton(patch);

        ImGui.SameLine(0, IconGap());
        DrawFertilizeButton(patch);

        ImGui.SameLine(0, IconGap());
        DrawHarvestButton(patch, status);

        ImGui.SameLine(0, IconGap());
        // A toggle: blue while this patch is part of the run (walking, tending or queued), and clicking it then stops.
        // While another patch is being worked on, it is disabled.
        var watering = gardenService.IsWatering(patch);
        ImGui.BeginDisabled(gardenService.IsAutomationRunning && !watering);
        if (IconButton("Tend", FontAwesomeIcon.Tint, ThemeManager.Water,
                watering ? "Stop" : "Tend every growing plant of this patch", watering, ThemeManager.Water))
        {
            if (watering)
            {
                gardenService.StopAutomation();
                statusMessage = "Stopped.";
            }
            else
            {
                statusMessage = gardenService.TendAll(patch);
            }
        }

        ImGui.EndDisabled();

        // The content below keeps using the state from the start of the frame; the change shows next frame
        ImGui.SameLine(0, IconGap());
        if (IconButton("Fold", collapsed ? FontAwesomeIcon.AngleDown : FontAwesomeIcon.AngleUp, ThemeManager.Text,
                collapsed ? "Expand" : "Collapse", !collapsed))
        {
            if (collapsed)
                configuration.CollapsedPatches.Remove(patch.Id);
            else
                configuration.CollapsedPatches.Add(patch.Id);

            configuration.Save();
        }

        if (collapsed)
        {
            ImGui.TextDisabled(activity ?? CollapsedSummary(patch));
        }
        else
        {
            if (AllSlotsUnknown(patch))
            {
                ImGui.PushStyleColor(ImGuiCol.Text, ThemeManager.NeedsWater);
                ImGui.TextWrapped("Plant data is not available yet. Only the patch itself was detected.");
                ImGui.PopStyleColor();
            }

            ImGui.Spacing();

            var settings = PlantSettingsFor(patch);
            var plan = PlantingPlanner.ResolvePlan(settings, configuration.Presets, out var planProblem);
            DrawGrid(patch, plan);

            // A titled divider inside the card between the ring and the planting choices
            ImGui.Spacing();
            GardenWidgets.SectionHeader("Planting");
            DrawPlanting(patch, settings, plan, planProblem);
        }

        // 10 is the bottom padding set by the theme; the last ItemSpacing (6) is subtracted
        cardHeights[heightKey] = ImGui.GetCursorPosY() + (4f * scale);
    }

    /// <summary>"\n3 plants can be fertilized now." or "\nNext one in 23m.", for the seedling's tooltip.</summary>
    private static string FertilizeWhen(GardenPatchModel patch)
    {
        var status = PatchStatus.Of(patch);
        if (status.CanFertilize > 0)
            return $"\n{status.CanFertilize} plant(s) can be fertilized now.";

        return status.NextFertilizeUtc != null
            ? $"\nNext one can be fertilized in {PatchStatus.FormatLeft(status.NextFertilizeUtc.Value - DateTime.UtcNow)}."
            : string.Empty;
    }

    /// <summary>
    /// Seedling icon: fertilizes every growing plant of the patch whose hour has passed. Lime and active while this
    /// patch is being fertilized; a second click then stops.
    /// </summary>
    private void DrawFertilizeButton(GardenPatchModel patch)
    {
        var fertilizing = gardenService.ActivityLabel(patch) == "Fertilizing...";
        var have = GardenWidgets.CountInBags(configuration.Fertilizer);
        var tooltip = fertilizing
            ? "Stop"
            : $"Fertilize the growing plants (once per hour each) with {configuration.Fertilizer}. In your bags: {have}." + FertilizeWhen(patch);

        ImGui.BeginDisabled(gardenService.IsAutomationRunning && !fertilizing);
        if (IconButton("Fertilize", FontAwesomeIcon.Seedling, ThemeManager.Fertilizer, tooltip, fertilizing, ThemeManager.Fertilizer))
        {
            if (fertilizing)
            {
                gardenService.StopAutomation();
                statusMessage = "Stopped.";
            }
            else
            {
                statusMessage = gardenService.Fertilize(patch);
            }
        }

        ImGui.EndDisabled();
    }

    /// <summary>
    /// Basket icon: harvests every ready plant of the patch. Cyan like the ready plants, dim while none is ready, and
    /// active while this patch is being harvested; a second click then stops.
    /// </summary>
    private void DrawHarvestButton(GardenPatchModel patch, PatchStatus status)
    {
        var harvesting = gardenService.ActivityLabel(patch) == "Harvesting...";
        var tooltip = harvesting ? "Stop"
            : status.Ready > 0 ? $"Harvest the {status.Ready} ready plant(s) of this patch"
            : "Nothing is ready to harvest";

        ImGui.BeginDisabled((gardenService.IsAutomationRunning && !harvesting) || (status.Ready == 0 && !harvesting));
        if (IconButton("Harvest", FontAwesomeIcon.ShoppingBasket, status.Ready > 0 || harvesting ? ThemeManager.Ready : ThemeManager.Empty,
                tooltip, harvesting, ThemeManager.Ready))
        {
            if (harvesting)
            {
                gardenService.StopAutomation();
                statusMessage = "Stopped.";
            }
            else
            {
                statusMessage = gardenService.Harvest(patch);
            }
        }

        ImGui.EndDisabled();
    }

    /// <summary>
    /// Trash icon: removes every crop of the patch. It only acts while Shift or Ctrl is held, and turns red then,
    /// so a plain click can never destroy anything.
    /// </summary>
    private void DrawRemoveAllButton(GardenPatchModel patch)
    {
        var unlocked = GardenWidgets.DestructiveModifierHeld();
        var planted = patch.Slots.Where(s => s.IsKnown && s.HealthState != PlantHealthState.Empty).Select(s => s.Index - 1).ToList();

        ImGui.BeginDisabled(planted.Count == 0 || gardenService.IsAutomationRunning);
        var clicked = IconButton("RemoveAll", FontAwesomeIcon.Trash, unlocked ? ThemeManager.Wilted : ThemeManager.Empty,
            unlocked
                ? $"Click to remove all {planted.Count} crop(s) of this patch. This cannot be undone."
                : "Remove every crop: hold Shift or Ctrl and click.",
            unlocked, ThemeManager.Wilted);
        ImGui.EndDisabled();

        if (clicked && unlocked)
            statusMessage = gardenService.RemoveCrops(patch, planted);
    }

    /// <summary>Eye icon: green and open while the patch is watched (overlay and chat notices), dim and crossed out otherwise.</summary>
    private void DrawWatchButton(GardenPatchModel patch)
    {
        var watched = configuration.WatchedPatches.Contains(patch.Id);
        var clicked = IconButton("Watch",
            watched ? FontAwesomeIcon.Eye : FontAwesomeIcon.EyeSlash,
            watched ? ThemeManager.Healthy : ThemeManager.Empty,
            watched ? "Watched: shown in the overlay, with chat notices. Click to stop." : "Not watched. Click to show it in the overlay.",
            watched, ThemeManager.Healthy);

        if (!clicked)
            return;

        if (watched)
            configuration.WatchedPatches.Remove(patch.Id);
        else
            configuration.WatchedPatches.Add(patch.Id);

        configuration.Save();
    }

    /// <summary>Square icon button, shared with the preset editor (see <see cref="GardenWidgets.IconButton"/>).</summary>
    private static bool IconButton(string id, FontAwesomeIcon icon, Vector4 iconColor, string tooltip,
                                   bool active = false, Vector4? activeTint = null)
        => GardenWidgets.IconButton(id, icon, iconColor, tooltip, active, activeTint);

    private static float IconGap() => 4f * ImGuiHelpers.GlobalScale;

    /// <summary>Width of a row of square icon buttons separated by <see cref="IconGap"/>.</summary>
    private static float IconRowWidth(int count)
        => (ImGui.GetFrameHeight() * count) + (IconGap() * (count - 1));

    /// <summary>Moves the next item to the same line, ending at the right edge of the current area.</summary>
    private static void AlignRight(float width)
    {
        ImGui.SameLine(ImGui.GetWindowContentRegionMax().X - width);
    }

    /// <summary>Shortens the text with "..." so it fits the given width.</summary>
    private static string FitText(string text, float width)
    {
        if (ImGui.CalcTextSize(text).X <= width)
            return text;

        for (var length = text.Length - 1; length > 0; length--)
        {
            var candidate = text[..length].TrimEnd(' ', '·') + "...";
            if (ImGui.CalcTextSize(candidate).X <= width)
                return candidate;
        }

        return string.Empty;
    }

    /// <summary>A small filled circle centered on a frame-height line, followed by its space.</summary>
    private static void DrawStatusDot(Vector4 color)
    {
        var radius = 4f * ImGuiHelpers.GlobalScale;
        var height = ImGui.GetFrameHeight();
        var start = ImGui.GetCursorScreenPos();
        ImGui.GetWindowDrawList().AddCircleFilled(start + new Vector2(radius, height / 2f), radius, ImGui.GetColorU32(color));
        ImGui.Dummy(new Vector2(radius * 2, height));
    }

    private static string CollapsedSummary(GardenPatchModel patch)
    {
        if (AllSlotsUnknown(patch))
            return "Plant data unavailable";

        var ready = 0;
        var thirsty = 0;
        var empty = 0;
        foreach (var slot in patch.Slots)
        {
            if (!slot.IsKnown)
                continue;

            switch (slot.HealthState)
            {
                case PlantHealthState.ReadyToHarvest:
                    ready++;
                    break;
                case PlantHealthState.NeedsWater:
                case PlantHealthState.Wilted:
                    thirsty++;
                    break;
                case PlantHealthState.Empty:
                    empty++;
                    break;
            }
        }

        return $"Ready: {ready} · Thirsty: {thirsty} · Empty: {empty}";
    }

    /// <summary>
    /// Slot shown in each of the 9 grid cells, as slot indexes. The Deluxe Garden Patch has its 8 plants in a ring:
    /// 1 2 3 / 8 - 4 / 7 6 5, so the cells follow that ring and the middle one holds the patch summary (-1).
    /// </summary>
    private static readonly int[] RingOrder = { 0, 1, 2, 7, -1, 3, 6, 5, 4 };

    /// <summary>Width of a ring cell. The ring keeps this size and stays centered in the card.</summary>
    private const float MaxCellWidth = 128f;

    /// <summary>The ring of beds inside a rounded frame, centered in the card at a fixed size.</summary>
    private void DrawGrid(GardenPatchModel patch, BedPlan?[]? plan)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var padding = ImGui.GetStyle().WindowPadding.X * 2;
        var available = ImGui.GetContentRegionAvail().X;
        var tableWidth = MathF.Min(available - padding, MaxCellWidth * 3 * scale);
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ((available - tableWidth - padding) / 2f));

        var open = GardenWidgets.BeginFrame("RingFrame", tableWidth);
        try
        {
            if (!open || !ImGui.BeginTable("Grid", 3, ImGuiTableFlags.SizingStretchSame, new Vector2(tableWidth, 0)))
                return;

            try
            {
                for (var position = 0; position < 9; position++)
                {
                    ImGui.TableNextColumn();
                    using var id = ImRaii.PushId(position);

                    var slotIndex = RingOrder[position];
                    if (slotIndex < 0)
                        DrawCenterCell(patch);
                    else if (slotIndex < patch.Slots.Count)
                        DrawSlotCell(patch, patch.Slots[slotIndex], plan?[slotIndex]);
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

    // Three text lines and the thin bar, plus the cell padding
    private static float CellHeight()
        => (ImGui.GetTextLineHeightWithSpacing() * 3) + (26f * ImGuiHelpers.GlobalScale);

    private static void DrawCenterCell(GardenPatchModel patch)
    {
        // The ring's middle: no box of its own, it reads as the hole inside the frame
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
        try
        {
            using var cell = ImRaii.Child("Center", new Vector2(0, CellHeight()), false,
                ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
            if (!cell.Success)
                return;

            var ready = 0;
            var thirsty = 0;
            foreach (var slot in patch.Slots)
            {
                if (slot.HealthState == PlantHealthState.ReadyToHarvest)
                    ready++;
                if (slot.HealthState is PlantHealthState.NeedsWater or PlantHealthState.Wilted)
                    thirsty++;
            }

            ImGui.TextColored(ThemeManager.Primary, patch.DisplayId);
            ImGui.TextColored(ready > 0 ? ThemeManager.Ready : ThemeManager.TextMuted, $"Ready {ready}");
            ImGui.TextColored(thirsty > 0 ? ThemeManager.Thirsty : ThemeManager.TextMuted, $"Thirsty {thirsty}");
        }
        finally
        {
            ImGui.PopStyleColor();
        }
    }

    /// <summary>
    /// One bed. An empty bed shows what the current plan would plant there. Shift+click or Ctrl+click on a planted bed
    /// removes its crop (the game still asks, and the automation checks the question before answering).
    /// </summary>
    private void DrawSlotCell(GardenPatchModel patch, PlantSlotModel slot, BedPlan? planned)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, ThemeManager.Cell);
        try
        {
            var hovered = false;
            var clicked = false;
            using (var cell = ImRaii.Child("Slot", new Vector2(0, CellHeight()), true,
                       ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
            {
                if (cell.Success)
                {
                    var unknown = !slot.IsKnown;
                    var color = unknown ? ThemeManager.Empty : ThemeManager.ColorFor(slot.HealthState);
                    var empty = unknown || slot.HealthState == PlantHealthState.Empty;
                    var label = unknown ? "Unknown" : StateLabel(slot.HealthState);

                    ImGui.TextColored(color, $"{slot.Index} · {label}");
                    if (!unknown && empty && planned != null)
                        ImGui.TextDisabled($"→ {ShortSeedName(planned.Seed)}");
                    else
                        ImGui.Text(unknown ? "No data" : empty ? "No seed" : ShortSeedName(slot.SeedName));

                    DrawThinBar(empty ? 0f : slot.Hydration, color);
                    DrawStatusLine(slot, empty);

                    hovered = ImGui.IsWindowHovered();
                    clicked = hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
                }
            }

            var planted = slot.IsKnown && slot.HealthState != PlantHealthState.Empty;
            if (clicked && planted && GardenWidgets.DestructiveModifierHeld() && !gardenService.IsAutomationRunning)
                statusMessage = gardenService.RemoveCrops(patch, new[] { slot.Index - 1 });

            if (hovered && planted)
            {
                ImGui.BeginTooltip();
                ImGui.TextUnformatted(slot.SeedName);
                if (slot.SoilName.Length > 0)
                    ImGui.TextUnformatted(slot.SoilName);
                if (slot.HasTimers)
                    ImGui.TextUnformatted($"Hydration: {slot.Hydration * 100f:F0}%");
                else
                    ImGui.TextUnformatted($"Stage {slot.GrowthStage}");

                DrawCareTooltipLines(slot);
                ImGui.TextColored(ThemeManager.Wilted, "Shift+click or Ctrl+click: remove this crop");
                ImGui.EndTooltip();
            }
            else if (hovered && planned != null && slot.IsKnown)
            {
                ImGui.SetTooltip($"Plan: {planned.Seed}\n{planned.Soil}");
            }
        }
        finally
        {
            ImGui.PopStyleColor();
        }
    }

    private static void DrawThinBar(float fraction, Vector4 color)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var size = new Vector2(ImGui.GetContentRegionAvail().X, 4f * scale);
        var start = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();

        drawList.AddRectFilled(start, start + size,
            ImGui.GetColorU32(ThemeManager.Control), 2f * scale);

        var filled = size.X * Math.Clamp(fraction, 0f, 1f);
        if (filled > 0f)
        {
            drawList.AddRectFilled(start, start + new Vector2(filled, size.Y),
                ImGui.GetColorU32(color), 2f * scale);
        }

        // Reserve the space taken by the bar
        ImGui.Dummy(size);
    }

    private static readonly string[] ModeLabels = { "Same seed", "A / B", "Preset" };

    /// <summary>The planting choice of a patch; a patch never set up starts empty (each patch remembers its own).</summary>
    private PatchPlantSettings PlantSettingsFor(GardenPatchModel patch)
    {
        if (configuration.PatchPlanting.TryGetValue(patch.Id, out var settings))
            return settings;

        return new PatchPlantSettings();
    }

    private void SavePlantSettings(GardenPatchModel patch, PatchPlantSettings settings)
    {
        configuration.PatchPlanting[patch.Id] = settings;
        configuration.Save();
    }

    /// <summary>
    /// The planting row of an expanded card: the mode with its seeds and soil, what it needs from the bags,
    /// then Go to Patch, Plant empty and Replace.
    /// </summary>
    private void DrawPlanting(GardenPatchModel patch, PatchPlantSettings settings, BedPlan?[]? plan, string planProblem)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var spacing = 6f * scale;
        var full = ImGui.GetContentRegionAvail().X;

        var mode = (int)settings.Mode;
        ImGui.SetNextItemWidth(100f * scale);
        if (ImGui.Combo("##mode", ref mode, ModeLabels, ModeLabels.Length))
        {
            settings.Mode = (PlantMode)mode;
            SavePlantSettings(patch, settings);
        }

        ImGui.SameLine(0, spacing);
        var rest = full - (100f * scale) - spacing;
        switch (settings.Mode)
        {
            case PlantMode.Alternating:
            {
                // Row 1: the goal. Row 2: seeds limited to pairs that can give it, and the soil.
                DrawGoalCombo(patch, settings, rest, CrossbreedData.Results);

                var width = (full - (spacing * 2)) / 3f;
                var goal = settings.Goal;
                var aOptions = goal.Length > 0 ? SeedsAmong(CrossbreedData.ParentsOf(goal)) : GardenCatalog.Seeds;
                if (GardenWidgets.ItemCombo("##seedA", settings.SeedA, aOptions, width, "Seed A (1,3,5,7)", false, out var a))
                {
                    settings.SeedA = a;
                    if (goal.Length > 0 && !CrossbreedData.PartnersOf(goal, a).Contains(settings.SeedB, StringComparer.OrdinalIgnoreCase))
                        settings.SeedB = string.Empty;

                    SavePlantSettings(patch, settings);
                }

                ImGui.SameLine(0, spacing);
                var bOptions = goal.Length == 0 ? GardenCatalog.Seeds
                    : settings.SeedA.Length > 0 ? SeedsAmong(CrossbreedData.PartnersOf(goal, settings.SeedA))
                    : SeedsAmong(CrossbreedData.ParentsOf(goal));
                if (GardenWidgets.ItemCombo("##seedB", settings.SeedB, bOptions, width, "Seed B (2,4,6,8)", false, out var b))
                {
                    settings.SeedB = b;
                    SavePlantSettings(patch, settings);
                }

                ImGui.SameLine(0, spacing);
                DrawSoilCombo(patch, settings, width);
                DrawCrossResult(settings);
                break;
            }

            case PlantMode.Preset:
            {
                // Row 1: the goal. Row 2: the presets made for it (all of them when no goal is chosen).
                DrawGoalCombo(patch, settings, rest, PresetGoals());

                var editWidth = ImGui.CalcTextSize("Edit...").X + (ImGui.GetStyle().FramePadding.X * 2);
                ImGui.SetNextItemWidth(full - editWidth - spacing);
                var current = configuration.Presets.FirstOrDefault(p => p.Name == settings.PresetName);
                var shown = configuration.Presets
                    .Where(p => settings.Goal.Length == 0 || string.Equals(p.EffectiveGoal(), settings.Goal, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (ImGui.BeginCombo("##preset", current?.DisplayName ?? "Choose a preset..."))
                {
                    foreach (var preset in shown)
                    {
                        if (ImGui.Selectable(preset.DisplayName, preset == current))
                        {
                            settings.PresetName = preset.Name;
                            SavePlantSettings(patch, settings);
                        }
                    }

                    if (shown.Count == 0)
                    {
                        ImGui.TextDisabled(settings.Goal.Length > 0
                            ? $"No preset for {settings.Goal} yet. Use Edit... to create one."
                            : "No presets yet. Use Edit... to create one.");
                    }

                    ImGui.EndCombo();
                }

                ImGui.SameLine(0, spacing);
                if (ImGui.Button("Edit..."))
                    OpenPresets(settings.PresetName, settings.Goal);
                break;
            }

            default:
            {
                // Same seed everywhere: nothing crosses, so there is no goal here
                var width = (rest - spacing) / 2f;
                if (GardenWidgets.ItemCombo("##seed", settings.SeedA, GardenCatalog.Seeds, width, "Seed", false, out var seed))
                {
                    settings.SeedA = seed;
                    SavePlantSettings(patch, settings);
                }

                ImGui.SameLine(0, spacing);
                DrawSoilCombo(patch, settings, width);
                break;
            }
        }

        // Beds that "Plant empty" would fill now, and what they need from the bags
        var emptyPlanned = new List<int>();
        if (plan != null)
        {
            foreach (var slot in patch.Slots)
            {
                if (slot.IsKnown && slot.HealthState == PlantHealthState.Empty && plan[slot.Index - 1] != null)
                    emptyPlanned.Add(slot.Index - 1);
            }
        }

        var shortOfItems = false;
        if (plan == null)
        {
            ImGui.TextDisabled(planProblem);
        }
        else if (emptyPlanned.Count > 0)
        {
            shortOfItems = DrawNeeds(emptyPlanned.Select(i => plan[i]!));
        }
        else
        {
            ImGui.TextDisabled("No empty beds to plant.");
        }

        ImGui.Spacing();
        var buttonWidth = (full - (spacing * 2)) / 3f;
        var canNavigate = gardenService.IsNavigationAvailable;
        var running = gardenService.IsAutomationRunning;

        ImGui.BeginDisabled(!canNavigate || running);
        if (ImGui.Button("Go to Patch", new Vector2(buttonWidth, 0)))
            statusMessage = gardenService.NavigateTo(patch);
        ImGui.EndDisabled();

        ImGui.SameLine(0, spacing);
        ImGui.BeginDisabled(plan == null || emptyPlanned.Count == 0 || shortOfItems || running);
        if (ImGui.Button(emptyPlanned.Count > 0 ? $"Plant empty ({emptyPlanned.Count})" : "Plant empty", new Vector2(buttonWidth, 0)))
            statusMessage = gardenService.Plant(patch, plan!, replace: false);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Plants the empty beds following the plan, in the order that gives the most crossbreeding chances.");

        ImGui.SameLine(0, spacing);
        ImGui.BeginDisabled(plan == null || running);
        if (ImGui.Button("Replace...", new Vector2(buttonWidth, 0)))
            ImGui.OpenPopup("ReplaceConfirm");
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Removes the crops of every bed the plan covers, then plants the plan. Asks first.");

        if (plan != null)
            DrawReplaceConfirm(patch, plan);

        if (!canNavigate)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, ThemeManager.NeedsWater);
            ImGui.TextWrapped(NavmeshWarning);
            ImGui.PopStyleColor();
        }
    }

    /// <summary>The goals that have at least one preset, sorted: the only goals worth offering in Preset mode.</summary>
    private IReadOnlyList<string> PresetGoals()
        => configuration.Presets
            .Select(p => p.EffectiveGoal())
            .Where(g => g.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// The seed to obtain by crossing, chosen among <paramref name="goals"/>. Changing it drops seeds and presets that
    /// can no longer produce it.
    /// </summary>
    private void DrawGoalCombo(GardenPatchModel patch, PatchPlantSettings settings, float width, IReadOnlyList<string> goals)
    {
        if (!GardenWidgets.ItemCombo("##goal", settings.Goal, goals, width, "Goal: any seed", true, out var goal))
        {
            if (ImGui.IsItemHovered() && settings.Goal.Length == 0)
                ImGui.SetTooltip("Pick the seed you want to obtain by crossing, to see only the seeds and presets that can give it.");
            return;
        }

        settings.Goal = goal;
        if (goal.Length > 0)
        {
            var parents = CrossbreedData.ParentsOf(goal);
            if (!parents.Contains(settings.SeedA, StringComparer.OrdinalIgnoreCase))
                settings.SeedA = string.Empty;
            if (settings.SeedA.Length == 0
                || !CrossbreedData.PartnersOf(goal, settings.SeedA).Contains(settings.SeedB, StringComparer.OrdinalIgnoreCase))
                settings.SeedB = string.Empty;

            var preset = configuration.Presets.FirstOrDefault(p => p.Name == settings.PresetName);
            if (preset != null && !string.Equals(preset.EffectiveGoal(), goal, StringComparison.OrdinalIgnoreCase))
                settings.PresetName = string.Empty;
        }

        SavePlantSettings(patch, settings);
    }

    /// <summary>"Mirror Apple + Old World Fig → Royal Kukuru", with the alternates, or a warning when they do not cross.</summary>
    private static void DrawCrossResult(PatchPlantSettings settings)
    {
        if (settings.SeedA.Length == 0 || settings.SeedB.Length == 0)
            return;

        if (string.Equals(settings.SeedA, settings.SeedB, StringComparison.OrdinalIgnoreCase))
        {
            ImGui.TextColored(ThemeManager.NeedsWater, "A and B are the same seed: nothing will cross.");
            return;
        }

        var results = CrossbreedData.ResultsOf(settings.SeedA, settings.SeedB);
        if (results.Count == 0)
        {
            ImGui.TextColored(ThemeManager.NeedsWater, "No known cross between these two seeds.");
            return;
        }

        var main = settings.Goal.Length > 0 && results.Contains(settings.Goal, StringComparer.OrdinalIgnoreCase)
            ? settings.Goal
            : results[0];
        var others = results.Where(r => !string.Equals(r, main, StringComparison.OrdinalIgnoreCase)).ToList();

        ImGui.TextColored(ThemeManager.Primary, $"Cross → {ShortSeedName(main)}");
        if (others.Count > 0)
        {
            ImGui.SameLine();
            ImGui.TextDisabled($"(or {string.Join(", ", others.Select(ShortSeedName))})");
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Community cross data (FFXIV-Crossbreed-Helper). A successful cross gives one of these seeds at harvest.");
    }

    /// <summary>The catalog's seed names that are in the given list, in catalog order.</summary>
    private static IReadOnlyList<string> SeedsAmong(IReadOnlyList<string> names)
    {
        var set = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        return GardenCatalog.Seeds.Where(set.Contains).ToList();
    }

    private void DrawSoilCombo(GardenPatchModel patch, PatchPlantSettings settings, float width)
    {
        if (GardenWidgets.ItemCombo("##soil", settings.Soil, GardenCatalog.Soils, width, "Soil", false, out var soil))
        {
            settings.Soil = soil;
            SavePlantSettings(patch, settings);
        }
    }

    /// <summary>
    /// "Needs: 4x Mirror Apple Seeds (have 37) · ..." in red when the bags fall short. When Allagan Tools shows some of
    /// the missing items on retainers, a "Restock from retainers" button follows.
    /// </summary>
    /// <returns>True when something is missing.</returns>
    private bool DrawNeeds(IEnumerable<BedPlan> beds, float wrapWidth = 0f)
    {
        var needed = new Dictionary<string, int>();
        foreach (var bed in beds)
        {
            needed[bed.Seed] = needed.GetValueOrDefault(bed.Seed) + 1;
            needed[bed.Soil] = needed.GetValueOrDefault(bed.Soil) + 1;
        }

        var parts = new List<string>();
        var shortOfItems = false;
        var missing = new Dictionary<uint, int>();
        var onRetainers = false;
        foreach (var (name, count) in needed)
        {
            var have = GardenWidgets.CountInBags(name);
            if (have >= count)
            {
                parts.Add($"{count}x {name} (have {have})");
                continue;
            }

            // Short: Allagan Tools (when installed) tells where more of it is
            shortOfItems = true;
            var itemId = GardenWidgets.ItemIdOf(name);
            missing[itemId] = count - have;
            onRetainers |= AllaganTools.CountOutsideBags(itemId)?.Retainers > 0;

            var elsewhere = AllaganTools.DescribeOutsideBags(itemId);
            parts.Add(elsewhere.Length > 0
                ? $"{count}x {name} (have {have}; {elsewhere})"
                : $"{count}x {name} (have {have})");
        }

        var text = "Needs: " + string.Join(" · ", parts) + (shortOfItems ? ". Not enough in your bags." : string.Empty);

        // A fixed wrap width is needed inside auto-sized popups, where wrapping at the window edge would never wrap
        ImGui.PushStyleColor(ImGuiCol.Text, shortOfItems ? ThemeManager.Wilted : ThemeManager.TextMuted);
        ImGui.PushTextWrapPos(wrapWidth > 0f ? ImGui.GetCursorPosX() + wrapWidth : 0f);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.PopStyleColor();

        if (onRetainers)
        {
            ImGui.BeginDisabled(gardenService.IsAutomationRunning);
            if (ImGui.SmallButton("Restock from retainers"))
                statusMessage = gardenService.Restock(missing);
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                ImGui.SetTooltip("Stand next to a Summoning Bell, then click: it calls the retainers that hold the missing items\n" +
                                 "(Allagan Tools knows which) and takes exactly what is missing. The Stop button stops it.");
            }
        }

        return shortOfItems;
    }

    /// <summary>Confirmation before replacing: what will be destroyed (ready crops called out) and what will be planted.</summary>
    private void DrawReplaceConfirm(GardenPatchModel patch, BedPlan?[] plan)
    {
        if (!ImGui.BeginPopupModal("ReplaceConfirm", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar))
            return;

        try
        {
            var removed = new List<PlantSlotModel>();
            foreach (var slot in patch.Slots)
            {
                if (slot.IsKnown && slot.HealthState != PlantHealthState.Empty && plan[slot.Index - 1] != null)
                    removed.Add(slot);
            }

            var ready = removed.Count(s => s.HealthState == PlantHealthState.ReadyToHarvest);
            var planted = plan.Count(b => b != null);

            ImGui.TextColored(ThemeManager.Wilted, $"Replace {patch.Name}?");
            ImGui.Spacing();
            ImGui.TextUnformatted(removed.Count == 0
                ? "No crop will be removed."
                : $"{removed.Count} crop(s) will be removed and lost: beds {string.Join(", ", removed.Select(s => s.Index))}.");
            if (ready > 0)
                ImGui.TextColored(ThemeManager.NeedsWater, $"{ready} of them are ready to harvest. Harvest them first to keep them.");

            ImGui.TextUnformatted($"Then {planted} bed(s) will be planted with the plan.");

            // Replacing plants every bed the plan covers, so it needs items for all of them, not only the empty ones
            var shortOfItems = DrawNeeds(plan.Where(b => b != null).Select(b => b!), 420f * ImGuiHelpers.GlobalScale);

            ImGui.TextDisabled("This cannot be undone.");
            ImGui.Spacing();

            ImGui.BeginDisabled(shortOfItems);
            ImGui.PushStyleColor(ImGuiCol.Button, ThemeManager.Mix(ThemeManager.Control, ThemeManager.Wilted, 0.5f));
            if (ImGui.Button("Replace", new Vector2(120f * ImGuiHelpers.GlobalScale, 0)))
            {
                statusMessage = gardenService.Plant(patch, plan, replace: true);
                ImGui.CloseCurrentPopup();
            }

            ImGui.PopStyleColor();
            ImGui.EndDisabled();
            ImGui.SameLine();
            if (ImGui.Button("Cancel", new Vector2(120f * ImGuiHelpers.GlobalScale, 0)))
                ImGui.CloseCurrentPopup();
        }
        finally
        {
            ImGui.EndPopup();
        }
    }

    private void DrawSettings()
    {
        DrawOverlaySettings();
        ImGui.Spacing();
        DrawNoticeSettings();
        ImGui.Spacing();
        DrawFertilizerSettings();
        ImGui.Spacing();
        DrawRecommendedPlugins();
        ImGui.Spacing();
        DrawDeveloperTools();
    }

    /// <summary>Which patches are watched, and how the in-game overlay looks.</summary>
    private void DrawOverlaySettings()
    {
        var open = GardenWidgets.BeginSection("OverlaySettings");
        try
        {
            if (!open)
                return;

            ImGui.TextColored(ThemeManager.Primary, "Overlay");

            var patches = gardenService.Patches;
            var watched = patches.Count(p => configuration.WatchedPatches.Contains(p.Id));
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled($"Watching {watched} of {patches.Count} patches (the eye on each card).");
            ImGui.SameLine();
            if (ImGui.SmallButton("Watch all"))
            {
                foreach (var patch in patches)
                    configuration.WatchedPatches.Add(patch.Id);

                configuration.Save();
            }

            ImGui.SameLine();
            if (ImGui.SmallButton("Watch none"))
            {
                // Only the patches listed here, so saved ids from the other data source are kept
                foreach (var patch in patches)
                    configuration.WatchedPatches.Remove(patch.Id);

                configuration.Save();
            }

            SettingCheckbox("Show overlay", configuration.OverlayEnabled, v => configuration.OverlayEnabled = v,
                "A small window with one line per watched patch. Also /garden overlay.");
            SettingCheckbox("Lock position", configuration.OverlayLocked, v => configuration.OverlayLocked = v,
                "Keeps it in place. Its buttons still work.");
            SettingCheckbox("Click-through", configuration.OverlayClickThrough, v => configuration.OverlayClickThrough = v,
                "Clicks pass through the overlay to the game. Its water and fertilize buttons are hidden then.");
            SettingCheckbox("Only patches that need attention", configuration.OverlayOnlyAttention,
                v => configuration.OverlayOnlyAttention = v,
                "Hides watched patches with nothing thirsty, ready or overdue.");
            SettingCheckbox("Hide overlay in combat", configuration.OverlayHideInCombat, v => configuration.OverlayHideInCombat = v, null);
            SettingCheckbox("Color plants that can be fertilized", configuration.OverlayShowFertilize,
                v => configuration.OverlayShowFertilize = v,
                "Yellow dot: fertilize now, it helps most early in the growth. Green dot with a yellow ring: can be fertilized, but it helps little now.");

            var opacity = configuration.OverlayOpacity;
            ImGui.SetNextItemWidth(200f * ImGuiHelpers.GlobalScale);
            if (ImGui.SliderFloat("Background opacity", ref opacity, 0f, 1f, "%.2f"))
                configuration.OverlayOpacity = opacity;
            if (ImGui.IsItemDeactivatedAfterEdit())
                configuration.Save();

            ImGui.PushStyleColor(ImGuiCol.Text, ThemeManager.TextMuted);
            ImGui.TextWrapped("Thirst can only be read while you are on your own plot. Elsewhere the overlay shows the last saved state.");
            ImGui.PopStyleColor();
        }
        finally
        {
            GardenWidgets.EndFrame();
        }
    }

    /// <summary>Chat notices for watched patches, and the reminder before plants wilt.</summary>
    private void DrawNoticeSettings()
    {
        var open = GardenWidgets.BeginSection("NoticeSettings");
        try
        {
            if (!open)
                return;

            ImGui.TextColored(ThemeManager.Primary, "Chat notices (watched patches)");
            SettingCheckbox("When a plant needs water", configuration.ChatAlertThirsty, v => configuration.ChatAlertThirsty = v, null);
            SettingCheckbox("When a plant is ready to harvest", configuration.ChatAlertReady, v => configuration.ChatAlertReady = v, null);

            // The reminder: on/off, and the hours only while it is on
            var remind = configuration.TendReminderHours > 0;
            if (ImGui.Checkbox("Remind me before plants wilt", ref remind))
            {
                configuration.TendReminderHours = remind ? DefaultReminderHours : 0;
                configuration.Save();
            }

            if (remind)
            {
                // Values saved by the old "hours after the last tend" setting are brought into the new range
                var hours = Math.Clamp(configuration.TendReminderHours, 1, MaxReminderHours);
                ImGui.Indent();
                ImGui.SetNextItemWidth(200f * ImGuiHelpers.GlobalScale);
                if (ImGui.SliderInt("hours before a plant wilts", ref hours, 1, MaxReminderHours, "%d h"))
                    configuration.TendReminderHours = hours;
                if (ImGui.IsItemDeactivatedAfterEdit())
                    configuration.Save();
                ImGui.Unindent();
            }

            ImGui.PushStyleColor(ImGuiCol.Text, ThemeManager.TextMuted);
            ImGui.TextWrapped(
                "Each seed wilts (turns purple) when nobody tends it for 24, 36 or 48 hours, depending on the seed, and dies " +
                "24 hours later. The game does not show that timer, so the plugin counts it from the last tend it saw: planting, " +
                "its own tending, or a thirsty plant you watered by hand. The reminder sends a chat message and marks the patch " +
                "\"tend\" in the overlay. Seed times are community data (ffxivgardening.com).");
            ImGui.PopStyleColor();
        }
        finally
        {
            GardenWidgets.EndFrame();
        }
    }

    private const int DefaultReminderHours = 4;
    private const int MaxReminderHours = 12;

    /// <summary>The fertilizer to use, fertilizing while tending, and what fertilizer does.</summary>
    private void DrawFertilizerSettings()
    {
        var open = GardenWidgets.BeginSection("FertilizerSettings");
        try
        {
            if (!open)
                return;

            ImGui.TextColored(ThemeManager.Fertilizer, "Fertilizing");

            GardenWidgets.RowLabel("Fertilizer", 80f * ImGuiHelpers.GlobalScale);
            if (GardenWidgets.ItemCombo("##fertilizer", configuration.Fertilizer, GardenCatalog.Fertilizers,
                    240f * ImGuiHelpers.GlobalScale, "Choose...", false, out var fertilizer))
            {
                configuration.Fertilizer = fertilizer;
                configuration.Save();
            }

            SettingCheckbox("Also fertilize when tending", configuration.FertilizeWhenTending,
                v => configuration.FertilizeWhenTending = v,
                "Every tend (the blue drop) also fertilizes each growing plant whose hour has passed, while fertilizer lasts.");

            SettingCheckbox("Also harvest when tending", configuration.HarvestWhenTending,
                v => configuration.HarvestWhenTending = v,
                "Every tend (the blue drop) also harvests the ready plants of the patch, after the growing ones are tended.");

            ImGui.PushStyleColor(ImGuiCol.Text, ThemeManager.TextMuted);
            ImGui.TextWrapped(
                "Fish Meal shortens the time left to harvest by about 1% each time, so earlier uses help more " +
                "(a 5-day plant saves about 1h 11m on the first use and about 11h after 10 hourly uses). " +
                "A plant takes fertilizer once per Earth hour, with no limit on the number of uses. " +
                "The plugin can only count its own fertilizing; fertilizing by hand leaves no trace it can read. " +
                "Community data (ffxivgardening.com).");
            ImGui.PopStyleColor();
        }
        finally
        {
            GardenWidgets.EndFrame();
        }
    }

    /// <summary>Optional plugins that GardenMinimal works with, and whether each one is installed and running.</summary>
    private void DrawRecommendedPlugins()
    {
        var open = GardenWidgets.BeginSection("RecommendedPlugins");
        try
        {
            if (!open)
                return;

            ImGui.TextColored(ThemeManager.Primary, "Recommended plugins");

            DrawPluginRow("vnavmesh", "vnavmesh",
                "Walks your character to the patches. Used by Go to Patch and by watering, planting and removing when a patch is out of reach.",
                "Custom repository: https://puni.sh/api/repository/veyn", "https://puni.sh/api/repository/veyn");

            ImGui.Spacing();
            DrawPluginRow("Allagan Tools", "InventoryTools",
                "Knows every item you own, also on retainers and in the saddlebag. When your bags lack seeds, soil or fertilizer, " +
                "the needs line says how many more you have there.",
                "Available in the main Dalamud plugin list.", null);
        }
        finally
        {
            GardenWidgets.EndFrame();
        }
    }

    /// <summary>Name, status (active / installed but off / not installed), what it is for and where to get it.</summary>
    private static void DrawPluginRow(string name, string internalName, string purpose, string source, string? copyText)
    {
        Dalamud.Plugin.IExposedPlugin? plugin = null;
        try
        {
            plugin = Plugin.PluginInterface.InstalledPlugins
                .FirstOrDefault(p => string.Equals(p.InternalName, internalName, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception)
        {
            // The list is informative only
        }

        ImGui.Text(name);
        ImGui.SameLine();
        if (plugin == null)
            ImGui.TextColored(ThemeManager.TextMuted, "Not installed");
        else if (plugin.IsLoaded)
            ImGui.TextColored(ThemeManager.Healthy, $"Active · v{plugin.Version}");
        else
            ImGui.TextColored(ThemeManager.NeedsWater, "Installed but disabled");

        ImGui.PushStyleColor(ImGuiCol.Text, ThemeManager.TextMuted);
        ImGui.TextWrapped(purpose);
        if (plugin == null)
        {
            ImGui.TextWrapped(source);
            if (copyText != null)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton($"Copy##{internalName}"))
                    ImGui.SetClipboardText(copyText);
            }
        }

        ImGui.PopStyleColor();
    }

    /// <summary>Testing aids, folded away: they are not needed to use the plugin.</summary>
    private void DrawDeveloperTools()
    {
        if (!ImGui.CollapsingHeader("Developer tools"))
            return;

        ImGui.PushStyleColor(ImGuiCol.Text, ThemeManager.TextMuted);
        ImGui.TextWrapped("For testing the window away from the game. Leave them off in normal use.");
        ImGui.PopStyleColor();

        SettingCheckbox("Show sample patches instead of yours", configuration.UseSimulatedData,
            v => configuration.UseSimulatedData = v,
            "Made-up patches to try the window. Nothing is done in game while it is on.");
        SettingCheckbox("Pretend vnavmesh is ready", configuration.MockNavmeshAvailable,
            v => configuration.MockNavmeshAvailable = v,
            "Enables the walking buttons even without vnavmesh, to test the window.");
        SettingCheckbox("Enable diagnostic commands", configuration.DiagnosticCommands,
            v => configuration.DiagnosticCommands = v,
            "Unlocks /garden record, dump, watch, mark, items, item, sheets, findtexts, navtest and the test commands\n" +
            "plant, remove and fertilize. Their output goes to /xllog. Only needed to report a problem.");
    }

    private void SettingCheckbox(string label, bool value, System.Action<bool> set, string? tooltip)
    {
        if (ImGui.Checkbox(label, ref value))
        {
            set(value);
            configuration.Save();
        }

        if (tooltip != null && ImGui.IsItemHovered())
            ImGui.SetTooltip(tooltip);
    }

    private static bool AllSlotsUnknown(GardenPatchModel patch)
    {
        foreach (var slot in patch.Slots)
        {
            if (slot.IsKnown)
                return false;
        }

        return true;
    }

    private static string DataSourceLabel(GardenDataSource source) => source switch
    {
        GardenDataSource.Live => "Live",
        GardenDataSource.Simulated => "Simulated data",
        _ => "Saved data"
    };

    private static Vector4 DataSourceColor(GardenDataSource source) => source switch
    {
        GardenDataSource.Live => ThemeManager.Healthy,
        GardenDataSource.Simulated => ThemeManager.NeedsWater,
        _ => ThemeManager.Ready
    };

    private static string PatchSourceLabel(GardenPatchModel patch) => patch.Source switch
    {
        GardenDataSource.Live => "Live",
        GardenDataSource.Simulated => "Simulated",
        _ => $"Saved · seen {FormatAgo(patch.LastSeenUtc)}"
    };

    private static string FormatAgo(DateTime utc)
    {
        if (utc == default)
            return "never";

        var span = DateTime.UtcNow - utc;
        if (span < TimeSpan.FromMinutes(1))
            return "just now";
        if (span < TimeSpan.FromHours(1))
            return $"{(int)span.TotalMinutes}m ago";

        return span < TimeSpan.FromDays(1)
            ? $"{(int)span.TotalHours}h ago"
            : $"{(int)span.TotalDays}d ago";
    }

    private static string LocationLabel(GardenLocationType type) => type switch
    {
        GardenLocationType.FreeCompany => "Free Company",
        GardenLocationType.PersonalHouse => "Personal House",
        GardenLocationType.Apartment => "Apartment",
        _ => "Unknown"
    };

    private static string StateLabel(PlantHealthState state) => state switch
    {
        PlantHealthState.Healthy => "Healthy",
        PlantHealthState.NeedsWater => "Needs Water",
        PlantHealthState.Wilted => "Wilted",
        PlantHealthState.ReadyToHarvest => "Ready",
        _ => "Empty"
    };

    /// <summary>Under this many hours left before wilting, the countdown turns amber.</summary>
    private const int WiltSoonHours = 6;

    /// <summary>
    /// One short line under the bar. Live data: the growth stage and, when the last tend and the seed's wilt time are
    /// known, the time left before the plant wilts ("Stage 2 · wilts 18h"), amber when it is close.
    /// Simulated data: its made-up timers.
    /// </summary>
    private void DrawStatusLine(PlantSlotModel slot, bool empty)
    {
        if (empty)
        {
            ImGui.TextDisabled("-");
            return;
        }

        if (slot.HasTimers)
        {
            ImGui.TextDisabled($"W {FormatTime(slot.TimeUntilNextWatering)} · H {FormatTime(slot.TimeUntilHarvest)}");
            return;
        }

        switch (slot.HealthState)
        {
            case PlantHealthState.ReadyToHarvest:
                ImGui.TextDisabled("Harvest now");
                return;
            case PlantHealthState.NeedsWater:
                ImGui.TextColored(ThemeManager.Thirsty, $"Stage {slot.GrowthStage} · water!");
                return;
        }

        var wiltAt = SeedTimes.WiltAtUtc(slot);
        if (wiltAt == null)
        {
            ImGui.TextDisabled($"Stage {slot.GrowthStage}");
            return;
        }

        var left = wiltAt.Value - DateTime.UtcNow;
        var soon = left <= TimeSpan.FromHours(Math.Max(WiltSoonHours, configuration.TendReminderHours));
        var text = $"Stage {slot.GrowthStage} · wilts {PatchStatus.FormatLeft(left)}";
        if (soon)
            ImGui.TextColored(ThemeManager.NeedsWater, text);
        else
            ImGui.TextDisabled(text);
    }

    /// <summary>Tooltip lines about care: last tend, when it wilts and dies, and the last fertilizer.</summary>
    private static void DrawCareTooltipLines(PlantSlotModel slot)
    {
        var now = DateTime.UtcNow;
        var wiltHours = SeedTimes.WiltHoursFor(slot);

        ImGui.TextUnformatted(slot.LastTendedUtc == default
            ? "Last tend: unknown (tend it once with the plugin)"
            : $"Last tend: {PatchStatus.FormatAge(now - slot.LastTendedUtc)}");

        var wiltAt = SeedTimes.WiltAtUtc(slot);
        if (wiltAt != null)
        {
            var left = wiltAt.Value - now;
            ImGui.TextUnformatted(left > TimeSpan.Zero
                ? $"Wilts in ~{PatchStatus.FormatLeft(left)} without tending ({wiltHours}h for this seed)"
                : $"Wilted; dies ~{SeedTimes.HoursFromWiltToDeath}h after wilting");
        }
        else if (wiltHours == null && slot.HealthState != PlantHealthState.ReadyToHarvest)
        {
            ImGui.TextUnformatted("Wilt time: not listed for this seed");
        }

        ImGui.TextUnformatted(slot.LastFertilizedUtc == default
            ? "Fertilized: not by the plugin yet"
            : $"Fertilized: {PatchStatus.FormatAge(now - slot.LastFertilizedUtc)}");
var again = PatchStatus.FertilizeAgainAtUtc(slot);        if (again != null)            ImGui.TextUnformatted($"Can be fertilized again in {PatchStatus.FormatLeft(again.Value - now)}");        else if (slot.HealthState is not PlantHealthState.ReadyToHarvest)            ImGui.TextColored(ThemeManager.Fertilizer, "Can be fertilized now");
    }

    private static string ShortSeedName(string name)
        => name.Replace(" Seeds", string.Empty);

    private static string FormatTime(TimeSpan time)
    {
        if (time <= TimeSpan.Zero)
            return "now";

        return time.TotalDays >= 1
            ? $"{(int)time.TotalDays}d {time.Hours}h"
            : $"{(int)time.TotalHours}h {time.Minutes}m";
    }
}
