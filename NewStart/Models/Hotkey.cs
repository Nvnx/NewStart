using System.Windows.Input;

namespace NewStart.Models
{
    /// <summary>
    /// One key combination, stored in settings as text ("Ctrl+Shift+Space") so the file stays
    /// readable and hand-editable.
    /// </summary>
    public readonly record struct Hotkey(ModifierKeys Modifiers, Key Key)
    {
        public static readonly Hotkey None = new(ModifierKeys.None, Key.None);

        public bool IsSet => Key != Key.None;

        /// <summary>
        /// A global hotkey with no modifier would swallow that key everywhere, in every app, so
        /// the settings screen refuses to register one.
        /// </summary>
        public bool IsUsable => IsSet && Modifiers != ModifierKeys.None;

        public override string ToString()
        {
            if (!IsSet) return string.Empty;

            var parts = new List<string>(4);

            if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
            if (Modifiers.HasFlag(ModifierKeys.Alt))     parts.Add("Alt");
            if (Modifiers.HasFlag(ModifierKeys.Shift))   parts.Add("Shift");
            if (Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");

            parts.Add(Key.ToString());

            return string.Join("+", parts);
        }

        public static Hotkey Parse(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return None;

            var modifiers = ModifierKeys.None;
            var key       = Key.None;

            foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries))
            {
                var part = raw.Trim();

                switch (part.ToLowerInvariant())
                {
                    case "ctrl" or "control": modifiers |= ModifierKeys.Control; continue;
                    case "alt":               modifiers |= ModifierKeys.Alt;     continue;
                    case "shift":             modifiers |= ModifierKeys.Shift;   continue;
                    case "win" or "windows":  modifiers |= ModifierKeys.Windows; continue;
                }

                if (Enum.TryParse<Key>(part, ignoreCase: true, out var parsed)) key = parsed;
            }

            return new Hotkey(modifiers, key);
        }

        /// <summary>True for the modifier keys themselves, which are never the combination's key.</summary>
        public static bool IsModifier(Key key) => key is
            Key.LeftCtrl  or Key.RightCtrl  or
            Key.LeftAlt   or Key.RightAlt   or
            Key.LeftShift or Key.RightShift or
            Key.LWin      or Key.RWin       or
            Key.System;
    }
}
