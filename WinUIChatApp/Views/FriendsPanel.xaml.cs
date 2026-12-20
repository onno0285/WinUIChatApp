using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIChatApp.Models;
using WinUIChatApp.Services;

namespace WinUIChatApp.Views
{
    // Bạn bè (tương ứng FriendsActivity):
    // - list trên: mọi người trên server mà mình chưa kết bạn (lọc theo ô tìm kiếm);
    // - list dưới: bạn bè đã kết bạn (bấm vào để nhắn tin).
    public sealed partial class FriendsPanel : UserControl
    {
        public event Action<ChatTarget, string>? OpenChat;

        public FriendsPanel()
        {
            InitializeComponent();
        }

        private ChatClient Chat => ChatClient.Instance;

        private void Search_TextChanged(object sender, TextChangedEventArgs e) => Refresh();

        // Danh sách tài khoản và trạng thái kết bạn lấy từ server.
        public void Refresh()
        {
            var query = txtSearch.Text.Trim();
            var strangers = new List<FriendItem>();
            var friends = new List<FriendItem>();
            foreach (var u in Chat.Users)
            {
                var item = new FriendItem
                {
                    Name = u.Username,
                    Status = u.Friendship switch
                    {
                        "sent_pending" => "Đã gửi lời mời",
                        "received_pending" => "Muốn kết bạn với bạn",
                        _ => u.Online ? "Đang hoạt động" : "Ngoại tuyến",
                    },
                    IsOnline = u.Online,
                    Friendship = u.Friendship,
                    Avatar = AvatarCache.Get(u.Username, u.AvatarVersion),
                };
                if (u.Friendship == "accepted") friends.Add(item);
                else if (query.Length == 0 || u.Username.Contains(query, StringComparison.CurrentCultureIgnoreCase)) strangers.Add(item);
            }
            // Người đang chờ mình đồng ý lên đầu
            strangers = strangers.OrderBy(s => s.Friendship == "received_pending" ? 0 : 1).ToList();
            friends = friends.OrderByDescending(f => f.IsOnline).ThenBy(f => f.Name).ToList();

            listStrangers.ItemsSource = strangers;
            listFriends.ItemsSource = friends;
            txtStrangersEmpty.Visibility = strangers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            txtStrangersEmpty.Text = query.Length == 0 ? "Không có ai" : $"Không tìm thấy \"{query}\"";
            txtFriendsEmpty.Visibility = friends.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            txtFriendsHeader.Text = $"Bạn bè ({friends.Count})";
        }

        private void Friend_Click(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is FriendItem f) OpenChat?.Invoke(ChatTarget.Dm(f.Name), f.Name);
        }

        private async void Action_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not FriendItem friend) return;
            switch (friend.Friendship)
            {
                case "none":
                    Send(friend, "request", $"Đã gửi lời mời kết bạn đến {friend.Name}");
                    break;
                case "received_pending":
                    Send(friend, "accept", "Đã chấp nhận lời mời kết bạn!");
                    break;
                case "sent_pending":
                    Send(friend, "cancel", "Đã hủy yêu cầu kết bạn");
                    break;
                case "accepted":
                    if (await UiHelpers.ConfirmAsync(XamlRoot, "Hủy kết bạn", $"Hủy kết bạn với {friend.Name}?", "Hủy kết bạn", "Không"))
                        Send(friend, "cancel", "Đã hủy kết bạn");
                    break;
            }
        }

        private void Send(FriendItem friend, string action, string message)
        {
            if (!Chat.FriendAction(friend.Name, action))
            {
                UiHelpers.Toast("Chưa kết nối được server");
                return;
            }
            UiHelpers.Toast(message);
        }
    }
}
