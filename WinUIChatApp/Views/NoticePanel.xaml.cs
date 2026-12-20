using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIChatApp.Models;
using WinUIChatApp.Services;

namespace WinUIChatApp.Views
{
    // Thông báo: lời mời kết bạn và lời mời vào nhóm, mỗi cái có nút Đồng ý / Từ chối (tương ứng NoticeActivity).
    public sealed partial class NoticePanel : UserControl
    {
        public event Action<ChatTarget, string>? OpenChat;

        public NoticePanel()
        {
            InitializeComponent();
        }

        private ChatClient Chat => ChatClient.Instance;

        public void Refresh()
        {
            var notices = new List<NoticeItem>();
            foreach (var u in Chat.Users.Where(u => u.Friendship == "received_pending"))
            {
                notices.Add(new NoticeItem
                {
                    Text = $"{u.Username} đã gửi cho bạn lời mời kết bạn",
                    Sub = "Lời mời kết bạn",
                    AcceptText = "Đồng ý",
                    DisplayName = u.Username,
                    Avatar = AvatarCache.Get(u.Username, u.AvatarVersion),
                    FriendFrom = u.Username,
                });
            }
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            foreach (var i in Chat.Invites.Where(i => i.ExpiresAt > now))
            {
                notices.Add(new NoticeItem
                {
                    Text = $"{i.From} mời bạn tham gia nhóm \"{i.GroupName}\"",
                    Sub = Remaining(i.ExpiresAt),
                    AcceptText = "Tham gia",
                    IsGroup = true,
                    Invite = i,
                });
            }
            listNotices.ItemsSource = notices;
            txtEmpty.Visibility = notices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // "Hết hạn sau 2 ngày", "Hết hạn sau 5 giờ"...
        private static string Remaining(long expiresAt)
        {
            var hours = (expiresAt - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) / 3_600_000;
            if (hours >= 24) return $"Hết hạn sau {hours / 24} ngày" + (hours % 24 > 0 ? $" {hours % 24} giờ" : "");
            if (hours >= 1) return $"Hết hạn sau {hours} giờ";
            return "Sắp hết hạn";
        }

        private void Accept_Click(object sender, RoutedEventArgs e) => Answer(sender, true);
        private void Decline_Click(object sender, RoutedEventArgs e) => Answer(sender, false);

        private void Answer(object sender, bool accept)
        {
            if ((sender as FrameworkElement)?.DataContext is not NoticeItem n) return;
            if (n.FriendFrom != null) AnswerFriend(n.FriendFrom, accept);
            else if (n.Invite != null) _ = AnswerInviteAsync(n.Invite, accept);
        }

        private void AnswerFriend(string from, bool accept)
        {
            if (!Chat.FriendAction(from, accept ? "accept" : "cancel"))
            {
                UiHelpers.Toast("Chưa kết nối được server");
                return;
            }
            UiHelpers.Toast(accept ? $"Đã kết bạn với {from}" : $"Đã từ chối lời mời của {from}");
        }

        private async Task AnswerInviteAsync(InviteInfo invite, bool accept)
        {
            var res = await Chat.RespondInviteAsync(invite.Id, accept);
            if (res == null || !res.Value.Bool("ok"))
            {
                UiHelpers.Toast(res?.Str("error") is { Length: > 0 } err ? err : "Chưa kết nối được server");
                return;
            }
            if (!accept)
            {
                UiHelpers.Toast("Đã từ chối lời mời vào nhóm");
                return;
            }
            UiHelpers.Toast($"Đã tham gia nhóm {invite.GroupName}");
            OpenChat?.Invoke(ChatTarget.Group(invite.GroupId), invite.GroupName);
        }
    }
}
