using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dalamud.Plugin.Services;
using GardenMinimal.Models;

namespace GardenMinimal.Services;

/// <summary>Saves and loads scanned patches as JSON inside the plugin config directory.</summary>
public sealed class GardenStateStorage
{
    private const int CurrentVersion = 1;
    private const string FileName = "garden_state.json";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        IncludeFields = true, // Vector3 exposes X, Y and Z as fields
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string filePath;
    private readonly IPluginLog log;

    public GardenStateStorage(string directory, IPluginLog log)
    {
        this.log = log;
        filePath = Path.Combine(directory, FileName);

        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (Exception ex)
        {
            log.Error(ex, "Could not create the config directory.");
        }
    }

    public List<GardenPatchModel> Load()
    {
        try
        {
            if (!File.Exists(filePath))
                return new List<GardenPatchModel>();

            var state = JsonSerializer.Deserialize<GardenStateFile>(File.ReadAllText(filePath), Options);
            if (state?.Patches == null)
                return new List<GardenPatchModel>();

            if (state.Version > CurrentVersion)
                log.Warning($"Garden state file version {state.Version} is newer than supported ({CurrentVersion}).");

            foreach (var patch in state.Patches)
                Normalize(patch);

            log.Information($"Loaded {state.Patches.Count} saved garden patches.");
            return state.Patches;
        }
        catch (Exception ex)
        {
            log.Error(ex, "Could not read the garden state file. Starting empty.");
            BackupCorruptFile();
            return new List<GardenPatchModel>();
        }
    }

    /// <returns>True when the file was written.</returns>
    public bool Save(IReadOnlyList<GardenPatchModel> patches)
    {
        try
        {
            var state = new GardenStateFile
            {
                Version = CurrentVersion,
                SavedUtc = DateTime.UtcNow,
                Patches = new List<GardenPatchModel>(patches)
            };

            // Write to a temporary file first so a crash never leaves a half-written state
            var tempPath = filePath + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(state, Options));
            File.Move(tempPath, filePath, true);
            return true;
        }
        catch (Exception ex)
        {
            log.Error(ex, "Could not save the garden state file.");
            return false;
        }
    }

    private static void Normalize(GardenPatchModel patch)
    {
        patch.Source = GardenDataSource.Persisted;

        if (patch.Slots.Count > GardenPatchModel.SlotCount)
            patch.Slots.RemoveRange(GardenPatchModel.SlotCount, patch.Slots.Count - GardenPatchModel.SlotCount);

        while (patch.Slots.Count < GardenPatchModel.SlotCount)
            patch.Slots.Add(new PlantSlotModel { Index = patch.Slots.Count + 1, IsKnown = false });

        foreach (var slot in patch.Slots)
            slot.Hydration = Math.Clamp(float.IsFinite(slot.Hydration) ? slot.Hydration : 0f, 0f, 1f);
    }

    private void BackupCorruptFile()
    {
        try
        {
            if (File.Exists(filePath))
                File.Move(filePath, filePath + ".corrupt", true);
        }
        catch (Exception ex)
        {
            log.Error(ex, "Could not back up the corrupt garden state file.");
        }
    }

    internal sealed class GardenStateFile
    {
        public int Version { get; set; }
        public DateTime SavedUtc { get; set; }
        public List<GardenPatchModel> Patches { get; set; } = new();
    }
}
