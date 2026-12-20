using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WinUIChatApp.Models;
using WinUIChatApp.Services;

namespace WinUIChatApp
{
    // Màn hình chính: thanh điều hướng bên trái, danh sách ở giữa, đoạn chat bên phải.
    // Thay cho BottomNav + HomeActivity / FriendsActivity / NoticeActivity / ProfileActivity bên Android.
    public sealed partial class MainPage : Page
    {
        private enum Tab { Chat, Friends, Notice, Profile }

        private Tab _tab = Tab.Chat;
        private readonly ChatClient _chat = ChatClient.Instance;
        private DispatcherQueueTimer? _refreshTimer;
        private DispatcherQueueTimer? _toastTimer;

        public MainPage()
        {
            InitializeComponent();
        }

        private void Page_Loaded(object sender, RoutedEventArgs e)
        {
            var user = AppSettings.SavedUsername;
            var token = AppSettings.SavedToken;
            if (user == null || token == null)
            {
                Frame.Navigate(typeof(LoginPage));
                return;
            }

            // Gộp nhiều thay đổi liên tiếp (vd. lúc đồng bộ hàng trăm tin) thành một lần vẽ lại
            _refreshTimer = DispatcherQueue.CreateTimer();
            _refreshTimer.Interval = TimeSpan.FromMilliseconds(150);
            _refreshTimer.IsRepeating = false;
            _refreshTimer.Tick += (_, _) => RefreshAll();

            _toastTimer = DispatcherQueue.CreateTimer();
            _toastTimer.Interval = TimeSpan.FromSeconds(3);
            _toastTimer.IsRepeating = false;
            _toastTimer.Tick += (_, _) => toastBar.IsOpen = false;

            _chat.DataChanged += ScheduleRefresh;
            _chat.MessageAdded += OnMessageChanged;
            _chat.MessageUpdated += OnMessageChanged;
            _chat.ConnectionChanged += OnConnectionChanged;
            _chat.AuthError += OnAuthError;
            UiHelpers.ToastRequested += ShowToast;

            homePanel.OpenChat += OpenChat;
            homePanel.PinsChanged += RefreshPinned;
            friendsPanel.OpenChat += OpenChat;
            noticePanel.OpenChat += OpenChat;
            profilePanel.LoggedOut += Logout;
            chatView.Closed += () => homePanel.SetActive(null);
            chatView.RoomRead += ScheduleRefresh;
            chatView.MediaRequested += m => mediaViewer.Show(m);
            chatView.Opened += (target, _) =>
            {
                homePanel.SetActive(target.RoomKey(_chat.Username));
                ScheduleRefresh();
            };

            // Kết nối tới server chat trong mạng LAN
            _chat.Start(AppSettings.ServerUrl, user, token, DispatcherQueue);

            SelectTab(Tab.Chat);
            OnConnectionChanged(false);
            RefreshAll();
        }

        private void Page_Unloaded(object sender, RoutedEventArgs e)
        {
            _chat.DataChanged -= ScheduleRefresh;
            _chat.MessageAdded -= OnMessageChanged;
            _chat.MessageUpdated -= OnMessageChanged;
            _chat.ConnectionChanged -= OnConnectionChanged;
            _chat.AuthError -= OnAuthError;
            UiHelpers.ToastRequested -= ShowToast;
            chatView.Detach();
        }

        private void OnMessageChanged(ChatMessage m) => ScheduleRefresh();

        private void ScheduleRefresh()
        {
            _refreshTimer?.Stop();
            _refreshTimer?.Start();
        }

        // Có tin nhắn mới, người dùng / nhóm / lời mời thay đổi thì tải lại các danh sách.
        private void RefreshAll()
        {
            homePanel.Refresh(chatView.ActiveRoomKey);
            friendsPanel.Refresh();
            noticePanel.Refresh();
            profilePanel.Refresh();
            chatView.RefreshHeader();
            RefreshPinned();
            UpdateBadge();
            imgMyAvatar.DisplayName = _chat.Username;
            imgMyAvatar.ProfilePicture = AvatarCache.Get(_chat.Username);
        }

        // Số trên chấm đỏ của nút Thông báo.
        private void UpdateBadge()
        {
            var count = _chat.NoticeCount;
            badgeNotice.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
            txtNoticeBadge.Text = count > 9 ? "9+" : count.ToString();
        }

