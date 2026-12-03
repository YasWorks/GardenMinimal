using System;
using System.Numerics;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace GardenMinimal.Services;

/// <summary>
/// Thin wrapper over the vnavmesh IPC. Every endpoint name used here was confirmed as registered by
/// "/garden navtest". All calls are guarded: when vnavmesh is missing or not ready, the wrapper reports it
/// instead of throwing.
/// </summary>
public sealed class NavigationService
{
    private readonly IDalamudPluginInterface pluginInterface;
    private readonly IPluginLog log;

    public NavigationService(IDalamudPluginInterface pluginInterface, IPluginLog log)
    {
        this.pluginInterface = pluginInterface;
        this.log = log;
    }

    /// <summary>True when vnavmesh is loaded and has a navigation mesh for the current area.</summary>
    public bool IsReady => Try(() => pluginInterface.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady").InvokeFunc(), false);

    /// <summary>True while a path is being computed or followed.</summary>
    public bool IsMoving =>
        Try(() => pluginInterface.GetIpcSubscriber<bool>("vnavmesh.SimpleMove.PathfindInProgress").InvokeFunc(), false)
        || Try(() => pluginInterface.GetIpcSubscriber<bool>("vnavmesh.Path.IsRunning").InvokeFunc(), false);

    /// <summary>Starts walking to the destination. Returns false when vnavmesh refused or is unavailable.</summary>
    public bool MoveTo(Vector3 destination, float tolerance)
    {
        if (!IsReady)
            return false;

        Try(() =>
        {
            pluginInterface.GetIpcSubscriber<float, object>("vnavmesh.Path.SetTolerance").InvokeAction(tolerance);
            return true;
        }, false);

        return Try(
            () => pluginInterface.GetIpcSubscriber<Vector3, bool, bool>("vnavmesh.SimpleMove.PathfindAndMoveTo")
                .InvokeFunc(destination, false),
            false);
    }

    public void Stop()
    {
        Try(() =>
        {
            pluginInterface.GetIpcSubscriber<object>("vnavmesh.Path.Stop").InvokeAction();
            return true;
        }, false);
    }

    private T Try<T>(Func<T> call, T fallback)
    {
        try
        {
            return call();
        }
        catch (Exception ex)
        {
            log.Debug($"[Nav] vnavmesh call failed ({ex.GetType().Name}: {ex.Message})");
            return fallback;
        }
    }
}
