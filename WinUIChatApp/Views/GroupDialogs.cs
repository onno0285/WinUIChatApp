using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIChatApp.Models;
using WinUIChatApp.Services;

namespace WinUIChatApp.Views
{
    // Hộp thoại tạo nhóm và mời thêm thành viên (tương ứng CreateGroupActivity).
    public static class GroupDialogs
    {
        // Tạo nhóm mới. Trả về id nhóm, hoặc 0 nếu huỷ / lỗi.
        public static async Task<long> CreateGroupAsync(XamlRoot root)
        {
            var chat = ChatClient.Instance;
            var name = new TextBox { Header = "Tên nhóm", PlaceholderText = "Đặt tên nhóm", MaxLength = 50 };
            var list = FriendPicker(chat.Users.Where(u => u.Friendship == "accepted").Select(u => u.Username));
            var panel = new StackPanel { Spacing = 12, Width = 380 };
            panel.Children.Add(name);
            panel.Children.Add(new TextBlock { Text = "Mời bạn bè vào nhóm", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            panel.Children.Add(list.Items.Count == 0
                ? new TextBlock { Text = "Chưa có bạn bè nào", Foreground = Secondary }
                : list);

            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = "Tạo nhóm chat",
                Content = panel,
                PrimaryButtonText = "Tạo nhóm",
                CloseButtonText = "Huỷ",
                DefaultButton = ContentDialogButton.Primary,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return 0;

            var groupName = name.Text.Trim();
            if (groupName.Length == 0)
            {
                UiHelpers.Toast("Vui lòng đặt tên nhóm");
                return 0;
            }
            var members = list.SelectedItems.Cast<string>().ToList();
            var res = await chat.CreateGroupAsync(groupName, members);
            if (res == null || !res.Value.Bool("ok"))
            {
                UiHelpers.Toast(res?.Str("error") is { Length: > 0 } err ? err : "Chưa kết nối được server");
                return 0;
            }
            var invited = res.Value.Long("invited");
            UiHelpers.Toast(invited > 0 ? $"Đã tạo nhóm và mời {invited} người" : "Đã tạo nhóm");
            return res.Value.Long("groupId");
        }

        // Mời thêm bạn bè chưa ở trong nhóm.
        public static async Task InviteAsync(XamlRoot root, long groupId)
        {
            var chat = ChatClient.Instance;
            var group = chat.GroupById(groupId);
            if (group == null) return;
            var candidates = chat.Users
                .Where(u => u.Friendship == "accepted" && !group.Members.Contains(u.Username))
                .Select(u => u.Username);
            var list = FriendPicker(candidates);
            if (list.Items.Count == 0)
            {
                UiHelpers.Toast("Bạn bè của bạn đều đã ở trong nhóm");
                return;
            }
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = $"Mời vào nhóm \"{group.Name}\"",
                Content = list,
                PrimaryButtonText = "Gửi lời mời",
                CloseButtonText = "Huỷ",
                DefaultButton = ContentDialogButton.Primary,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            var members = list.SelectedItems.Cast<string>().ToList();
            if (members.Count == 0) return;
            var res = await chat.InviteToGroupAsync(groupId, members);
            if (res == null || !res.Value.Bool("ok"))
            {
                UiHelpers.Toast(res?.Str("error") is { Length: > 0 } err ? err : "Chưa kết nối được server");
                return;
            }
            UiHelpers.Toast($"Đã gửi lời mời cho {res.Value.Long("invited")} người");
        }

        private static ListView FriendPicker(IEnumerable<string> names) => new()
        {
            ItemsSource = names.OrderBy(n => n).ToList(),
            SelectionMode = ListViewSelectionMode.Multiple,
            MaxHeight = 320,
        };

        private static Microsoft.UI.Xaml.Media.Brush Secondary =>
            (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextSecondaryBrush"];
    }
}
