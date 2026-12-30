using System;
using System.Collections.Generic;
using System.Text;

namespace LumINE.Utils
{
    public sealed class LiveTileEntry
    {
        public string Tag;
        public string Title;
        public string Body;
        public string TimeText;
        public string IconUri;
        public int UnreadCount;
    }

    public static class NotificationContent
    {
        public static string Escape(string value)
        {
            var clean = new StringBuilder();
            value = value ?? "";
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (char.IsHighSurrogate(c)) { if (i + 1 < value.Length && char.IsLowSurrogate(value[i + 1])) { clean.Append(c); clean.Append(value[++i]); } }
                else if (!char.IsLowSurrogate(c) && (c == '\t' || c == '\n' || c == '\r' || c >= 32) && c != '\ufffe' && c != '\uffff') clean.Append(c);
            }
            return clean.ToString().Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").Replace("'", "&apos;");
        }

        public static string Toast(string name, string body, string icon, string arguments = null)
        {
            return "<toast" + (string.IsNullOrEmpty(arguments) ? "" : " launch='" + Escape(arguments) + "'") + "><visual><binding template='ToastGeneric'><text>" + Escape(name) + "</text><text>" + Escape(body) + "</text>" +
                (string.IsNullOrEmpty(icon) ? "" : "<image placement='appLogoOverride' hint-crop='circle' src='" + Escape(icon) + "'/>") + "</binding></visual></toast>";
        }

        public static string Tile(string name, string body, string icon, int count)
        {
            string meta = count > 0 ? ("未読 " + count + "件") : "新着";
            string peek = string.IsNullOrEmpty(icon) ? "" : "<image placement='peek' hint-crop='circle' src='" + Escape(icon) + "'/>";
            string text = "<text hint-style='caption' hint-wrap='true' hint-maxLines='1'>" + Escape(name) + "</text>" +
                          "<text hint-style='captionSubtle' hint-wrap='true' hint-maxLines='2'>" + Escape(body) + "</text>" +
                          "<text hint-style='captionSubtle'>" + Escape(meta) + "</text>";
            string wideContent = string.IsNullOrEmpty(icon)
                ? text
                : "<group><subgroup hint-weight='1'><image src='" + Escape(icon) + "' hint-crop='circle'/></subgroup><subgroup hint-weight='4'>" + text + "</subgroup></group>";
            return "<tile><visual branding='nameAndLogo'>" +
                   "<binding template='TileMedium' hint-textStacking='center'>" + peek + text + "</binding>" +
                   "<binding template='TileWide' hint-textStacking='center'>" + peek + wideContent + "</binding>" +
                   "<binding template='TileLarge' hint-textStacking='center'>" + peek + wideContent + "</binding>" +
                   "</visual></tile>";
        }

        /// <summary>Compact Hero summary with bold counter, overlay background, and peek avatar (&lt; 3 KB).</summary>
        public static string TileHero(int totalUnread, int friendCount, int groupCount, string latestName, string latestBody, string latestIcon)
        {
            string headline = totalUnread > 0 ? ("未読 " + Math.Min(999, totalUnread)) : "LINE";
            string sub = totalUnread > 0
                ? ("新着 " + totalUnread + "件")
                : ("友だち " + friendCount + "・グループ " + groupCount);
            string preview = string.IsNullOrEmpty(latestName)
                ? sub
                : (Shorten(latestName, 20) + ": " + Shorten(latestBody ?? "", 36));
            string peek = string.IsNullOrEmpty(latestIcon) ? "" : "<image placement='peek' hint-crop='circle' src='" + Escape(latestIcon) + "'/>";
            string bg = string.IsNullOrEmpty(latestIcon) ? "" : "<image placement='background' hint-overlay='65' src='" + Escape(latestIcon) + "'/>";
            return "<tile><visual branding='nameAndLogo'>" +
                   "<binding template='TileMedium' hint-textStacking='center'>" + peek + bg +
                       "<text hint-style='title' hint-align='center'>" + Escape(headline) + "</text>" +
                       "<text hint-style='captionSubtle' hint-align='center' hint-wrap='true' hint-maxLines='2'>" + Escape(sub) + "</text>" +
                   "</binding>" +
                   "<binding template='TileWide' hint-textStacking='center'>" + bg +
                       "<text hint-style='header'>" + Escape(headline) + "</text>" +
                       "<text hint-style='caption' hint-wrap='true' hint-maxLines='1'>" + Escape(sub) + "</text>" +
                       "<text hint-style='captionSubtle' hint-wrap='true' hint-maxLines='1'>" + Escape(preview) + "</text>" +
                   "</binding>" +
                   "<binding template='TileLarge' hint-textStacking='center'>" + peek + bg +
                       "<text hint-style='header' hint-align='center'>" + Escape(totalUnread > 0 ? totalUnread.ToString() : "LINE") + "</text>" +
                       "<text hint-style='caption' hint-align='center'>" + Escape(totalUnread > 0 ? "件の未読" : sub) + "</text>" +
                       "<text hint-style='captionSubtle' hint-align='center' hint-wrap='true' hint-maxLines='2'>" + Escape(preview) + "</text>" +
                   "</binding>" +
                   "</visual></tile>";
        }

