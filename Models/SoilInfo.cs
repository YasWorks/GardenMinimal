using System;

namespace GardenMinimal.Models;

/// <summary>
/// What each soil does, for tooltips. A summary of the community research on ffxivgardening.com (its gardening guide
/// and topsoil analysis); the plugin does not test it itself.
/// </summary>
public static class SoilInfo
{
    public static string Describe(string soil)
    {
        // The descriptions are keyed by English names; any client language is turned into English first
        soil = GardenCatalog.ToEnglish(soil);
        if (soil.Length == 0)
            return string.Empty;

        var grade = soil.Contains("Grade 3", StringComparison.OrdinalIgnoreCase) ? 3
            : soil.Contains("Grade 2", StringComparison.OrdinalIgnoreCase) ? 2
            : soil.Contains("Grade 1", StringComparison.OrdinalIgnoreCase) ? 1
            : 0;
        var gradeNote = grade > 0 ? $"\nGrade {grade}: higher grades give a stronger effect." : string.Empty;

        if (soil.Contains("Thanalan", StringComparison.OrdinalIgnoreCase))
        {
            var chance = grade switch { 3 => "~89%", 2 => "~71%", 1 => "~50%", _ => "higher" };
            return "Raises the crossbreeding chance.\n" +
                   $"Cross chance: {chance} for normal crosses (elemental crosses are much lower)." +
                   gradeNote + "\nBest soil for crossbreeding." + Source;
        }

        if (soil.Contains("Shroud", StringComparison.OrdinalIgnoreCase))
        {
            return "Raises the yield (more crops per harvest).\n" +
                   "Cross chance stays low (~5-8%).\n" +
                   "No yield bonus for Blood Pepper, Broombush, Glazenut, Jute and Thavnairian Onion." +
                   gradeNote + Source;
        }

        if (soil.Contains("La Noscean", StringComparison.OrdinalIgnoreCase))
        {
            return "Raises the quality of the crops (high quality).\n" +
                   "Considered obsolete today." + gradeNote + Source;
        }

        if (soil.Contains("Potting", StringComparison.OrdinalIgnoreCase))
            return "Basic soil without a known bonus (not verified)." + Source;

        return "No information about this soil.";
    }

    private const string Source = "\n\nSource: ffxivgardening.com (community data).";
}
