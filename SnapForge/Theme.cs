using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace SnapForge
{
    /// <summary>Dark / light / follow-Windows theming. All UI colours are DynamicResource brushes swapped here.</summary>
    public static class ThemeManager
    {
        public const int Dark = 0, Light = 1, System = 2;

        static readonly Dictionary<string, string> DarkPalette = new Dictionary<string, string>
        {
            ["Bg"] = "#1E2126", ["Panel"] = "#272B31", ["Panel2"] = "#30353C", ["Line"] = "#3A4048",
            ["Fg"] = "#E8EAED", ["FgDim"] = "#9AA0A6", ["Accent"] = "#3B82F6", ["Danger"] = "#E5484D",
            ["Stage"] = "#15171B", ["Rail"] = "#1E2023", ["RailHover"] = "#2A2D31", ["RailSelected"] = "#35383D",
            ["Hover"] = "#3A4048", ["Pressed"] = "#475059", ["ComboBg"] = "#33363B", ["ComboBorder"] = "#46494F",
            ["ComboBorderHover"] = "#6D7178", ["ComboPopup"] = "#2B2E33", ["SwitchOff"] = "#4A4D52",
            ["SwitchKnob"] = "#D5D7DB", ["Muted"] = "#C9CCD1", ["Blue"] = "#2F7FE0",
        };

        static readonly Dictionary<string, string> LightPalette = new Dictionary<string, string>
        {
            ["Bg"] = "#F3F4F6", ["Panel"] = "#FFFFFF", ["Panel2"] = "#E9EBEF", ["Line"] = "#D5D8DE",
            ["Fg"] = "#1F2328", ["FgDim"] = "#5F6670", ["Accent"] = "#2F6FDB", ["Danger"] = "#D93B40",
            ["Stage"] = "#E3E5E9", ["Rail"] = "#EEF0F3", ["RailHover"] = "#E2E5EA", ["RailSelected"] = "#FFFFFF",
            ["Hover"] = "#E4E7EC", ["Pressed"] = "#D3D7DE", ["ComboBg"] = "#FFFFFF", ["ComboBorder"] = "#C4C8CF",
            ["ComboBorderHover"] = "#8D939C", ["ComboPopup"] = "#FFFFFF", ["SwitchOff"] = "#C3C7CE",
            ["SwitchKnob"] = "#FFFFFF", ["Muted"] = "#3C424A", ["Blue"] = "#2F7FE0",
        };

        public static bool IsDark { get; private set; } = true;
        static bool _hooked;

        public static void Apply(int theme)
        {
            IsDark = theme == Light ? false : theme == Dark || WindowsUsesDarkApps();
            var res = Application.Current.Resources;
            foreach (var kv in IsDark ? DarkPalette : LightPalette)
            {
                var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(kv.Value));
                b.Freeze();
                res[kv.Key] = b;
            }
            foreach (Window w in Application.Current.Windows) ApplyTitleBar(w);

            if (!_hooked)
            {
                _hooked = true;
                // Title bars of windows opened later.
                EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, e) => ApplyTitleBar((Window)s)));
                SystemEvents.UserPreferenceChanged += (s, e) =>
                {
                    if (Settings.Current.Theme == System)
                        Application.Current.Dispatcher.BeginInvoke(new Action(() => Apply(System)));
                };
            }
        }

        public static bool WindowsUsesDarkApps()
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return k?.GetValue("AppsUseLightTheme") is int v ? v == 0 : true;
            }
            catch { return true; }
        }

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        /// <summary>Dark or light caption bar for windows that use the standard Windows frame.</summary>
        public static void ApplyTitleBar(Window w)
        {
            var h = new WindowInteropHelper(w).Handle;
            if (h == IntPtr.Zero) return;
            int dark = IsDark ? 1 : 0;
            DwmSetWindowAttribute(h, 20, ref dark, 4); // DWMWA_USE_IMMERSIVE_DARK_MODE
        }
    }

    /// <summary>"Run SnapForge when Windows starts" via the per-user Run key.</summary>
    public static class StartupManager
    {
        public static string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public const string ValueName = "SnapForge";

        static string Command => $"\"{Environment.ProcessPath}\" --tray";

        public static bool IsEnabled
        {
            get
            {
                using var k = Registry.CurrentUser.OpenSubKey(RunKeyPath);
                return k?.GetValue(ValueName) is string s && s.Length > 0;
            }
        }

        public static void Set(bool enable)
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKeyPath, true);
            if (enable) k.SetValue(ValueName, Command);
            else if (k.GetValue(ValueName) != null) k.DeleteValue(ValueName, false);
        }

        /// <summary>Keeps the registered path current if the app was moved or rebuilt elsewhere.</summary>
        public static void RefreshPathIfEnabled()
        {
            try { if (IsEnabled) Set(true); } catch { }
        }
    }
}
