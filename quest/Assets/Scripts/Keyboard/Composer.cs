using System.Collections.Generic;
using System.Text;

namespace Zr.Keyboard
{
    /// What the keyboard's keys do to the text (spec: Suggestion bar and function keys, Case), as text and keys
    /// for a window it can't read. The composing word stays here until committed; what goes out is queued in
    /// Out for the window. It remembers what it sent since the field started, which is all it knows of the field.
    public class Composer
    {
        public enum Caps { Off, Shift, Lock }

        public struct Output
        {
            /// Text to type, or null for a key.
            public string Text;
            /// A key combo (host/src/keymap.rs names: Return, BackSpace, Escape), when Text is null.
            public string Key;
            public override string ToString() => Text != null ? $"text {Text}" : $"key {Key}";
        }

        public const double DoubleTapSeconds = 0.3;

        public readonly Predictor Predictor;
        public readonly List<Output> Out = new List<Output>();

        /// Auto-capitalize, auto-space and double-space period: prose habits, off for terminals (ARCHITECTURE.md,
        /// VR keyboard), where commands are lower case and spaces are the user's.
        public bool Prose = true;
        public bool AutoCapitalize = true, DoubleSpacePeriod = true;

        public Caps CapsState { get; private set; }
        public int Highlight { get; private set; }

        /// Spell mode (spec: Spell mode): pads give exact letters, picked from a popup, and nothing predicts.
        public bool Spelling { get; private set; }
        public bool SpellStaysOn;
        readonly StringBuilder spelled = new StringBuilder();

        // The text sent since the field started (its end, at most TailMax characters), whether it really starts at
        // the field's start, and whether the last thing sent was an auto-space that punctuation may take back.
        readonly StringBuilder tail = new StringBuilder();
        const int TailMax = 64;
        bool tailFromStart = true, tailCut;
        bool autoSpaced;
        double lastCapsTap = double.NegativeInfinity;

        public Composer(Predictor predictor) => Predictor = predictor;

        public bool Composing => Spelling ? spelled.Length > 0 : Predictor.Composing;
        public List<string> Candidates() => Spelling ? new List<string>() : Predictor.Candidates();

        /// The composing word as it would be committed now (case applied), or null when nothing matches.
        public string Preview()
        {
            string p = Spelling ? spelled.ToString() : Predictor.Preview();
            return p == null ? null : Cased(p);
        }

        /// Spell on: the word being composed keeps the letters its preview shows, so the end of it can be fixed
        /// letter by letter. Spell off with letters spelled commits them, as Space would without the space.
        public void SpellToggle()
        {
            if (Spelling)
            {
                if (spelled.Length > 0)
                    CommitSpelled("");
                Spelling = false;
                return;
            }
            string p = Predictor.Composing ? Predictor.Preview() : null;
            Predictor.Clear();
            Highlight = 0;
            spelled.Clear();
            if (p != null)
                spelled.Append(p);
            Spelling = true;
        }

        /// A letter picked from a pad's popup in Spell mode.
        public void SpellLetter(char letter)
        {
            if (Spelling)
                spelled.Append(char.ToLowerInvariant(letter));
        }

        /// The keyboard opened, or now types into another window, or Enter went: a fresh field as far as
        /// capitals and spacing know.
        public void StartField()
        {
            tail.Clear();
            tailFromStart = true;
            tailCut = false;
            autoSpaced = false;
        }

        public void Pad(string id)
        {
            if (Spelling)
                return; // the pad's popup gives the letter
            Predictor.Press(id);
            Highlight = 0;
        }

        public void MoveHighlight(int by)
        {
            int n = Candidates().Count;
            if (n > 0)
                Highlight = System.Math.Max(0, System.Math.Min(n - 1, Highlight + by));
        }

        /// Commit a suggestion slot (touched, or the highlighted one); false if there is no such word.
        public bool Pick(int slot)
        {
            var c = Candidates();
            if (slot < 0 || slot >= c.Count)
                return false;
            Commit(c[slot], Prose ? " " : "");
            return true;
        }

        public bool PickHighlighted() => Pick(Highlight);

        public void Space()
        {
            if (Spelling && spelled.Length > 0)
            {
                CommitSpelled(" ");
                Spelling = SpellStaysOn;
                return;
            }
            if (Composing)
            {
                var c = Candidates();
                if (c.Count > 0)
                {
                    // In prose the commit's auto-space is the space; elsewhere Space types one itself.
                    Commit(c[System.Math.Min(Highlight, c.Count - 1)], " ");
                    return;
                }
                // Nothing matches: the presses are dropped rather than typed as something the user didn't mean.
                Predictor.Clear();
            }
            if (Prose && DoubleSpacePeriod && autoSpaced && EndsWithWord())
            {
                Key("BackSpace");
                Send(". ");
                autoSpaced = true;
                return;
            }
            Send(" ");
            autoSpaced = false;
        }

        public void Enter()
        {
            if (Spelling)
            {
                if (spelled.Length > 0)
                    CommitSpelled("");
                Spelling = SpellStaysOn;
            }
            else if (Composing)
            {
                var c = Candidates();
                if (c.Count > 0)
                    Commit(c[System.Math.Min(Highlight, c.Count - 1)], "");
                Predictor.Clear();
            }
            Key("Return");
            StartField();
        }

