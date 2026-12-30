using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;
using LumINE.Models;
using LumINE.Utils;

namespace LumINE.Services.Vyline
{
    /// <summary>
    /// Keeps the Start screen Live Tile lively with compact (&lt;5 KB) animated XML cards:
    /// 1) Populates all 5 OS notification queue slots (fallback when suspended).
    /// 2) Runs a lightweight 3.5s rotation timer while the app process is alive
    ///    (including ExtendedExecution) to cycle through up to 12 chats/friends &amp; avatar mosaics.
    /// </summary>
    public static class LiveTileUpdater
    {
        private const int TickerIntervalMs = 3500;
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
        private static readonly object StateLock = new object();
        private static List<string> _deckXml = new List<string>();
        private static int _deckIndex;
        private static Timer _ticker;

        public static async Task RefreshFromChatsAsync(LineSession session, IEnumerable<ChatSummary> allChats, int friendCount, int groupCount)
        {
            if (session == null || allChats == null) return;
            if (!await Gate.WaitAsync(0).ConfigureAwait(false)) return;
            try
            {
                var list = allChats.Where(c => c != null).ToList();
                int totalUnread = list.Sum(c => Math.Max(0, c.UnreadCount));
                bool hideBody = AppSettings.HideMessageContent;

                var chosen = list
                    .OrderByDescending(c => c.UnreadCount > 0 ? 2 : (c.LastMessage != null ? 1 : 0))
                    .ThenByDescending(c => c.LastActivityTime)
                    .ThenByDescending(c => !string.IsNullOrEmpty(c.PicturePath) ? 1 : 0)
                    .Take(10)
                    .ToList();

                var avatarCandidates = list
                    .Where(c => !string.IsNullOrEmpty(c.PicturePath))
                    .OrderByDescending(c => c.UnreadCount > 0 ? 2 : (c.LastMessage != null ? 1 : 0))
                    .ThenByDescending(c => c.LastActivityTime)
                    .Select(c => c.PicturePath)
                    .Distinct(StringComparer.Ordinal)
                    .Take(10)
                    .ToList();

                var avatarUriCache = new Dictionary<string, string>(StringComparer.Ordinal);
                var mosaicUris = new List<string>();
                foreach (var pic in avatarCandidates)
                {
                    try
                    {
                        string uri = await AvatarCache.GetNotificationUriAsync(session.AccountId, pic).ConfigureAwait(false);
                        if (!string.IsNullOrEmpty(uri))
                        {
                            avatarUriCache[pic] = uri;
                            mosaicUris.Add(uri);
                        }
                    }
                    catch { }
                }

                var entries = new List<LiveTileEntry>();
                for (int i = 0; i < chosen.Count; i++)
                {
                    var chat = chosen[i];
                    string iconUri = null;
                    if (!string.IsNullOrEmpty(chat.PicturePath))
                        avatarUriCache.TryGetValue(chat.PicturePath, out iconUri);
                    string body = hideBody ? "メッセージ" : (chat.LastMessagePreview ?? "");
                    if (string.IsNullOrWhiteSpace(body))
                        body = chat.UnreadCount > 0 ? "新着メッセージ" : (chat.IsFriend ? "友だち" : "グループ");
                    entries.Add(new LiveTileEntry
                    {
                        Tag = "slot" + (i + 1),
                        Title = string.IsNullOrWhiteSpace(chat.Name) ? "LINE" : chat.Name,
                        Body = body,
                        TimeText = chat.LastMessageTimeLabel ?? "",
                        IconUri = iconUri,
                        UnreadCount = Math.Max(0, chat.UnreadCount)
                    });
                }

                var deck = new List<string>();
                var first = entries.Count > 0 ? entries[0] : null;
                string heroIcon = first != null && !string.IsNullOrEmpty(first.IconUri)
                    ? first.IconUri
                    : (mosaicUris.Count > 0 ? mosaicUris[0] : null);
                deck.Add(NotificationContent.TileHero(
                    totalUnread, friendCount, groupCount,
                    first == null ? null : first.Title,
                    first == null ? null : first.Body,
                    heroIcon));

                for (int i = 0; i < entries.Count; i++)
                {
                    var entry = entries[i];
                    var feed = new List<LiveTileEntry> { entry };
                    for (int k = 1; k < entries.Count && feed.Count < 3; k++)
                        feed.Add(entries[(i + k) % entries.Count]);
                    deck.Add(NotificationContent.TileCard(entry, feed, i));
                    if (mosaicUris.Count >= 2 && (i == 1 || i == 4 || i == 7))
                        deck.Add(NotificationContent.TileAvatarMosaic(mosaicUris, friendCount, groupCount, totalUnread, i));
                }

                if (mosaicUris.Count > 0)
                    deck.Add(NotificationContent.TileAvatarMosaic(mosaicUris, friendCount, groupCount, totalUnread, 0));

                // Publish first 5 distinct slides into the OS queue (per-slot try/catch so one failure never blocks others)
                var tile = TileUpdateManager.CreateTileUpdaterForApplication();
                tile.EnableNotificationQueue(true);
                int slotCount = Math.Min(5, deck.Count);
                for (int s = 0; s < slotCount; s++)
                    TryPush(tile, deck[s], "slot" + (s + 1));

                lock (StateLock)
                {
                    _deckXml = deck;
                    _deckIndex = 0;
                    if (_ticker == null && deck.Count > 1)
                        _ticker = new Timer(OnTick, null, TickerIntervalMs, TickerIntervalMs);
                }

                var badge = BadgeUpdateManager.CreateBadgeUpdaterForApplication();
                if (totalUnread == 0) badge.Clear();
                else badge.Update(new BadgeNotification(LoadXml(NotificationContent.Badge(totalUnread))));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[LiveTile] refresh failed: " + ex.Message);
            }
            finally
            {
                Gate.Release();
            }
        }

        private static void OnTick(object state)
        {
            string xml;
            int slot;
            lock (StateLock)
            {
                if (_deckXml == null || _deckXml.Count == 0) return;
                _deckIndex = (_deckIndex + 1) % _deckXml.Count;
                xml = _deckXml[_deckIndex];
                // Rotating tags triggers immediate OS slide-in transition on the Start screen
                slot = (_deckIndex % 5) + 1;
            }
            try
            {
                var tile = TileUpdateManager.CreateTileUpdaterForApplication();
                TryPush(tile, xml, "live" + slot);
            }
            catch { }
        }

        private static void TryPush(TileUpdater tile, string xml, string tag)
        {
            if (tile == null || string.IsNullOrEmpty(xml)) return;
            try
            {
                // Keep safely below Windows 10 Mobile's 5 KB tile notification cap
                if (System.Text.Encoding.UTF8.GetByteCount(xml) > 4950) return;
                tile.Update(new TileNotification(LoadXml(xml)) { Tag = tag });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[LiveTile] push " + tag + " failed: " + ex.Message);
            }
        }

        private static XmlDocument LoadXml(string xml)
        {
            var doc = new XmlDocument();
            doc.LoadXml(xml);
            return doc;
        }
    }
}
