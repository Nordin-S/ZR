using System;
using System.Collections.Generic;
using System.Linq;

namespace Zr.Keyboard
{
    /// Pad sequence → ranked words (spec: Prediction engine). A trie keyed by pad, each node holding the words
    /// that end there and the best K of its whole subtree, so a press is one child step and the candidates come
    /// from at most 1 + 8 short lists.
    public class Predictor
    {
        public const int K = 8, Slots = 5;

        public class Word
        {
            public string Text;
            public double Base;
            public int User;
            public double Score;
            internal Node Node;
        }

        internal class Node
        {
            public Node Parent;
            // Most nodes are leaves holding no word of their own, so their children and words are shared empties
            // until something goes there: the build allocates a third as much (the 300 ms budget).
            public Node[] Children = NoChildren;
            public List<Word> Exact = NoWords;
            public List<Word> TopK = NoWords;
            public Node(Node parent) { Parent = parent; }
            public static readonly Node[] NoChildren = new Node[0];
            public static readonly List<Word> NoWords = new List<Word>(0);
        }

        public readonly LanguagePack Pack;
        public double UserWeight = 0.5;

        readonly Node root;
        readonly Dictionary<string, Word> words = new Dictionary<string, Word>();
        // The current sequence: the nodes it passed through, and how many presses went past the trie's end.
        readonly List<Node> path = new List<Node>();
        int beyond;

        static readonly Comparison<Word> ByScore = (a, b) =>
        {
            int c = b.Score.CompareTo(a.Score);
            return c != 0 ? c : string.CompareOrdinal(a.Text, b.Text);
        };

        public Predictor(LanguagePack pack, IEnumerable<(string Word, double Count)> lexicon)
        {
            Pack = pack;
            root = new Node(null);
            path.Add(root);
            foreach (var (text, count) in lexicon)
                Insert(new Word { Text = text, Base = count });
            Finish(root);
        }

        void Insert(Word w)
        {
            w.Score = Score(w);
            Node n = root;
            foreach (char c in w.Text)
            {
                if (c == '\'')
                    continue;
                int i = Pack.PadIndexOf(c);
                if (n.Children == Node.NoChildren)
                    n.Children = new Node[Pack.Pads.Count];
                n = n.Children[i] ??= new Node(n);
            }
            if (n.Exact == Node.NoWords)
                n.Exact = new List<Word>(1);
            n.Exact.Add(w);
            w.Node = n;
            words[w.Text] = w;
        }

        // Bottom-up: a node's best K are among its own words and its children's best K.
        void Finish(Node n)
        {
            if (n.Exact.Count > 1)
                n.Exact.Sort(ByScore);
            var top = new List<Word>(K);
            for (int i = 0; i < n.Exact.Count && i < K; i++)
                top.Add(n.Exact[i]);
            foreach (var c in n.Children)
            {
                if (c == null)
                    continue;
                Finish(c);
                top.AddRange(c.TopK);
            }
            if (top.Count > 1)
                top.Sort(ByScore);
            if (top.Count > K)
                top.RemoveRange(K, top.Count - K);
            n.TopK = top;
        }

        double Score(Word w) => Math.Log10(w.Base + 1) + UserWeight * Math.Log(1 + w.User, 2);

        public int Presses => path.Count - 1 + beyond;
        public bool Composing => Presses > 0;
        /// The sequence left the trie: no word starts with it.
        public bool NoMatch => beyond > 0;

        public void Press(string pad)
        {
            int i = Pack.PadIndex(pad);
            if (i < 0)
                throw new ArgumentException($"no pad {pad}");
            var children = path[path.Count - 1].Children;
            Node next = beyond == 0 && children.Length > 0 ? children[i] : null;
            if (next == null)
                beyond++;
            else
                path.Add(next);
        }

        /// Takes back the last press; false if there was none.
        public bool Back()
        {
            if (beyond > 0)
                beyond--;
            else if (path.Count > 1)
                path.RemoveAt(path.Count - 1);
            else
                return false;
            return true;
        }

        public void Clear()
        {
            path.RemoveRange(1, path.Count - 1);
            beyond = 0;
        }

