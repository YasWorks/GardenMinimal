using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Hooking;
using Dalamud.Memory;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;


namespace GardenMinimal.Services;

/// <summary>
/// Diagnostic for "/garden record". While it is on, it writes to the log:
///   - every game window (addon) that opens or closes, with the current target;
///   - the values a window is opened or refreshed with (texts, numbers, lists), e.g. the "1st Bed, 3rd Patch" text
///     or the seeds and soils offered by the planting window;
///   - every click or selection inside any window (mouse hover events are skipped);
///   - every callback a window sends to the game (AtkUnitBase.FireCallback) with its exact values. This is what an
///     automation has to reproduce, so it is the key data for planting and removing.
/// It only observes. The callback hook calls the original function unchanged and exists only while recording.
/// </summary>
public sealed unsafe class InteractionRecorder : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);
    private const int MaxValuesLogged = 60;

    // Windows that open constantly (tooltips, name plates) and would drown the useful lines
    private static readonly HashSet<string> Ignored = new(StringComparer.Ordinal)
    {
        "NamePlate", "Tooltip", "ItemDetail", "ActionDetail", "ScreenFrameSystem", "AreaMap", "_TargetInfo",
        "ChatLog", "ChatLogPanel_0", "ChatLogPanel_1", "ChatLogPanel_2", "ChatLogPanel_3", "Hud", "HudLayout"
    };

    // Event types that only mean the mouse moved; everything else (clicks, selections, key presses) is logged
    private static readonly string[] HoverEventWords = { "Over", "Out", "Move", "Wheel", "Focus", "Timer", "Rollover" };

    private delegate bool FireCallbackDelegate(AtkUnitBase* addon, uint valueCount, AtkValue* values, bool close);

    private readonly IAddonLifecycle addonLifecycle;
    private readonly ITargetManager targetManager;
    private readonly IObjectTable objectTable;
    private readonly IFramework framework;
    private readonly IGameInteropProvider interop;
    private readonly IPluginLog log;

    private Hook<FireCallbackDelegate>? fireCallbackHook;
    private bool enabled;
    private string lastTarget = string.Empty;
    private DateTime lastPoll;
    private string lastEvent = string.Empty;

    public InteractionRecorder(
        IAddonLifecycle addonLifecycle,
        ITargetManager targetManager,
        IObjectTable objectTable,
        IFramework framework,
        IGameInteropProvider interop,
        IPluginLog log)
    {
        this.addonLifecycle = addonLifecycle;
        this.targetManager = targetManager;
        this.objectTable = objectTable;
        this.framework = framework;
        this.interop = interop;
        this.log = log;
    }

    public void Toggle()
    {
        if (enabled)
            Stop();
        else
            Start();
    }

    private void Start()
    {
        enabled = true;
        lastTarget = string.Empty;
        lastEvent = string.Empty;
        addonLifecycle.RegisterListener(AddonEvent.PostSetup, OnAddonOpened);
        addonLifecycle.RegisterListener(AddonEvent.PostRefresh, OnAddonRefreshed);
        addonLifecycle.RegisterListener(AddonEvent.PreFinalize, OnAddonClosed);
        addonLifecycle.RegisterListener(AddonEvent.PostReceiveEvent, OnAddonEvent);
        framework.Update += OnUpdate;
        EnableCallbackHook();
        log.Information("[Record] ON: windows, their values, clicks, callbacks and target changes are logged. " +
                        "Do the action by hand, using /garden mark between steps.");
    }

    private void Stop()
    {
        if (!enabled)
            return;

        enabled = false;
        addonLifecycle.UnregisterListener(OnAddonOpened);
        addonLifecycle.UnregisterListener(OnAddonRefreshed);
        addonLifecycle.UnregisterListener(OnAddonClosed);
        addonLifecycle.UnregisterListener(OnAddonEvent);
        framework.Update -= OnUpdate;

        fireCallbackHook?.Disable();
        fireCallbackHook?.Dispose();
        fireCallbackHook = null;

        log.Information("[Record] OFF.");
    }

    private void EnableCallbackHook()
    {
        try
        {
            var address = (nint)AtkUnitBase.MemberFunctionPointers.FireCallback;
            fireCallbackHook = interop.HookFromAddress<FireCallbackDelegate>(address, FireCallbackDetour);
            fireCallbackHook.Enable();
        }
        catch (Exception ex)
        {
            fireCallbackHook = null;
            log.Warning(ex, "[Record] Callback logging is unavailable; windows and clicks are still logged.");
        }
    }

    private bool FireCallbackDetour(AtkUnitBase* addon, uint valueCount, AtkValue* values, bool close)
    {
        try
        {
            var name = addon == null ? "?" : addon->NameString;
            if (!Ignored.Contains(name))
            {
                log.Information($"[Record] callback '{name}' close={close} values({valueCount}): " +
                                FormatValues(values, (int)valueCount));
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[Record] Could not log a callback.");
        }

        return fireCallbackHook!.Original(addon, valueCount, values, close);
    }

    private void OnAddonOpened(AddonEvent type, AddonArgs args)
    {
        try
        {
            if (!IsInteresting(args.AddonName))
                return;

            log.Information($"[Record] window OPEN  '{args.AddonName}' target={DescribeTarget()} {DescribePlayer()}");
            if (args is AddonSetupArgs setup)
                LogValues(args.AddonName, "open", (AtkValue*)setup.AtkValues, (int)setup.AtkValueCount);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[Record] Could not log a window opening.");
        }
    }

    private void OnAddonRefreshed(AddonEvent type, AddonArgs args)
    {
        try
        {
            if (!IsInteresting(args.AddonName))
                return;

            if (args is AddonRefreshArgs refresh)
                LogValues(args.AddonName, "refresh", (AtkValue*)refresh.AtkValues, (int)refresh.AtkValueCount);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[Record] Could not log a window refresh.");
        }
    }

    private void OnAddonClosed(AddonEvent type, AddonArgs args)
    {
        try
        {
            if (IsInteresting(args.AddonName))
                log.Information($"[Record] window CLOSE '{args.AddonName}' target={DescribeTarget()}");
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[Record] Could not log a window closing.");
        }
    }

    /// <summary>Clicks, selections and key presses inside any window. Identical consecutive lines are skipped.</summary>
    private void OnAddonEvent(AddonEvent type, AddonArgs args)
    {
        try
        {
            if (!IsInteresting(args.AddonName) || args is not AddonReceiveEventArgs receive)
                return;

            var eventName = receive.AtkEventType.ToString();
            if (HoverEventWords.Any(w => eventName.Contains(w, StringComparison.OrdinalIgnoreCase)))
                return;

            var text = $"[Record] event '{args.AddonName}' type={eventName} param={receive.EventParam}";
            if (text == lastEvent)
                return;

            lastEvent = text;
            log.Information(text);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[Record] Could not log a window event.");
        }
    }

    private static bool IsInteresting(string name)
        => !string.IsNullOrEmpty(name) && !name.StartsWith('_') && !Ignored.Contains(name);

    private void LogValues(string addonName, string when, AtkValue* values, int count)
    {
        if (values == null || count <= 0)
            return;

        log.Information($"[Record] values '{addonName}' ({when}, {count}): {FormatValues(values, count)}");
    }

    /// <summary>Formats AtkValues as "index:type=value", skipping empty ones, up to <see cref="MaxValuesLogged"/>.</summary>
    private static string FormatValues(AtkValue* values, int count)
    {
        if (values == null || count <= 0)
            return "(none)";

        var sb = new StringBuilder();
        var shown = Math.Min(count, MaxValuesLogged);
        for (var i = 0; i < shown; i++)
        {
            var formatted = FormatValue(values[i]);
            if (formatted == null)
                continue;

            sb.Append(i).Append(':').Append(formatted).Append("  ");
        }

        if (count > shown)
            sb.Append($"... ({count - shown} more)");

        return sb.ToString();
    }

    private static string? FormatValue(AtkValue value)
    {
        // The type can carry flags (managed string), so compare on the base type name
        var type = value.Type;
        var name = type.ToString();

        if (type == AtkValueType.Int)
            return $"i={value.Int}";
        if (type == AtkValueType.UInt)
            return $"u={value.UInt}";
        if (type == AtkValueType.Bool)
            return $"b={value.Byte != 0}";
        if (type == AtkValueType.Float)
            return $"f={value.Float:F2}";

        if (name.Contains("String", StringComparison.OrdinalIgnoreCase))
        {
            var pointer = (nint)value.String.Value;
            if (pointer == nint.Zero)
                return "s=\"\"";

            var text = MemoryHelper.ReadSeStringNullTerminated(pointer).TextValue;
            return $"s=\"{text}\"";
        }

        // Undefined and null values only add noise
        if (name is "Undefined" or "Null")
            return null;

        return $"{name}";
    }

    private void OnUpdate(IFramework _)
    {
        var now = DateTime.UtcNow;
        if (now - lastPoll < PollInterval)
            return;

        lastPoll = now;
        try
        {
            var current = DescribeTarget();
            if (current != lastTarget)
            {
                lastTarget = current;
                log.Information($"[Record] target -> {current} {DescribePlayer()}");
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[Record] Could not read the target.");
        }
    }

    private string DescribeTarget()
    {
        var target = targetManager.Target;
        if (target == null)
            return "none";

        // EntityId and GameObjectId tell objects apart even when several share the same position and baseId
        return $"'{target.Name.TextValue}' kind={target.ObjectKind} baseId={target.BaseId} " +
               $"entityId={target.EntityId:X} gameObjectId={target.GameObjectId:X} " +
               $"pos=({target.Position.X:F1}, {target.Position.Y:F1}, {target.Position.Z:F1}) " +
               $"{DescribeSiblings(target)}";
    }

    /// <summary>The other event objects of the same type within 1.5y of the target: are there one or several per patch?</summary>
    private string DescribeSiblings(Dalamud.Game.ClientState.Objects.Types.IGameObject target)
    {
        var siblings = objectTable
            .Where(o => o != null && o.ObjectKind == target.ObjectKind && o.BaseId == target.BaseId)
            .Where(o => System.Numerics.Vector3.Distance(o.Position, target.Position) <= 1.5f)
            .Select(o => $"{o.EntityId:X}")
            .ToList();

        return $"siblings({siblings.Count})=[{string.Join(",", siblings)}]";
    }

    private string DescribePlayer()
    {
        var player = objectTable[0];
        return player == null
            ? string.Empty
            : $"player=({player.Position.X:F1}, {player.Position.Z:F1}) facing={player.Rotation:F2}";
    }

    public void Dispose() => Stop();
}
