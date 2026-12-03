using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace GardenMinimal.Services;

/// <summary>
/// Diagnostic for "/garden navtest": checks which vnavmesh IPC endpoints exist in the installed version, which helps
/// when a vnavmesh update renames something. It only asks whether each endpoint is registered and reads two harmless
/// status values; it never starts a path or moves the character.
/// </summary>
public static class NavigationProbe
{
    public static void Run(IDalamudPluginInterface pluginInterface, IPluginLog log)
    {
        log.Information("[Nav] --- vnavmesh IPC probe (nothing is moved) ---");

        var checks = new List<(string Name, Func<bool> Exists)>
        {
            ("vnavmesh.Nav.IsReady", () => pluginInterface.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady").HasFunction),
            ("vnavmesh.Nav.BuildProgress", () => pluginInterface.GetIpcSubscriber<float>("vnavmesh.Nav.BuildProgress").HasFunction),
            ("vnavmesh.Nav.Pathfind", () => pluginInterface
                .GetIpcSubscriber<Vector3, Vector3, bool, Task<List<Vector3>>>("vnavmesh.Nav.Pathfind").HasFunction),
            ("vnavmesh.SimpleMove.PathfindAndMoveTo", () => pluginInterface
                .GetIpcSubscriber<Vector3, bool, bool>("vnavmesh.SimpleMove.PathfindAndMoveTo").HasFunction),
            ("vnavmesh.SimpleMove.PathfindInProgress", () => pluginInterface
                .GetIpcSubscriber<bool>("vnavmesh.SimpleMove.PathfindInProgress").HasFunction),
            ("vnavmesh.Path.IsRunning", () => pluginInterface.GetIpcSubscriber<bool>("vnavmesh.Path.IsRunning").HasFunction),
            ("vnavmesh.Path.NumWaypoints", () => pluginInterface.GetIpcSubscriber<int>("vnavmesh.Path.NumWaypoints").HasFunction),
            ("vnavmesh.Path.Stop", () => pluginInterface.GetIpcSubscriber<object>("vnavmesh.Path.Stop").HasAction),
            ("vnavmesh.Path.SetTolerance", () => pluginInterface.GetIpcSubscriber<float, object>("vnavmesh.Path.SetTolerance").HasAction)
        };

        foreach (var (name, exists) in checks)
        {
            try
            {
                log.Information($"[Nav] {name}: {(exists() ? "registered" : "NOT registered")}");
            }
            catch (Exception ex)
            {
                log.Information($"[Nav] {name}: check failed ({ex.GetType().Name}: {ex.Message})");
            }
        }

        Read(log, "vnavmesh.Nav.IsReady", () => pluginInterface.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady").InvokeFunc());
        Read(log, "vnavmesh.Path.IsRunning", () => pluginInterface.GetIpcSubscriber<bool>("vnavmesh.Path.IsRunning").InvokeFunc());

        log.Information("[Nav] --- end ---");
    }

    private static void Read(IPluginLog log, string name, Func<bool> call)
    {
        try
        {
            log.Information($"[Nav] {name} returned {call()}");
        }
        catch (Exception ex)
        {
            log.Information($"[Nav] {name} could not be called ({ex.GetType().Name}: {ex.Message})");
        }
    }
}
