using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using WinUIChatApp.Services;

namespace WinUIChatApp.Views
{
    // Hồ sơ cá nhân: ảnh đại diện, tên tài khoản, đăng xuất (tương ứng ProfileActivity).
    public sealed partial class ProfilePanel : UserControl
    {
        public event Action? LoggedOut;

        public ProfilePanel()
        {
            InitializeComponent();
        }

        private ChatClient Chat => ChatClient.Instance;

        public void Refresh()
        {
            txtName.Text = Chat.Username;
            txtUsername.Text = Chat.Username;
            txtServer.Text = Chat.ServerUrl;
            txtStatus.Text = Chat.IsConnected ? "Đang hoạt động" : "Đang kết nối...";
            dotOnline.Visibility = Chat.IsConnected ? Visibility.Visible : Visibility.Collapsed;
            // Ảnh đại diện của mình lấy từ server
            imgAvatar.DisplayName = Chat.Username;
            imgAvatar.ProfilePicture = AvatarCache.Get(Chat.Username);
        }

        // Chọn ảnh trên máy, thu nhỏ rồi tải lên server để người khác cũng thấy.
        private async void ChangeAvatar_Click(object sender, RoutedEventArgs e)
        {
            var file = await UiHelpers.PickFileAsync(new[] { ".jpg", ".jpeg", ".png" });
            if (file == null) return;

            byte[] jpeg;
            try
            {
                jpeg = await ShrinkToJpegAsync(file);
            }
            catch
            {
                UiHelpers.Toast("Không đọc được ảnh đã chọn");
                return;
            }

            UiHelpers.Toast("Đang tải ảnh lên...");
            var result = await ApiClient.UploadAvatarAsync(Chat.ServerUrl, Chat.Token, jpeg);
            if (result.Ok)
            {
                Chat.SetMyAvatarVersion(result.AvatarVersion);
                Refresh();
                UiHelpers.Toast("Đã cập nhật ảnh đại diện mới!");
            }
            else
            {
                UiHelpers.Toast(result.Error ?? "Không tải ảnh lên được");
            }
        }

        // Thu nhỏ ảnh về cạnh dài tối đa 512px, nén JPEG (server nhận tối đa 2 MB).
        private static async Task<byte[]> ShrinkToJpegAsync(Windows.Storage.StorageFile file)
        {
            using var input = await file.OpenReadAsync();
            var decoder = await BitmapDecoder.CreateAsync(input);
            var scale = Math.Min(1.0, 512.0 / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
            var transform = new BitmapTransform
            {
                ScaledWidth = (uint)Math.Max(1, decoder.PixelWidth * scale),
                ScaledHeight = (uint)Math.Max(1, decoder.PixelHeight * scale),
                InterpolationMode = BitmapInterpolationMode.Fant,
            };
            var pixels = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);

            using var output = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output);
            encoder.SetSoftwareBitmap(pixels);
            await encoder.FlushAsync();

            var bytes = new byte[output.Size];
            output.Seek(0);
            using var reader = new DataReader(output);
            await reader.LoadAsync((uint)output.Size);
            reader.ReadBytes(bytes);
            return bytes;
        }

        private async void Logout_Click(object sender, RoutedEventArgs e)
        {
            if (!await UiHelpers.ConfirmAsync(XamlRoot, "Đăng xuất", "Đăng xuất khỏi tài khoản này?", "Đăng xuất")) return;
            // Ngắt kết nối server và xoá phiên đăng nhập đã lưu
            LoggedOut?.Invoke();
        }
    }
}
