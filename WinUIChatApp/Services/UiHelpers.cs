using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace WinUIChatApp.Services
{
    // Các hàm giao diện dùng chung: thông báo nhanh, hộp thoại xác nhận, chọn file.
    public static class UiHelpers
    {
        // Thay cho Toast bên Android: MainPage hiện dòng thông báo ở trên cùng.
        public static event Action<string>? ToastRequested;

        public static void Toast(string text) => ToastRequested?.Invoke(text);

        // Hộp thoại hỏi lại (giống MaterialAlertDialogBuilder). Trả về true nếu bấm nút chính.
        public static async Task<bool> ConfirmAsync(XamlRoot root, string title, string message, string primary, string close = "Huỷ")
        {
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = title,
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = primary,
                CloseButtonText = close,
                DefaultButton = ContentDialogButton.Primary,
            };
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }

        // Chọn một file trên máy. filters vd. [".jpg", ".png"]; null = mọi loại file.
        public static async Task<StorageFile?> PickFileAsync(IEnumerable<string>? filters)
        {
            var picker = new FileOpenPicker { ViewMode = PickerViewMode.Thumbnail };
            if (filters == null) picker.FileTypeFilter.Add("*");
            else foreach (var f in filters) picker.FileTypeFilter.Add(f);
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            return await picker.PickSingleFileAsync();
        }

        public static async Task<byte[]> ReadAllBytesAsync(StorageFile file)
        {
            var buffer = await FileIO.ReadBufferAsync(file);
            var bytes = new byte[buffer.Length];
            using var reader = Windows.Storage.Streams.DataReader.FromBuffer(buffer);
            reader.ReadBytes(bytes);
            return bytes;
        }

        // "vừa xong", "5 phút trước", "2 giờ trước", "3 ngày trước".
        public static string RelativeTime(long time)
        {
            var minutes = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - time) / 60000;
            if (minutes < 1) return "vừa xong";
            if (minutes < 60) return $"{minutes} phút trước";
            if (minutes < 24 * 60) return $"{minutes / 60} giờ trước";
            return $"{minutes / (24 * 60)} ngày trước";
        }

        // Giờ nếu là hôm nay, ngày/tháng nếu là ngày khác.
        public static string ShortTime(long timestamp)
        {
            if (timestamp <= 0) return "";
            var t = DateTimeOffset.FromUnixTimeMilliseconds(timestamp).LocalDateTime;
            return t.Date == DateTime.Today ? t.ToString("HH:mm") : t.ToString("dd/MM");
        }
    }
}
