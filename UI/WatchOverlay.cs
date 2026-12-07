using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using GardenMinimal.Models;
using GardenMinimal.Services;

namespace GardenMinimal.UI;

/// <summary>
/// Small always-on window listing the watched patches, one line each: the patch label, two small buttons (water,
/// fertilize) that go to the patch and do it, a dot per plant (1 to 8) colored by what it needs, and a short status.
/// Away from your plot it shows the last saved state, because thirst can only be read there.
/// </summary>
public sealed class WatchOverlay : Window, IDisposable
{
    private const ImGuiWindowFlags BaseFlags =
        ImGuiWindowFlags.NoTitleBar
        | ImGuiWindowFlags.NoScrollbar
        | ImGuiWindowFlags.NoScrollWithMouse
        | ImGuiWindowFlags.AlwaysAutoResize
        | ImGuiWindowFlags.NoFocusOnAppearing
        | ImGuiWindowFlags.NoNav
        | ImGuiWindowFlags.NoCollapse
        | ImGuiWindowFlags.NoDocking;

    /// <summary>Plants up to this growth stage get the "fertilize now" color: fertilizer cuts ~1% of the time left,
    /// so it helps most early in the growth (ffxivgardening).</summary>
    private const int FertilizeMattersUpToStage = 2;

    private readonly Configuration configuration;
    private readonly IGardenService gardenService;
    private readonly IClientState clientState;
    private readonly ICondition condition;
    private readonly System.Action<string> report;

    // Filled in DrawConditions and used by Draw in the same frame
    private readonly List<(GardenPatchModel Patch, PatchStatus Status)> rows = new();
    private int watchedCount;
    private IDisposable? theme;

    public WatchOverlay(Configuration configuration, IGardenService gardenService, IClientState clientState, ICondition condition,
                        System.Action<string> report)
        : base("GardenMinimal Watch###GardenMinimalOverlay", BaseFlags)
    {
        this.configuration = configuration;
        this.gardenService = gardenService;
        this.clientState = clientState;
        this.condition = condition;
        this.report = report;

        IsOpen = true;
        RespectCloseHotkey = false;
        DisableWindowSounds = true;
        Position = new Vector2(80, 300);
        PositionCondition = ImGuiCond.FirstUseEver;
    }

    public void Dispose()
    {
        theme = null;
    }

    public override bool DrawConditions()
    {
        rows.Clear();
        watchedCount = 0;

        if (!configuration.OverlayEnabled || !clientState.IsLoggedIn)
            return false;

        if (condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51])
            return false;

        if (configuration.OverlayHideInCombat && condition[ConditionFlag.InCombat])
            return false;

        var now = DateTime.UtcNow;
        foreach (var patch in gardenService.Patches)
        {
            if (!configuration.WatchedPatches.Contains(patch.Id))
                continue;

            watchedCount++;
            var status = PatchStatus.Of(patch);
            if (configuration.OverlayOnlyAttention && !status.NeedsAttention(configuration.TendReminderHours, now))
                continue;

            rows.Add((patch, status));
        }

