using System.Text.RegularExpressions;

namespace PersonalDashboard.Api.Writing;

public record LyricAnalysis(
    int WordCount,
    int LineCount,
    int StanzaCount,
    double Mattr,
    double Concreteness,
    double ClichePenalty,
    double SyllableSymmetry,
    double RhymeDensity,
    double SectionContrast,
    double EditRatio,
    double HookStrength,
    double OverallBaseScore,
    IReadOnlyDictionary<string, double> SpokeScores,
    IReadOnlyList<string> ClichesFound);

/// <summary>
/// Deterministic songwriting craft analyzer scoring lyrics on a tough 0.0-8.5 Objective Base
/// without requiring any LLM call: MATTR lexical diversity, concreteness, cliche scanning,
/// syllable symmetry, trailing vowel/coda rhyme density, section contrast, and draft edit ratio.
/// </summary>
public static partial class LyricAnalyzer
{
    private static readonly string[] ClichePhrases =
    [
        "broken heart", "heart in two", "tears fall", "tears roll", "shattered glass", "bleeding out",
        "darkest night", "find my way", "falling apart", "lost in the dark", "fade away", "chase the sun",
        "stand the rain", "light inside", "shadow of my", "burn so bright", "empty room", "end of time",
        "through the storm", "pick up the pieces", "open my eyes", "lost my mind", "cold as ice", "on my knees",
        "weight of the world", "ghost of you", "fire in my soul", "drowning in", "slipping away", "against the wall",
        "set me free", "save my soul", "hold on tight", "screaming out",
    ];

