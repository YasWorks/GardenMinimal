using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Memory;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using GardenMinimal.Models;

namespace GardenMinimal.Services;

/// <summary>What the automation does to one bed.</summary>
public enum BedAction
{
    Tend,
    Plant,
    Remove,
    Fertilize,
    Harvest
}

/// <summary>
/// One bed to act on. Slot is 0 to 7 (plant number - 1). Soil and seed are item ids used to plant; the fertilizer item id
/// is used to fertilize.
/// </summary>
public readonly record struct BedTask(int Slot, BedAction Action, uint SoilItemId = 0, uint SeedItemId = 0, uint FertilizerItemId = 0);

/// <summary>
/// Walks to garden patches and acts on their beds one safe step at a time: tending (watering), planting and removing.
///
/// How the game handles a bed (worked out with /garden record and /garden watch on the English client):
///   - Every bed of a Deluxe Garden Patch is its own EventObj with baseId 2003757. The 8 objects of a patch share
///     the patch position and have consecutive entity ids. Bed N has the id (highest id of the 8) minus (N - 1).
///   - Interacting first shows a Talk window, then one SelectString menu whose value [2] names the bed and patch
///     ("3rd Bed, 1st Patch"). Planted bed: "Fertilize Crop", "Tend Crop", "Remove Crop", "Quit".
///     Empty bed: "Plant Seeds", "Quit".
///   - Tending: a thirsty plant has its Value4 go from 1 to 0; otherwise the menu closing is the only confirmation.
///   - Planting: "Plant Seeds" opens HousingGardening. Its callback (1, 0, 48 + screen page, slot) puts the soil,
///     (1, 1, 48 + page, slot) the seed, (0) confirms. A SelectYesno then asks "Prepare the bed with a bag of
///     <soil> and a bag of <seed>?"; Yes is callback 0. The bed then stores Value1 = GardeningSeed row, Value2 = 1.
///   - Removing: "Remove Crop", then SelectYesno "Are you certain you wish to remove this crop?", Yes = 0.
///   - Fertilizing: "Fertilize Crop" puts the inventory in a "Select fertilizer to apply." mode.
///     The fertilizer's item context menu (right click) then lists "Fertilize" first; choosing it is the ContextMenu
///     callback (0, entry index, 0). The automation opens that context menu with AgentInventoryContext.OpenForItemSlot
///     (memory bag and slot, owner = the open inventory window). The bed data shows no trace
///     of fertilizing, so success is the fertilizer count in the bags going down by one.
///   - Harvesting: a ready bed's menu is "Harvest Crop", "Quit". Choosing it opens a HousingHarvest window naming the
///     crop and its amount ([3], [4]); its callback (0) takes it. When the bed crossbred, a second HousingHarvest
///     follows with the new seeds, taken the same way. The bed then no longer holds a ready plant.
///
/// Safety rules built in:
///   - It only acts on patches the tracker reports as live (your own estate), and only on the known bed objects.
///   - Before each action the bed is checked in the data: tend needs a growing plant, plant an empty bed, remove a plant.
///   - When the menu title names a bed or patch, it must be the expected one, or everything stops. Removing also stops
///     when the title cannot be read at all.
///   - A menu entry is chosen only when its text matches the configured label exactly, and it is checked again right
///     before choosing. "Remove Crop" can only be chosen by a remove task.
///   - "Yes" is pressed only when the question matches what is expected (both item names when planting, the exact
///     configured text when removing). Otherwise "No" is pressed and everything stops.
///   - Each result is verified in the data afterwards.
///   - It stops on Stop, in combat, when the zone changes, on logout, on any error and after a fixed number of tries.
///   - Every step is separated by Configuration.ActionDelayMs and written to the log with the [Auto] prefix.
/// </summary>
public sealed unsafe class GardenAutomation : IDisposable
{
    /// <summary>Base id of a Deluxe Garden Patch bed. Other patch types may use another one.</summary>
    public const uint PatchEventBaseId = 2003757;

    private const float InteractRange = 3.5f;
    private const float MoveTolerance = 2.0f;
    private const float EventMatchRadius = 1.5f;
    private const int PlantsPerPatch = 8;
    private const int MaxFailuresPerPlant = 3;

    private static readonly TimeSpan MenuTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan WindowTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan ResultTimeout = TimeSpan.FromSeconds(6);

    /// <summary>A plant can be fertilized once per Earth hour (ffxivgardening's fertilizer timer).</summary>
    public static readonly TimeSpan FertilizeCooldown = PatchStatus.FertilizeCooldown;

    // Inventory windows that can host the fertilizer selection, depending on the player's inventory layout
    private static readonly string[] InventoryAddons = { "InventoryExpansion", "InventoryLarge", "Inventory" };
    private static readonly TimeSpan MoveTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan MoveStartGrace = TimeSpan.FromMilliseconds(600);

    // TextAdvance (or the player) usually closes the Talk window at once; after this the automation closes it itself
    private static readonly TimeSpan TalkGrace = TimeSpan.FromMilliseconds(700);

    // The two numbers of the bed menu title ("3rd Bed, 1st Patch" in English), whatever the language
    private static readonly Regex TitleNumbers = new(@"\d+", RegexOptions.CultureInvariant);

    private enum Step
    {
        Idle,
        Moving,
        Target,
        Interact,
        WaitMenu,
        Choose,
        WaitTendDone,
        WaitGardening,
        PutSoil,
        PutSeed,
        Confirm,
        WaitYesno,
        AnswerYes,
        WaitPlanted,
        WaitRemoved,
        WaitFertilizeMode,
        OpenFertilizerMenu,
        WaitFertilizerMenu,
        ChooseFertilize,
        WaitFertilized,
        WaitHarvestWindow,
        AcceptHarvest,
        WaitHarvested,
        LeaveWalk,
        LeaveInteract,
        LeaveWaitQuestion,
        LeaveWaitOutside,
        TeleportWaitStart,
        TeleportWaitArrive
    }

    private sealed class PatchJob
    {
        public GardenObjectInfo Patch;
        public List<BedTask>? Tasks; // null: computed on arrival (every growing plant is tended)
    }

    private readonly IFramework framework;
    private readonly IClientState clientState;
    private readonly ICondition condition;
    private readonly IObjectTable objectTable;
    private readonly ITargetManager targetManager;
    private readonly IGameGui gameGui;
    private readonly GardenScanner scanner;
    private readonly NavigationService navigation;
    private readonly Configuration configuration;
    private readonly IPluginLog log;

    private readonly Queue<PatchJob> pending = new();
    private readonly Queue<BedTask> taskQueue = new();
    private List<uint> plantIds = new();
    private PatchJob? job;
    private GardenObjectInfo current;
    private BedTask task;
    private BedAction runKind;
    private Step step = Step.Idle;
    private bool allowMove;
    private bool moveOnly;
    private DateTime notBefore;
    private DateTime deadline;
    private DateTime? talkSince;
    private uint startTerritory;
    private int failures;
    private bool slotWasThirsty;
    private int chosenIndex;
    private int done;
    private bool titleWarningLogged;

    public GardenAutomation(
        IFramework framework,
        IClientState clientState,
        ICondition condition,
        IObjectTable objectTable,
        ITargetManager targetManager,
        IGameGui gameGui,
        GardenScanner scanner,
        NavigationService navigation,
        Configuration configuration,
        IPluginLog log)
    {
        this.framework = framework;
        this.clientState = clientState;
        this.condition = condition;
        this.objectTable = objectTable;
        this.targetManager = targetManager;
        this.gameGui = gameGui;
        this.scanner = scanner;
        this.navigation = navigation;
        this.configuration = configuration;
        this.log = log;

        framework.Update += OnUpdate;
    }

    public NavigationService Navigation => navigation;

    /// <summary>
    /// The game's number of a patch ("1st Patch" = 1). Supplied by the tracker, which numbers patches by furniture slot.
    /// 0 means unknown, and then the patch part of the menu title is not checked.
    /// </summary>
    public Func<GardenObjectInfo, int>? PatchNumberProvider { get; set; }

    /// <summary>Raised after a plant was tended: the patch position and the slot index (0 to 7).</summary>
    public event System.Action<Vector3, int>? PlantTended;

    /// <summary>Raised after a plant was fertilized: the patch position and the slot index (0 to 7).</summary>
    public event System.Action<Vector3, int>? PlantFertilized;

