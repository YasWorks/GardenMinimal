using Dalamud.Game.Command;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using GardenMinimal.Models;
using GardenMinimal.Services;
using GardenMinimal.UI;

namespace GardenMinimal;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ITextureProvider TextureProvider { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IPlayerState PlayerState { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static IAddonLifecycle AddonLifecycle { get; private set; } = null!;
    [PluginService] internal static ITargetManager TargetManager { get; private set; } = null!;
    [PluginService] internal static IObjectTable ObjectTable { get; private set; } = null!;
    [PluginService] internal static ICondition Condition { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IChatGui ChatGui { get; private set; } = null!;
    [PluginService] internal static IGameInteropProvider GameInterop { get; private set; } = null!;
    [PluginService] internal static IAetheryteList AetheryteList { get; private set; } = null!;

    private const string CommandName = "/garden";
    private const string CommandAlias = "/gm";
    private const string CommandHelp =
        "Opens or closes the GardenMinimal window. Subcommands: overlay (show/hide the overlay), tend (patches within reach), water (walk and tend all), stop, rescan.";

    // Diagnostic and test subcommands: only run with Settings > Developer tools > "Enable diagnostic commands"
    private static readonly string[] DiagnosticVerbs =
        { "watch", "record", "plant", "fertilize", "remove", "navtest", "sheets", "findtexts", "items", "item", "mark", "dump" };

    public Configuration Configuration { get; init; }

    public readonly WindowSystem WindowSystem = new("GardenMinimal");
    private GardenTracker GardenTracker { get; init; }
    private IGardenService GardenService { get; init; }
    private MainWindow MainWindow { get; init; }
    private PresetEditorPanel PresetEditor { get; init; }
    private InteractionRecorder InteractionRecorder { get; init; }
    private GardenAutomation GardenAutomation { get; init; }
    private RestockAutomation RestockAutomation { get; init; }
    private WatchOverlay WatchOverlay { get; init; }
    private GardenAlertService GardenAlertService { get; init; }

    public Plugin()
    {
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        if (Configuration.MigratePresets())
            Configuration.Save();

        GardenCatalog.Initialize(DataManager, Log);
        CrossbreedData.Initialize(Log);

        // Menu and question texts in the client's language (English defaults stay when a text cannot be read)
        GameTexts.Apply(DataManager, Configuration, Log);
        GardenScanner.AddLocalizedNames(DataManager, Log);

        // A saved fertilizer name the game does not know (older versions saved "Fishmeal"; the item is called "Fish Meal")
        // falls back to the first fertilizer of the game data
        if (!GardenCatalog.TryGetFertilizerItemId(Configuration.Fertilizer, out _) && GardenCatalog.Fertilizers.Count > 0)
        {
            Configuration.Fertilizer = GardenCatalog.Fertilizers[0];
            Configuration.Save();
        }
        AllaganTools.Initialize(PluginInterface, Log);

        var storage = new GardenStateStorage(PluginInterface.GetPluginConfigDirectory(), Log);

        // The scanner is shared: the tracker finds the patches and the reader decodes their slots
        var scanner = new GardenScanner();
        GardenTracker = new GardenTracker(
            Framework,
            ClientState,
            Log,
            new HousingContextReader(),
            scanner,
            new PlantSlotReader(scanner, new PlantCodeResolver(DataManager, Log)),
            storage);

        // Only annotates the /garden watch log with where the player stands
        GardenTracker.PlayerProvider = () =>
        {
            var player = ObjectTable[0];
            return player == null ? null : (player.Position, player.Rotation);
        };

        // Walks to patches (vnavmesh) and waters them. Every step is logged with the [Auto] prefix
        GardenAutomation = new GardenAutomation(
            Framework,
            ClientState,
            Condition,
            ObjectTable,
            TargetManager,
            GameGui,
            scanner,
            new NavigationService(PluginInterface, Log),
            Configuration,
            Log);

        // The game refuses fertilizer in chat; the automation listens so it can skip that plant
        ChatGui.ChatMessage += OnChatMessage;

        // Remembers when each plant was tended, for the overlay and the reminder
        GardenAutomation.PlantTended += GardenTracker.MarkTended;

        // Lets the automation check the "3rd Bed, 1st Patch" menu title against the game's patch number
        GardenAutomation.PatchNumberProvider = GardenTracker.PatchNumberOf;

        // Fertilizing: remember when each plant was fertilized, and respect its one-hour cooldown
        GardenAutomation.PlantFertilized += GardenTracker.MarkFertilized;
        GardenAutomation.LastFertilizedProvider = GardenTracker.LastFertilized;

        // Teleport destination of an estate, found by its name in the teleport list
        GardenAutomation.EstateAetheryteProvider = FindEstateTeleport;

        // Withdraws missing seeds, soils and fertilizer from retainers at a Summoning Bell (needs Allagan Tools)
        RestockAutomation = new RestockAutomation(Framework, ClientState, Condition, ObjectTable, TargetManager, GameGui,
            GardenAutomation.Navigation, Configuration, Log);

        // The router switches between real and simulated data when the setting changes, without a reload
        GardenService = new GardenServiceRouter(
            Configuration,
            new RealGardenService(Configuration, GardenTracker, GardenAutomation, RestockAutomation),
            new MockGardenService(Configuration));

        PresetEditor = new PresetEditorPanel(Configuration);
        MainWindow = new MainWindow(Configuration, GardenService, PresetEditor);
        WatchOverlay = new WatchOverlay(Configuration, GardenService, ClientState, Condition, ReportCommand);

        // Chat notices about the watched patches. Only reads the patch list, never acts in game
        GardenAlertService = new GardenAlertService(Framework, ClientState, ChatGui, Configuration, GardenService, Log);

        // Observes windows and targets only (see /garden record); nothing is clicked or sent
        InteractionRecorder = new InteractionRecorder(AddonLifecycle, TargetManager, ObjectTable, Framework, GameInterop, Log);

        WindowSystem.AddWindow(MainWindow);
        WindowSystem.AddWindow(WatchOverlay);

        CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = CommandHelp
        });

