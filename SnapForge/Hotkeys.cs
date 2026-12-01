using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;

namespace SnapForge
{
    public sealed class HotkeySpec
    {
        public int Mods { get; set; }          // MOD_ALT=1, MOD_CONTROL=2, MOD_SHIFT=4, MOD_WIN=8
        public string Key { get; set; } = "None";
        public HotkeySpec Copy() => new HotkeySpec { Mods = Mods, Key = Key };
    }

    public static class Hotkeys
    {
        public const int Alt = 1, Ctrl = 2, Shift = 4, Win = 8;

        public sealed record HotkeyAction(string Id, string Name, int DefaultMods, Key DefaultKey);

        public static readonly HotkeyAction[] All =
        {
            new("capture", "Capture (uses the selected tab)", 0, Key.Snapshot),
            new("full", "Full screen capture", Ctrl | Shift, Key.Snapshot),
            new("scroll", "Scrolling capture", Ctrl | Alt, Key.Snapshot),
            new("record", "Video recording start / stop", Shift, Key.Snapshot),
            new("pause", "Video recording pause / resume", Shift, Key.F9),
            new("window", "Show / hide the capture window", Ctrl | Shift, Key.X),
            new("repeat", "Repeat last capture (same area, no selection)", Ctrl | Shift | Alt, Key.Snapshot),
        };

        public static readonly Key[] Choices = BuildChoices();

        static Key[] BuildChoices()
        {
            var list = new List<Key> { Key.None, Key.Snapshot };
            for (var k = Key.F1; k <= Key.F12; k++) list.Add(k);
            for (var k = Key.A; k <= Key.Z; k++) list.Add(k);
            for (var k = Key.D0; k <= Key.D9; k++) list.Add(k);
            list.AddRange(new[] { Key.Pause, Key.Scroll, Key.Insert, Key.Delete, Key.Home, Key.End, Key.PageUp, Key.PageDown });
            return list.ToArray();
        }

        public static HotkeySpec Default(string id)
        {
            var a = All.First(x => x.Id == id);
            return new HotkeySpec { Mods = a.DefaultMods, Key = a.DefaultKey.ToString() };
        }

        public static HotkeySpec Get(string id) =>
            Settings.Current.Hotkeys != null && Settings.Current.Hotkeys.TryGetValue(id, out var s) && s != null ? s : Default(id);

        public static Key ParseKey(string name) => Enum.TryParse<Key>(name, out var k) ? k : Key.None;

        public static string KeyName(Key k)
        {
            if (k == Key.Snapshot) return "Print Screen";
            if (k >= Key.D0 && k <= Key.D9) return ((int)(k - Key.D0)).ToString();
            if (k == Key.PageUp) return "Page Up";
            if (k == Key.PageDown) return "Page Down";
            if (k == Key.Scroll) return "Scroll Lock";
            if (k == Key.None) return "None";
            return k.ToString();
        }

        public static string Label(HotkeySpec s)
        {
            var key = ParseKey(s.Key);
            if (key == Key.None) return "None";
            var parts = new List<string>();
            if ((s.Mods & Ctrl) != 0) parts.Add("Ctrl");
            if ((s.Mods & Shift) != 0) parts.Add("Shift");
            if ((s.Mods & Alt) != 0) parts.Add("Alt");
            if ((s.Mods & Win) != 0) parts.Add("Win");
            parts.Add(KeyName(key));
            return string.Join("+", parts);
        }

        public static string Label(string id) => Label(Get(id));
    }
}
