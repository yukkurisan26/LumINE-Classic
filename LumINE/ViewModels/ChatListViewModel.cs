using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Linq;
using System.Collections.Generic;
using LumINE.Models;
using LumINE.Services.Vyline;

namespace LumINE.ViewModels
{
    public class ChatListViewModel : BaseViewModel
    {
        public ObservableCollection<ChatSummary> FriendChats { get; } = new ObservableCollection<ChatSummary>();
        public ObservableCollection<ChatSummary> TalkChats { get; } = new ObservableCollection<ChatSummary>();
        public ObservableCollection<ChatSummary> GroupChats { get; } = new ObservableCollection<ChatSummary>();
        public ObservableCollection<ChatSummary> Chats { get { return _tabIndex == 0 ? FriendChats : (_tabIndex == 1 ? TalkChats : GroupChats); } }
        private string _searchQuery = "";
        public string SearchQuery { get { return _searchQuery; } set { _searchQuery = value ?? ""; OnPropertyChanged("SearchQuery"); RefreshVisibleChats(); } }
        public string SearchSummary { get { return "友だち " + FriendChats.Count + "件・トーク " + TalkChats.Count + "件・グループ " + GroupChats.Count + "件"; } }
        private readonly System.Collections.Generic.List<ChatSummary> _friends = new System.Collections.Generic.List<ChatSummary>();
        private readonly System.Collections.Generic.List<ChatSummary> _groups = new System.Collections.Generic.List<ChatSummary>();
        private int _tabIndex = 0;
        private string _statusMessage;
        private int _loadGeneration;
        public event Action LatestMessagesUpdated;

        public int TabIndex { get { return _tabIndex; } }
        public bool ShowFriends { get { return _tabIndex == 0; } }

        public string StatusMessage
        {
            get { return _statusMessage; }
            set { _statusMessage = value; OnPropertyChanged("StatusMessage"); }
        }

        /// <summary>Must be called on the UI thread.</summary>
        public Task LoadChatsAsync() { return RunBusyAsync(LoadChatsCoreAsync); }

        private async Task LoadChatsCoreAsync()
        {
            var session = SessionManager.Current;
            if (session == null)
            {
                StatusMessage = "ログインセッションがありません。アプリを再起動してログインしてください。";
                return;
            }
            try
            {
                int generation = ++_loadGeneration;
                int foreground = LumINE.Utils.ForegroundUi.Generation;
                await session.Store.LoadChatActivityAsync();
                // vyline: local-first then refresh (refresh=true races 3s, falls back local)
                var chats = await session.Line.FetchChatsAsync(false, true);
                if (generation != _loadGeneration || !LumINE.Utils.ForegroundUi.IsCurrent(foreground)) return;
                var existing = _friends.Concat(_groups).ToDictionary(item => item.ChatMid, StringComparer.Ordinal);
                _friends.Clear();
                _groups.Clear();
                foreach (var chat in chats)
                {
                    ChatSummary summary;
                    if (!existing.TryGetValue(chat.ChatMid, out summary)) summary = new ChatSummary();
                    summary.ChatMid = chat.ChatMid; summary.ChatType = chat.ChatType;
                    summary.Name = string.IsNullOrEmpty(chat.ChatName) ? chat.ChatMid : chat.ChatName;
                    summary.PicturePath = chat.PicturePath;
                    summary.LastMessage = session.Store.GetLastMessage(chat.ChatMid);
                    summary.IsFriend = chat.ChatType == 2;
                    summary.UnreadCount = session.Store.GetUnreadCount(chat.ChatMid);
                    if (summary.IsFriend) _friends.Add(summary);
                    else _groups.Add(summary);
                    if (!string.IsNullOrEmpty(chat.PicturePath))
                    {
                        var ignored = LoadAvatarAsync(session.AccountId, chat.PicturePath, summary);
                    }
                }
                RefreshVisibleChats();
                _ = LiveTileUpdater.RefreshFromChatsAsync(session, _friends.Concat(_groups).ToList(), _friends.Count, _groups.Count);
                _ = RunBusyAsync(() => RefreshLatestAsync(session, generation));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[ChatList] load failed: " + ex.Message);
                StatusMessage = "トークを取得できませんでした。通信状態を確認してください。";
            }
        }

