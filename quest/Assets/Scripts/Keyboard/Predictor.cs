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
            public readonly Node[] Children;
            public readonly List<Word> Exact = new List<Word>();
            public readonly List<Word> TopK = new List<Word>();
            public Node(int pads, Node parent) { Children = new Node[pads]; Parent = parent; }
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
            root = new Node(pack.Pads.Count, null);
            path.Add(root);
            foreach (var (text, count) in lexicon)
                Insert(new Word { Text = text, Base = count });
            Finish(root);
        }

        void Insert(Word w)
        {
            w.Score = Score(w);
            Node n = root;
            foreach (string pad in Pack.Code(w.Text))
            {
                int i = Pack.PadIndex(pad);
                n = n.Children[i] ??= new Node(Pack.Pads.Count, n);
            }
            n.Exact.Add(w);
            w.Node = n;
            words[w.Text] = w;
        }

        // Bottom-up: a node's best K are among its own words and its children's best K.
        void Finish(Node n)
        {
            n.Exact.Sort(ByScore);
            n.TopK.AddRange(n.Exact.Take(K));
            foreach (var c in n.Children)
            {
                if (c == null)
                    continue;
                Finish(c);
                n.TopK.AddRange(c.TopK);
            }
            n.TopK.Sort(ByScore);
            if (n.TopK.Count > K)
                n.TopK.RemoveRange(K, n.TopK.Count - K);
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
            Node next = beyond == 0 ? path[path.Count - 1].Children[i] : null;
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
                if (Pack.Code(text) == null || text.Replace("'", "").Length == 0)
                    return false;
                w = new Word { Text = text };
                Insert(w);
            }
            w.User += times;
            w.Score = Score(w);
            w.Node.Exact.Sort(ByScore);
            // Scores only rise, so the word belongs in each ancestor's best K if it beats the last one there.
            for (Node n = w.Node; n != null; n = n.Parent)
            {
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

        public int WordCount => words.Count;
    }
}
