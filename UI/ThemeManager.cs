using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using GardenMinimal.Models;

namespace GardenMinimal.UI;

/// <summary>
/// Dark Material-style theme with a teal accent, inspired by GatherBuddy Reborn's look (its RebornMaterial theme with the
/// teal preset 0x00897B): tonal dark surfaces, rounded frames, pill-shaped tabs, round slider grabs, thin outlines.
/// The colors and sizes are approximations written for this plugin; no code of that library is used.
/// </summary>
public static class ThemeManager
{
    // Surfaces, from darkest to lightest (tonal steps of a teal-tinted neutral)
    public static readonly Vector4 Background = Hex(0x0F1514);       // window
    public static readonly Vector4 Card = Hex(0x171D1C);             // cards and panels
    public static readonly Vector4 Cell = Hex(0x1F2625);             // cells inside a card
    public static readonly Vector4 IconBackground = Hex(0x283130);   // square behind icon buttons
    public static readonly Vector4 Control = Hex(0x2B3432);          // frames: combos, inputs, sliders
    public static readonly Vector4 ControlHovered = Hex(0x34403E);
    public static readonly Vector4 ControlActive = Hex(0x3C4D4A);

    // Accent (teal)
    public static readonly Vector4 Primary = Hex(0x4FD8C4);
    public static readonly Vector4 PrimaryDim = Hex(0x2FB5A3);
    public static readonly Vector4 PrimaryContainer = Hex(0x00504A);
    public static readonly Vector4 SecondaryContainer = Hex(0x2C4A46);
    public static readonly Vector4 OutlineVariant = Hex(0x3F4947);

    public static readonly Vector4 Text = Hex(0xDDE4E2);
    public static readonly Vector4 TextMuted = Hex(0x93A29F);

    // Plant states (the overlay uses them too)
    public static readonly Vector4 Healthy = Hex(0x7EDC8A);
    public static readonly Vector4 NeedsWater = Hex(0xE8B84A);
    public static readonly Vector4 Wilted = Hex(0xE07562);

    public static readonly Vector4 Ready = Hex(0x5BC4E0);

    /// <summary>A plant that needs water: purple, like the glow the game shows on a thirsty crop.</summary>
    public static readonly Vector4 Thirsty = Hex(0xB57EDC);
    public static readonly Vector4 Empty = Hex(0x76836F);

    /// <summary>Blue used by every watering action, so "water" reads at a glance.</summary>
    public static readonly Vector4 Water = Hex(0x4FA3F0);

    /// <summary>Lime used by fertilizing, so it never looks like water (blue) or thirst (purple).</summary>
    public static readonly Vector4 Fertilizer = Hex(0xB5D06A);

    /// <summary>Overlay dot: fertilize now, while it still helps a lot (muted yellow).</summary>
    public static readonly Vector4 FertilizeSoon = Hex(0xC9B458);

    /// <summary>Soft tint that the card fades towards while a patch is being worked on.</summary>
    public static readonly Vector4 Tending = Hex(0x1E4A45);
    public static readonly Vector4 TendingBorder = Primary;

    public static Vector4 Mix(Vector4 from, Vector4 to, float amount) => Vector4.Lerp(from, to, Math.Clamp(amount, 0f, 1f));

    public static Vector4 WithAlpha(Vector4 color, float alpha) => color with { W = alpha };

    public static Vector4 ColorFor(PlantHealthState state) => state switch
    {
        PlantHealthState.Healthy => Healthy,
        PlantHealthState.NeedsWater => Thirsty,
        PlantHealthState.Wilted => Wilted,
        PlantHealthState.ReadyToHarvest => Ready,
        _ => Empty
    };

    /// <summary>Applies the theme. Disposing pops exactly the pushes made here.</summary>
    public static IDisposable Apply() => new ThemeScope();

    private static Vector4 Hex(uint rgb) => new(
        ((rgb >> 16) & 0xFF) / 255f,
        ((rgb >> 8) & 0xFF) / 255f,
        (rgb & 0xFF) / 255f,
        1f);

    private sealed class ThemeScope : IDisposable
    {
        private int colors;
        private int vars;
        private bool disposed;