        // Các cuộc trò chuyện đã ghim hiện dưới 3 nút điều hướng.
        private void RefreshPinned()
        {
            var pinned = homePanel.AllConversations.Where(c => c.IsPinned).ToList();
            listPinned.ItemsSource = pinned;
            pinDivider.Visibility = pinned.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnConnectionChanged(bool connected)
        {
            dotConnection.Fill = (Brush)Application.Current.Resources[connected ? "OnlineBrush" : "ErrorBrush"];
            ToolTipService.SetToolTip(btnProfile, connected
                ? $"{_chat.Username} · Đã kết nối {_chat.ServerUrl}"
                : $"Đang kết nối tới {_chat.ServerUrl}...");
            chatView.RefreshHeader();
        }

        private void OnAuthError(string error)
        {
            UiHelpers.Toast(error);
            Logout();
        }

        // Ngắt kết nối server, xoá phiên đăng nhập đã lưu và quay về màn hình đăng nhập.
        private void Logout()
        {
            _chat.Stop();
            Views.MediaGalleryWindow.CloseAll();
            AppSettings.ClearSession();
            Frame.Navigate(typeof(LoginPage));
        }

        private void ShowToast(string text)
        {
            toastBar.Message = text;
            toastBar.IsOpen = true;
            _toastTimer?.Stop();
            _toastTimer?.Start();
        }

        // CHUYỂN TRANG

        private void NavChat_Click(object sender, RoutedEventArgs e) => SelectTab(Tab.Chat);
        private void NavFriends_Click(object sender, RoutedEventArgs e) => SelectTab(Tab.Friends);
        private void NavNotice_Click(object sender, RoutedEventArgs e) => SelectTab(Tab.Notice);
        private void Profile_Click(object sender, RoutedEventArgs e) => SelectTab(Tab.Profile);

        private void SelectTab(Tab tab)
        {
            _tab = tab;
            homePanel.Visibility = tab == Tab.Chat ? Visibility.Visible : Visibility.Collapsed;
            friendsPanel.Visibility = tab == Tab.Friends ? Visibility.Visible : Visibility.Collapsed;
            noticePanel.Visibility = tab == Tab.Notice ? Visibility.Visible : Visibility.Collapsed;
            profilePanel.Visibility = tab == Tab.Profile ? Visibility.Visible : Visibility.Collapsed;

            // Nút đang chọn: nền xanh, biểu tượng trắng (giống bg_active_tab)
            SetActive(btnNavChat, tab == Tab.Chat);
            SetActive(btnNavFriends, tab == Tab.Friends);
            SetActive(btnNavNotice, tab == Tab.Notice);
            btnProfile.BorderThickness = new Thickness(tab == Tab.Profile ? 2 : 0);
            btnProfile.BorderBrush = (Brush)Application.Current.Resources["BrandBrush"];
        }

        private static void SetActive(Button b, bool active)
        {
            b.Background = active
                ? (Brush)Application.Current.Resources["BrandBrush"]
                : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            b.Foreground = active
                ? new SolidColorBrush(Microsoft.UI.Colors.White)
                : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x33, 0x33, 0x33));
        }

        // MỞ ĐOẠN CHAT

        private void OpenChat(ChatTarget target, string name)
        {
            chatView.Open(target, name);
            homePanel.SetActive(target.RoomKey(_chat.Username));
            ScheduleRefresh();
        }

        private void Pinned_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is ConversationItem item)
            {
                SelectTab(Tab.Chat);
                OpenChat(item.Target, item.Name);
            }
        }

        // Chuột phải vào cuộc trò chuyện đã ghim: bỏ ghim.
        private void Pinned_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not ConversationItem item) return;
            var menu = new MenuFlyout();
            var unpin = new MenuFlyoutItem { Text = "Bỏ ghim", Icon = new FontIcon { Glyph = "\uE77A" } };
            unpin.Click += (_, _) =>
            {
                AppSettings.SetPinned(_chat.Username, item.Key, false);
                ScheduleRefresh();
            };
            menu.Items.Add(unpin);
            menu.ShowAt((FrameworkElement)sender);
            e.Handled = true;
        }

        // Nút "+" dưới cùng thanh bên: tạo nhóm chat.
        private async void CreateGroup_Click(object sender, RoutedEventArgs e)
        {
            var groupId = await Views.GroupDialogs.CreateGroupAsync(XamlRoot);
            if (groupId > 0)
            {
                SelectTab(Tab.Chat);
                var g = _chat.GroupById(groupId);
                OpenChat(ChatTarget.Group(groupId), g?.Name ?? "Nhóm");
            }
        }
    }
}
