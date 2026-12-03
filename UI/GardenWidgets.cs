using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Bindings.ImGui;
using GardenMinimal.Models;
using GardenMinimal.Services;

namespace GardenMinimal.UI;

/// <summary>Small widgets shared by the main window and the preset editor.</summary>
public static class GardenWidgets
{
    // Search text of each open combo, by its id
    private static readonly Dictionary<string, string> Filters = new();

    /// <summary>
    /// A seed or soil dropdown with a search box at the top. Each option shows how many the bags hold.
    /// </summary>
    /// <returns>True when the selection changed.</returns>
    public static bool ItemCombo(string id, string current, IReadOnlyList<string> options, float width,
                                 string placeholder, bool allowNone, out string selected)
    {
        selected = current;
        ImGui.SetNextItemWidth(width);
        // A closed combo shows no tooltip: resting the mouse on it should not cover the screen. Soil effects are
        // explained only inside the open list, while choosing.
        if (!ImGui.BeginCombo(id, current.Length > 0 ? current : placeholder, ImGuiComboFlags.HeightLarge))
            return false;

        var changed = false;
        try
        {
            if (ImGui.IsWindowAppearing())
            {
                Filters[id] = string.Empty;
                ImGui.SetKeyboardFocusHere();
            }

            var filter = Filters.GetValueOrDefault(id, string.Empty);
            ImGui.SetNextItemWidth(-1);
            if (ImGui.InputTextWithHint("##search", "Search...", ref filter, 64))
                Filters[id] = filter;

            if (allowNone && ImGui.Selectable("(none)", current.Length == 0))
            {
                selected = string.Empty;
                changed = current.Length > 0;
            }

            foreach (var option in options)
            {
                if (filter.Length > 0 && !option.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    continue;

                var have = CountInBags(option);
                var label = have > 0 ? $"{option}  ({have})" : option;
                if (have <= 0)
                    ImGui.PushStyleColor(ImGuiCol.Text, ThemeManager.TextMuted);

                if (ImGui.Selectable($"{label}##{option}", option == current))
                {
                    selected = option;
                    changed = option != current;
                }

                if (have <= 0)
                    ImGui.PopStyleColor();

                if (ImGui.IsItemHovered() && IsSoil(option))
                    ImGui.SetTooltip(SoilInfo.Describe(option));
            }
        }
        finally
        {
            ImGui.EndCombo();
        }

        return changed;
    }

    /// <summary>How many of a seed or soil (by name) the four bags hold.</summary>
    public static int CountInBags(string itemName) => InventoryLocator.Count(ItemIdOf(itemName));

    /// <summary>The item id of a seed, soil or fertilizer name, or 0 when it is none of them.</summary>
    public static uint ItemIdOf(string itemName)
    {
        if (GardenCatalog.TryGetSeedItemId(itemName, out var id)
            || GardenCatalog.TryGetSoilItemId(itemName, out id)
            || GardenCatalog.TryGetFertilizerItemId(itemName, out id))
            return id;

        return 0;
    }

    private static bool IsSoil(string name) => GardenCatalog.TryGetSoilItemId(name, out _);

    /// <summary>
    /// Tabs drawn as pill buttons (Material style): the selected one filled with the secondary container and teal text,
    /// the others flat with muted text. Tabs listed in <paramref name="groupStarts"/> begin a new group, set apart by a
    /// wider gap with a thin vertical line. With <paramref name="divider"/>, a thin line under the row separates it
    /// from the content (leave it off to use the pills as a choice inside a section).
    /// </summary>
    /// <returns>True when the selection changed.</returns>
    public static bool PillTabs(string id, IReadOnlyList<string> labels, ref int selected,
                                IReadOnlyCollection<int>? groupStarts = null, bool divider = true)
    {
        var changed = false;
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        ImGui.PushID(id);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, ImGui.GetFrameHeight() / 2f);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new System.Numerics.Vector2(14f, 5f) * scale);
        try
        {
            for (var i = 0; i < labels.Count; i++)
            {
                if (i > 0 && groupStarts != null && groupStarts.Contains(i))
                {
                    // Group gap: space, a short vertical line, space
                    ImGui.SameLine(0, 9f * scale);
                    var top = ImGui.GetCursorScreenPos();
                    var height = ImGui.GetFrameHeight();
                    ImGui.GetWindowDrawList().AddLine(top + new Vector2(0, height * 0.2f), top + new Vector2(0, height * 0.8f),
                        ImGui.GetColorU32(ThemeManager.OutlineVariant), 1f * scale);
                    ImGui.Dummy(new Vector2(1f * scale, height));
                    ImGui.SameLine(0, 9f * scale);
                }
                else if (i > 0)
                {
                    ImGui.SameLine(0, 4f * scale);
                }

                var active = i == selected;
                ImGui.PushStyleColor(ImGuiCol.Button, active ? ThemeManager.SecondaryContainer : System.Numerics.Vector4.Zero);
                ImGui.PushStyleColor(ImGuiCol.ButtonHovered,
                    active ? ThemeManager.SecondaryContainer : ThemeManager.WithAlpha(ThemeManager.Text, 0.08f));
                ImGui.PushStyleColor(ImGuiCol.ButtonActive, ThemeManager.WithAlpha(ThemeManager.Primary, 0.18f));
                ImGui.PushStyleColor(ImGuiCol.Text, active ? ThemeManager.Primary : ThemeManager.TextMuted);
                if (ImGui.Button(labels[i]) && !active)
                {
                    selected = i;
                    changed = true;
                }

                ImGui.PopStyleColor(4);
            }
        }
        finally
        {
            ImGui.PopStyleVar(2);
            ImGui.PopID();
        }

