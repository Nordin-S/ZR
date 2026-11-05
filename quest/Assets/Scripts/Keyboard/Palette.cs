using System.Collections.Generic;

namespace Zr.Keyboard
{
    /// What the user's own keys can hold (the user's, 2026-11-05: keys of their own, placed like function keys):
    /// any ASCII symbol, typed as it is, or a command, a key combo in host/src/keymap.rs's names. A token is one
    /// or the other by its length: symbols are one character, commands are names.
    public static class Palette
    {
        public const string Symbols = "!\"#$%&'()*+,-./:;<=>?@[\\]^_`{|}~";

        /// Terminals first: completion, history, the cursor, and the ctrl keys a shell reads.
        public static readonly (string Combo, string Label)[] Commands =
        {
            ("tab", "Tab"), ("shift+tab", "S-Tab"), ("left", "←"), ("down", "↓"), ("up", "↑"), ("right", "→"),
            ("home", "Home"), ("end", "End"), ("pageup", "PgUp"), ("pagedown", "PgDn"), ("delete", "Del"),
            ("ctrl+c", "^C"), ("ctrl+d", "^D"), ("ctrl+z", "^Z"), ("ctrl+r", "^R"), ("ctrl+l", "^L"),
            ("ctrl+a", "^A"), ("ctrl+e", "^E"), ("ctrl+w", "^W"), ("ctrl+u", "^U"), ("ctrl+k", "^K"),
        };

        /// Every token, in the palette's order: symbols, then commands.
        public static IEnumerable<string> Tokens()
        {
            foreach (char c in Symbols)
                yield return c.ToString();
            foreach (var c in Commands)
                yield return c.Combo;
        }

        public static bool IsCommand(string token) => token.Length > 1;

        public static bool IsToken(string token)
        {
            if (string.IsNullOrEmpty(token))
                return false;
            if (token.Length == 1)
                return Symbols.IndexOf(token[0]) >= 0;
            foreach (var c in Commands)
                if (c.Combo == token)
                    return true;
            return false;
        }

        public static string Label(string token)
        {
            if (token.Length == 1)
                return token;
            foreach (var c in Commands)
                if (c.Combo == token)
                    return c.Label;
            return token;
        }
    }
}