        /// Up to five words for the sequence, best first (spec: Candidate list).
        public List<string> Candidates()
        {
            var result = new List<Word>(Slots);
            if (!Composing || NoMatch)
                return new List<string>();
            Node n = path[path.Count - 1];
            if (n.Exact.Count > 0)
            {
                result.Add(n.Exact[0]);
                // "The best completion" is the best word longer than the sequence: the best of the children's
                // best. Exact words close to it stay visible (some / home), rare ones (tv after "is") don't.
                double bestLonger = double.NegativeInfinity;
                foreach (var c in n.Children)
                    if (c != null && c.TopK.Count > 0)
                        bestLonger = Math.Max(bestLonger, c.TopK[0].Score);
                for (int i = 1; i < 3 && i < n.Exact.Count; i++)
                {
                    if (n.Exact[i].Score < bestLonger - 1.0)
                        break;
                    result.Add(n.Exact[i]);
                }
            }
            // Then the user's own words that fit exactly: a word added in Spell mode has no base count, so ranked
            // by score alone it would never reach the bar (spec test 13).
            foreach (var w in n.Exact)
                if (result.Count < Slots && w.User > 0 && !result.Contains(w))
                    result.Add(w);
            var rest = new List<Word>(n.Exact);
            rest.AddRange(n.TopK);
            rest.Sort(ByScore);
            foreach (var w in rest)
            {
                if (result.Count >= Slots)
                    break;
                if (!result.Contains(w))
                    result.Add(w);
            }
            return result.Select(w => w.Text).ToList();
        }

        /// The composing word as shown: the first n letters of the best candidate for n presses, apostrophes
        /// included where the word has them. Null when nothing matches.
        public string Preview()
        {
            var c = Candidates();
            if (c.Count == 0)
                return NoMatch ? null : "";
            return Prefix(c[0], Presses);
        }

        public static string Prefix(string word, int letters)
        {
            int n = 0, end = 0;
            while (end < word.Length && n < letters)
            {
                if (word[end] != '\'')
                    n++;
                end++;
            }
            return word.Substring(0, end);
        }

        /// The user committed a word: it ranks higher from now on. A word the lexicon lacks (typed in Spell mode)
        /// joins as a personal word with no base count. False for a word no pads can type.
        public bool Learn(string text, int times = 1)
        {
            text = text.ToLowerInvariant();
            if (!words.TryGetValue(text, out var w))
            {
                if (!Pack.Typable(text) || text.Replace("'", "").Length == 0)
                    return false;
                w = new Word { Text = text };
                Insert(w);
            }
            w.User += times;
            w.Score = Score(w);
            Revision++;
            w.Node.Exact.Sort(ByScore);
            // Scores only rise, so the word belongs in each ancestor's best K if it beats the last one there.
            for (Node n = w.Node; n != null; n = n.Parent)
            {
                // A node made for a new personal word still has the shared empty list.
                if (n.TopK == Node.NoWords)
                    n.TopK = new List<Word>(K);
                if (!n.TopK.Contains(w))
                    n.TopK.Add(w);
                n.TopK.Sort(ByScore);
                if (n.TopK.Count > K)
                    n.TopK.RemoveRange(K, n.TopK.Count - K);
            }
            return true;
        }

        /// Words the user has committed, with their counts: what Learn has seen, for saving.
        public IEnumerable<(string Word, int Count)> Learned =>
            words.Values.Where(w => w.User > 0).Select(w => (w.Text, w.User));

        /// Goes up with every Learn: the learned words changed since a save that saw an older value.
        public int Revision { get; private set; }

        /// The learned words file (spec: Data model): `{ "words": { "<word>": <commitCount> } }`, personal words
        /// included.
        public string LearnedJson()
        {
            var b = new System.Text.StringBuilder("{\n  \"words\": {");
            bool first = true;
            foreach (var (word, count) in Learned.OrderBy(l => l.Word, StringComparer.Ordinal))
            {
                b.Append(first ? "\n    " : ",\n    ").Append(KeyboardJson.Quote(word)).Append(": ").Append(count);
                first = false;
            }
            return b.Append(first ? "}\n}\n" : "\n  }\n}\n").ToString();
        }

        /// Words learned in earlier sessions; returns how many were taken. Entries no pad can type, or with no
        /// positive count, are skipped. Throws FormatException on a file that isn't the shape above.
        public int LoadLearned(string json)
        {
            if (!(KeyboardJson.Parse(json) is Dictionary<string, object> o) || !(o.TryGetValue("words", out var ws) && ws is Dictionary<string, object> words))
                throw new FormatException("learned words: no \"words\" object");
            int taken = 0;
            foreach (var kv in words)
                if (kv.Value is double count && count >= 1 && Learn(kv.Key, (int)Math.Min(count, 1e6)))
                    taken++;
            return taken;
        }

        public int WordCount => words.Count;
    }
}