        if (!divider)
            return changed;

        // Divider under the tab row
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        ImGui.GetWindowDrawList().AddLine(start, start + new System.Numerics.Vector2(width, 0),
            ImGui.GetColorU32(ThemeManager.WithAlpha(ThemeManager.OutlineVariant, 0.8f)), 1f * scale);
        ImGui.Dummy(new System.Numerics.Vector2(width, 2f * scale));
        return changed;
    }

    /// <summary>True while Shift or Ctrl is held: the modifier that unlocks destructive clicks.</summary>
    public static bool DestructiveModifierHeld()
    {
        var io = ImGui.GetIO();
        return io.KeyShift || io.KeyCtrl;
    }

    /// <summary>
    /// Square icon button with a dim rounded background. While <paramref name="active"/> is true the background
    /// stays tinted with <paramref name="activeTint"/>, so toggles and running actions read at a glance.
    /// The id keeps two equal icons apart.
    /// </summary>
    public static bool IconButton(string id, FontAwesomeIcon icon, Vector4 iconColor, string tooltip,
                                   bool active = false, Vector4? activeTint = null)
    {
        // Measured with the normal font, so the square matches the height of the text line
        var size = new Vector2(ImGui.GetFrameHeight());
        var background = active
            ? ThemeManager.Mix(ThemeManager.IconBackground, activeTint ?? ThemeManager.ControlActive, 0.35f)
            : ThemeManager.IconBackground;

        // The button has no label; the icon is drawn on top, centered by hand. ImGui left-aligns a label that is
        // wider than the button (the eye glyphs are), so its own centering cannot be relied on.
        bool clicked;
        using (ImRaii.PushColor(ImGuiCol.Button, background))
        using (ImRaii.PushColor(ImGuiCol.ButtonHovered, ThemeManager.Mix(background, ThemeManager.Text, 0.12f)))
        using (ImRaii.PushColor(ImGuiCol.ButtonActive, ThemeManager.Mix(background, ThemeManager.Text, 0.22f)))
        {
            clicked = ImGui.Button($"##{id}", size);
        }

        DrawCenteredIcon(icon, iconColor, ImGui.GetItemRectMin(), size);

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(tooltip);

        return clicked;
    }

    /// <summary>
    /// Draws the icon in the exact middle of the box. Icons wider or taller than about 70% of the box are scaled down,
    /// so wide glyphs such as the crossed eye keep a margin on both sides.
    /// </summary>
    public static void DrawCenteredIcon(FontAwesomeIcon icon, Vector4 color, Vector2 boxMin, Vector2 boxSize)
    {
        var glyph = icon.ToIconString();
        var font = UiBuilder.IconFont;

        float fontSize;
        Vector2 textSize;
        using (ImRaii.PushFont(font))
        {
            fontSize = ImGui.GetFontSize();
            textSize = ImGui.CalcTextSize(glyph);
        }

        if (textSize.X <= 0f || textSize.Y <= 0f)
            return;

        var fit = MathF.Min(1f, MathF.Min(boxSize.X * 0.7f / textSize.X, boxSize.Y * 0.7f / textSize.Y));
        var drawn = textSize * fit;
        var position = boxMin + ((boxSize - drawn) / 2f);

        // GetColorU32 applies the current style alpha, so the icon also dims inside BeginDisabled
        ImGui.GetWindowDrawList().AddText(font, fontSize * fit,
            new Vector2(MathF.Round(position.X), MathF.Round(position.Y)), ImGui.GetColorU32(color), glyph);
    }


    /// <summary>
    /// A rounded, bordered frame whose height follows its content, used around the ring of beds.
    /// Always call <see cref="EndFrame"/> afterwards, whatever this returns.
    /// </summary>
    /// <param name="innerWidth">Width of the content; the frame adds its padding around it.</param>
    public static bool BeginFrame(string id, float innerWidth)
        => BeginBox(id, innerWidth + (ImGui.GetStyle().WindowPadding.X * 2), ThemeManager.Background);

    /// <summary>
    /// A full-width rounded section with its own background, whose height follows its content (title rows, goal, ...).
    /// Always call <see cref="EndFrame"/> afterwards, whatever this returns.
    /// </summary>
    public static bool BeginSection(string id) => BeginBox(id, ImGui.GetContentRegionAvail().X, ThemeManager.Cell);

    /// <summary>A label on the left at a fixed width, so the controls after it line up across rows.</summary>
    public static void RowLabel(string label, float width)
    {
        var start = ImGui.GetCursorPosX();
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled(label);
        ImGui.SameLine(start + width);
    }

    private static bool BeginBox(string id, float width, Vector4 background)
    {
        // This ImGui version has no auto-height child, so the height measured on the previous frame is used
        var key = ImGui.GetID(id);
        var height = FrameHeights.TryGetValue(key, out var measured) ? measured : ImGui.GetFrameHeightWithSpacing() * 2;

        ImGui.PushStyleColor(ImGuiCol.ChildBg, background);
        var open = ImGui.BeginChild(id, new Vector2(width, height), true,
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        ImGui.PopStyleColor();

        FrameKeys.Push((key, open));
        return open;
    }

    public static void EndFrame()
    {
        // Content height plus the bottom padding, without the spacing after the last item. A frame scrolled out of
        // view draws nothing, so it is only measured while visible; measuring it empty made cards shrink and grow
        // while scrolling, which made the scrollbar jump.
        var style = ImGui.GetStyle();
        var (key, open) = FrameKeys.Count > 0 ? FrameKeys.Pop() : (0u, false);
        if (open)
            FrameHeights[key] = ImGui.GetCursorPosY() - style.ItemSpacing.Y + style.WindowPadding.Y;

        ImGui.EndChild();
    }

    private static readonly Dictionary<uint, float> FrameHeights = new();
    private static readonly Stack<(uint Key, bool Open)> FrameKeys = new();

    /// <summary>A small muted section title followed by a thin line to the right edge, to separate parts of a card.</summary>
    public static void SectionHeader(string title)
    {
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        ImGui.TextDisabled(title);
        ImGui.SameLine();
        var start = ImGui.GetCursorScreenPos() + new Vector2(0, ImGui.GetTextLineHeight() / 2f);
        var width = ImGui.GetContentRegionAvail().X;
        ImGui.GetWindowDrawList().AddLine(start, start + new Vector2(width, 0),
            ImGui.GetColorU32(ThemeManager.WithAlpha(ThemeManager.OutlineVariant, 0.9f)), 1f * scale);
        ImGui.NewLine();
    }

    // ---- Segmented toggle ----

    private static readonly Dictionary<uint, float> ToggleKnobs = new();

    /// <summary>
    /// A switch: a capsule holding every option, with a rounded knob that slides behind the selected one. It reads as
    /// "pick one of these", unlike loose pill buttons.
    /// </summary>
    /// <returns>True when the selection changed.</returns>
    public static bool SegmentedToggle(string id, IReadOnlyList<string> labels, ref int selected, float width)
    {
        var scale = Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        var key = ImGui.GetID(id);
        var height = ImGui.GetFrameHeight() + (4f * scale);
        var inset = 3f * scale;
        var segment = width / labels.Count;
        var origin = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();

        // The knob eases towards the selected segment
        var position = ToggleKnobs.TryGetValue(key, out var stored) ? stored : selected;
        position += (selected - position) * MathF.Min(1f, ImGui.GetIO().DeltaTime * 14f);
        if (MathF.Abs(selected - position) < 0.001f)
            position = selected;
        ToggleKnobs[key] = position;

        drawList.AddRectFilled(origin, origin + new Vector2(width, height), ImGui.GetColorU32(ThemeManager.Control), height / 2f);
        var knobMin = origin + new Vector2((position * segment) + inset, inset);
        var knobMax = knobMin + new Vector2(segment - (inset * 2), height - (inset * 2));
        drawList.AddRectFilled(knobMin, knobMax, ImGui.GetColorU32(ThemeManager.PrimaryContainer), (height - (inset * 2)) / 2f);

        var changed = false;
        ImGui.PushID(id);
        for (var i = 0; i < labels.Count; i++)
        {
            var min = origin + new Vector2(i * segment, 0);
            ImGui.SetCursorScreenPos(min);
            if (ImGui.InvisibleButton($"##seg{i}", new Vector2(segment, height)))
            {
                // Clicking the option that is already on flips a two-way switch to the other side
                var next = i != selected ? i : labels.Count == 2 ? 1 - i : i;
                changed = next != selected;
                selected = next;
            }

            var color = i == selected ? ThemeManager.Primary : ImGui.IsItemHovered() ? ThemeManager.Text : ThemeManager.TextMuted;
            var text = ImGui.CalcTextSize(labels[i]);
            drawList.AddText(min + new Vector2((segment - text.X) / 2f, (height - text.Y) / 2f), ImGui.GetColorU32(color), labels[i]);
        }

        ImGui.PopID();
        ImGui.SetCursorScreenPos(origin);
        ImGui.Dummy(new Vector2(width, height));
        return changed;
    }

    // ---- Scroll area ----

    /// <summary>
    /// A scrolling region with ImGui's own scrollbar (styled wider and round in the theme). The bar is always shown,
    /// so the content never changes width when it starts to overflow.
    /// Always call <see cref="EndScrollArea"/> afterwards, whatever this returns.
    /// </summary>
    /// <param name="size">Size of the whole region; zero components fill the available space.</param>
    public static bool BeginScrollArea(string id, Vector2 size, bool border, Vector4? background = null)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, background ?? Vector4.Zero);
        var open = ImGui.BeginChild(id, size, border, ImGuiWindowFlags.AlwaysVerticalScrollbar);
        ImGui.PopStyleColor();
        return open;
    }

    public static void EndScrollArea() => ImGui.EndChild();

    /// <summary>
    /// Space kept between scrolling content and the scrollbar, equal to the window's side padding, so the content
    /// has the same margin on both sides.
    /// </summary>
    public static float ScrollContentGap() => ImGui.GetStyle().WindowPadding.X;

    /// <summary>Width the scrollbar plus that gap take from the right side of a scroll area.</summary>
    public static float ScrollReserve() => ImGui.GetStyle().ScrollbarSize + ScrollContentGap();
}