        CommandManager.AddHandler(CommandAlias, new CommandInfo(OnCommand)
        {
            HelpMessage = "Alias for /garden"
        });

        // Draw the plugin's windows every frame
        PluginInterface.UiBuilder.Draw += WindowSystem.Draw;

        // Adds a settings button to the plugin installer entry
        PluginInterface.UiBuilder.OpenConfigUi += DrawConfigUi;

        // Adds a button to the plugin installer entry for the main window
        PluginInterface.UiBuilder.OpenMainUi += ToggleMainUi;

        Log.Information($"{PluginInterface.Manifest.Name} loaded.");
    }

    public void Dispose()
    {
        // Unregister all actions to not leak anything during disposal of plugin
        PluginInterface.UiBuilder.Draw -= WindowSystem.Draw;
        PluginInterface.UiBuilder.OpenConfigUi -= DrawConfigUi;
        PluginInterface.UiBuilder.OpenMainUi -= ToggleMainUi;

        WindowSystem.RemoveAllWindows();

        MainWindow.Dispose();
        WatchOverlay.Dispose();
        GardenAlertService.Dispose();
        ChatGui.ChatMessage -= OnChatMessage;
        GardenAutomation.PlantTended -= GardenTracker.MarkTended;
        GardenAutomation.PlantFertilized -= GardenTracker.MarkFertilized;
        GardenAutomation.Dispose();
        RestockAutomation.Dispose();
        InteractionRecorder.Dispose();
        GardenTracker.Dispose();

        CommandManager.RemoveHandler(CommandName);
        CommandManager.RemoveHandler(CommandAlias);
    }

