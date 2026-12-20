using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace WinUIChatApp.Services
{
    // Ảnh đại diện lấy từ server: GET /avatars/&lt;username&gt;?v=&lt;avatarVersion&gt;.
    // avatarVersion = 0 nghĩa là chưa có ảnh: trả về null để PersonPicture hiện chữ cái đầu.
    // Chỉ gọi trên luồng giao diện.
    public static class AvatarCache
    {
        private static readonly Dictionary<string, BitmapImage> Cache = new();

        public static ImageSource? Get(string username) =>
            Get(username, ChatClient.Instance.AvatarVersionOf(username));

        public static ImageSource? Get(string username, long version)
        {
            if (string.IsNullOrEmpty(username) || version <= 0) return null;
            var key = username + "?v=" + version;
            if (!Cache.TryGetValue(key, out var img))
            {
                var url = $"{ChatClient.Instance.ServerUrl}/avatars/{Uri.EscapeDataString(username)}?v={version}";
                img = new BitmapImage(new Uri(url));
                Cache[key] = img;
            }
            return img;
        }

        public static void Clear() => Cache.Clear();
    }
}