    /// <summary>
    /// When the plugin last fertilized a plant (patch position, slot), or null when never. Supplied by the tracker,
    /// used to respect the one-hour cooldown.
    /// </summary>
    public Func<Vector3, int, DateTime?>? LastFertilizedProvider { get; set; }

    /// <summary>True when this plant's fertilizer hour has passed (or it was never fertilized by the plugin).</summary>
    public bool CanFertilizeNow(Vector3 patchPosition, int slot)
    {
        var last = LastFertilizedProvider?.Invoke(patchPosition, slot);
        return last == null || DateTime.UtcNow - last.Value >= FertilizeCooldown;
    }

    public bool IsRunning => step != Step.Idle;

    public string Status { get; private set; } = "Idle.";

    /// <summary>True while the beds of the patch at this position are being worked on (not while walking).</summary>
    public bool IsTendingAt(Vector3 position)
        => step is >= Step.Target and <= Step.WaitHarvested && !moveOnly && Vector3.Distance(current.Position, position) < 0.3f;

    /// <summary>True while leaving the house or teleporting on the way to the patch at this position.</summary>
    public bool IsPreparingFor(Vector3 position)
        => step is >= Step.LeaveWalk and <= Step.TeleportWaitArrive && Vector3.Distance(prepTarget, position) < 0.3f;

    /// <summary>"Leaving the house..." or "Teleporting..." while preparing.</summary>
    public string PreparingLabel => step is Step.TeleportWaitStart or Step.TeleportWaitArrive ? "Teleporting..." : "Leaving the house...";

    /// <summary>What is being done to the bed being worked on (meaningful while <see cref="IsTendingAt"/> is true).</summary>
    public BedAction CurrentAction => task.Action;

    /// <summary>True while a watering run includes the patch at this position: walking to it, tending it or queued.</summary>
    public bool IsWateringIncludes(Vector3 position)
    {
        if (step == Step.Idle || moveOnly || runKind != BedAction.Tend)
            return false;

        if (Vector3.Distance(current.Position, position) < 0.3f)
            return true;

        foreach (var queued in pending)
        {
            if (Vector3.Distance(queued.Patch.Position, position) < 0.3f)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Waters every plant that is still growing in each patch of the list, thirsty or not (watering also resets the
    /// plant's timer, so it avoids coming back for just a few). Walks there when allowMove is true.
    /// </summary>
    /// <returns>A short result message for the window or the chat.</returns>
    public string StartWater(IEnumerable<GardenObjectInfo> patches, bool allowMove)
    {
        if (IsRunning)
            return "Already running. Use /garden stop first.";

        if (!clientState.IsLoggedIn)
            return "Not logged in.";

        var targets = patches.Where(p => TendableSlots(p).Count > 0 || (configuration.HarvestWhenTending && HarvestableSlots(p).Count > 0))
            .OrderBy(p => DistanceTo(p.Position))
            .ToList();
        if (targets.Count == 0)
            return "No patch with plants to water was found on this plot.";

        if (!allowMove && targets.All(p => DistanceTo(p.Position) > InteractRange))
            return "No patch is within reach. Move next to one, or use /garden water to walk there.";

        pending.Clear();
        foreach (var patch in targets)
            pending.Enqueue(new PatchJob { Patch = patch });

        BeginRun(BedAction.Tend, allowMove);
        log.Information($"[Auto] Starting: {pending.Count} patch(es) to water, allowMove={allowMove}.");
        return BeginNextPatch() ? "Watering started." : Status;
    }

    // ---- Leaving the house first ----
    //
    // The door is an EventObj named "Exit" (baseId 2002738) near the entrance. Interacting with it asks
    // "Leave the estate hall?" (SelectYesno, in an FC house); Yes is callback 0. The yard loads and the patches show
    // up a few seconds later. A private house may word the question a little differently, so only its start is checked.

    private static readonly TimeSpan OutsideTimeout = TimeSpan.FromSeconds(40);
    private Func<bool>? outsideReady;
    private Vector3 prepTarget;
    private bool walkingToPatch;
    private bool teleportLoaded;
    private Func<string>? resumeOutside;
    private string leaveFor = string.Empty;

    /// <summary>
    /// From inside the house: walks to the exit, leaves (the one zone change a run accepts), waits until
    /// <paramref name="ready"/> says the yard and the patch are loaded, then calls <paramref name="resume"/>, which starts
    /// the real job (tend, fertilize, plant...) as if it had been clicked outside.
    /// </summary>
    /// <returns>A short result message for the window or the chat.</returns>
    public string StartLeavingHouse(string purpose, Vector3 target, Func<bool> ready, Func<string> resume)
    {
        if (IsRunning)
            return "Already running. Use /garden stop first.";

        var exit = FindExit();
        if (exit == null)
            return "You are inside the house, but its exit was not found nearby. Step out to the garden first.";

        outsideReady = ready;
        prepTarget = target;
        walkingToPatch = false;
        teleportLoaded = false;
        resumeOutside = resume;
        leaveFor = purpose;
        BeginRun(BedAction.Tend, allowMove: true);

        if (DistanceTo(exit.Position) > InteractRange)
        {
            if (!navigation.IsReady || !navigation.MoveTo(exit.Position, MoveTolerance))
            {
                step = Step.Idle;
                return "Walk to the house's exit first (vnavmesh is not available here to walk there).";
            }

            SetStep(Step.LeaveWalk, MoveStartGrace, MoveTimeout);
        }
        else
        {
            SetStep(Step.LeaveInteract, TimeSpan.Zero, TimeSpan.Zero);
        }

        Status = "Leaving the house.";
        log.Information($"[Auto] Inside the house: leaving it first, then {purpose}.");
        return $"Leaving the house, then {purpose}.";
    }

    private void TickLeaving(DateTime now)
    {
        switch (step)
        {
            case Step.LeaveWalk:
                if (navigation.IsMoving)
                {
                    if (now > deadline)
                    {
                        navigation.Stop();
                        Stop("walking to the exit took too long");
                    }

                    return;
                }

                SetStep(Step.LeaveInteract, Delay(), TimeSpan.Zero);
                break;

            case Step.LeaveInteract:
            {
                var exit = FindExit();
                if (exit == null || DistanceTo(exit.Position) > InteractRange)
                {
                    Stop("the house's exit is out of reach");
                    return;
                }

                targetManager.Target = exit;
                TargetSystem.Instance()->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)exit.Address, false);
                SetStep(Step.LeaveWaitQuestion, TimeSpan.FromMilliseconds(300), WindowTimeout);
                break;
            }

            case Step.LeaveWaitQuestion:
            {
                var yesno = GetVisibleAddon("SelectYesno");
                var question = yesno == null ? null : ReadAddonString(yesno, 0);
                if (string.IsNullOrWhiteSpace(question))
                {
                    if (now > deadline)
                        Stop("the exit did not ask to leave");
                    return;
                }

                // Only the leave question gets a Yes
                if (!question.Trim().StartsWith(configuration.LeaveHouseQuestionStart, StringComparison.OrdinalIgnoreCase))
                {
                    yesno->FireCallbackInt(1);
                    Stop($"unexpected question at the exit: \"{question}\"");
                    return;
                }

                yesno->FireCallbackInt(0);
                log.Information($"[Auto] Answered Yes to \"{question}\".");
                SetStep(Step.LeaveWaitOutside, TimeSpan.FromSeconds(1), OutsideTimeout);
                break;
            }

            case Step.LeaveWaitOutside:
            {
                // The yard must be loaded and the patch seen by the tracker before the job starts
                var loading = condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51];
                if (loading || clientState.TerritoryType == startTerritory || outsideReady?.Invoke() != true)
                {
                    if (now > deadline)
                        Stop("the garden did not load in time after leaving the house");
                    return;
                }

                Resume("Outside");
                break;
            }

            case Step.TeleportWaitStart:
                // The cast (or the loading screen) must begin; otherwise the game refused (combat, duty, no gil...)
                if (condition[ConditionFlag.Casting] || condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51]
                    || clientState.TerritoryType != startTerritory)
                    SetStep(Step.TeleportWaitArrive, TimeSpan.FromSeconds(1), TeleportArriveTimeout);
                else if (now > deadline)
                    Stop("the teleport did not start (see the game's chat for why)");
                break;

            case Step.TeleportWaitArrive:
            {
                // Arrived once a loading screen was seen and is over (a teleport within the same ward keeps the zone)
                var loading = condition[ConditionFlag.Casting] || condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51];
                if (condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51])
                    teleportLoaded = true;