    private void OnCommand(string command, string args)
    {
        var trimmed = args.Trim();
        var space = trimmed.IndexOf(' ');
        var verb = (space < 0 ? trimmed : trimmed[..space]).ToLowerInvariant();
        var rest = space < 0 ? string.Empty : trimmed[(space + 1)..].Trim();

        if (!Configuration.DiagnosticCommands && System.Array.IndexOf(DiagnosticVerbs, verb) >= 0)
        {
            ReportCommand($"\"/garden {verb}\" is a diagnostic command. Turn on Settings > Developer tools > Enable diagnostic commands to use it.");
            return;
        }

        switch (verb)
        {
            case "rescan":
                GardenTracker.RequestRescan();
                Log.Information("Rescan requested.");
                break;

            case "overlay":
                Configuration.OverlayEnabled = !Configuration.OverlayEnabled;
                Configuration.Save();
                Log.Information($"Overlay {(Configuration.OverlayEnabled ? "shown" : "hidden")}.");
                break;

            case "watch":
                // Toggles logging of every raw slot value change (output goes to /xllog)
                GardenTracker.ToggleWatch();
                break;

            case "record":
                // Toggles logging of every window and target change (output goes to /xllog)
                InteractionRecorder.Toggle();
                break;

            case "tend":
                // Waters every growing plant of the patches already within reach. Does not walk
                Log.Information($"[Auto] {GardenAutomation.StartWater(GardenTracker.LiveGardenObjects, allowMove: false)}");
                break;

            case "water":
                // Walks to every patch with growing plants and waters all of them
                Log.Information($"[Auto] {GardenAutomation.StartWater(GardenTracker.LiveGardenObjects, allowMove: true)}");
                break;

            case "stop":
                GardenAutomation.Stop("Stopped by command.");
                break;

            case "plant":
                // Test command: /garden plant <patch> <bed> <seed name>; <soil name>
                ReportCommand(PlantCommand(rest));
                break;

            case "fertilize":
                // Test command: /garden fertilize <patch>. Fertilizes every growing plant whose hour has passed
                ReportCommand(TryGetLivePatch(rest, out var fertilizePatch, out var fertilizeProblem)
                    ? GardenAutomation.StartFertilize(fertilizePatch)
                    : fertilizeProblem);
                break;

            case "remove":
                // Test command: /garden remove <patch> <bed>. Destroys that crop
                ReportCommand(RemoveCommand(rest));
                break;

            case "navtest":
                // Checks which vnavmesh IPC endpoints exist. Nothing is moved (output goes to /xllog)
                NavigationProbe.Run(PluginInterface, Log);
                break;

            case "sheets":
                // Logs the gardening data found in the game files (output goes to /xllog)
                GardenSheetProbe.Run(DataManager, Log, rest);
                break;

            case "findtexts":
                // Diagnostic: where the game data keeps the texts the automation matches (output goes to /xllog)
                TextFinder.Run(DataManager, Log);
                break;

            case "items":
                // Logs where every seed and soil sits in the bags (output goes to /xllog)
                InventoryProbe.Run(Log);
                break;

            case "item":
                // Logs every Item sheet column for the given item ids
                GardenSheetProbe.LogItems(DataManager, Log, rest);
                break;

            case "mark":
                GardenTracker.Mark(rest);
                break;

            case "dump":
                // Output goes to the Dalamud log (/xllog)
                GardenTracker.DumpDiagnostics();
                break;

            default:
                MainWindow.Toggle();
                break;
        }
    }

    /// <summary>
    /// The teleport destination of the Free Company estate or the private house, matched by place name in the
    /// teleport list ("Estate Hall (Free Company)"). Apartments and shared houses are skipped.
    /// </summary>
    private (uint AetheryteId, byte SubIndex)? FindEstateTeleport(GardenLocationType estate)
    {
        // Matched by place id (any client language); the configured English name is a fallback
        var name = estate == GardenLocationType.FreeCompany ? Configuration.FcEstateTeleportName : Configuration.PrivateEstateTeleportName;
        var placeId = estate == GardenLocationType.FreeCompany ? GameTexts.FcEstatePlaceName : GameTexts.PrivateEstatePlaceName;
        try
        {
            foreach (var entry in AetheryteList)
            {
                if (entry.IsApartment || entry.IsSharedHouse)
                    continue;

                var placeRef = entry.AetheryteData.Value.PlaceName;
                var place = placeRef.Value.Name.ToString();
                if (placeRef.RowId == placeId || string.Equals(place, name, System.StringComparison.OrdinalIgnoreCase))
                {
                    Log.Information($"[Auto] Estate teleport: {place} = aetheryte {entry.AetheryteId}, sub {entry.SubIndex}, ward {entry.Ward}, plot {entry.Plot}.");
                    return (entry.AetheryteId, entry.SubIndex);
                }
            }
        }
        catch (System.Exception ex)
        {
            Log.Warning(ex, "[Auto] Could not read the teleport list.");
        }

        Log.Warning($"[Auto] No teleport named \"{name}\" in the teleport list.");
        return null;
    }