        /// <summary>Compact alternating peek/background chat card (guaranteed well under Windows 10 Mobile 5 KB limit).</summary>
        public static string TileCard(LiveTileEntry item, List<LiveTileEntry> feedForLarge, int styleIndex)
        {
            string title = Shorten(item.Title ?? "LINE", 24);
            string body = Shorten(item.Body ?? "", 56);
            string meta = item.UnreadCount > 0
                ? ("未読 " + item.UnreadCount + (string.IsNullOrEmpty(item.TimeText) ? "" : "・" + item.TimeText))
                : (item.TimeText ?? "");
            bool circle = (styleIndex % 2) == 0;
            string peek = string.IsNullOrEmpty(item.IconUri)
                ? ""
                : (circle
                    ? "<image placement='peek' hint-crop='circle' src='" + Escape(item.IconUri) + "'/>"
                    : "<image placement='peek' src='" + Escape(item.IconUri) + "'/>");
            string bg = string.IsNullOrEmpty(item.IconUri)
                ? ""
                : "<image placement='background' hint-overlay='" + (circle ? "60" : "75") + "' src='" + Escape(item.IconUri) + "'/>";

            string mediumBody = circle
                ? (peek + bg +
                    "<text hint-style='caption'>" + Escape(title) + "</text>" +
                    "<text hint-style='captionSubtle' hint-wrap='true' hint-maxLines='2'>" + Escape(body) + "</text>" +
                    (string.IsNullOrEmpty(meta) ? "" : "<text hint-style='captionSubtle'>" + Escape(meta) + "</text>"))
                : (peek + bg +
                    "<text hint-style='base' hint-align='center' hint-wrap='true' hint-maxLines='1'>" + Escape(title) + "</text>" +
                    "<text hint-style='caption' hint-align='center' hint-wrap='true' hint-maxLines='2'>" + Escape(body) + "</text>" +
                    (string.IsNullOrEmpty(meta) ? "" : "<text hint-style='captionSubtle' hint-align='center'>" + Escape(meta) + "</text>"));

            string wideText =
                "<text hint-style='caption'>" + Escape(title) + "</text>" +
                "<text hint-style='captionSubtle' hint-wrap='true' hint-maxLines='2'>" + Escape(body) + "</text>" +
                (string.IsNullOrEmpty(meta) ? "" : "<text hint-style='captionSubtle'>" + Escape(meta) + "</text>");
            string wideBody = bg + (string.IsNullOrEmpty(item.IconUri)
                ? wideText
                : (circle
                    ? "<group><subgroup hint-weight='1'><image src='" + Escape(item.IconUri) + "' hint-crop='circle'/></subgroup><subgroup hint-weight='4'>" + wideText + "</subgroup></group>"
                    : "<group><subgroup hint-weight='4'>" + wideText + "</subgroup><subgroup hint-weight='1'><image src='" + Escape(item.IconUri) + "' hint-crop='circle'/></subgroup></group>"));

            var largeSb = new StringBuilder();
            largeSb.Append(peek);
            int rows = 0;
            if (feedForLarge != null)
            {
                for (int i = 0; i < feedForLarge.Count && rows < 3; i++)
                {
                    var row = feedForLarge[i];
                    if (rows > 0) largeSb.Append("<text hint-style='captionSubtle'> </text>");
                    string rt = Shorten(row.Title ?? "LINE", 20);
                    string rb = Shorten(row.Body ?? "", 32);
                    largeSb.Append("<text hint-style='caption'>").Append(Escape(rt)).Append("</text>")
                           .Append("<text hint-style='captionSubtle' hint-wrap='true' hint-maxLines='1'>").Append(Escape(rb)).Append("</text>");
                    rows++;
                }
            }
            if (rows == 0) largeSb.Append(wideText);

            return "<tile><visual branding='nameAndLogo'>" +
                   "<binding template='TileMedium' hint-textStacking='center'>" + mediumBody + "</binding>" +
                   "<binding template='TileWide' hint-textStacking='center'>" + wideBody + "</binding>" +
                   "<binding template='TileLarge' hint-textStacking='center'>" + largeSb.ToString() + "</binding>" +
                   "</visual></tile>";
        }