        private async Task RefreshLatestAsync(LineSession session, int generation)
        {
            int foreground = LumINE.Utils.ForegroundUi.Generation;
            try
            {
                await session.Store.RefreshChatActivityAsync();
                if (generation != _loadGeneration || !LumINE.Utils.ForegroundUi.IsCurrent(foreground) || !object.ReferenceEquals(session, SessionManager.Current)) return;
                foreach (var item in _friends.Concat(_groups))
                {
                    item.LastMessage = session.Store.GetLastMessage(item.ChatMid);
                    item.UnreadCount = session.Store.GetUnreadCount(item.ChatMid);
                }
                RefreshVisibleChats();
                LatestMessagesUpdated?.Invoke();
                var allForTile = _friends.Concat(_groups).ToList();
                int fCount = _friends.Count;
                int gCount = _groups.Count;
                _ = LiveTileUpdater.RefreshFromChatsAsync(session, allForTile, fCount, gCount);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine("[ChatList] latest refresh: " + ex.Message); }
        }

        public void SelectTab(int index)
        {
            _tabIndex = index < 0 ? 0 : (index > 2 ? 2 : index);
            OnPropertyChanged("TabIndex");
            OnPropertyChanged("ShowFriends");
            OnPropertyChanged("Chats");
            RefreshVisibleChats();
        }

        public void SelectFriends() { SelectTab(0); }
        public void SelectTalks() { SelectTab(1); }
        public void SelectGroups() { SelectTab(2); }

        private void RefreshVisibleChats()
        {
            Reconcile(FriendChats, _friends);
            var activeTalks = _friends.Concat(_groups).Where(item => item.LastMessage != null || item.UnreadCount > 0).ToList();
            Reconcile(TalkChats, activeTalks);
            Reconcile(GroupChats, _groups);
            OnPropertyChanged("SearchSummary");
            var diag = SessionManager.Current?.Store?.LastContactsDiagnostic;
            string friendEmpty = string.IsNullOrEmpty(diag) ? "友だちがいません。" : ("友だちがいません。 (" + diag + ")");
            StatusMessage = Chats.Count == 0 ? (!string.IsNullOrWhiteSpace(_searchQuery) ? "該当するトークがありません。" : (_tabIndex == 0 ? friendEmpty : (_tabIndex == 1 ? "トーク履歴はまだありません。\n友だちを選んで会話を開始できます。" : "グループがありません。"))) : "";
        }

        private void Reconcile(ObservableCollection<ChatSummary> target, List<ChatSummary> source)
        {
            string query = _searchQuery.Trim();
            var ordered = source.Where(item => query.Length == 0 || (item.Name ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderByDescending(item => item.LastActivityTime)
                .ThenByDescending(item => item.LastMessage == null ? "" : item.LastMessage.Id, StringComparer.Ordinal)
                .ThenBy(item => item.Name, StringComparer.CurrentCulture).ToList();
            for (int i = 0; i < ordered.Count; i++)
            {
                int index = target.IndexOf(ordered[i]);
                if (index < 0) target.Insert(i, ordered[i]); else if (index != i) target.Move(index, i);
            }
            while (target.Count > ordered.Count) target.RemoveAt(target.Count - 1);
        }

        private async Task LoadAvatarAsync(string accountId, string picturePath, ChatSummary summary)
        {
            try { summary.Avatar = await AvatarCache.GetAsync(accountId, picturePath); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine("[Avatar] load failed: " + ex.Message); }
        }

        /// <summary>
        /// Apply drained talk events to the visible list (UI thread).
        /// Message events update the last-message preview in place;
        /// anything else triggers a full refresh.
        /// </summary>
        public void ApplyEvents(System.Collections.Generic.IReadOnlyList<TalkPollEvent> events)
        {
            if (events == null || events.Count == 0) return;
            var session = SessionManager.Current;
            if (session == null) return;

            bool needReload = false;
            bool receivedMessage = false;
            foreach (var ev in events)
            {
                if (ev.Kind == TalkEventKind.Message) receivedMessage = true;
                if (string.IsNullOrEmpty(ev.ChatMid) || (ev.Kind != TalkEventKind.Message && ev.Kind != TalkEventKind.Revoke && ev.Kind != TalkEventKind.Read && ev.Kind != TalkEventKind.Reaction))
                {
                    needReload = true;
                    continue;
                }

                var item = _friends.Concat(_groups).FirstOrDefault(chat => chat.ChatMid == ev.ChatMid);
                if (item == null) { needReload = true; continue; }
                item.LastMessage = session.Store.GetLastMessage(item.ChatMid);
                item.UnreadCount = session.Store.GetUnreadCount(item.ChatMid);
            }

            if (needReload)
            {
                var _ = LoadChatsAsync();
            }
            else
            {
                RefreshVisibleChats();
                if (receivedMessage)
                {
                    LatestMessagesUpdated?.Invoke();
                    _ = LiveTileUpdater.RefreshFromChatsAsync(session, _friends.Concat(_groups).ToList(), _friends.Count, _groups.Count);
                }
            }
        }
    }
}