    private void OnChatMessage(Dalamud.Game.Chat.IHandleableChatMessage message)
    {
        try
        {
            GardenAutomation.OnGameMessage(message.Message.TextValue);
        }
        catch (System.Exception ex)
        {
            Log.Warning(ex, "Could not read a chat message.");
        }
    }

    /// <summary>Shows a command's result in the chat (and the log), since test commands have no window.</summary>
    private static void ReportCommand(string message)
    {
        Log.Information($"[Auto] {message}");
        ChatGui.Print(message, "GardenMinimal");
    }

    /// <summary>"/garden plant 1 3 Old World Fig Seeds; Potting Soil" plants bed 3 of the game's 1st patch.</summary>
    private string PlantCommand(string args)
    {
        var parts = args.Split(' ', 3, System.StringSplitOptions.RemoveEmptyEntries);
        var names = parts.Length == 3 ? parts[2].Split(';') : System.Array.Empty<string>();
        if (parts.Length < 3 || names.Length != 2)
            return "Usage: /garden plant <patch> <bed> <seed name>; <soil name>";

        if (!TryGetLivePatch(parts[0], out var patch, out var problem))
            return problem;

        if (!int.TryParse(parts[1], out var bed) || bed < 1 || bed > 8)
            return "The bed must be a number from 1 to 8.";

        var seed = GardenCatalog.FindSeed(names[0]);
        var soil = GardenCatalog.FindSoil(names[1]);
        if (seed == null || !GardenCatalog.TryGetSeedItemId(seed, out var seedId))
            return $"Unknown seed '{names[0].Trim()}'. Use the exact item name, such as Old World Fig Seeds.";
        if (soil == null || !GardenCatalog.TryGetSoilItemId(soil, out var soilId))
            return $"Unknown soil '{names[1].Trim()}'. Use the exact item name, such as Potting Soil.";

        return GardenAutomation.StartPlant(patch, new[] { new BedTask(bed - 1, BedAction.Plant, soilId, seedId) });
    }

    /// <summary>"/garden remove 1 3" removes the crop of bed 3 of the game's 1st patch.</summary>
    private string RemoveCommand(string args)
    {
        var parts = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2)
            return "Usage: /garden remove <patch> <bed>";

        if (!TryGetLivePatch(parts[0], out var patch, out var problem))
            return problem;

        if (!int.TryParse(parts[1], out var bed) || bed < 1 || bed > 8)
            return "The bed must be a number from 1 to 8.";

        return GardenAutomation.StartRemove(patch, new[] { bed - 1 });
    }

    /// <summary>The live patch with the game's number ("1st Patch" = 1) on the current plot.</summary>
    private bool TryGetLivePatch(string text, out GardenObjectInfo patch, out string problem)
    {
        patch = default;
        var objects = GardenTracker.LiveGardenObjects;
        if (objects.Count == 0)
        {
            problem = "No patch is loaded. Stand on your plot first.";
            return false;
        }

        if (!int.TryParse(text, out var number) || number < 1 || number > objects.Count)
        {
            problem = $"The patch must be a number from 1 to {objects.Count}.";
            return false;
        }

        patch = objects[number - 1];
        problem = string.Empty;
        return true;
    }

    public void DrawConfigUi() => MainWindow.OpenSettings();
    public void ToggleMainUi() => MainWindow.Toggle();
}
