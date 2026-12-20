using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using WinUIChatApp.Models;
using WinUIChatApp.Services;

namespace WinUIChatApp.Views
{
    // Trang Home: danh sách các cuộc trò chuyện (tương ứng HomeActivity).
    public sealed partial class HomePanel : UserControl
    {
        private const string PublicRoomName = "Phòng hoạt động chung";

        public event Action<ChatTarget, string>? OpenChat;
        public event Action? PinsChanged;

        // Toàn bộ cuộc trò chuyện (chưa lọc theo ô tìm kiếm), dùng cho Shortcut bên trái.
        public List<ConversationItem> AllConversations { get; private set; } = new();

        private string? _activeKey;
        private bool _updatingSelection;

        public HomePanel()
        {
            InitializeComponent();
        }

        private ChatClient Chat => ChatClient.Instance;

        private void Search_TextChanged(object sender, TextChangedEventArgs e) => Refresh(_activeKey);

        // Tin của mình hiện "Bạn: ..." thay vì tên mình.
        // Tin hệ thống (vd. "X đã tham gia nhóm") hiện không kèm tên người gửi.
        private string PreviewOf(ChatMessage? last, string fallback)
        {
            if (last == null) return fallback;
            if (last.IsSystem) return last.Preview;
            var sender = last.IsMine ? "Bạn" : last.Sender;
            return $"{sender}: {last.Preview}";
        }

        public void Refresh(string? activeKey)
        {
            _activeKey = activeKey;
            var me = Chat.Username;
            var pins = AppSettings.Pinned(me);
            var list = new List<ConversationItem>();

            // 1. Phòng hoạt động chung
            var lastPublic = Chat.LastMessageOf("public");
            list.Add(new ConversationItem
            {
                Target = ChatTarget.Public,
                Key = "public",
                Name = PublicRoomName,
                Preview = PreviewOf(lastPublic, "Chào mừng tất cả thành viên tham gia trao đổi!"),
                Time = lastPublic != null ? UiHelpers.ShortTime(lastPublic.Timestamp) : "Mới nhất",
                Unread = Chat.UnreadCount("public"),
                SortTime = lastPublic?.Timestamp ?? 0,
                IsPinned = pins.Contains("public"),
            });

            // 2. Các nhóm mình đang ở
            foreach (var g in Chat.Groups)
            {
                var target = ChatTarget.Group(g.Id);
                var key = target.RoomKey(me);
                var last = Chat.LastMessageOf(key);
                list.Add(new ConversationItem
                {
                    Target = target,
                    Key = key,
                    Name = g.Name,
                    Preview = PreviewOf(last, $"{g.Members.Count} thành viên"),
                    Time = UiHelpers.ShortTime(last?.Timestamp ?? 0),
                    Unread = Chat.UnreadCount(key),
                    SortTime = last?.Timestamp ?? 0,
                    IsPinned = pins.Contains(key),
                });
            }

            // 3. Tài khoản khác lấy từ server
            foreach (var u in Chat.Users)
            {
                var target = ChatTarget.Dm(u.Username);
                var key = target.RoomKey(me);
                var last = Chat.LastMessageOf(key);
                // Chỉ hiện bạn bè và người đã từng nhắn tin với mình
                if (u.Friendship != "accepted" && last == null) continue;
                list.Add(new ConversationItem
                {
                    Target = target,
                    Key = key,
                    Name = u.Username,
                    Preview = PreviewOf(last, "Bấm để bắt đầu trò chuyện"),
                    Time = UiHelpers.ShortTime(last?.Timestamp ?? 0),
                    IsOnline = u.Online,
                    Avatar = AvatarCache.Get(u.Username, u.AvatarVersion),
                    Unread = Chat.UnreadCount(key),
                    SortTime = last?.Timestamp ?? 0,
                    IsPinned = pins.Contains(key),
                });
            }

            // Phòng chung luôn ở đầu, còn lại cuộc trò chuyện có tin mới nhất lên trước
            var sorted = list.Take(1).Concat(list.Skip(1).OrderByDescending(c => c.SortTime)).ToList();
            AllConversations = sorted;

            var query = txtSearch.Text.Trim();
            var shown = query.Length == 0
                ? sorted
                : sorted.Where(c => c.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();

            _updatingSelection = true;
            listConversations.ItemsSource = shown;
            listConversations.SelectedItem = shown.FirstOrDefault(c => c.Key == activeKey);
            _updatingSelection = false;
        }

        // Đánh dấu cuộc trò chuyện đang mở ở khung bên phải.
        public void SetActive(string? key)
        {
            _activeKey = key;
            _updatingSelection = true;
            listConversations.SelectedItem = (listConversations.ItemsSource as List<ConversationItem>)
                ?.FirstOrDefault(c => c.Key == key);
            _updatingSelection = false;
        }

        // Chọn một cuộc trò chuyện (bấm chuột hoặc dùng phím mũi tên): mở ở khung bên phải.
        private void Conversation_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingSelection || listConversations.SelectedItem is not ConversationItem item) return;
            if (item.Key == _activeKey) return;
            OpenChat?.Invoke(item.Target, item.Name);
        }

        // Chuột phải một cuộc trò chuyện để ghim / bỏ ghim lên thanh bên trái.
        private void Item_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not ConversationItem item) return;
            var me = Chat.Username;
            var pinned = AppSettings.IsPinned(me, item.Key);
            var menu = new MenuFlyout();
            var toggle = new MenuFlyoutItem
            {
                Text = pinned ? "Bỏ ghim khỏi thanh bên" : "Ghim lên thanh bên",
                Icon = new FontIcon { Glyph = pinned ? "\uE77A" : "\uE718" },
            };
            toggle.Click += (_, _) =>
            {
                AppSettings.SetPinned(me, item.Key, !pinned);
                Refresh(_activeKey);
                PinsChanged?.Invoke();
            };
            menu.Items.Add(toggle);
            menu.ShowAt((FrameworkElement)sender, e.GetPosition((FrameworkElement)sender));
            e.Handled = true;
        }
    }
}
