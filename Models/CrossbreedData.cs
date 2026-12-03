using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Dalamud.Plugin.Services;

namespace GardenMinimal.Models;

/// <summary>
/// Cross recipes: which pairs of parent seeds can produce which seed. Read from the embedded
/// Data/crossbreeding.json (FFXIV-Crossbreed-Helper, MIT, see THIRD_PARTY_NOTICES.md), shaped as
/// { "Result Seeds": [ ["Parent A", "Parent B"], ... ], ... }.
///
/// This is community data; the plugin does not check it in game. A pair can list several results: a successful cross
/// gives one of them (ffxivgardening.com calls these "alternate" crosses). Names are the English item names.
/// </summary>
public static class CrossbreedData
{
    private const string ResourceName = "GardenMinimal.crossbreeding.json";

    // result -> parents -> partners of that parent for this result
    private static readonly Dictionary<string, Dictionary<string, HashSet<string>>> ByResult = new(StringComparer.OrdinalIgnoreCase);

    // "A|B" (sorted) -> results
    private static readonly Dictionary<string, List<string>> ByPair = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Every seed that can be obtained by crossing, sorted by name.</summary>
    public static IReadOnlyList<string> Results { get; private set; } = Array.Empty<string>();

    public static bool IsLoaded => Results.Count > 0;

    public static void Initialize(IPluginLog log)
    {
        try
        {
            using var stream = typeof(CrossbreedData).Assembly.GetManifestResourceStream(ResourceName);
            if (stream == null)
            {
                log.Warning("[Cross] The crossbreeding data is missing from the plugin.");
                return;
            }

            var data = JsonSerializer.Deserialize<Dictionary<string, List<List<string>>>>(stream);
            if (data == null)
                return;

            ByResult.Clear();
            ByPair.Clear();
            var pairs = 0;
            foreach (var (rawResult, parentPairs) in data)
            {
                var result = Canonical(rawResult);
                var parents = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
                foreach (var pair in parentPairs)
                {
                    if (pair.Count != 2)
                        continue;

                    var a = Canonical(pair[0]);
                    var b = Canonical(pair[1]);
                    Link(parents, a, b);
                    Link(parents, b, a);

                    var key = PairKey(a, b);
                    if (!ByPair.TryGetValue(key, out var results))
                        ByPair[key] = results = new List<string>();
                    if (!results.Contains(result, StringComparer.OrdinalIgnoreCase))
                        results.Add(result);

                    pairs++;
                }

                ByResult[result] = parents;
            }

            Results = ByResult.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();

            // Names the game does not know would never match a dropdown entry
            var unknown = ByResult.Keys.Concat(ByResult.Values.SelectMany(p => p.Keys))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(n => GardenCatalog.FindSeed(n) == null)
                .ToList();
            log.Information($"[Cross] Loaded {Results.Count} crossbred seeds from {pairs} parent pairs." +
                            (unknown.Count == 0 ? string.Empty : $" Names not in the game data: {string.Join(", ", unknown)}."));
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[Cross] Could not read the crossbreeding data. Goal filters are off.");
        }
    }

    /// <summary>Every seed that appears in a parent pair for this goal.</summary>
    public static IReadOnlyList<string> ParentsOf(string goal)
        => ByResult.TryGetValue(goal, out var parents)
            ? parents.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray()
            : Array.Empty<string>();

    /// <summary>The seeds that, next to this parent, can produce the goal.</summary>
    public static IReadOnlyList<string> PartnersOf(string goal, string parent)
        => ByResult.TryGetValue(goal, out var parents) && parents.TryGetValue(parent, out var partners)
            ? partners.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray()
            : Array.Empty<string>();

    /// <summary>What these two seeds can produce when they cross (empty: no known cross).</summary>
    public static IReadOnlyList<string> ResultsOf(string a, string b)
        => ByPair.TryGetValue(PairKey(a, b), out var results) ? results : Array.Empty<string>();

    /// <summary>
    /// The game's name for a seed of the data file. A few names differ slightly ("Gysahl Green Seeds"); they are matched
    /// ignoring case and a plural "s" on each word. Names that match nothing are kept as they are.
    /// </summary>
    private static string Canonical(string name)
    {
        var exact = GardenCatalog.FindSeed(name);
        if (exact != null)
            return exact;

        // The data file uses English names: map them to the client's names through the item ids
        var fromEnglish = GardenCatalog.FromEnglish(name);
        if (fromEnglish != null)
            return fromEnglish;

        // A few English names differ slightly ("Gysahl Green Seeds"): compare ignoring case and plural "s"
        var key = Normalize(name);
        return GardenCatalog.Seeds.FirstOrDefault(s => Normalize(GardenCatalog.ToEnglish(s)) == key) ?? name;
    }

    private static string Normalize(string name)
        => string.Join(" ", name.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w.TrimEnd('s')));

    private static void Link(Dictionary<string, HashSet<string>> parents, string parent, string partner)
    {
        if (!parents.TryGetValue(parent, out var partners))
            parents[parent] = partners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        partners.Add(partner);
    }

    private static string PairKey(string a, string b)
        => string.Compare(a, b, StringComparison.OrdinalIgnoreCase) <= 0 ? $"{a}|{b}" : $"{b}|{a}";
}
