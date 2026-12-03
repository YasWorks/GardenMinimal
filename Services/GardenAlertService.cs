using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;
using GardenMinimal.Models;

namespace GardenMinimal.Services;

/// <summary>
/// Prints a chat notice when a plant of a watched patch becomes thirsty or ready, and an optional reminder some hours
/// before one of its plants wilts. Only changes are announced: the first state seen for each plant
/// (for example the saved state at load) is recorded silently, so nothing is repeated after a reload.
/// Thirst can only be read on your own plot, so notices about thirst arrive when you get there.
/// </summary>
public sealed class GardenAlertService : IDisposable
{
    private const string ChatTag = "GardenMinimal";
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(2);

    private readonly IFramework framework;
    private readonly IClientState clientState;
    private readonly IChatGui chatGui;
    private readonly Configuration configuration;
    private readonly IGardenService gardenService;
    private readonly IPluginLog log;

    // Last state seen per plant, keyed by "patch id#slot index"
    private readonly Dictionary<string, PlantHealthState> lastStates = new();

    // Patches whose overdue reminder was already printed; cleared when they are tended again
    private readonly HashSet<string> reminded = new();

    private DateTime lastCheckUtc;

    public GardenAlertService(
        IFramework framework,
        IClientState clientState,
        IChatGui chatGui,
        Configuration configuration,
        IGardenService gardenService,
        IPluginLog log)
    {
        this.framework = framework;
        this.clientState = clientState;
        this.chatGui = chatGui;
        this.configuration = configuration;
        this.gardenService = gardenService;
        this.log = log;

        framework.Update += OnUpdate;
    }

    public void Dispose()
    {
        framework.Update -= OnUpdate;
    }

    private void OnUpdate(IFramework _)
    {
        var now = DateTime.UtcNow;
        if (now - lastCheckUtc < CheckInterval)
            return;

        lastCheckUtc = now;

        try
        {
            Check(now);
        }
        catch (Exception ex)
        {
            log.Error(ex, "Garden alert check failed.");
        }
    }

    private void Check(DateTime now)
    {
        // Simulated data is for trying the window only, it must never produce notices
        if (!clientState.IsLoggedIn || gardenService.DataSource == GardenDataSource.Simulated)
            return;

        foreach (var patch in gardenService.Patches)
        {
            if (!configuration.WatchedPatches.Contains(patch.Id))
                continue;

            var becameThirsty = 0;
            var becameReady = 0;
            foreach (var slot in patch.Slots)
            {
                if (!slot.IsKnown)
                    continue;

                var key = $"{patch.Id}#{slot.Index}";
                var known = lastStates.TryGetValue(key, out var previous);
                lastStates[key] = slot.HealthState;

                if (!known || previous == slot.HealthState)
                    continue;

                if (slot.HealthState == PlantHealthState.NeedsWater)
                    becameThirsty++;
                else if (slot.HealthState == PlantHealthState.ReadyToHarvest)
                    becameReady++;
            }

            if (becameThirsty > 0 && configuration.ChatAlertThirsty)
                Notify($"{patch.DisplayId}: {Plants(becameThirsty)} need{(becameThirsty == 1 ? "s" : string.Empty)} water.");

            if (becameReady > 0 && configuration.ChatAlertReady)
                Notify($"{patch.DisplayId}: {Plants(becameReady)} {(becameReady == 1 ? "is" : "are")} ready to harvest.");

            CheckReminder(patch, now);
        }
    }

    private void CheckReminder(GardenPatchModel patch, DateTime now)
    {
        var status = PatchStatus.Of(patch);
        if (!status.IsOverdue(configuration.TendReminderHours, now))
        {
            reminded.Remove(patch.Id);
            return;
        }

        // One reminder per overdue period (and once per session for a patch already overdue at load)
        if (!reminded.Add(patch.Id))
            return;

        var left = status.NextWiltUtc!.Value - now;
        Notify(left <= TimeSpan.Zero
            ? $"{patch.DisplayId}: a plant has wilted. Tend it within {SeedTimes.HoursFromWiltToDeath}h or it dies."
            : $"{patch.DisplayId}: a plant wilts in ~{PatchStatus.FormatLeft(left)}. Tend the patch to reset it.");
    }

    private void Notify(string message)
    {
        log.Information($"[Alert] {message}");
        chatGui.Print(message, ChatTag);
    }

    private static string Plants(int count) => count == 1 ? "1 plant" : $"{count} plants";
}