    private static readonly HashSet<string> ConcreteWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "salt", "rust", "steel", "iron", "copper", "tin", "glass", "gravel", "asphalt", "concrete", "tar", "mud",
        "harbour", "harbor", "pier", "tide", "wake", "wakeboard", "hull", "lantern", "lamp", "bulb", "neon", "sodium",
        "amp", "tube", "cable", "wire", "fret", "string", "pick", "snare", "kick", "cymbal", "tape", "reel", "microphone",
        "denim", "collar", "cuff", "boot", "heel", "knuckle", "thumb", "jaw", "tooth", "rib", "scar", "spine",
        "kitchen", "porch", "corrugated", "roof", "window", "doorframe", "stairwell", "platform", "station", "rail", "train",
        "cedar", "pine", "ash", "smoke", "cinder", "ember", "rain", "gale", "fog", "frost", "steam", "condensation",
        "coffee", "sleeve", "paper", "ink", "matchbook", "key", "latch", "hinge", "nail", "hammer", "kettle", "bottle",
        "dust", "chalk", "velvet", "brass", "chrome", "oak", "brick", "tile", "sill", "gutter", "fender", "speaker",
    };

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "a", "an", "and", "or", "but", "in", "on", "at", "to", "of", "for", "with", "from", "by", "as",
        "is", "are", "was", "were", "be", "been", "am", "it", "its", "this", "that", "these", "those", "my", "your",
        "our", "their", "i", "you", "we", "they", "he", "she", "me", "us", "them", "will", "would", "could", "should",
        "do", "did", "does", "have", "has", "had", "if", "so", "no", "not", "all", "into", "out", "up", "down",
    };

    public static LyricAnalysis Analyze(string? currentLyrics, string? initialDraft = null, string? centralLine = null)
    {
        var text = (currentLyrics ?? "").Replace("\r\n", "\n").Trim();
        if (text.Length == 0)
        {
            var zeroSpokes = new Dictionary<string, double>
            {
                ["observation_ideas"] = 0, ["imagery_wordcraft"] = 0, ["hooks_central_line"] = 0,
                ["rhythm_prosody"] = 0, ["structure_arc"] = 0, ["revision_finishing"] = 0,
            };
            return new LyricAnalysis(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, zeroSpokes, []);
        }

        var stanzas = text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToArray())
            .Where(lines => lines.Length > 0)
            .ToArray();
        var allLines = stanzas.SelectMany(s => s).ToArray();
        var words = Tokenize(text);

        var mattr = ComputeMattr(words, 25);
        var contentWords = words.Where(w => !StopWords.Contains(w) && w.Length > 2).ToArray();
        var concreteHits = contentWords.Count(w => ConcreteWords.Contains(w));
        var concreteness = contentWords.Length == 0 ? 0 : Math.Min(1.0, (double)concreteHits / Math.Max(8, contentWords.Length * 0.25));

        var lower = text.ToLowerInvariant();
        var cliches = ClichePhrases.Where(c => lower.Contains(c, StringComparison.Ordinal)).Distinct().ToList();
        var clichePenalty = Math.Min(3.0, cliches.Count * 0.65);

        var lineSyllables = allLines.Select(l => Tokenize(l).Sum(EstimateSyllables)).ToArray();
        var syllableSymmetry = ComputeSyllableSymmetry(stanzas);
        var rhymeDensity = ComputeRhymeDensity(stanzas);
        var sectionContrast = ComputeSectionContrast(stanzas);
        var editRatio = ComputeEditRatio(initialDraft, text);

        var hookStr = 0.0;
        if (!string.IsNullOrWhiteSpace(centralLine))
        {
            hookStr += 0.55;
            var clTokens = Tokenize(centralLine).Where(w => !StopWords.Contains(w)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (clTokens.Count > 0)
            {
                var lineHits = allLines.Count(l => Tokenize(l).Count(t => clTokens.Contains(t)) >= Math.Min(2, clTokens.Count));
                if (lineHits >= 1) hookStr += 0.25;
                if (lineHits >= 2) hookStr += 0.20;
            }
        }
        else if (allLines.Length >= 4)
        {
            var repeatedLines = allLines.GroupBy(l => l.ToLowerInvariant()).Count(g => g.Count() >= 2);
            if (repeatedLines > 0) hookStr = 0.45;
        }
        hookStr = Math.Clamp(hookStr, 0, 1.0);

        // Spoke mappings on strict 0.0-8.5 scale (volume gate so 1-line stub cannot hit 8.5)
        var lengthFactor = Math.Clamp(words.Length / 90.0, 0.15, 1.0);
        var sObs = Math.Clamp((concreteness * 5.2 + Math.Min(1.0, words.Length / 140.0) * 3.3) * Math.Max(0.4, lengthFactor), 0, 8.5);
        var sImg = Math.Clamp((mattr * 4.8 + concreteness * 4.2 - clichePenalty) * Math.Max(0.4, lengthFactor), 0, 8.5);
        var sHook = Math.Clamp((hookStr * 6.5 + Math.Min(1.0, rhymeDensity) * 2.0) * Math.Max(0.45, lengthFactor), 0, 8.5);
        var sProsody = Math.Clamp((syllableSymmetry * 4.8 + rhymeDensity * 3.7) * Math.Max(0.4, lengthFactor), 0, 8.5);
        var sArc = Math.Clamp((Math.Min(1.0, stanzas.Length / 4.0) * 4.8 + sectionContrast * 3.7) * Math.Max(0.4, lengthFactor), 0, 8.5);
        var sRev = Math.Clamp((editRatio * 6.0 + lengthFactor * 2.5), 0, 8.5);

        var spokes = new Dictionary<string, double>
        {
            ["observation_ideas"] = Math.Round(sObs, 2),
            ["imagery_wordcraft"] = Math.Round(sImg, 2),
            ["hooks_central_line"] = Math.Round(sHook, 2),
            ["rhythm_prosody"] = Math.Round(sProsody, 2),
            ["structure_arc"] = Math.Round(sArc, 2),
            ["revision_finishing"] = Math.Round(sRev, 2),
        };
        var overall = Math.Round(spokes.Values.Average(), 2);

        return new LyricAnalysis(
            words.Length,
            allLines.Length,
            stanzas.Length,
            Math.Round(mattr, 3),
            Math.Round(concreteness, 3),
            Math.Round(clichePenalty, 2),
            Math.Round(syllableSymmetry, 3),
            Math.Round(rhymeDensity, 3),
            Math.Round(sectionContrast, 3),
            Math.Round(editRatio, 3),
            Math.Round(hookStr, 3),
            overall,
            spokes,
            cliches);
    }

    private static string[] Tokenize(string text) =>
        WordRegex().Matches(text.ToLowerInvariant()).Select(m => m.Value).ToArray();

    private static double ComputeMattr(string[] words, int window)
    {
        if (words.Length == 0) return 0;
        if (words.Length <= window)
            return (double)words.Distinct(StringComparer.OrdinalIgnoreCase).Count() / words.Length;

        double sum = 0;
        var count = words.Length - window + 1;
        for (var i = 0; i < count; i++)
        {
            var unique = new HashSet<string>(words.AsSpan(i, window).ToArray(), StringComparer.OrdinalIgnoreCase).Count;
            sum += (double)unique / window;
        }
        return sum / count;
    }

    private static int EstimateSyllables(string word)
    {
        var w = Regex.Replace(word.ToLowerInvariant(), "[^a-z]", "");
        if (w.Length == 0) return 0;
        if (w.Length <= 3) return 1;
        w = Regex.Replace(w, "(?:[^laeiouy]es|ed|[^laeiouy]e)$", "");
        w = Regex.Replace(w, "^y", "");
        var groups = VowelGroupRegex().Matches(w).Count;
        return Math.Max(1, groups);
    }

    private static double ComputeSyllableSymmetry(string[][] stanzas)
    {
        var scores = new List<double>();
        foreach (var stanza in stanzas)
        {
            if (stanza.Length < 2) continue;
            var counts = stanza.Select(l => (double)Math.Max(1, Tokenize(l).Sum(EstimateSyllables))).ToArray();
            var mean = counts.Average();
            var sd = Math.Sqrt(counts.Sum(c => (c - mean) * (c - mean)) / counts.Length);
            var cv = sd / Math.Max(1.0, mean);
            scores.Add(Math.Clamp(1.0 - cv * 1.6, 0, 1.0));
        }
        return scores.Count == 0 ? 0.35 : scores.Average();
    }

    private static double ComputeRhymeDensity(string[][] stanzas)
    {
        var checkedLines = 0;
        var rhymedLines = 0;
        foreach (var stanza in stanzas)
        {
            var tails = stanza.Select(l => RhymeTail(Tokenize(l).LastOrDefault())).ToArray();
            for (var i = 0; i < tails.Length; i++)
            {
                if (tails[i] is null) continue;
                checkedLines++;
                var matched = (i > 0 && tails[i] == tails[i - 1])
                    || (i + 1 < tails.Length && tails[i] == tails[i + 1])
                    || (i >= 2 && tails[i] == tails[i - 2])
                    || (i + 2 < tails.Length && tails[i] == tails[i + 2]);
                if (matched) rhymedLines++;
            }
        }
        return checkedLines < 2 ? 0 : (double)rhymedLines / checkedLines;
    }

    private static string? RhymeTail(string? word)
    {
        if (string.IsNullOrEmpty(word)) return null;
        var w = Regex.Replace(word.ToLowerInvariant(), "[^a-z]", "");
        if (w.Length < 2) return w.Length == 0 ? null : w;
        var idx = -1;
        for (var i = w.Length - 1; i >= 0; i--)
        {
            if ("aeiouy".Contains(w[i])) { idx = i; break; }
        }
        if (idx <= 0) return w.Length <= 3 ? w : w[^3..];
        return w[Math.Max(0, idx - 0)..];
    }

    private static double ComputeSectionContrast(string[][] stanzas)
    {
        if (stanzas.Length < 2) return 0.25;
        var avgLens = stanzas.Select(s => s.Average(l => Tokenize(l).Length)).ToArray();
        var minLen = avgLens.Min();
        var maxLen = avgLens.Max();
        var spread = maxLen > 0 ? Math.Clamp((maxLen - minLen) / maxLen * 1.4, 0, 1.0) : 0;
        var vocabSets = stanzas.Select(s => Tokenize(string.Join(' ', s)).ToHashSet()).ToArray();
        var overlapDiffs = new List<double>();
        for (var i = 1; i < vocabSets.Length; i++)
        {
            var u = vocabSets[i].Union(vocabSets[i - 1]).Count();
            var inter = vocabSets[i].Intersect(vocabSets[i - 1]).Count();
            if (u > 0) overlapDiffs.Add(1.0 - (double)inter / u);
        }
        var novelty = overlapDiffs.Count > 0 ? overlapDiffs.Average() : 0.4;
        return Math.Clamp(0.45 * spread + 0.55 * novelty, 0, 1.0);
    }

    public static double ComputeEditRatio(string? initialDraft, string? currentLyrics)
    {
        var a = Tokenize(initialDraft ?? "");
        var b = Tokenize(currentLyrics ?? "");
        if (a.Length == 0 || b.Length == 0) return 0;
        var setA = a.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var setB = b.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var union = setA.Union(setB).Count();
        if (union == 0) return 0;
        var diff = 1.0 - (double)setA.Intersect(setB).Count() / union;
        var lengthDelta = Math.Abs(b.Length - a.Length) / (double)Math.Max(a.Length, b.Length);
        return Math.Clamp(Math.Max(diff, lengthDelta * 0.8), 0, 1.0);
    }

    [GeneratedRegex(@"[a-z']+")]
    private static partial Regex WordRegex();

    [GeneratedRegex(@"[aeiouy]{1,2}")]
    private static partial Regex VowelGroupRegex();
}
