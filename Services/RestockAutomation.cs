using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Memory;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using GardenMinimal.Models;

namespace GardenMinimal.Services;

/// <summary>
/// Withdraws the seeds, soils and fertilizer a plan is missing from the retainers that hold them, at a Summoning Bell.
/// Allagan Tools says which retainer holds how many (its counts stay valid while retainers are closed).
///
/// How the retainer windows work (seen on the English client):
///   - Interacting with the bell opens RetainerList. Retainer i's name is its AtkValues[3 + 10 i]. Picking it is the
///     callback (int 2, uint i).
///   - Talk, then SelectString titled "Retainer: NAME ...". "Entrust or withdraw items. (Slots filled: N)" is entry 0.
///   - The retainer inventory opens (InventoryRetainerLarge, or InventoryRetainer with the small inventory layout).
///   - An item's context menu lists "Retrieve from Retainer" (whole stack) and "Retrieve Quantity"; choosing is the
///     ContextMenu callback (0, entry index, 0). Retrieve Quantity opens InputNumeric "Select amount to withdraw."
///     (min [2], max [3]); the amount is the callback (int amount).
///   - Leaving: retainer inventory callback (-1), SelectString "Quit.", then RetainerList callback (-1).
/// The context menu is opened with AgentInventoryContext.OpenForItemSlot on the retainer page, like fertilizing.
///
/// Safety: only the configured entries are ever chosen, each checked right before; the retainer menu title must name the
/// expected retainer; every withdrawal is verified by the bag count; anything unexpected stops the run.
/// Start it next to a Summoning Bell.
/// </summary>
public sealed unsafe class RestockAutomation : IDisposable
{
    private const float BellRange = 3.5f;
    private const float BellSearchRadius = 40f;
    private const int RetainerValuesStride = 10;
    private const int RetainerNameOffset = 3;

    private static readonly TimeSpan WindowTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ResultTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MoveTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan TalkGrace = TimeSpan.FromMilliseconds(700);
    private static readonly string[] RetainerInventoryAddons = { "InventoryRetainerLarge", "InventoryRetainer" };

    private static readonly InventoryType[] RetainerPages =
    {
        InventoryType.RetainerPage1, InventoryType.RetainerPage2, InventoryType.RetainerPage3, InventoryType.RetainerPage4,
        InventoryType.RetainerPage5, InventoryType.RetainerPage6, InventoryType.RetainerPage7
    };

    private enum Step
    {
        Idle,
        Moving,
        Interact,
        WaitList,
        SelectRetainer,
        WaitRetainerMenu,
        WaitRetainerInventory,
        OpenItemMenu,
        WaitItemMenu,
        WaitAmount,
        WaitWithdrawn,
        CloseRetainerInventory,
        WaitQuitMenu,
        WaitListAgain
    }

    /// <summary>One retainer to visit and what to take from it.</summary>
    private sealed class Visit
    {
        public ulong RetainerId;
        public string Name = string.Empty;
        public Queue<(uint ItemId, int Amount)> Items = new();
    }

    private readonly IFramework framework;
    private readonly IClientState clientState;
    private readonly ICondition condition;
    private readonly IObjectTable objectTable;
    private readonly ITargetManager targetManager;
    private readonly IGameGui gameGui;
    private readonly NavigationService navigation;
    private readonly Configuration configuration;
    private readonly IPluginLog log;

    private readonly Queue<Visit> visits = new();
    private Visit? visit;
    private (uint ItemId, int Amount) item;
    private Step step = Step.Idle;
    private DateTime notBefore;
    private DateTime deadline;
    private DateTime? talkSince;
    private uint startTerritory;
    private int bagsBefore;
    private int expectedGain;
    private int withdrawn;

    public RestockAutomation(
        IFramework framework,
        IClientState clientState,
        ICondition condition,
        IObjectTable objectTable,
        ITargetManager targetManager,
        IGameGui gameGui,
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
        this.navigation = navigation;
        this.configuration = configuration;
        this.log = log;

        framework.Update += OnUpdate;
    }

