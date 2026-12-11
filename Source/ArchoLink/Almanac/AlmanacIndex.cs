using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ArchoLink.Almanac
{
    /// <summary>
    /// The Almanac Module's knowledge base (issue #35): tips loaded from Almanac/almanac.json and a small
    /// keyword search over them. Plain C# with no game types, so it can be tested outside RimWorld.
    ///
    /// Search is BM25, the standard keyword ranking used by search engines: a word that appears in few
    /// entries counts for more than a common one, and long entries don't win just by being long. Each
    /// entry's title, questions and keywords are indexed (keywords and title weigh a little more), with
    /// a short synonym list so "raiders" finds "raid".
    /// </summary>
    public sealed class AlmanacIndex
    {
        /// <summary>Only entries with this status ship; drafts and unchecked tips are skipped.</summary>
        public const string ShippedStatus = "verified";

        // BM25's usual constants: k1 is how quickly repeats of a word stop adding score, b how much
        // entry length is evened out.
        const double K1 = 1.2;
        const double B = 0.75;

        static readonly Dictionary<string, string> Synonyms = new Dictionary<string, string>
        {
            ["raider"] = "raid", ["raiding"] = "raid", ["attack"] = "raid", ["attacker"] = "raid", ["siege"] = "raid",
            ["colonist"] = "pawn", ["people"] = "pawn", ["person"] = "pawn", ["settler"] = "pawn",
            ["unhappy"] = "mood", ["sad"] = "mood", ["happiness"] = "mood", ["breakdown"] = "break",
            ["hungry"] = "food", ["starving"] = "food", ["starve"] = "food", ["meal"] = "food",
            ["sick"] = "disease", ["illness"] = "disease", ["doctor"] = "medicine", ["heal"] = "medicine",
            ["electricity"] = "power", ["battery"] = "power", ["generator"] = "power",
            ["money"] = "wealth", ["rich"] = "wealth", ["silver"] = "wealth",
            ["hard"] = "difficulty", ["harder"] = "difficulty", ["difficult"] = "difficulty",
            ["defence"] = "defense", ["turret"] = "defense", ["killbox"] = "defense",
        };

        readonly List<Doc> docs = new List<Doc>();
        readonly Dictionary<string, int> docFrequency = new Dictionary<string, int>();
        double averageLength;

        /// <summary>How many entries in the file were skipped because they aren't verified yet.</summary>
        public int Skipped { get; private set; }

        /// <summary>Entries that ship (verified ones), in file order.</summary>
        public int Count => docs.Count;

        sealed class Doc
        {
            public string Id;
            public string Category;
            public JsonObject Entry;
            public Dictionary<string, double> TermWeights;
            public double Length;
        }

        /// <summary>
        /// Builds the index from the almanac file's text ({ "entries": [ ... ] }, or a bare array).
        /// Throws FormatException with a readable reason when the file can't be used.
        /// </summary>
        public static AlmanacIndex Parse(string json)
        {
            JsonNode root;
            try
            {
                root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            }
            catch (JsonException e)
            {
                throw new FormatException($"almanac.json is not valid JSON ({e.Message})");
            }

            JsonArray entries = root as JsonArray ?? root?["entries"] as JsonArray;
            if (entries == null)
                throw new FormatException("almanac.json has no \"entries\" list");

            var index = new AlmanacIndex();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonNode node in entries)
            {
                if (!(node is JsonObject entry)) continue;
                string id = Str(entry, "id");
                string status = Str(entry, "status");
                if (string.IsNullOrWhiteSpace(id) || !string.Equals(status, ShippedStatus, StringComparison.OrdinalIgnoreCase))
                {
                    index.Skipped++;
                    continue;
                }
                if (!seen.Add(id))
                {
                    index.Skipped++;
                    continue;
                }
                index.Add(id, (JsonObject)entry.DeepClone());
            }
            index.Finish();
            return index;
        }

        void Add(string id, JsonObject entry)
        {
            var weights = new Dictionary<string, double>();
            void AddText(string text, double weight)
            {
                foreach (string term in Tokenize(text))
                    weights[term] = weights.TryGetValue(term, out double w) ? w + weight : weight;
            }

            AddText(Str(entry, "title"), 2.0);
            foreach (string q in Strings(entry, "questions")) AddText(q, 1.0);
            foreach (string k in Strings(entry, "keywords")) AddText(k, 2.0);

            docs.Add(new Doc
            {
                Id = id,
                Category = Str(entry, "category"),
                Entry = entry,
                TermWeights = weights,
                Length = weights.Values.Sum(),
            });
            foreach (string term in weights.Keys)
                docFrequency[term] = docFrequency.TryGetValue(term, out int n) ? n + 1 : 1;
        }

        void Finish() => averageLength = docs.Count == 0 ? 0 : docs.Average(d => d.Length);

        /// <summary>One search hit: the entry and its score.</summary>
        public sealed class Hit
        {
            public string Id;
            public string Title;
            public string Category;
            public string Answer;
            public double Score;
        }

        /// <summary>The best matches for a question, best first. An optional category narrows the search.</summary>
        public List<Hit> Search(string query, string category = null, int limit = 5)
        {
            List<string> terms = Tokenize(query).Distinct().ToList();
            var hits = new List<Hit>();
            if (terms.Count == 0) return hits;

            foreach (Doc doc in docs)
            {
                if (!string.IsNullOrWhiteSpace(category) && !string.Equals(doc.Category, category.Trim(), StringComparison.OrdinalIgnoreCase))
                    continue;
                double score = 0;
                foreach (string term in terms)
                {
                    if (!doc.TermWeights.TryGetValue(term, out double tf)) continue;
                    int df = docFrequency[term];
                    double idf = Math.Log(1 + (docs.Count - df + 0.5) / (df + 0.5));
                    double norm = K1 * (1 - B + B * doc.Length / Math.Max(averageLength, 1));
                    score += idf * tf * (K1 + 1) / (tf + norm);
                }
                if (score > 0)
                {
                    hits.Add(new Hit
                    {
                        Id = doc.Id,
                        Title = Str(doc.Entry, "title"),
                        Category = doc.Category,
                        Answer = Str(doc.Entry, "answer"),
                        Score = score,
                    });
                }
            }
            return hits.OrderByDescending(h => h.Score).ThenBy(h => h.Id, StringComparer.Ordinal).Take(Math.Max(1, limit)).ToList();
        }

        /// <summary>The full entry with this id, or null.</summary>
        public JsonObject Get(string id)
        {
            Doc doc = docs.FirstOrDefault(d => string.Equals(d.Id, id?.Trim(), StringComparison.OrdinalIgnoreCase));
            return (JsonObject)doc?.Entry.DeepClone();
        }

        /// <summary>The categories that have at least one shipped entry, sorted.</summary>
        public List<string> Categories() =>
            docs.Select(d => d.Category).Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList();

        /// <summary>
        /// Lower-case words with simple plural endings removed ("raids" → "raid", "batteries" →
        /// "battery"), very common words dropped, and synonyms mapped to one word.
        /// </summary>
        public static IEnumerable<string> Tokenize(string text)
        {
            if (string.IsNullOrEmpty(text)) yield break;
            var word = new StringBuilder();
            foreach (char c in text + " ")
            {
                if (char.IsLetterOrDigit(c))
                {
                    word.Append(char.ToLowerInvariant(c));
                    continue;
                }
                if (word.Length == 0) continue;
                string w = Normalize(word.ToString());
                word.Clear();
                if (w.Length < 2 || StopWords.Contains(w)) continue;
                yield return w;
            }
        }

        static string Normalize(string w)
        {
            if (w.Length > 4 && w.EndsWith("ies")) w = w.Substring(0, w.Length - 3) + "y";
            else if (w.Length > 3 && w.EndsWith("s") && !w.EndsWith("ss") && !w.EndsWith("us")) w = w.Substring(0, w.Length - 1);
            return Synonyms.TryGetValue(w, out string mapped) ? mapped : w;
        }

        static readonly HashSet<string> StopWords = new HashSet<string>
        {
            "the", "and", "for", "are", "how", "what", "why", "who", "can", "does", "do", "is", "it", "my", "me",
            "to", "of", "in", "on", "at", "an", "or", "so", "be", "too", "get", "getting", "keep", "with", "when",
            "this", "that", "there", "their", "they", "you", "your", "should", "would", "will", "from", "about", "any",
        };

        static string Str(JsonObject o, string key)
        {
            try { return o[key]?.GetValue<string>(); }
            catch (InvalidOperationException) { return null; }
        }

        static IEnumerable<string> Strings(JsonObject o, string key)
        {
            if (!(o[key] is JsonArray arr)) yield break;
            foreach (JsonNode n in arr)
            {
                string s = null;
                try { s = n?.GetValue<string>(); }
                catch (InvalidOperationException) { }
                if (!string.IsNullOrEmpty(s)) yield return s;
            }
        }
    }
}
