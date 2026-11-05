using System;
using System.Collections.Generic;
using System.Linq;

namespace Zr.Keyboard
{
    /// The letters, groups and lexicon of one language (spec: Data model, Language pack). Read-only data, so a
    /// new language is a new pack, not new code.
    public class LanguagePack
    {
        public class Pad
        {
            public string Id, Hand, Slot, Letters;
        }

        public string Id;
        public List<Pad> Pads = new List<Pad>();
        public Dictionary<string, string> SymbolLayer = new Dictionary<string, string>();
        public string Punctuation;
        /// File names inside the pack, as pack.json names them.
        public string LexiconFile, BlocklistFile;

        readonly Dictionary<char, string> padOf = new Dictionary<char, string>();

        /// The pad holding a letter, or null for one without a pad (the apostrophe).
        public string PadOf(char letter) => padOf.TryGetValue(letter, out var p) ? p : null;

        // Letter → index in Pads, for building the trie without a lookup by name per letter (-1: no pad).
        readonly int[] padIndexOf = new int[128];

        public int PadIndexOf(char letter) => letter < 128 ? padIndexOf[letter] : -1;

        /// Every letter has a pad (apostrophes are skipped): what Code would return non-null for, without
        /// building the code.
        public bool Typable(string word)
        {
            foreach (char c in word)
                if (c != '\'' && PadIndexOf(c) < 0)
                    return false;
            return true;
        }

        /// Throws with what is wrong when a letter a-z is on no pad or on two: such a pack would make words
        /// untypeable or ambiguous in a way prediction can't show.
        public static LanguagePack Parse(string json)
        {
            var o = (Dictionary<string, object>)KeyboardJson.Parse(json);
            var pack = new LanguagePack
            {
                Id = (string)o["id"],
                Punctuation = (string)o["punctuation"],
                LexiconFile = (string)o["lexicon"],
                BlocklistFile = (string)o["blocklist"],
            };
            foreach (Dictionary<string, object> p in (List<object>)o["pads"])
            {
                pack.Pads.Add(new Pad
                {
                    Id = (string)p["id"],
                    Hand = (string)p["hand"],
                    Slot = (string)p["slot"],
                    Letters = (string)p["letters"],
                });
            }
            foreach (var kv in (Dictionary<string, object>)o["symbolLayer"])
                pack.SymbolLayer[kv.Key] = (string)kv.Value;

            var problems = new List<string>();
            foreach (var pad in pack.Pads)
            {
                foreach (char c in pad.Letters)
                {
                    if (pack.padOf.TryGetValue(c, out var other))
                        problems.Add($"'{c}' is on both {other} and {pad.Id}");
                    else
                        pack.padOf[c] = pad.Id;
                }
            }
            for (char c = 'a'; c <= 'z'; c++)
                if (!pack.padOf.ContainsKey(c))
                    problems.Add($"'{c}' is on no pad");
            if (problems.Count > 0)
                throw new FormatException($"language pack {pack.Id}: " + string.Join("; ", problems));
            for (int c = 0; c < 128; c++)
                pack.padIndexOf[c] = pack.padOf.TryGetValue((char)c, out var id) ? pack.PadIndex(id) : -1;
            return pack;
        }

        /// The pad sequence that types a word; null if a letter has no pad (apostrophes are skipped).
        public string[] Code(string word)
        {
            var code = new List<string>(word.Length);
            foreach (char c in word)
            {
                if (c == '\'')
                    continue;
                string pad = PadOf(c);
                if (pad == null)
                    return null;
                code.Add(pad);
            }
            return code.ToArray();
        }

        public int PadIndex(string id) => Pads.FindIndex(p => p.Id == id);

        /// The spec's curation (Lexicon): one-letter words other than a and i go, blocklisted entries go, and of
        /// two spellings with the same letters (don't / dont) only the more frequent stays. Returns (word, count),
        /// most frequent first.
        public List<(string Word, double Count)> Curate(string lexiconJson, string blocklist)
        {
            var blocked = new HashSet<string>(
                blocklist.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
            var best = new Dictionary<string, (string Word, double Count)>();
            foreach (var (w, count) in KeyboardJson.Pairs(lexiconJson))
            {
                if (w.Length == 1 && w != "a" && w != "i")
                    continue;
                if (blocked.Contains(w) || !Typable(w))
                    continue;
                string letters = w.Replace("'", "");
                if (!best.TryGetValue(letters, out var have) || count > have.Count)
                    best[letters] = (w, count);
            }
            return best.Values.OrderByDescending(e => e.Count).ToList();
        }
    }
}