    public bool IsRunning => step != Step.Idle;

    public string Status { get; private set; } = "Idle.";

    public void Dispose()
    {
        framework.Update -= OnUpdate;
        Stop("Plugin unloaded.");
    }

    /// <summary>
    /// Plans and starts the withdrawals for these missing items (item id -> amount still needed in the bags).
    /// Needs Allagan Tools, and a Summoning Bell within reach (or within sight, with vnavmesh).
    /// </summary>
    /// <returns>A short result message for the window or the chat.</returns>
    public string Start(IReadOnlyDictionary<uint, int> missing)
    {
        if (IsRunning)
            return "Restocking is already running.";

        if (!clientState.IsLoggedIn)
            return "Not logged in.";

        if (!AllaganTools.IsAvailable)
            return "Restocking needs Allagan Tools to know which retainer holds what.";

        var wanted = missing.Where(m => m.Value > 0).ToDictionary(m => m.Key, m => m.Value);
        if (wanted.Count == 0)
            return "Nothing is missing.";

        var bell = FindBell();
        if (bell == null)
            return "Stand next to a Summoning Bell first.";

        var retainers = ReadRetainers();
        if (retainers.Count == 0)
            return "No retainer found for this character.";

        // Retainers in display order; each takes what it can of what is still wanted
        visits.Clear();
        var notFound = new List<string>();
        foreach (var (itemId, amount) in wanted)
        {
            var counts = AllaganTools.CountsByRetainer(itemId);
            var left = amount;
            foreach (var retainer in retainers)
            {
                if (left <= 0)
                    break;

                if (counts == null || !counts.TryGetValue(retainer.Id, out var held) || held <= 0)
                    continue;

                var take = (int)Math.Min(left, held);
                var target = visits.FirstOrDefault(v => v.RetainerId == retainer.Id);
                if (target == null)
                {
                    target = new Visit { RetainerId = retainer.Id, Name = retainer.Name };
                    visits.Enqueue(target);
                }

                target.Items.Enqueue((itemId, take));
                left -= take;
            }

            if (left > 0)
                notFound.Add($"{left}x {ItemName(itemId)}");
        }

        if (visits.Count == 0)
            return "Your retainers do not hold any of the missing items.";

        // Visits follow the retainer list order, so the run goes down the list once
        var ordered = visits.OrderBy(v => retainers.FindIndex(r => r.Id == v.RetainerId)).ToList();
        visits.Clear();
        foreach (var v in ordered)
            visits.Enqueue(v);

        withdrawn = 0;
        startTerritory = clientState.TerritoryType;
        log.Information("[Restock] Plan: " + string.Join("; ", visits.Select(v =>
            $"{v.Name}: " + string.Join(", ", v.Items.Select(i => $"{i.Amount}x {ItemName(i.ItemId)}")))) +
            (notFound.Count > 0 ? $". Not on any retainer: {string.Join(", ", notFound)}." : "."));

        if (Distance(bell.Position) > BellRange)
        {
            if (!navigation.IsReady || !navigation.MoveTo(bell.Position, 2f))
                return "Stand next to the Summoning Bell (vnavmesh is not available to walk there).";

            SetStep(Step.Moving, TimeSpan.FromMilliseconds(600), MoveTimeout);
            Status = "Walking to the Summoning Bell.";
        }
        else
        {
            SetStep(Step.Interact, TimeSpan.Zero, TimeSpan.Zero);
            Status = "Opening the retainer list.";
        }

        return notFound.Count > 0
            ? $"Restocking started. Not on any retainer: {string.Join(", ", notFound)}."
            : "Restocking started.";
    }