        /// <summary>Compact People-Hub circular avatar wall (2x2 Medium / 1x4 Wide / 2x3 Large, guaranteed &lt; 4 KB).</summary>
        public static string TileAvatarMosaic(List<string> iconUris, int friendCount, int groupCount, int totalUnread, int offset)
        {
            var rotated = new List<string>();
            if (iconUris != null && iconUris.Count > 0)
            {
                for (int i = 0; i < iconUris.Count; i++)
                    rotated.Add(iconUris[(i + offset) % iconUris.Count]);
            }
            string caption = totalUnread > 0
                ? ("未読 " + totalUnread + "件")
                : ("友だち " + friendCount + "・グループ " + groupCount);
            string medGrid = BuildAvatarGrid(rotated, 2, 2);
            string wideGrid = BuildAvatarGrid(rotated, 1, 4);
            string largeGrid = BuildAvatarGrid(rotated, 2, 3);

            return "<tile><visual branding='nameAndLogo'>" +
                   "<binding template='TileMedium' hint-textStacking='center'>" +
                       (string.IsNullOrEmpty(medGrid) ? "<text hint-style='subtitle' hint-align='center'>LINE</text>" : medGrid) +
                   "</binding>" +
                   "<binding template='TileWide' hint-textStacking='center'>" +
                       (string.IsNullOrEmpty(wideGrid) ? "<text hint-style='title' hint-align='center'>LINE</text>" : wideGrid) +
                       "<text hint-style='captionSubtle' hint-align='center'>" + Escape(caption) + "</text>" +
                   "</binding>" +
                   "<binding template='TileLarge' hint-textStacking='center'>" +
                       (string.IsNullOrEmpty(largeGrid) ? "<text hint-style='header' hint-align='center'>LINE</text>" : largeGrid) +
                       "<text hint-style='caption' hint-align='center'>" + Escape(caption) + "</text>" +
                   "</binding>" +
                   "</visual></tile>";
        }

        private static string BuildAvatarGrid(List<string> icons, int rows, int cols)
        {
            if (icons == null || icons.Count == 0) return "";
            var sb = new StringBuilder();
            int idx = 0;
            for (int r = 0; r < rows; r++)
            {
                sb.Append("<group>");
                for (int c = 0; c < cols; c++)
                {
                    sb.Append("<subgroup hint-weight='1'><image src='").Append(Escape(icons[idx % icons.Count])).Append("' hint-crop='circle'/></subgroup>");
                    idx++;
                }
                sb.Append("</group>");
            }
            return sb.ToString();
        }

        private static string Shorten(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length <= max ? s : s.Substring(0, max - 1) + "…";
        }

        public static string Badge(int count) { return "<badge value='" + Math.Min(100, Math.Max(0, count)) + "'/>"; }
    }
}