        // Nothing watched: stay hidden. Watch a patch from its card in the main window.
        return watchedCount > 0;
    }

    public override void PreDraw()
    {
        var flags = BaseFlags;
        if (configuration.OverlayLocked)
            flags |= ImGuiWindowFlags.NoMove;
        if (configuration.OverlayClickThrough)
            flags |= ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoMove;

        Flags = flags;
        theme = ThemeManager.Apply();
        ImGui.SetNextWindowBgAlpha(Math.Clamp(configuration.OverlayOpacity, 0f, 1f));
    }

    public override void PostDraw()
    {
        theme?.Dispose();
        theme = null;
    }

    public override void Draw()
    {
        if (rows.Count == 0)
            ImGui.TextColored(ThemeManager.Healthy, "Garden: all watched patches are fine");

        var labelWidth = ImGui.CalcTextSize("WW-WW").X;
        var now = DateTime.UtcNow;
        foreach (var (patch, status) in rows)
        {
            using var id = ImRaii.PushId(patch.Id);
            DrawRow(patch, status, labelWidth, now);
        }

        // Last line: a Stop button while anything runs (it takes the hint's place), the move hint otherwise.
        // A click-through overlay takes no clicks, so it shows neither.
        if (configuration.OverlayClickThrough)
            return;

        if (gardenService.IsAutomationRunning)
            DrawStopButton();
        else if (!configuration.OverlayLocked)
            ImGui.TextDisabled("Drag to move. Lock it in Settings.");
    }

    /// <summary>Red, full width, small: stops any walking, tending, planting, fertilizing, teleporting or restocking.</summary>
    private void DrawStopButton()
    {
        var scale = ImGuiHelpers.GlobalScale;
        using var padding = ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(6f, 1f) * scale);
        using var color = ImRaii.PushColor(ImGuiCol.Button, new Vector4(0.62f, 0.18f, 0.16f, 1f))
            .Push(ImGuiCol.ButtonHovered, new Vector4(0.78f, 0.22f, 0.2f, 1f))
            .Push(ImGuiCol.ButtonActive, new Vector4(0.5f, 0.14f, 0.12f, 1f));

        if (ImGui.Button("Stop", new Vector2(ImGui.GetContentRegionAvail().X, 0)))
            report(StopAll());
    }

    private void DrawRow(GardenPatchModel patch, PatchStatus status, float labelWidth, DateTime now)
    {
        var startX = ImGui.GetCursorPosX();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(patch.DisplayId);
        ImGui.SameLine(startX + labelWidth);

        // Buttons only when the overlay takes clicks (click-through hides them)
        if (!configuration.OverlayClickThrough)
        {
            DrawButtons(patch, status);
            ImGui.SameLine();
        }

        DrawDots(patch);

        // Kept short on purpose: counts only, no times. Times are in the main window.
        ImGui.SameLine();
        if (status.Thirsty > 0)
            ImGui.TextColored(ThemeManager.Thirsty, $"{status.Thirsty} thirsty");
        else if (status.Ready > 0)
            ImGui.TextColored(ThemeManager.Ready, $"{status.Ready} ready");
        else if (status.IsOverdue(configuration.TendReminderHours, now))
            ImGui.TextColored(ThemeManager.Wilted, "tend");
        else if (status.Growing > 0)
            ImGui.TextColored(ThemeManager.Healthy, "OK");
        else
            ImGui.TextDisabled("Empty");

        // Both counts matter when a patch has thirsty and ready plants at once
        if (status.Thirsty > 0 && status.Ready > 0)
        {
            ImGui.SameLine();
            ImGui.TextColored(ThemeManager.Ready, $"{status.Ready} ready");
        }
    }

    /// <summary>
    /// Small water, fertilize and harvest buttons. They go to the patch when needed (leaving the house or teleporting),
    /// and act like the card's icons: active while working on this patch, a second click stops.
    /// </summary>
    private void DrawButtons(GardenPatchModel patch, PatchStatus status)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var running = gardenService.IsAutomationRunning;
        var activity = gardenService.ActivityLabel(patch);
        var watering = gardenService.IsWatering(patch);
        var fertilizing = activity == "Fertilizing...";

        // Smaller squares than the main window's
        using var padding = ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(2f, 1f) * scale);

        ImGui.BeginDisabled((running && !watering) || status.Growing == 0);
        if (GardenWidgets.IconButton("Water", FontAwesomeIcon.Tint, ThemeManager.Water,
                watering ? "Stop" : "Go and tend this patch", watering, ThemeManager.Water))
        {
            report(watering ? StopAll() : gardenService.TendAll(patch));
        }

        ImGui.EndDisabled();

        ImGui.SameLine(0, 2f * scale);
        ImGui.BeginDisabled((running && !fertilizing) || (status.CanFertilize == 0 && !fertilizing));
        var fertilizeTip = fertilizing ? "Stop"
            : status.CanFertilize > 0 ? $"Go and fertilize this patch ({status.CanFertilize} plant(s) can take it now)"
            : status.NextFertilizeUtc != null ? $"Next plant can be fertilized in {PatchStatus.FormatLeft(status.NextFertilizeUtc.Value - DateTime.UtcNow)}"
            : "Nothing to fertilize";
        if (GardenWidgets.IconButton("Fertilize", FontAwesomeIcon.Seedling, ThemeManager.Fertilizer, fertilizeTip, fertilizing, ThemeManager.Fertilizer))
            report(fertilizing ? StopAll() : gardenService.Fertilize(patch));

        ImGui.EndDisabled();

        ImGui.SameLine(0, 2f * scale);
        var harvesting = activity == "Harvesting...";
        ImGui.BeginDisabled((running && !harvesting) || (status.Ready == 0 && !harvesting));
        var harvestTip = harvesting ? "Stop"
            : status.Ready > 0 ? $"Go and harvest this patch ({status.Ready} plant(s) ready)"
            : "Nothing is ready to harvest";
        if (GardenWidgets.IconButton("Harvest", FontAwesomeIcon.ShoppingBasket, ThemeManager.Ready, harvestTip, harvesting, ThemeManager.Ready))
            report(harvesting ? StopAll() : gardenService.Harvest(patch));

        ImGui.EndDisabled();
    }

    private string StopAll()
    {
        gardenService.StopAutomation();
        return "Stopped.";
    }

    /// <summary>
    /// One dot per plant, 1 to 8 from left to right, colored by what it needs most: water (purple), fertilizer while it
    /// still helps a lot (muted yellow), fertilizer that helps little (green with a yellow ring), nothing (green), harvest (cyan).
    /// A ring outline is an empty bed. Hovering the dots explains the colors.
    /// </summary>
    private void DrawDots(GardenPatchModel patch)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var radius = 4.5f * scale;
        var gap = 3f * scale;
        var height = ImGui.GetFrameHeight();
        var start = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();

        for (var i = 0; i < GardenPatchModel.SlotCount; i++)
        {
            var center = start + new Vector2(radius + (i * ((radius * 2) + gap)), height / 2f);
            var slot = i < patch.Slots.Count ? patch.Slots[i] : null;

            if (slot == null || !slot.IsKnown)
            {
                drawList.AddCircle(center, radius - (0.5f * scale), ImGui.GetColorU32(ThemeManager.Empty with { W = 0.5f }), 0, 1f * scale);
                continue;
            }

            if (slot.HealthState == PlantHealthState.Empty)
            {
                drawList.AddCircle(center, radius - (0.5f * scale), ImGui.GetColorU32(ThemeManager.Empty), 0, 1.2f * scale);
                continue;
            }

            drawList.AddCircleFilled(center, radius, ImGui.GetColorU32(DotColor(slot)));

            // Can be fertilized, but it helps little now: a green dot with a thin yellow ring (a shape, not a near-green hue)
            if (FertilizeIsOptional(slot))
                drawList.AddCircle(center, radius + (1.5f * scale), ImGui.GetColorU32(ThemeManager.FertilizeSoon), 0, 1.2f * scale);
        }

        var width = (GardenPatchModel.SlotCount * ((radius * 2) + gap)) - gap;
        ImGui.Dummy(new Vector2(width, height));

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("Purple: needs water (like the glow in game)\n" +
                             "Yellow: fertilize now (it helps most early in the growth)\n" +
                             "Green with a yellow ring: can be fertilized, but it helps little now\n" +
                             "Green: nothing to do\n" +
                             "Cyan: ready to harvest\n" +
                             "Empty ring: empty bed");
        }
    }

    private Vector4 DotColor(PlantSlotModel slot)
    {
        switch (slot.HealthState)
        {
            case PlantHealthState.ReadyToHarvest:
                return ThemeManager.Ready;
            case PlantHealthState.NeedsWater:
                return ThemeManager.Thirsty;
            case PlantHealthState.Wilted:
                return ThemeManager.Wilted;
        }

        return CanFertilize(slot) && slot.GrowthStage <= FertilizeMattersUpToStage ? ThemeManager.FertilizeSoon : ThemeManager.Healthy;
    }

    /// <summary>A growing, not thirsty plant that can take fertilizer now (when that coloring is on).</summary>
    private bool CanFertilize(PlantSlotModel slot)
        => configuration.OverlayShowFertilize && slot.HealthState == PlantHealthState.Healthy
           && PatchStatus.FertilizeAgainAtUtc(slot) == null;

    private bool FertilizeIsOptional(PlantSlotModel slot)
        => CanFertilize(slot) && slot.GrowthStage > FertilizeMattersUpToStage;
}