    public void Stop(string reason)
    {
        if (step == Step.Idle)
            return;

        if (step == Step.Moving)
            navigation.Stop();

        // Do not leave a half-answered question or menu behind; the retainer windows are left to the player
        CloseIfOpen("ContextMenu");
        var numeric = GetVisibleAddon("InputNumeric");
        if (numeric != null)
            numeric->Close(true);

        log.Information($"[Restock] Stopped: {reason} ({withdrawn} withdrawal(s) done).");
        Status = $"Stopped: {reason}";
        visits.Clear();
        visit = null;
        step = Step.Idle;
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

            if (clientState.TerritoryType != startTerritory)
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
            log.Error(ex, "[Restock] Unexpected error.");
            Stop("Unexpected error, see /xllog.");
        }
    }

    private void Tick(DateTime now)
    {
        switch (step)
        {
            case Step.Moving:
                if (navigation.IsMoving)
                {
                    if (now > deadline)
                    {
                        navigation.Stop();
                        Stop("walking to the bell took too long");
                    }

                    return;
                }

                SetStep(Step.Interact, Delay(), TimeSpan.Zero);
                break;

            case Step.Interact:
            {
                var bell = FindBell();
                if (bell == null || Distance(bell.Position) > BellRange)
                {
                    Stop("the Summoning Bell is out of reach");
                    return;
                }

                targetManager.Target = bell;
                TargetSystem.Instance()->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)bell.Address, false);
                SetStep(Step.WaitList, TimeSpan.FromMilliseconds(300), WindowTimeout);
                break;
            }

            case Step.WaitList:
            case Step.WaitListAgain:
                TickWaitList(now);
                break;

            case Step.SelectRetainer:
                SelectRetainer();
                break;

            case Step.WaitRetainerMenu:
                TickWaitRetainerMenu(now);
                break;

            case Step.WaitRetainerInventory:
                if (FindRetainerInventory() != null && RetainerPagesLoaded())
                    NextItem();
                else if (now > deadline)
                    Stop("the retainer's inventory did not open");
                break;

            case Step.OpenItemMenu:
                OpenItemMenu();
                break;

            case Step.WaitItemMenu:
                TickWaitItemMenu(now);
                break;

            case Step.WaitAmount:
                TickWaitAmount(now);
                break;

            case Step.WaitWithdrawn:
                if (InventoryLocator.Count(item.ItemId) >= bagsBefore + expectedGain)
                {
                    withdrawn++;
                    log.Information($"[Restock] Took {expectedGain}x {ItemName(item.ItemId)} from {visit!.Name}.");
                    item = (item.ItemId, item.Amount - expectedGain);
                    if (item.Amount > 0)
                        SetStep(Step.OpenItemMenu, Delay(), TimeSpan.Zero); // the rest is in another stack
                    else
                        NextItem();
                }
                else if (now > deadline)
                {
                    Stop($"{ItemName(item.ItemId)} did not arrive in your bags");
                }

                break;

            case Step.CloseRetainerInventory:
            {
                var inventory = FindRetainerInventory();
                if (inventory != null)
                    Fire(inventory, true, Int(-1));

                SetStep(Step.WaitQuitMenu, TimeSpan.FromMilliseconds(300), WindowTimeout);
                break;
            }

            case Step.WaitQuitMenu:
                TickWaitQuitMenu(now);
                break;
        }
    }

    /// <summary>RetainerList open: pick the next retainer to visit, or close the list when done.</summary>
    private void TickWaitList(DateTime now)
    {
        if (CloseTalkIfStuck(now))
            return;

        var list = GetVisibleAddon("RetainerList");
        if (list == null || ReadAddonString(list, RetainerNameOffset).IsNullOrEmpty())
        {
            if (now > deadline)
                Stop("the retainer list did not open");
            return;
        }

        if (visits.Count == 0)
        {
            Fire(list, true, Int(-1));
            Stop($"restocking finished");
            return;
        }

        visit = visits.Dequeue();
        SetStep(Step.SelectRetainer, Delay(), TimeSpan.Zero);
    }

    private void SelectRetainer()
    {
        var list = GetVisibleAddon("RetainerList");
        if (list == null)
        {
            Stop("the retainer list closed");
            return;
        }

        // The list order on screen is read from the window itself, so the index always matches the name
        var index = -1;
        for (var i = 0; i < 10; i++)
        {
            var name = ReadAddonString(list, RetainerNameOffset + (i * RetainerValuesStride));
            if (string.IsNullOrEmpty(name))
                break;

            if (string.Equals(name, visit!.Name, StringComparison.OrdinalIgnoreCase))
            {
                index = i;
                break;
            }
        }

        if (index < 0)
        {
            Stop($"{visit!.Name} is not in the retainer list");
            return;
        }

        Fire(list, true, Int(2), UInt((uint)index), default, default);
        log.Information($"[Restock] Calling {visit!.Name} (list entry {index + 1}).");
        talkSince = null;
        SetStep(Step.WaitRetainerMenu, TimeSpan.FromMilliseconds(300), WindowTimeout);
    }

    /// <summary>The retainer's menu: its title must name the retainer; then "Entrust or withdraw items."</summary>
    private void TickWaitRetainerMenu(DateTime now)
    {
        if (CloseTalkIfStuck(now))
            return;

        var menu = (AddonSelectString*)GetVisibleAddon("SelectString");
        var entries = menu == null ? new List<string>() : ReadEntries(menu);
        if (entries.Count == 0 || entries.All(string.IsNullOrWhiteSpace))
        {
            if (now > deadline)
                Stop("the retainer's menu did not open");
            return;
        }

        var title = ReadAddonString((AtkUnitBase*)menu, 2) ?? string.Empty;
        if (!title.Contains(visit!.Name, StringComparison.OrdinalIgnoreCase))
        {
            Stop($"the open menu is not {visit.Name}'s (\"{title.Split('\n')[0]}\")");
            return;
        }

        var label = configuration.RetainerItemsMenuLabel;
        var index = entries.FindIndex(e => e.Trim().StartsWith(label, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            Stop($"the retainer's menu has no '{label}' entry");
            return;
        }

        ((AtkUnitBase*)menu)->FireCallbackInt(index);
        SetStep(Step.WaitRetainerInventory, TimeSpan.FromMilliseconds(500), WindowTimeout);
    }

    private void NextItem()
    {
        if (visit == null || visit.Items.Count == 0)
        {
            SetStep(Step.CloseRetainerInventory, Delay(), TimeSpan.Zero);
            return;
        }

        item = visit.Items.Dequeue();
        SetStep(Step.OpenItemMenu, Delay(), TimeSpan.Zero);
    }

    /// <summary>Opens the item's context menu on the retainer page that holds it.</summary>
    private void OpenItemMenu()
    {
        var inventory = FindRetainerInventory();
        var location = FindOnRetainer(item.ItemId);
        if (inventory == null || location == null)
        {
            // Nothing left of it on this retainer: go on with the next item
            log.Warning($"[Restock] {visit!.Name} has no {ItemName(item.ItemId)} left; {item.Amount} still missing.");
            NextItem();
            return;
        }

        var agent = AgentInventoryContext.Instance();
        if (agent == null)
        {
            Stop("the item menu is not available");
            return;
        }

        // A whole stack is taken with "Retrieve from Retainer"; part of one with "Retrieve Quantity"
        expectedGain = Math.Min(item.Amount, location.Value.Quantity);
        bagsBefore = InventoryLocator.Count(item.ItemId);
        agent->OpenForItemSlot(location.Value.Page, location.Value.Slot, 0, inventory->Id);
        SetStep(Step.WaitItemMenu, TimeSpan.Zero, WindowTimeout);
    }

    private bool wholeStack;

    private void TickWaitItemMenu(DateTime now)
    {
        var menu = GetVisibleAddon("ContextMenu");
        var entries = menu == null ? new List<string>() : ReadContextEntries(menu);
        if (entries.Count == 0)
        {
            if (now > deadline)
                Stop("the item menu did not open");
            return;
        }

        var stack = FindOnRetainer(item.ItemId);
        wholeStack = stack != null && expectedGain >= stack.Value.Quantity;
        var label = wholeStack ? configuration.RetrieveAllLabel : configuration.RetrieveQuantityLabel;
        var index = entries.FindIndex(e => string.Equals(e.Trim(), label, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            log.Warning($"[Restock] Item menu entries: [{string.Join(" | ", entries)}]. None is '{label}'.");
            Stop($"the item menu has no '{label}' entry");
            return;
        }

        // Answered in the same frame it is seen, after the check (the menu opens at the mouse)
        Fire(menu!, true, Int(0), Int(index), UInt(0), default, default);
        SetStep(wholeStack ? Step.WaitWithdrawn : Step.WaitAmount, TimeSpan.FromMilliseconds(300),
            wholeStack ? ResultTimeout : WindowTimeout);
    }

    /// <summary>"Select amount to withdraw.": the amount must fit between its min and max before it is sent.</summary>
    private void TickWaitAmount(DateTime now)
    {
        var numeric = GetVisibleAddon("InputNumeric");
        if (numeric == null)
        {
            if (now > deadline)
                Stop("the amount window did not open");
            return;
        }

        var prompt = ReadAddonString(numeric, 6) ?? string.Empty;
        if (!prompt.Contains(configuration.WithdrawAmountText, StringComparison.OrdinalIgnoreCase))
        {
            Stop($"unexpected amount window (\"{prompt}\")");
            return;
        }

        var max = ReadAddonUInt(numeric, 3);
        if (max == null || expectedGain < 1 || expectedGain > max.Value)
        {
            Stop($"the amount {expectedGain} does not fit (max {max})");
            return;
        }

        Fire(numeric, true, Int(expectedGain));
        SetStep(Step.WaitWithdrawn, TimeSpan.FromMilliseconds(300), ResultTimeout);
    }

    /// <summary>Back at the retainer's menu: "Quit." returns to the list for the next retainer.</summary>
    private void TickWaitQuitMenu(DateTime now)
    {
        var menu = (AddonSelectString*)GetVisibleAddon("SelectString");
        var entries = menu == null ? new List<string>() : ReadEntries(menu);
        if (entries.Count == 0)
        {
            if (now > deadline)
                Stop("the retainer's menu did not come back");
            return;
        }

        var index = entries.FindIndex(e => string.Equals(e.Trim(), configuration.RetainerQuitLabel, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            Stop($"the retainer's menu has no '{configuration.RetainerQuitLabel}' entry");
            return;
        }

        ((AtkUnitBase*)menu)->FireCallbackInt(index);
        talkSince = null;
        SetStep(Step.WaitListAgain, TimeSpan.FromMilliseconds(500), WindowTimeout);
    }

    /// <summary>Closes a retainer greeting that nothing else closed (without TextAdvance or AutoRetainer).</summary>
    private bool CloseTalkIfStuck(DateTime now)
    {
        var talk = GetVisibleAddon("Talk");
        if (talk == null)
        {
            talkSince = null;
            return false;
        }

        talkSince ??= now;
        if (now - talkSince.Value > TalkGrace)
        {
            Fire(talk, true);
            talkSince = null;
        }

        deadline = now + WindowTimeout;
        return true;
    }

    // ---- Lookups ----

    private Dalamud.Game.ClientState.Objects.Types.IGameObject? FindBell()
    {
        Dalamud.Game.ClientState.Objects.Types.IGameObject? best = null;
        var bestDistance = BellSearchRadius;
        foreach (var obj in objectTable)
        {
            if (obj == null || !string.Equals(obj.Name.TextValue, configuration.SummoningBellName, StringComparison.OrdinalIgnoreCase))
                continue;

            var distance = Distance(obj.Position);
            if (distance < bestDistance)
            {
                best = obj;
                bestDistance = distance;
            }
        }

        return best;
    }

    private static List<(ulong Id, string Name)> ReadRetainers()
    {
        var result = new List<(ulong, string)>();
        var manager = RetainerManager.Instance();
        if (manager == null)
            return result;

        for (var i = 0; i < manager->Retainers.Length; i++)
        {
            var retainer = manager->Retainers[i];
            if (retainer.RetainerId != 0 && retainer.NameString.Length > 0)
                result.Add((retainer.RetainerId, retainer.NameString));
        }

        return result;
    }

    /// <summary>The first stack of the item on the open retainer's pages (memory page, slot, quantity).</summary>
    private static (InventoryType Page, int Slot, int Quantity)? FindOnRetainer(uint itemId)
    {
        var manager = InventoryManager.Instance();
        if (manager == null)
            return null;

        foreach (var page in RetainerPages)
        {
            var container = manager->GetInventoryContainer(page);
            if (container == null || !container->IsLoaded)
                continue;

            for (var slot = 0; slot < container->Size; slot++)
            {
                var stack = container->GetInventorySlot(slot);
                if (stack != null && stack->ItemId == itemId && stack->Quantity > 0)
                    return (page, slot, (int)stack->Quantity);
            }
        }

        return null;
    }

    private static bool RetainerPagesLoaded()
    {
        var manager = InventoryManager.Instance();
        var first = manager == null ? null : manager->GetInventoryContainer(InventoryType.RetainerPage1);
        return first != null && first->IsLoaded;
    }

    private AtkUnitBase* FindRetainerInventory()
    {
        foreach (var name in RetainerInventoryAddons)
        {
            var window = GetVisibleAddon(name);
            if (window != null)
                return window;
        }

        return null;
    }

    private float Distance(Vector3 position)
    {
        var player = objectTable[0];
        return player == null ? float.MaxValue : Vector3.Distance(player.Position, position);
    }

    private static string ItemName(uint itemId) => GardenCatalog.TryGetName(itemId, out var name) ? name : $"item {itemId}";

    private TimeSpan Delay() => TimeSpan.FromMilliseconds(Math.Clamp(configuration.ActionDelayMs, 200, 5000));

    private void SetStep(Step next, TimeSpan wait, TimeSpan timeout)
    {
        step = next;
        var now = DateTime.UtcNow;
        notBefore = now + wait;
        deadline = now + wait + timeout;
    }

    // ---- Game windows ----

    private AtkUnitBase* GetVisibleAddon(string name)
    {
        var pointer = gameGui.GetAddonByName(name);
        if (pointer.Address == nint.Zero)
            return null;

        var addon = (AtkUnitBase*)pointer.Address;
        return addon->IsVisible ? addon : null;
    }

    private void CloseIfOpen(string name)
    {
        try
        {
            var addon = GetVisibleAddon(name);
            if (addon != null)
                addon->Close(true);
        }
        catch (Exception ex)
        {
            log.Warning(ex, $"[Restock] Could not close {name}.");
        }
    }

    private static List<string> ReadEntries(AddonSelectString* addon)
    {
        var entries = new List<string>();
        var count = Math.Min((int)addon->PopupMenu.PopupMenu.EntryCount, 32);
        for (var i = 0; i < count; i++)
            entries.Add(MemoryHelper.ReadStringNullTerminated((nint)(byte*)addon->PopupMenu.PopupMenu.EntryNames[i]));

        return entries;
    }

    /// <summary>Context menu entry texts: its string values from index 8 on (the layout seen in game).</summary>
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

    private static uint? ReadAddonUInt(AtkUnitBase* addon, int index)
    {
        if (addon == null || addon->AtkValues == null || index < 0 || index >= addon->AtkValuesCount)
            return null;

        var value = addon->AtkValues[index];
        return value.Type switch
        {
            AtkValueType.UInt => value.UInt,
            AtkValueType.Int => (uint)Math.Max(0, value.Int),
            _ => null
        };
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

internal static class StringExtensions
{
    public static bool IsNullOrEmpty(this string? text) => string.IsNullOrEmpty(text);
}