        public void Escape()
        {
            if (Composing)
            {
                spelled.Clear();
                Predictor.Clear();
                Highlight = 0;
                return;
            }
            Key("Escape");
        }

        public void Backspace()
        {
            if (Spelling && spelled.Length > 0)
            {
                spelled.Length--;
                return;
            }
            if (Composing)
            {
                Predictor.Back();
                Highlight = 0;
                return;
            }
            Key("BackSpace");
        }

        /// Backspace held long: the word before the cursor goes (ctrl+BackSpace), as far as the window's idea of a
        /// word goes, so what is left of the field is unknown from here.
        public void DeleteWord()
        {
            Out.Add(new Output { Key = "ctrl+BackSpace" });
            autoSpaced = false;
            tail.Clear();
            tailFromStart = false;
        }

        /// One tap of Caps at `time` seconds: off → Shift, Shift tapped again within 0.3 s → Lock, else off.
        public void CapsTap(double time)
        {
            bool doubleTap = time - lastCapsTap <= DoubleTapSeconds;
            lastCapsTap = time;
            CapsState = CapsState switch
            {
                Caps.Off => Caps.Shift,
                Caps.Shift when doubleTap => Caps.Lock,
                _ => Caps.Off,
            };
        }

        /// Punctuation (the Punct popup): commits the word, takes back the auto-space before it, and in prose is
        /// followed by a space. Apostrophe and hyphen join words, so no space follows them.
        public void Punctuation(char p)
        {
            CommitComposing();
            if (autoSpaced)
                Key("BackSpace");
            bool joins = p == '\'' || p == '-';
            Send(Prose && !joins ? p + " " : p.ToString());
            autoSpaced = Prose && !joins;
        }

        /// A symbol from the symbol layer, as it is.
        public void Symbol(string s)
        {
            CommitComposing();
            Send(s);
            autoSpaced = false;
        }

        /// A command from one of the user's keys (Tab, an arrow, ctrl+c). A word being composed goes first as the
        /// letters its preview shows, not the whole best word, so `cd Doc` + Tab completes in a shell. Where the
        /// cursor is afterwards is the window's business, so capitals and spacing stop assuming anything.
        public void Command(string combo)
        {
            if (Spelling)
            {
                if (spelled.Length > 0)
                    CommitSpelled("");
                Spelling = SpellStaysOn;
            }
            else if (Composing)
            {
                string p = Predictor.Preview();
                if (!string.IsNullOrEmpty(p))
                    Send(Cased(p));
                Predictor.Clear();
                Highlight = 0;
                if (CapsState == Caps.Shift)
                    CapsState = Caps.Off;
            }
            Out.Add(new Output { Key = combo });
            autoSpaced = false;
            tail.Clear();
            tailFromStart = false;
        }

        /// Punct commits the word before its popup opens (spec), so the bar clears while a mark is chosen.
        public void CommitWord() => CommitComposing();

        /// The keyboard closed or its layout is being edited: the word and Spell mode go, nothing is typed.
        public void Discard()
        {
            Predictor.Clear();
            spelled.Clear();
            Spelling = false;
            Highlight = 0;
        }

        // Before punctuation or a symbol: the highlighted word with its auto-space (prose), or nothing if nothing
        // matches.
        void CommitComposing()
        {
            if (Spelling)
            {
                if (spelled.Length > 0)
                    CommitSpelled(Prose ? " " : "");
            }
            else if (Composing && !PickHighlighted())
                Predictor.Clear();
        }

        // The spelled word, which joins the personal lexicon (spec test 13).
        void CommitSpelled(string after)
        {
            string word = spelled.ToString();
            spelled.Clear();
            Commit(word, after);
        }

        void Commit(string word, string after)
        {
            Send(Cased(word) + after);
            autoSpaced = after == " " && Prose;
            Predictor.Learn(word);
            Predictor.Clear();
            Highlight = 0;
            if (CapsState == Caps.Shift)
                CapsState = Caps.Off;
        }

        /// A word as committing it now would type it: Caps, the sentence's start, and I.
        public string Cased(string word)
        {
            if (word.Length == 0)
                return word;
            if (CapsState == Caps.Lock)
                return word.ToUpperInvariant();
            bool first = CapsState == Caps.Shift || (Prose && AutoCapitalize && SentenceStart())
                // The word i, and its contractions, are always I.
                || word == "i" || word.StartsWith("i'");
            return first ? char.ToUpperInvariant(word[0]) + word.Substring(1) : word;
        }

        bool SentenceStart()
        {
            if (tail.Length == 0)
                return tailFromStart && !tailCut;
            int n = tail.Length;
            return n >= 2 && tail[n - 1] == ' ' && ".?!".IndexOf(tail[n - 2]) >= 0;
        }

        bool EndsWithWord() => tail.Length >= 2 && tail[tail.Length - 1] == ' ' && char.IsLetter(tail[tail.Length - 2]);

        void Send(string text)
        {
            Out.Add(new Output { Text = text });
            tail.Append(text);
            if (tail.Length > TailMax)
            {
                tail.Remove(0, tail.Length - TailMax);
                tailCut = true;
            }
        }

        void Key(string combo)
        {
            Out.Add(new Output { Key = combo });
            autoSpaced = false;
            if (combo != "BackSpace")
                return;
            if (tail.Length > 0)
                tail.Length--;
            else
                tailFromStart = false; // deleting text from before the field started, which it never saw
        }
    }
}