        public ThemeScope()
        {
            Color(ImGuiCol.WindowBg, Background);
            Color(ImGuiCol.ChildBg, Card);
            Color(ImGuiCol.PopupBg, Hex(0x1D2423));
            Color(ImGuiCol.Border, WithAlpha(OutlineVariant, 0.6f));
            Color(ImGuiCol.BorderShadow, Vector4.Zero);
            Color(ImGuiCol.Text, Text);
            Color(ImGuiCol.TextDisabled, TextMuted);
            Color(ImGuiCol.TextSelectedBg, WithAlpha(Primary, 0.35f));
            Color(ImGuiCol.TitleBg, Background);
            Color(ImGuiCol.TitleBgActive, Card);
            Color(ImGuiCol.TitleBgCollapsed, Background);

            Color(ImGuiCol.FrameBg, Control);
            Color(ImGuiCol.FrameBgHovered, ControlHovered);
            Color(ImGuiCol.FrameBgActive, ControlActive);

            Color(ImGuiCol.Button, SecondaryContainer);
            Color(ImGuiCol.ButtonHovered, Mix(SecondaryContainer, Text, 0.10f));
            Color(ImGuiCol.ButtonActive, Mix(SecondaryContainer, Primary, 0.25f));

            Color(ImGuiCol.Header, WithAlpha(SecondaryContainer, 0.7f));
            Color(ImGuiCol.HeaderHovered, Mix(SecondaryContainer, Text, 0.10f));
            Color(ImGuiCol.HeaderActive, Mix(SecondaryContainer, Primary, 0.25f));

            Color(ImGuiCol.CheckMark, Primary);
            Color(ImGuiCol.SliderGrab, Primary);
            Color(ImGuiCol.SliderGrabActive, PrimaryDim);

            Color(ImGuiCol.Separator, WithAlpha(OutlineVariant, 0.8f));
            Color(ImGuiCol.SeparatorHovered, WithAlpha(Primary, 0.6f));
            Color(ImGuiCol.SeparatorActive, Primary);
            Color(ImGuiCol.ResizeGrip, Vector4.Zero);
            Color(ImGuiCol.ResizeGripHovered, WithAlpha(Primary, 0.35f));
            Color(ImGuiCol.ResizeGripActive, WithAlpha(Primary, 0.65f));

            Color(ImGuiCol.ScrollbarBg, Vector4.Zero);
            Color(ImGuiCol.ScrollbarGrab, WithAlpha(Hex(0x889491), 0.45f));
            Color(ImGuiCol.ScrollbarGrabHovered, WithAlpha(Hex(0x889491), 0.7f));
            Color(ImGuiCol.ScrollbarGrabActive, WithAlpha(Primary, 0.8f));

            Color(ImGuiCol.Tab, Card);
            Color(ImGuiCol.TabHovered, SecondaryContainer);
            // The active tab color name differs between ImGui versions
            ColorByName(SecondaryContainer, "TabActive", "TabSelected");

            Color(ImGuiCol.TableHeaderBg, Cell);
            Color(ImGuiCol.TableBorderStrong, WithAlpha(OutlineVariant, 0.8f));
            Color(ImGuiCol.TableBorderLight, WithAlpha(OutlineVariant, 0.5f));
            Color(ImGuiCol.ModalWindowDimBg, new Vector4(0f, 0f, 0f, 0.55f));

            var scale = ImGuiHelpers.GlobalScale;
            Var(ImGuiStyleVar.WindowBorderSize, 0f);
            Var(ImGuiStyleVar.ChildBorderSize, 1f);
            Var(ImGuiStyleVar.FrameBorderSize, 0f);
            Var(ImGuiStyleVar.PopupBorderSize, 1f);
            Var(ImGuiStyleVar.WindowRounding, 10f * scale);
            Var(ImGuiStyleVar.ChildRounding, 9f * scale);
            Var(ImGuiStyleVar.PopupRounding, 9f * scale);
            Var(ImGuiStyleVar.FrameRounding, 6f * scale);
            Var(ImGuiStyleVar.TabRounding, 6f * scale);
            // Round slider grabs and scrollbars, like Material sliders. The scrollbar is 12 px wide so it is easy to grab.
            Var(ImGuiStyleVar.GrabRounding, 12f * scale);
            Var(ImGuiStyleVar.GrabMinSize, 13f * scale);
            Var(ImGuiStyleVar.ScrollbarRounding, 12f * scale);
            Var(ImGuiStyleVar.ScrollbarSize, 12f * scale);
            Var(ImGuiStyleVar.WindowPadding, new Vector2(10f, 8f) * scale);
            Var(ImGuiStyleVar.FramePadding, new Vector2(7f, 4f) * scale);
            Var(ImGuiStyleVar.ItemSpacing, new Vector2(6f, 5f) * scale);
            Var(ImGuiStyleVar.ItemInnerSpacing, new Vector2(5f, 4f) * scale);
            Var(ImGuiStyleVar.CellPadding, new Vector2(4f, 3f) * scale);
        }

        public void Dispose()
        {
            if (disposed)
                return;

            disposed = true;
            ImGui.PopStyleVar(vars);
            ImGui.PopStyleColor(colors);
        }

        private void Color(ImGuiCol target, Vector4 value)
        {
            ImGui.PushStyleColor(target, value);
            colors++;
        }

        private void ColorByName(Vector4 value, params string[] names)
        {
            foreach (var name in names)
            {
                if (Enum.TryParse<ImGuiCol>(name, out var target))
                {
                    Color(target, value);
                    return;
                }
            }
        }

        private void Var(ImGuiStyleVar target, float value)
        {
            ImGui.PushStyleVar(target, value);
            vars++;
        }

        private void Var(ImGuiStyleVar target, Vector2 value)
        {
            ImGui.PushStyleVar(target, value);
            vars++;
        }
    }
}