                if (loading || (!teleportLoaded && clientState.TerritoryType == startTerritory))
                {
                    if (now > deadline)
                        Stop("the estate did not load in time after teleporting");
                    return;
                }

                // The patch is seen only while standing on the plot
                if (outsideReady?.Invoke() == true)
                {
                    if (walkingToPatch)
                        navigation.Stop();

                    Resume("Arrived at the estate");
                    break;
                }

                // The teleport lands in front of the estate, outside the plot boundary: walk towards the patch's saved
                // position until the plot (and the patch) is seen. vnavmesh may still be building this zone's mesh.
                if (!walkingToPatch && navigation.IsReady)
                {
                    if (navigation.MoveTo(prepTarget, MoveTolerance))
                    {
                        walkingToPatch = true;
                        Status = "Walking to the patch.";
                        log.Information($"[Auto] Arrived in front of the estate; walking to the patch at {prepTarget.X:F1}, {prepTarget.Z:F1}.");
                    }
                }

                if (now > deadline)
                {
                    if (walkingToPatch)
                        navigation.Stop();

                    Stop(navigation.IsReady || walkingToPatch
                        ? "arrived at the estate, but the patch did not come into sight"
                        : "arrived at the estate; walk onto the plot (vnavmesh is not ready here)");
                }

                break;
            }
        }
    }

    /// <summary>The preparation is over: start the job that was clicked.</summary>
    private void Resume(string where)
    {
        var resume = resumeOutside;
        step = Step.Idle;
        outsideReady = null;
        resumeOutside = null;
        log.Information($"[Auto] {where}. Now {leaveFor}.");
        var message = resume?.Invoke() ?? string.Empty;
        log.Information($"[Auto] {message}");
        Status = message;
    }

    private static readonly TimeSpan TeleportStartTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan TeleportArriveTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Teleports to one of the player's estates (by the game's teleport, not the Teleport window), waits until
    /// <paramref name="ready"/> says the patch is loaded, then calls <paramref name="resume"/> to start the real job.
    /// The destination comes from <see cref="EstateAetheryteProvider"/> ("Estate Hall (Free Company)" in the
    /// Teleport list). Teleporting costs gil like a normal teleport.
    /// </summary>
    /// <returns>A short result message for the window or the chat.</returns>
    public string StartTeleportToEstate(GardenLocationType estate, string purpose, Vector3 target, Func<bool> ready, Func<string> resume)
    {
        if (IsRunning)
            return "Already running. Use /garden stop first.";

        if (!clientState.IsLoggedIn)
            return "Not logged in.";

        var destination = EstateAetheryteProvider?.Invoke(estate);
        if (destination == null)
            return "This estate is not in your teleport list.";

        var telepo = FFXIVClientStructs.FFXIV.Client.Game.UI.Telepo.Instance();
        if (telepo == null)
            return "Teleporting is not available right now.";

        outsideReady = ready;
        prepTarget = target;
        walkingToPatch = false;
        teleportLoaded = false;
        resumeOutside = resume;
        leaveFor = purpose;
        BeginRun(BedAction.Tend, allowMove: true);

        if (!telepo->Teleport(destination.Value.AetheryteId, destination.Value.SubIndex))
        {
            step = Step.Idle;
            return "The game refused the teleport.";
        }

        SetStep(Step.TeleportWaitStart, TimeSpan.FromMilliseconds(500), TeleportStartTimeout);
        Status = "Teleporting to the estate.";
        log.Information($"[Auto] Teleporting to the estate (aetheryte {destination.Value.AetheryteId}, sub {destination.Value.SubIndex}), then {purpose}.");
        return $"Teleporting to the estate, then {purpose}.";
    }

    /// <summary>
    /// The teleport destination of an estate (Free Company or private house), or null when the player has none.
    /// Supplied by the plugin from Dalamud's aetheryte list.
    /// </summary>
    public Func<GardenLocationType, (uint AetheryteId, byte SubIndex)?>? EstateAetheryteProvider { get; set; }

    /// <summary>The house's exit door nearby: an EventObj with the known baseId, or the configured name.</summary>
    private Dalamud.Game.ClientState.Objects.Types.IGameObject? FindExit()
    {
        Dalamud.Game.ClientState.Objects.Types.IGameObject? best = null;
        var bestDistance = 60f;
        foreach (var obj in objectTable)
        {
            if (obj == null || obj.ObjectKind != ObjectKind.EventObj)
                continue;

            if (obj.BaseId != HouseExitBaseId && !string.Equals(obj.Name.TextValue, configuration.HouseExitName, StringComparison.OrdinalIgnoreCase))
                continue;

            var distance = DistanceTo(obj.Position);
            if (distance < bestDistance)
            {
                best = obj;
                bestDistance = distance;
            }
        }

        return best;
    }

    /// <summary>The exit door of the FC house. Other houses may use another id; the name is the fallback.</summary>
    private const uint HouseExitBaseId = 2002738;

    /// <summary>
    /// Fertilizes every growing plant of one patch whose hour has passed, using the configured fertilizer, as many as
    /// the bags allow. Ready plants and empty beds are skipped.
    /// </summary>
    /// <returns>A short result message for the window or the chat.</returns>
    public string StartFertilize(GardenObjectInfo patch)
    {
        if (IsRunning)
            return "Already running. Use /garden stop first.";

        if (!clientState.IsLoggedIn)
            return "Not logged in.";

        if (!GardenCatalog.TryGetFertilizerItemId(configuration.Fertilizer, out var fertilizerId))
            return $"Unknown fertilizer '{configuration.Fertilizer}'. Pick one in Settings.";

        var have = InventoryLocator.Count(fertilizerId);
        if (have == 0)
            return $"No {configuration.Fertilizer} in your bags.";

        var growing = TendableSlots(patch);
        var due = growing.Where(s => CanFertilizeNow(patch.Position, s)).ToList();
        if (due.Count == 0)
        {
            return growing.Count == 0
                ? "No growing plant to fertilize in this patch."
                : "Every plant here was fertilized less than an hour ago.";
        }

        var tasks = due.Take(have).Select(s => new BedTask(s, BedAction.Fertilize, FertilizerItemId: fertilizerId)).ToList();
        pending.Clear();
        pending.Enqueue(new PatchJob { Patch = patch, Tasks = tasks });
        BeginRun(BedAction.Fertilize, allowMove: true);
        log.Information($"[Auto] Starting: fertilizing {tasks.Count} plant(s) with {configuration.Fertilizer}" +
                        (tasks.Count < due.Count ? $" (only {have} in the bags, {due.Count} were due)." : "."));
        return BeginNextPatch() ? "Fertilizing started." : Status;
    }

    /// <summary>Harvests every ready plant of one patch. Growing plants and empty beds are left alone.</summary>
    /// <returns>A short result message for the window or the chat.</returns>
    public string StartHarvest(GardenObjectInfo patch)
    {
        if (IsRunning)
            return "Already running. Use /garden stop first.";

        if (!clientState.IsLoggedIn)
            return "Not logged in.";

        var ready = HarvestableSlots(patch);
        if (ready.Count == 0)
            return "No plant is ready to harvest in this patch.";

        var tasks = ready.Select(s => new BedTask(s, BedAction.Harvest)).ToList();
        pending.Clear();
        pending.Enqueue(new PatchJob { Patch = patch, Tasks = tasks });
        BeginRun(BedAction.Harvest, allowMove: true);
        log.Information($"[Auto] Starting: harvesting bed(s) {string.Join(", ", ready.Select(s => s + 1))}.");
        return BeginNextPatch() ? "Harvesting started." : Status;
    }

    /// <summary>
    /// Plants the given beds of one patch, in the given order. Every bed must be empty when its turn comes, or it is
    /// skipped. Nothing starts when the bags do not hold enough soil and seeds for the beds that are empty now.
    /// </summary>
    /// <returns>A short result message for the window or the chat.</returns>
    public string StartPlant(GardenObjectInfo patch, IReadOnlyList<BedTask> tasks)
    {
        if (tasks.Any(t => t.Action != BedAction.Plant))
            return "Nothing valid to plant.";

        return StartBeds(patch, tasks);
    }

    /// <summary>
    /// Runs removals and plantings on one patch, in the given order (used to replace a patch with a new layout:
    /// removals first, then plantings). A bed planted after its removal in the same run counts as empty for the
    /// item check. Nothing starts when the bags lack soil or seeds.
    /// </summary>
    /// <returns>A short result message for the window or the chat.</returns>
    public string StartBeds(GardenObjectInfo patch, IReadOnlyList<BedTask> tasks)
    {
        if (IsRunning)
            return "Already running. Use /garden stop first.";

        if (!clientState.IsLoggedIn)
            return "Not logged in.";

        if (tasks.Count == 0 || tasks.Any(t => t.Action == BedAction.Tend || t.Slot < 0 || t.Slot >= PlantsPerPatch))
            return "Nothing valid to do.";

        foreach (var t in tasks.Where(t => t.Action == BedAction.Plant))
        {
            if (!GardenCatalog.TryGetName(t.SoilItemId, out _) || !GardenCatalog.TryGetSeedRow(t.SeedItemId, out _))
                return $"Bed {t.Slot + 1}: unknown soil or seed.";
        }

        // Beds that will be empty when their planting turn comes use items
        var removed = tasks.Where(t => t.Action == BedAction.Remove).Select(t => t.Slot).ToHashSet();
        var plants = tasks.Where(t => t.Action == BedAction.Plant && (removed.Contains(t.Slot) || IsSlotEmpty(patch, t.Slot))).ToList();
        if (plants.Count == 0 && removed.Count == 0)
            return "None of these beds is empty.";

        var missing = MissingItems(plants);
        if (missing.Count > 0)
            return "Not enough in your bags: " + string.Join(", ", missing) + ". Nothing was done.";

        pending.Clear();
        pending.Enqueue(new PatchJob { Patch = patch, Tasks = tasks.ToList() });
        BeginRun(plants.Count > 0 ? BedAction.Plant : BedAction.Remove, allowMove: true);
        if (removed.Count > 0)
            log.Information($"[Auto] Starting: removing the crop of bed(s) {string.Join(", ", removed.Select(s => s + 1))}.");
        if (plants.Count > 0)
        {
            log.Information($"[Auto] Starting: planting {plants.Count} bed(s), in this order: " +
                            string.Join(", ", plants.Select(t => $"bed {t.Slot + 1} = {ItemName(t.SeedItemId)} in {ItemName(t.SoilItemId)}")));
        }

        return BeginNextPatch() ? (plants.Count > 0 ? "Planting started." : "Removing started.") : Status;
    }

    /// <summary>Removes (destroys) the crops of the given beds of one patch. Empty beds are skipped.</summary>
    /// <returns>A short result message for the window or the chat.</returns>
    public string StartRemove(GardenObjectInfo patch, IReadOnlyList<int> slots)
    {
        if (IsRunning)
            return "Already running. Use /garden stop first.";

        if (!clientState.IsLoggedIn)
            return "Not logged in.";

        var tasks = slots.Where(s => s >= 0 && s < PlantsPerPatch && !IsSlotEmpty(patch, s))
            .Distinct()
            .Select(s => new BedTask(s, BedAction.Remove))
            .ToList();
        if (tasks.Count == 0)
            return "None of these beds has a crop.";

        return StartBeds(patch, tasks);
    }

    /// <summary>Walks next to a patch and stops. Nothing is interacted with.</summary>
    public string StartMove(GardenObjectInfo patch)
    {
        if (IsRunning)
            return "Already running. Use /garden stop first.";

        if (!navigation.IsReady)
            return "vnavmesh is not ready (is it installed and does this area have a navigation mesh?).";

        pending.Clear();
        current = patch;
        allowMove = true;
        moveOnly = true;
        startTerritory = clientState.TerritoryType;
        if (!navigation.MoveTo(patch.Position, MoveTolerance))
            return "vnavmesh did not start the path.";

        log.Information($"[Auto] Walking to the patch at {patch.Position.X:F1}, {patch.Position.Z:F1}.");
        SetStep(Step.Moving, MoveStartGrace, MoveTimeout);
        Status = "Walking to the patch.";
        return "Walking to the patch.";
    }

    public void Stop(string reason)
    {
        if (step == Step.Idle)
            return;

        if (step is Step.Moving or Step.LeaveWalk || (step == Step.TeleportWaitArrive && walkingToPatch))
            navigation.Stop();

        // Never leave the planting window or a question open behind
        if (step is >= Step.WaitGardening and <= Step.AnswerYes)
            CloseActionWindows();

        // Never leave the fertilizer's context menu open behind (the inventory itself can stay open)
        if (step is >= Step.WaitFertilizeMode and <= Step.ChooseFertilize)
            CloseAddon("ContextMenu");

        log.Information($"[Auto] Stopped: {reason} ({done} bed(s) done).");
        Status = $"Stopped: {reason}";
        pending.Clear();
        taskQueue.Clear();
        step = Step.Idle;
    }

    public void Dispose()
    {
        framework.Update -= OnUpdate;
        Stop("Plugin unloaded.");
    }

    private void BeginRun(BedAction kind, bool allowMove)
    {
        runKind = kind;
        this.allowMove = allowMove;
        moveOnly = false;
        done = 0;
        titleWarningLogged = false;
        startTerritory = clientState.TerritoryType;
    }

    private void OnUpdate(IFramework _)
    {
        if (step == Step.Idle)
            return;

        var now = DateTime.UtcNow;
        if (now < notBefore)
            return;

        try
        {
            if (!clientState.IsLoggedIn)
            {
                Stop("Logged out.");
                return;
            }

            // The only zone change a run accepts: leaving the house for its own yard
            if (clientState.TerritoryType != startTerritory && step is not (Step.LeaveWaitOutside or Step.TeleportWaitStart or Step.TeleportWaitArrive))
            {
                Stop("The zone changed.");
                return;
            }

            if (condition[ConditionFlag.InCombat])
            {
                Stop("In combat.");
                return;
            }

            Tick(now);
        }
        catch (Exception ex)
        {
            log.Error(ex, "[Auto] Unexpected error.");
            Stop("Unexpected error, see /xllog.");
        }
    }

    private void Tick(DateTime now)
    {
        switch (step)
        {
            case Step.LeaveWalk:
            case Step.LeaveInteract:
            case Step.LeaveWaitQuestion:
            case Step.LeaveWaitOutside:
            case Step.TeleportWaitStart:
            case Step.TeleportWaitArrive:
                TickLeaving(now);
                break;

            case Step.Moving:
                TickMoving(now);
                break;

            case Step.Target:
                TickTarget();
                break;

            case Step.Interact:
            {
                var plant = FindPlantObject(task.Slot);
                if (plant == null)
                {
                    RegisterFailure("the bed's interaction object disappeared");
                    return;
                }

                var target = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)plant.Address;
                TargetSystem.Instance()->InteractWithObject(target, false);
                talkSince = null;
                SetStep(Step.WaitMenu, TimeSpan.Zero, MenuTimeout);
                break;
            }

            case Step.WaitMenu:
                TickWaitMenu(now);
                break;

            case Step.Choose:
                TickChoose();
                break;

            case Step.WaitTendDone:
                TickWaitTendDone(now);
                break;

            case Step.WaitGardening:
                if (GetVisibleAddon("HousingGardening") != null)
                    SetStep(Step.PutSoil, Delay(), TimeSpan.Zero);
                else if (now > deadline)
                    Abort("the planting window did not open");
                break;

            case Step.PutSoil:
                PutItem(task.SoilItemId, 0, Step.PutSeed);
                break;

            case Step.PutSeed:
                PutItem(task.SeedItemId, 1, Step.Confirm);
                break;

            case Step.Confirm:
            {
                var window = GetVisibleAddon("HousingGardening");
                if (window == null)
                {
                    Abort("the planting window closed before confirming");
                    return;
                }

                Fire(window, true, Int(0));
                log.Information($"[Auto] Bed {task.Slot + 1}: confirm pressed, waiting for the question.");
                SetStep(Step.WaitYesno, TimeSpan.FromMilliseconds(300), WindowTimeout);
                break;
            }

            case Step.WaitYesno:
                TickWaitYesno(now);
                break;

            case Step.AnswerYes:
            {
                var yesno = GetVisibleAddon("SelectYesno");
                var question = yesno == null ? null : ReadAddonString(yesno, 0);
                if (yesno == null || question == null || !QuestionMatches(question, out var why))
                {
                    Abort("the question changed before answering");
                    return;
                }

                yesno->FireCallbackInt(0);
                log.Information($"[Auto] Bed {task.Slot + 1}: answered Yes to \"{question}\".");
                SetStep(task.Action == BedAction.Plant ? Step.WaitPlanted : Step.WaitRemoved,
                    TimeSpan.FromMilliseconds(500), ResultTimeout);
                break;
            }

            case Step.WaitPlanted:
            {
                GardenCatalog.TryGetSeedRow(task.SeedItemId, out var seedRow);
                var values = scanner.ReadSlotValues(current.FurnitureIndex);
                if (values != null && task.Slot < values.Length && values[task.Slot].Value1 == seedRow && values[task.Slot].Value2 >= 1)
                {
                    done++;
                    log.Information($"[Auto] Bed {task.Slot + 1}: planted {ItemName(task.SeedItemId)} (verified in the data).");
                    NextTask();
                }
                else if (now > deadline)
                {
                    Abort("the bed did not show the new plant in time; check it in game");
                }

                break;
            }

            case Step.WaitRemoved:
            {
                if (IsSlotEmpty(current, task.Slot))
                {
                    done++;
                    log.Information($"[Auto] Bed {task.Slot + 1}: crop removed (verified in the data).");
                    NextTask();
                }
                else if (now > deadline)
                {
                    Abort("the bed still shows a crop; check it in game");
                }

                break;
            }

            case Step.WaitFertilizeMode:
                // The game refused in chat ("already been sufficiently fertilized"): that plant is skipped, and it
                // counts as fertilized now so the hour is respected
                if (fertilizeRefused)
                {
                    log.Information($"[Auto] Bed {task.Slot + 1}: the game says it is already fertilized; skipped.");
                    RecordFertilized();
                    NextTask();
                    break;
                }

                // "Fertilize Crop" puts the open inventory in a fertilizer selection mode; give it a moment to show
                if (FindInventoryWindow() != null)
                    SetStep(Step.OpenFertilizerMenu, TimeSpan.FromMilliseconds(150), TimeSpan.Zero);
                else if (now > deadline)
                    Abort("the inventory did not open for the fertilizer");
                break;

            case Step.OpenFertilizerMenu:
                OpenFertilizerMenu();
                break;

            case Step.WaitFertilizerMenu:
                TickWaitFertilizerMenu(now);
                break;

            case Step.ChooseFertilize:
                ChooseFertilize();
                break;

            case Step.WaitFertilized:
            {
                // Fertilizing leaves no trace in the bed data, so the fertilizer count going down is the proof
                if (InventoryLocator.Count(task.FertilizerItemId) < fertilizerBefore)
                {
                    done++;
                    log.Information($"[Auto] Bed {task.Slot + 1}: fertilized with {ItemName(task.FertilizerItemId)}.");
                    RecordFertilized();
                    NextTask();
                }
                else if (now > deadline)
                {
                    Abort("the fertilizer was not used; check the plant in game");
                }

                break;
            }

            case Step.WaitHarvestWindow:
                if (GetVisibleAddon("HousingHarvest") != null)
                    SetStep(Step.AcceptHarvest, Delay(), TimeSpan.Zero);
                else if (now > deadline)
                    Abort("the harvest window did not open (are your bags full?)");
                break;

            case Step.AcceptHarvest:
            {
                var window = GetVisibleAddon("HousingHarvest");
                if (window == null)
                {
                    // Closed by the player or another plugin: the result check below decides
                    SetStep(Step.WaitHarvested, TimeSpan.Zero, ResultTimeout);
                    break;
                }

                if (++harvestWindows > MaxHarvestWindows)
                {
                    Abort("too many harvest windows in a row; check the bed in game");
                    break;
                }

                var crop = ReadAddonString(window, 3) ?? "?";
                var amount = ReadAddonString(window, 4) ?? "?";
                Fire(window, true, Int(0));
                log.Information($"[Auto] Bed {task.Slot + 1}: took {amount}x {crop}.");

                // A crossbred bed shows a second window with the new seeds right after the first one closes
                SetStep(Step.WaitHarvested, TimeSpan.FromMilliseconds(500), ResultTimeout);
                break;
            }

            case Step.WaitHarvested:
            {
                if (GetVisibleAddon("HousingHarvest") != null)
                {
                    SetStep(Step.AcceptHarvest, Delay(), TimeSpan.Zero);
                    break;
                }

                if (!IsSlotReady(current, task.Slot))
                {
                    done++;
                    log.Information($"[Auto] Bed {task.Slot + 1}: harvested (verified in the data).");
                    NextTask();
                }
                else if (now > deadline)
                {
                    // Nothing was destroyed, so the run goes on with the next bed
                    log.Warning($"[Auto] Bed {task.Slot + 1}: still shows a ready plant after harvesting; check it in game.");
                    NextTask();
                }

                break;
            }
        }
    }

    // Harvest windows answered for the current bed: one for the crop, a second one when it crossbred
    private int harvestWindows;
    private const int MaxHarvestWindows = 4;

    private int fertilizerBefore;

    // Set when the game refuses the fertilizer in chat while the current bed is being fertilized
    private bool fertilizeRefused;

    /// <summary>
    /// Game chat lines, passed in by the plugin. While a bed is being fertilized, the refusal message ("This crop has
    /// already been sufficiently fertilized.") marks it so the run skips it instead of stopping.
    /// </summary>
    public void OnGameMessage(string text)
    {
        if (task.Action != BedAction.Fertilize || step is < Step.Choose or > Step.WaitFertilizerMenu)
            return;

        if (text.Contains(configuration.FertilizeRefusedText, StringComparison.OrdinalIgnoreCase))
            fertilizeRefused = true;
    }

    /// <summary>Tells the tracker this plant was fertilized now (or refused as already fertilized), for its hour.</summary>
    private void RecordFertilized()
    {
        try
        {
            PlantFertilized?.Invoke(current.Position, task.Slot);
        }
        catch (Exception ex)
        {
            log.Error(ex, "[Auto] Recording the fertilize failed. The run continues.");
        }
    }
    private int fertilizeEntry;

    /// <summary>The inventory window that is open (whichever layout the player uses), or null.</summary>
    private AtkUnitBase* FindInventoryWindow()
    {
        foreach (var name in InventoryAddons)
        {
            var window = GetVisibleAddon(name);
            if (window != null)
                return window;
        }

        return null;
    }

    /// <summary>Opens the fertilizer's item context menu, as a right click on it would, owned by the open inventory.</summary>
    private void OpenFertilizerMenu()
    {
        var inventory = FindInventoryWindow();
        if (inventory == null)
        {
            Abort("the inventory closed before choosing the fertilizer");
            return;
        }

        var location = InventoryLocator.FindInMemory(task.FertilizerItemId);
        if (location == null)
        {
            Abort($"{ItemName(task.FertilizerItemId)} is not in your bags anymore");
            return;
        }

        var agent = AgentInventoryContext.Instance();
        if (agent == null)
        {
            Abort("the item menu is not available");
            return;
        }

        fertilizerBefore = InventoryLocator.Count(task.FertilizerItemId);
        agent->OpenForItemSlot(location.Value.Bag, location.Value.Slot, 0, inventory->Id);
        log.Information($"[Auto] Bed {task.Slot + 1}: opened the item menu of {ItemName(task.FertilizerItemId)} " +
                        $"({location.Value.Bag} slot {location.Value.Slot}, owner {inventory->NameString}).");
        // Checked every frame from now on, so the menu is answered as soon as it shows (it opens at the mouse)
        SetStep(Step.WaitFertilizerMenu, TimeSpan.Zero, WindowTimeout);
    }

    /// <summary>The item menu must list the configured "Fertilize" entry; anything else stops the run.</summary>
    private void TickWaitFertilizerMenu(DateTime now)
    {
        var menu = GetVisibleAddon("ContextMenu");
        var entries = menu == null ? new List<string>() : ReadContextEntries(menu);
        if (entries.Count == 0)
        {
            if (now > deadline)
                Abort("the fertilizer's item menu did not open");
            return;
        }

        var label = configuration.FertilizeContextLabel;
        var index = entries.FindIndex(e => string.Equals(e.Trim(), label, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            log.Warning($"[Auto] Item menu entries: [{string.Join(" | ", entries)}]. None is '{label}', so nothing was chosen.");
            Abort($"the item menu has no '{label}' entry (the plant may not accept fertilizer right now)");
            return;
        }

        // Chosen in the same frame the menu is seen, after its entry was checked, so it only flashes on screen
        fertilizeEntry = index;
        ChooseFertilize();
        return;
    }

    private void ChooseFertilize()
    {
        // Re-check the entry right before choosing, in case the menu changed during the delay
        var menu = GetVisibleAddon("ContextMenu");
        var entries = menu == null ? new List<string>() : ReadContextEntries(menu);
        if (fertilizeEntry >= entries.Count
            || !string.Equals(entries[fertilizeEntry].Trim(), configuration.FertilizeContextLabel, StringComparison.OrdinalIgnoreCase))
        {
            Abort("the item menu changed before the choice, nothing was chosen");
            return;
        }

        // Same values the game sent when "Fertilize" was clicked by hand: (0, entry index, 0)
        Fire(menu, true, Int(0), Int(fertilizeEntry), UInt(0), default, default);
        log.Information($"[Auto] Bed {task.Slot + 1}: chose '{configuration.FertilizeContextLabel}'.");
        SetStep(Step.WaitFertilized, TimeSpan.FromMilliseconds(400), ResultTimeout);
    }

    /// <summary>The entry texts of the item context menu: its string values from index 8 on (the layout seen in game).</summary>
    private static List<string> ReadContextEntries(AtkUnitBase* menu)
    {
        var entries = new List<string>();
        for (var i = 8; i < menu->AtkValuesCount; i++)
        {
            var text = ReadAddonString(menu, i);
            if (text == null)
                break;

            entries.Add(text);
        }

        return entries;
    }

    private void CloseAddon(string name)
    {
        try
        {
            var addon = GetVisibleAddon(name);
            if (addon != null)
                addon->Close(true);
        }
        catch (Exception ex)
        {
            log.Warning(ex, $"[Auto] Could not close {name}.");
        }
    }

    private void TickMoving(DateTime now)
    {
        if (navigation.IsMoving)
        {
            if (now > deadline)
            {
                navigation.Stop();
                if (moveOnly)
                    Stop("Walking took too long.");
                else
                    SkipPatch("walking took too long");
            }

            return;
        }

        if (moveOnly)
        {
            Stop("Arrived.");
            return;
        }

        StartPatchBeds();
    }

    private void TickTarget()
    {
        // The data is checked again right before each bed, since it may have changed since the run started
        if (!BedReady(task, out var reason))
        {
            log.Information($"[Auto] Bed {task.Slot + 1}: skipped, {reason}.");
            NextTask();
            return;
        }

        var plant = FindPlantObject(task.Slot);
        if (plant == null)
        {
            RegisterFailure("the bed's interaction object was not found");
            return;
        }

        if (DistanceTo(plant.Position) > InteractRange)
        {
            SkipPatch($"too far to interact ({DistanceTo(plant.Position):F1}y)");
            return;
        }

        slotWasThirsty = IsSlotThirsty(current, task.Slot);
        targetManager.Target = plant;
        log.Information($"[Auto] Targeted bed {task.Slot + 1} for {task.Action} (object {plant.EntityId:X}, thirsty={slotWasThirsty}).");
        SetStep(Step.Interact, Delay(), TimeSpan.Zero);
    }

    private void TickWaitMenu(DateTime now)
    {
        // Every bed shows a Talk window first. TextAdvance closes it at once; without it, close it here.
        var talk = GetVisibleAddon("Talk");
        if (talk != null)
        {
            talkSince ??= now;
            if (now - talkSince.Value > TalkGrace)
            {
                log.Information("[Auto] Closing the bed's dialogue.");
                Fire(talk, true);
                talkSince = null;
                deadline = now + MenuTimeout;
            }
            else if (now > deadline)
            {
                deadline = now + MenuTimeout;
            }

            return;
        }

        var menu = GetSelectString();
        if (menu == null)
        {
            if (now > deadline)
                RegisterFailure("the menu did not open");

            return;
        }

        var entries = ReadEntries(menu);
        if (entries.Count == 0 || entries.All(string.IsNullOrWhiteSpace))
        {
            // The window can be visible a few frames before its entries are filled in
            if (now > deadline)
                RegisterFailure("the menu opened but stayed empty");

            return;
        }

        if (!TitleNamesThisBed((AtkUnitBase*)menu, out var titleProblem))
        {
            CloseMenu(menu);
            Stop(titleProblem);
            return;
        }

        var label = LabelFor(task.Action);
        var index = entries.FindIndex(e => string.Equals(e.Trim(), label, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            log.Warning($"[Auto] Menu entries: [{string.Join(" | ", entries)}]. None matches '{label}', so nothing was chosen. " +
                        "Change the label in the configuration if the game language differs.");
            CloseMenu(menu);
            Stop($"the menu has no '{label}' entry");
            return;
        }

        chosenIndex = index;
        SetStep(Step.Choose, Delay(), TimeSpan.Zero);
    }

    private void TickChoose()
    {
        var menu = GetSelectString();
        if (menu == null)
        {
            RegisterFailure("the menu closed before a choice was made");
            return;
        }

        // Re-check the entry right before choosing, in case the menu changed during the delay
        var label = LabelFor(task.Action);
        var entries = ReadEntries(menu);
        if (chosenIndex >= entries.Count || !string.Equals(entries[chosenIndex].Trim(), label, StringComparison.OrdinalIgnoreCase))
        {
            Stop("the menu changed before the choice, nothing was chosen");
            return;
        }

        // A refusal printed in chat from now on belongs to this bed
        fertilizeRefused = false;
        ((AtkUnitBase*)menu)->FireCallbackInt(chosenIndex);
        log.Information($"[Auto] Bed {task.Slot + 1}: chose '{label}'.");

        switch (task.Action)
        {
            case BedAction.Tend:
                SetStep(Step.WaitTendDone, TimeSpan.FromMilliseconds(300), ResultTimeout);
                break;
            case BedAction.Fertilize:
                SetStep(Step.WaitFertilizeMode, TimeSpan.FromMilliseconds(300), WindowTimeout);
                break;
            case BedAction.Plant:
                SetStep(Step.WaitGardening, TimeSpan.FromMilliseconds(300), WindowTimeout);
                break;
            case BedAction.Harvest:
                harvestWindows = 0;
                SetStep(Step.WaitHarvestWindow, TimeSpan.FromMilliseconds(300), WindowTimeout);
                break;
            default:
                SetStep(Step.WaitYesno, TimeSpan.FromMilliseconds(300), WindowTimeout);
                break;
        }
    }

    private void TickWaitTendDone(DateTime now)
    {
        // Success: the menu closed, and a thirsty plant lost its flag
        var closed = GetSelectString() == null;
        var stillThirsty = slotWasThirsty && IsSlotThirsty(current, task.Slot);
        if (closed && !stillThirsty)
        {
            done++;
            log.Information($"[Auto] Tended plant {task.Slot + 1}.");

            try
            {
                PlantTended?.Invoke(current.Position, task.Slot);
            }
            catch (Exception ex)
            {
                log.Error(ex, "[Auto] Recording the tend failed. Tending continues.");
            }

            NextTask();
            return;
        }

        if (now > deadline)
            RegisterFailure(closed ? "the plant stayed thirsty" : "the menu did not close");
    }

    private void TickWaitYesno(DateTime now)
    {
        var yesno = GetVisibleAddon("SelectYesno");
        var question = yesno == null ? null : ReadAddonString(yesno, 0);
        if (yesno == null || string.IsNullOrWhiteSpace(question))
        {
            if (now > deadline)
                Abort("the confirmation question did not appear");

            return;
        }

        if (!QuestionMatches(question, out var why))
        {
            // Abort answers No and closes the planting window
            log.Warning($"[Auto] Bed {task.Slot + 1}: unexpected question \"{question}\" ({why}). Answering No.");
            Abort($"unexpected question: {why}");
            return;
        }

        SetStep(Step.AnswerYes, Delay(), TimeSpan.Zero);
    }

    /// <summary>Puts the soil (kind 0) or the seed (kind 1) into the planting window, by its position on screen.</summary>
    private void PutItem(uint itemId, uint kind, Step next)
    {
        var window = GetVisibleAddon("HousingGardening");
        if (window == null)
        {
            Abort("the planting window closed");
            return;
        }

        var position = InventoryLocator.FindOnScreen(itemId);
        if (position == null)
        {
            Abort($"{ItemName(itemId)} is not in your bags anymore");
            return;
        }

        var code = InventoryLocator.ScreenPageCodeBase + position.Value.Page;
        Fire(window, true, Int(1), UInt(kind), UInt(code), UInt(position.Value.Slot), default);
        log.Information($"[Auto] Bed {task.Slot + 1}: put {ItemName(itemId)} (screen page {position.Value.Page}, slot {position.Value.Slot}).");
        SetStep(next, Delay(), TimeSpan.Zero);
    }

    /// <summary>The question must be the expected one before Yes is pressed.</summary>
    private bool QuestionMatches(string question, out string why)
    {
        var text = question.Trim();
        if (task.Action == BedAction.Remove)
        {
            var ok = string.Equals(text, configuration.RemoveConfirmText.Trim(), StringComparison.OrdinalIgnoreCase);
            why = ok ? string.Empty : $"expected \"{configuration.RemoveConfirmText}\"";
            return ok;
        }

        // "Prepare the bed with a bag of potting soil and a bag of Old World fig seeds?" (names in lower case)
        var soil = ItemName(task.SoilItemId);
        var seed = ItemName(task.SeedItemId);
        var hasSoil = text.Contains(soil, StringComparison.OrdinalIgnoreCase);
        var hasSeed = text.Contains(seed, StringComparison.OrdinalIgnoreCase);
        why = hasSoil && hasSeed ? string.Empty : $"expected it to name {soil} and {seed}";
        return hasSoil && hasSeed;
    }

    /// <summary>
    /// The menu value [2] names the bed and the patch ("3rd Bed, 1st Patch" in English, Addon#6420). Words and word
    /// order change with the client language, so only its two numbers are compared, as a pair in any order, with the
    /// expected bed and patch. A mismatch always stops everything. When the title does not hold two numbers, removing
    /// stops; tending, planting and fertilizing go on with a warning, since the bed object itself is already verified.
    /// </summary>
    private bool TitleNamesThisBed(AtkUnitBase* menu, out string problem)
    {
        problem = string.Empty;
        var title = ReadAddonString(menu, 2) ?? string.Empty;
        var numbers = TitleNumbers.Matches(title).Select(m => int.Parse(m.Value)).ToList();
        if (numbers.Count != 2)
        {
            if (task.Action == BedAction.Remove)
            {
                problem = $"could not confirm the bed from the menu title \"{title}\", so nothing is removed";
                return false;
            }

            if (!titleWarningLogged)
            {
                titleWarningLogged = true;
                log.Warning($"[Auto] The menu title \"{title}\" does not name a bed; going on without that check.");
            }

            return true;
        }

        var bed = task.Slot + 1;
        var expectedPatch = PatchNumberProvider?.Invoke(current) ?? 0;
        var matches = expectedPatch > 0
            ? (numbers[0] == bed && numbers[1] == expectedPatch) || (numbers[0] == expectedPatch && numbers[1] == bed)
            : numbers.Contains(bed);
        if (!matches)
        {
            problem = $"the menu title \"{title}\" does not name bed {bed} of patch " +
                      (expectedPatch > 0 ? expectedPatch.ToString() : "?");
            return false;
        }

        return true;
    }

    private string LabelFor(BedAction action) => action switch
    {
        BedAction.Plant => configuration.PlantMenuLabel,
        BedAction.Remove => configuration.RemoveMenuLabel,
        BedAction.Fertilize => configuration.FertilizeMenuLabel,
        BedAction.Harvest => configuration.HarvestMenuLabel,
        _ => configuration.TendMenuLabel
    };

    /// <summary>Checks the bed in the data: tend needs a growing plant, plant an empty bed, remove a crop.</summary>
    private bool BedReady(BedTask bed, out string reason)
    {
        var values = scanner.ReadSlotValues(current.FurnitureIndex);
        if (values == null || bed.Slot >= values.Length)
        {
            reason = "its data could not be read";
            return false;
        }

        var value = values[bed.Slot];
        var planted = value.Value1 != 0 || value.Value2 != 0;
        switch (bed.Action)
        {
            case BedAction.Plant:
                reason = "it is not empty";
                return !planted;
            case BedAction.Remove:
                reason = "it is already empty";
                return planted;
            case BedAction.Fertilize:
                if (!planted || value.Value2 >= PlantSlotReader.ReadyStage)
                {
                    reason = planted ? "it is ready to harvest" : "it is empty";
                    return false;
                }

                reason = "it was fertilized less than an hour ago";
                return CanFertilizeNow(current.Position, bed.Slot);
            case BedAction.Harvest:
                reason = planted ? "it is not ready yet" : "it is empty";
                return planted && value.Value2 >= PlantSlotReader.ReadyStage;
            default:
                reason = planted ? "it is ready to harvest" : "it is empty";
                return planted && value.Value2 < PlantSlotReader.ReadyStage;
        }
    }

    private bool BeginNextPatch()
    {
        while (pending.Count > 0)
        {
            job = pending.Dequeue();
            current = job.Patch;
            if (job.Tasks == null && TendableSlots(current).Count == 0
                && !(configuration.HarvestWhenTending && HarvestableSlots(current).Count > 0))
                continue;

            if (DistanceTo(current.Position) > InteractRange)
            {
                if (!allowMove)
                {
                    log.Information("[Auto] Skipping a patch that is out of reach.");
                    continue;
                }

                if (!navigation.MoveTo(current.Position, MoveTolerance))
                {
                    Stop("vnavmesh did not start the path.");
                    return false;
                }

                log.Information($"[Auto] Walking to the patch at {current.Position.X:F1}, {current.Position.Z:F1}.");
                Status = "Walking to a patch.";
                SetStep(Step.Moving, MoveStartGrace, MoveTimeout);
                return true;
            }

            StartPatchBeds();
            return true;
        }

        Stop(runKind switch
        {
            BedAction.Plant => "planting finished",
            BedAction.Remove => "removing finished",
            BedAction.Fertilize => "fertilizing finished",
            BedAction.Harvest => "harvesting finished",
            _ => "all reachable patches are watered"
        });
        return false;
    }

    /// <summary>
    /// A watering run's tasks for the current patch: tend every growing plant, and when "fertilize when tending" is on,
    /// fertilize each one right after its tend if its hour has passed, while the bags still hold fertilizer.
    /// </summary>
    private List<BedTask> WateringTasks()
    {
        var tasks = new List<BedTask>();
        uint fertilizerId = 0;
        var fertilize = configuration.FertilizeWhenTending
                        && GardenCatalog.TryGetFertilizerItemId(configuration.Fertilizer, out fertilizerId);
        var available = fertilize ? InventoryLocator.Count(fertilizerId) : 0;

        foreach (var slot in TendableSlots(current))
        {
            tasks.Add(new BedTask(slot, BedAction.Tend));
            if (available > 0 && CanFertilizeNow(current.Position, slot))
            {
                tasks.Add(new BedTask(slot, BedAction.Fertilize, FertilizerItemId: fertilizerId));
                available--;
            }
        }

        if (fertilize && available == 0 && tasks.Count(t => t.Action == BedAction.Fertilize) < tasks.Count(t => t.Action == BedAction.Tend))
            log.Information($"[Auto] Fertilizing only the plants that are due and while {configuration.Fertilizer} lasts.");

        // Ready plants are harvested at the end, so a full bag never blocks the tending
        if (configuration.HarvestWhenTending)
        {
            foreach (var slot in HarvestableSlots(current))
                tasks.Add(new BedTask(slot, BedAction.Harvest));
        }

        return tasks;
    }

    /// <summary>Finds the 8 bed objects of the current patch and queues its tasks.</summary>
    private void StartPatchBeds()
    {
        plantIds = FindPlantIds();
        if (plantIds.Count != PlantsPerPatch)
        {
            SkipPatch($"expected {PlantsPerPatch} interaction objects next to the patch but found {plantIds.Count}");
            return;
        }

        taskQueue.Clear();
        var tasks = job?.Tasks ?? WateringTasks();
        foreach (var t in tasks)
            taskQueue.Enqueue(t);

        log.Information($"[Auto] Patch at {current.Position.X:F1}, {current.Position.Z:F1}: {taskQueue.Count} bed(s) to {runKind}.");
        Status = runKind switch
        {
            BedAction.Plant => "Planting.",
            BedAction.Remove => "Removing.",
            BedAction.Fertilize => "Fertilizing.",
            BedAction.Harvest => "Harvesting.",
            _ => "Watering."
        };
        NextTask();
    }

    private void NextTask()
    {
        if (taskQueue.Count == 0)
        {
            BeginNextPatch();
            return;
        }

        task = taskQueue.Dequeue();
        failures = 0;
        SetStep(Step.Target, Delay(), TimeSpan.Zero);
    }

    private void SkipPatch(string reason)
    {
        log.Warning($"[Auto] Skipping this patch: {reason}.");
        BeginNextPatch();
    }

    /// <summary>Retries the bed from the start (targeting) a few times, then moves on to the next bed.</summary>
    private void RegisterFailure(string reason)
    {
        failures++;
        log.Warning($"[Auto] Bed {task.Slot + 1}: {reason} (failure {failures}/{MaxFailuresPerPlant}).");
        if (failures >= MaxFailuresPerPlant)
        {
            log.Warning($"[Auto] Giving up on bed {task.Slot + 1}.");
            NextTask();
        }
        else
        {
            // The character may still be busy with the previous action, so wait a little longer before retrying
            SetStep(Step.Target, Delay() + Delay(), TimeSpan.Zero);
        }
    }

    /// <summary>Something unexpected happened while planting or removing: close the windows and stop everything.</summary>
    private void Abort(string reason)
    {
        // Stop closes the planting window and answers No to an open question
        log.Warning($"[Auto] Bed {task.Slot + 1}: {reason}. Stopping everything.");
        Stop(reason);
    }

    private void CloseActionWindows()
    {
        try
        {
            var yesno = GetVisibleAddon("SelectYesno");
            if (yesno != null)
                yesno->FireCallbackInt(1); // No

            var gardening = GetVisibleAddon("HousingGardening");
            if (gardening != null)
                gardening->Close(true);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[Auto] Could not close the planting windows.");
        }
    }

    private static void CloseMenu(AddonSelectString* menu)
    {
        if (menu != null)
            ((AtkUnitBase*)menu)->Close(true);
    }

    private void SetStep(Step next, TimeSpan wait, TimeSpan timeout)
    {
        step = next;
        var now = DateTime.UtcNow;
        notBefore = now + wait;
        deadline = now + wait + timeout;
    }

    private TimeSpan Delay() => TimeSpan.FromMilliseconds(Math.Clamp(configuration.ActionDelayMs, 200, 5000));

    /// <summary>Slots with a plant that is still growing. Ready plants are harvested, not watered, so they are skipped.</summary>
    private List<int> TendableSlots(GardenObjectInfo patch)
    {
        var slots = new List<int>();
        var values = scanner.ReadSlotValues(patch.FurnitureIndex);
        if (values == null)
            return slots;

        for (var i = 0; i < values.Length && i < PlantsPerPatch; i++)
        {
            var planted = values[i].Value1 != 0 || values[i].Value2 != 0;
            if (planted && values[i].Value2 < PlantSlotReader.ReadyStage)
                slots.Add(i);
        }

        return slots;
    }

    /// <summary>Slots with a plant that is ready to harvest.</summary>
    private List<int> HarvestableSlots(GardenObjectInfo patch)
    {
        var slots = new List<int>();
        for (var i = 0; i < PlantsPerPatch; i++)
        {
            if (IsSlotReady(patch, i))
                slots.Add(i);
        }

        return slots;
    }

    private bool IsSlotReady(GardenObjectInfo patch, int slot)
    {
        var values = scanner.ReadSlotValues(patch.FurnitureIndex);
        return values != null && slot < values.Length
               && (values[slot].Value1 != 0 || values[slot].Value2 != 0)
               && values[slot].Value2 >= PlantSlotReader.ReadyStage;
    }

    private bool IsSlotEmpty(GardenObjectInfo patch, int slot)
    {
        var values = scanner.ReadSlotValues(patch.FurnitureIndex);
        return values != null && slot < values.Length && values[slot].Value1 == 0 && values[slot].Value2 == 0;
    }

    private bool IsSlotThirsty(GardenObjectInfo patch, int slot)
    {
        var values = scanner.ReadSlotValues(patch.FurnitureIndex);
        return values != null && slot < values.Length && PlantSlotReader.IsThirsty(values[slot]);
    }

    /// <summary>"Grade 3 Thanalan Topsoil x2" style list of what the bags lack for these beds.</summary>
    private static List<string> MissingItems(IEnumerable<BedTask> tasks)
    {
        var needed = new Dictionary<uint, int>();
        foreach (var t in tasks)
        {
            needed[t.SoilItemId] = needed.GetValueOrDefault(t.SoilItemId) + 1;
            needed[t.SeedItemId] = needed.GetValueOrDefault(t.SeedItemId) + 1;
        }

        var missing = new List<string>();
        foreach (var (itemId, count) in needed)
        {
            var have = InventoryLocator.Count(itemId);
            if (have < count)
                missing.Add($"{ItemName(itemId)} (need {count}, have {have})");
        }

        return missing;
    }

    private static string ItemName(uint itemId) => GardenCatalog.TryGetName(itemId, out var name) ? name : $"item {itemId}";

    private float DistanceTo(Vector3 position)
    {
        var player = objectTable[0];
        return player == null ? float.MaxValue : Vector3.Distance(player.Position, position);
    }

    /// <summary>Entity ids of the bed objects next to the current patch, ascending: same baseId, same position.</summary>
    private List<uint> FindPlantIds()
    {
        var ids = new List<uint>();
        foreach (var obj in objectTable)
        {
            if (obj == null || obj.ObjectKind != ObjectKind.EventObj || obj.BaseId != PatchEventBaseId)
                continue;

            // Horizontal distance only: the event objects and the housing object may differ slightly in height
            var dx = obj.Position.X - current.Position.X;
            var dz = obj.Position.Z - current.Position.Z;
            if (MathF.Sqrt(dx * dx + dz * dz) <= EventMatchRadius)
                ids.Add(obj.EntityId);
        }

        ids.Sort();
        return ids.Distinct().ToList();
    }

    /// <summary>
    /// The object of bed slot 0..7. Bed 1 has the highest entity id of the 8 and each following bed one less
    /// (the bed menu's title, "3rd Bed", confirms it before anything is chosen).
    /// </summary>
    private Dalamud.Game.ClientState.Objects.Types.IGameObject? FindPlantObject(int slot)
    {
        if (plantIds.Count != PlantsPerPatch || slot < 0 || slot >= PlantsPerPatch)
            return null;

        var entityId = plantIds[PlantsPerPatch - 1 - slot];
        foreach (var obj in objectTable)
        {
            if (obj != null && obj.ObjectKind == ObjectKind.EventObj && obj.EntityId == entityId)
                return obj;
        }

        return null;
    }

    private AtkUnitBase* GetVisibleAddon(string name)
    {
        var pointer = gameGui.GetAddonByName(name);
        if (pointer.Address == nint.Zero)
            return null;

        var addon = (AtkUnitBase*)pointer.Address;
        return addon->IsVisible ? addon : null;
    }

    private AddonSelectString* GetSelectString() => (AddonSelectString*)GetVisibleAddon("SelectString");

    private static List<string> ReadEntries(AddonSelectString* addon)
    {
        var entries = new List<string>();
        var count = Math.Min((int)addon->PopupMenu.PopupMenu.EntryCount, 16);
        for (var i = 0; i < count; i++)
            entries.Add(MemoryHelper.ReadStringNullTerminated((nint)(byte*)addon->PopupMenu.PopupMenu.EntryNames[i]));

        return entries;
    }

    /// <summary>A string value the window was opened with, or null when that value is not a string.</summary>
    private static string? ReadAddonString(AtkUnitBase* addon, int index)
    {
        if (addon == null || addon->AtkValues == null || index < 0 || index >= addon->AtkValuesCount)
            return null;

        var value = addon->AtkValues[index];
        if (!value.Type.ToString().Contains("String", StringComparison.OrdinalIgnoreCase))
            return null;

        var pointer = (nint)value.String.Value;
        return pointer == nint.Zero ? string.Empty : MemoryHelper.ReadSeStringNullTerminated(pointer).TextValue;
    }

    private static AtkValue Int(int number)
    {
        var value = new AtkValue { Type = AtkValueType.Int };
        value.Int = number;
        return value;
    }

    private static AtkValue UInt(uint number)
    {
        var value = new AtkValue { Type = AtkValueType.UInt };
        value.UInt = number;
        return value;
    }

    /// <summary>Sends a callback with exactly these values, like the game does when the window is used by hand.</summary>
    private static void Fire(AtkUnitBase* addon, bool close, params AtkValue[] values)
    {
        if (values.Length == 0)
        {
            var none = stackalloc AtkValue[1];
            none[0] = default;
            addon->FireCallback(0, none, close);
            return;
        }

        fixed (AtkValue* pointer = values)
            addon->FireCallback((uint)values.Length, pointer, close);
    }
}
