using System;
using Windows.Storage;

namespace LumINE.Services.Vyline
{
    /// <summary>
    /// LINE device identity (IOSIPAD by default, or DESKTOPWIN).
    /// X-Line-Application uses TAB (0x09) separators.
    /// </summary>
    public static class DesktopIdentity
    {
        private const string ModeSettingKey = "DeviceMode";
        public const string ModeIpad = "IOSIPAD";
        public const string ModeDesktopWin = "DESKTOPWIN";

        private static bool _loaded;
        private static bool _isIpad = true;

        private static void EnsureLoaded()
        {
            if (_loaded) return;
            try
            {
                object saved;
                if (ApplicationData.Current.LocalSettings.Values.TryGetValue(ModeSettingKey, out saved) && saved is string mode)
                    _isIpad = !string.Equals(mode, ModeDesktopWin, StringComparison.OrdinalIgnoreCase);
                else
                    _isIpad = true;
            }
            catch
            {
                _isIpad = true;
            }
            _loaded = true;
        }

        public static bool IsIpad
        {
            get { EnsureLoaded(); return _isIpad; }
        }

        public static void SetMode(bool isIpad)
        {
            _isIpad = isIpad;
            _loaded = true;
            try
            {
                ApplicationData.Current.LocalSettings.Values[ModeSettingKey] = isIpad ? ModeIpad : ModeDesktopWin;
            }
            catch { }
        }

        public static string Device { get { return IsIpad ? "IOSIPAD" : "DESKTOPWIN"; } }
        public static string AppVersion { get { return IsIpad ? "26.7.2" : "9.7.0.3556"; } }
        public static string SystemName { get { return IsIpad ? "iOS" : "WINDOWS"; } }
        public static string SystemVersion { get { return IsIpad ? "18.0" : "10.0.0-NT-x64"; } }
        public static string LoginSystemName { get { return IsIpad ? "iPad" : "WindowsPC"; } }
        public static string LoginModelName { get { return IsIpad ? "iPad" : "WindowsPC"; } }
        public static bool UseLoginZ { get { return IsIpad; } }

        /// <summary>x-line-application: DEVICE\t{ver}\tSYSTEM\t{os-ver}</summary>
        public static string ApplicationHeader
        {
            get { return Device + "\t" + AppVersion + "\t" + SystemName + "\t" + SystemVersion; }
        }

        /// <summary>User-Agent: Line/{ver} (IOSIPAD) or DESKTOP:WINDOWS:{os-nt}({ver})</summary>
        public static string UserAgent
        {
            get
            {
                return IsIpad
                    ? ("Line/" + AppVersion)
                    : ("DESKTOP:" + SystemName + ":" + SystemVersion + "(" + AppVersion + ")");
            }
        }

        public const string Endpoint = "legy-jp.line-apps.com";
        public const string Lal = "ja_JP";
        public const string Lpv = "1";
        public const string Lap = "5";
    }
}
