using System;

namespace GardenMinimal.Models;

/// <summary>Summary of one patch, shared by the overlay, the chat notices and the main window.</summary>
/// <param name="OldestTendUtc">The longest-ago tend among growing plants, when known.</param>
/// <param name="NextWiltUtc">
/// When the first growing plant wilts if nobody tends it (last tend + its seed's wilt time), when known.
/// </param>
/// <param name="CanFertilize">Growing plants that can take fertilizer now (their hour passed, or never fertilized by the plugin).</param>
/// <param name="NextFertilizeUtc">When the next plant can take fertilizer again, when none can now and it is known.</param>
public readonly record struct PatchStatus(
    int Thirsty, int Ready, int Growing, int Empty, DateTime? OldestTendUtc, DateTime? NextWiltUtc,
    int CanFertilize = 0, DateTime? NextFertilizeUtc = null)
{
    /// <summary>A plant takes fertilizer once per Earth hour (ffxivgardening; the game refuses earlier ones in chat).</summary>
    public static readonly TimeSpan FertilizeCooldown = TimeSpan.FromHours(1);

    public static PatchStatus Of(GardenPatchModel patch)
    {
        var now = DateTime.UtcNow;
        var thirsty = 0;
        var ready = 0;
        var growing = 0;
        var empty = 0;
        var canFertilize = 0;
        DateTime? oldest = null;
        DateTime? nextWilt = null;
        DateTime? nextFertilize = null;

        foreach (var slot in patch.Slots)
        {
            if (!slot.IsKnown)
                continue;

            switch (slot.HealthState)
            {
                case PlantHealthState.Empty:
                    empty++;
                    continue;
                case PlantHealthState.ReadyToHarvest:
                    ready++;
                    continue;
                case PlantHealthState.NeedsWater:
                case PlantHealthState.Wilted:
                    thirsty++;
                    break;
            }

            // Only growing plants need tending, so only they count for the tend and wilt times
            growing++;
            if (slot.LastTendedUtc != default && (oldest == null || slot.LastTendedUtc < oldest))
                oldest = slot.LastTendedUtc;

            var wilt = SeedTimes.WiltAtUtc(slot);
            if (wilt != null && (nextWilt == null || wilt < nextWilt))
                nextWilt = wilt;

            var fertilizeAt = slot.LastFertilizedUtc == default ? now : slot.LastFertilizedUtc + FertilizeCooldown;
            if (fertilizeAt <= now)
                canFertilize++;
            else if (nextFertilize == null || fertilizeAt < nextFertilize)
                nextFertilize = fertilizeAt;
        }

        return new PatchStatus(thirsty, ready, growing, empty, oldest, nextWilt, canFertilize,
            canFertilize > 0 ? null : nextFertilize);
    }

    /// <summary>When this plant can take fertilizer again, or null when it can now (or is not growing).</summary>
    public static DateTime? FertilizeAgainAtUtc(PlantSlotModel slot)
    {
        if (!slot.IsKnown || slot.HealthState is PlantHealthState.Empty or PlantHealthState.ReadyToHarvest || slot.LastFertilizedUtc == default)
            return null;

        var at = slot.LastFertilizedUtc + FertilizeCooldown;
        return at > DateTime.UtcNow ? at : null;
    }

    /// <summary>
    /// True when the reminder is on (<paramref name="hoursBeforeWilt"/> above 0) and a growing plant wilts within that
    /// many hours, or already has. Plants whose wilt time or last tend is unknown do not count.
    /// </summary>
    public bool IsOverdue(int hoursBeforeWilt, DateTime nowUtc)
        => hoursBeforeWilt > 0 && NextWiltUtc != null && NextWiltUtc.Value - nowUtc <= TimeSpan.FromHours(hoursBeforeWilt);

    public bool NeedsAttention(int hoursBeforeWilt, DateTime nowUtc)
        => Thirsty > 0 || Ready > 0 || IsOverdue(hoursBeforeWilt, nowUtc);

    /// <summary>Short age such as "just now", "12m ago", "5h ago" or "2d ago".</summary>
    public static string FormatAge(TimeSpan span)
    {
        if (span < TimeSpan.FromMinutes(1))
            return "just now";
        if (span < TimeSpan.FromHours(1))
            return $"{(int)span.TotalMinutes}m ago";

        return span < TimeSpan.FromDays(1)
            ? $"{(int)span.TotalHours}h ago"
            : $"{(int)span.TotalDays}d ago";
    }

    /// <summary>Short time left such as "now", "45m", "5h" or "1d 3h".</summary>
    public static string FormatLeft(TimeSpan span)
    {
        if (span <= TimeSpan.Zero)
            return "now";
        if (span < TimeSpan.FromHours(1))
            return $"{(int)span.TotalMinutes}m";

        return span < TimeSpan.FromDays(1)
            ? $"{(int)span.TotalHours}h"
            : $"{(int)span.TotalDays}d {span.Hours}h";
    }
}
