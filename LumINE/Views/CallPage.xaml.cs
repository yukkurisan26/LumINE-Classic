using System;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using LumINE.Services.Voip;
using LumINE.Services.Vyline;
using LumINE.Utils;

namespace LumINE.Views
{
    public sealed class CallPageArgs
    {
        public string PeerMid { get; set; }
        public string PeerName { get; set; }
        public bool Incoming { get; set; }
        public LineCallRoute IncomingRoute { get; set; }
    }

    public sealed partial class CallPage : Page
    {
        private DispatcherTimer _timer;
        private bool _closing;

        public CallPage()
        {
            this.InitializeComponent();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            CallManager.Current.SetUiDispatcher(Dispatcher);
            CallManager.Current.StateChanged += OnCallStateChanged;
            SystemNavigationManager.GetForCurrentView().AppViewBackButtonVisibility = AppViewBackButtonVisibility.Collapsed;

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (s, ev) => UpdateTimer();
            _timer.Start();

            var args = e.Parameter as CallPageArgs;
            var session = SessionManager.Current;
            if (args != null && session != null)
            {
                PeerNameText.Text = args.PeerName ?? "通話";
                _ = LoadAvatarAsync(session, args.PeerMid);
                if (args.Incoming)
                {
                    CallManager.Current.PrepareIncoming(session, args.PeerMid, args.PeerName, args.IncomingRoute);
                    UpdateUi();
                }
                else
                {
                    UpdateUi();
                    await CallManager.Current.StartOutgoingCallAsync(session, args.PeerMid, args.PeerName);
                }
            }
            else
            {
                UpdateUi();
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            CallManager.Current.StateChanged -= OnCallStateChanged;
            if (_timer != null) { _timer.Stop(); _timer = null; }
            base.OnNavigatedFrom(e);
        }

        private async System.Threading.Tasks.Task LoadAvatarAsync(LineSession session, string mid)
        {
            if (session == null || string.IsNullOrEmpty(mid)) return;
            try
            {
                var cached = await session.Store.GetCachedChatAsync(mid);
                if (cached != null && !string.IsNullOrEmpty(cached.PicturePath))
                {
                    var img = await AvatarCache.GetAsync(session.AccountId, cached.PicturePath);
                    if (img != null) PeerAvatarBrush.ImageSource = img;
                }
            }
            catch { }
        }

        private async void OnCallStateChanged()
        {
            try
            {
                var d = Dispatcher;
                if (d != null) await d.RunAsync(CoreDispatcherPriority.Normal, UpdateUi);
            }
            catch { }
        }

        private void UpdateUi()
        {
            var m = CallManager.Current;
            PeerNameText.Text = !string.IsNullOrEmpty(m.PeerName) ? m.PeerName : PeerNameText.Text;
            StatusText.Text = m.StatusText;
            // Show technical diagnostics only on failure; keep active/ended call screen clean.
            DiagText.Text = (m.State == ActiveCallState.Failed) ? m.DiagnosticsText : "";
            DiagText.Visibility = string.IsNullOrEmpty(DiagText.Text) ? Visibility.Collapsed : Visibility.Visible;
            MuteIcon.Text = m.IsMuted ? "\uE74F" : "\uE720";
            MuteLabel.Text = m.IsMuted ? "ミュート解除" : "ミュート";
            MuteButton.Background = new Windows.UI.Xaml.Media.SolidColorBrush(
                m.IsMuted ? Windows.UI.Color.FromArgb(255, 217, 48, 37) : Windows.UI.Color.FromArgb(255, 62, 75, 112));

            bool isIncoming = m.State == ActiveCallState.Incoming;
            bool isDone = m.State == ActiveCallState.Ended || m.State == ActiveCallState.Failed;
            IncomingControls.Visibility = isIncoming ? Visibility.Visible : Visibility.Collapsed;
            ActiveControls.Visibility = (!isIncoming && !isDone) ? Visibility.Visible : Visibility.Collapsed;
            CloseButton.Visibility = isDone ? Visibility.Visible : Visibility.Collapsed;
            UpdateTimer();
        }

        private void UpdateTimer()
        {
            var m = CallManager.Current;
            if (m.State == ActiveCallState.Connected && m.ConnectedAt.HasValue)
            {
                var span = DateTimeOffset.UtcNow - m.ConnectedAt.Value;
                TimerText.Text = span.TotalHours >= 1
                    ? string.Format("{0:00}:{1:00}:{2:00}", (int)span.TotalHours, span.Minutes, span.Seconds)
                    : string.Format("{0:00}:{1:00}", span.Minutes, span.Seconds);
            }
            else if (m.State != ActiveCallState.Ended)
            {
                TimerText.Text = "";
            }
        }

        private async void AnswerButton_Click(object sender, RoutedEventArgs e)
        {
            await CallManager.Current.AcceptIncomingCallAsync();
        }

        private void MuteButton_Click(object sender, RoutedEventArgs e)
        {
            CallManager.Current.ToggleMute();
        }

        private async void HangUpButton_Click(object sender, RoutedEventArgs e)
        {
            if (_closing) return;
            _closing = true;
            await CallManager.Current.HangUpAsync();
            UpdateUi();
            _closing = false;
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame != null && Frame.CanGoBack) Frame.GoBack();
        }
    }
}
