using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Media.Core;
using Windows.System;
using WinUIChatApp.Models;
using WinUIChatApp.Services;

namespace WinUIChatApp.Views
{
    // Xem ảnh (phóng to, kéo) và phát video ngay trong app, kèm nút tải về.
    public sealed partial class MediaViewer : UserControl
    {
        private ChatMessage? _message;

        // Nơi hiện dòng thông báo "Đang tải về..." (mặc định ở cửa sổ chính; cửa sổ kho ảnh dùng thanh của nó).
        public Action<string> ShowToast { get; set; } = UiHelpers.Toast;

        public MediaViewer()
        {
            InitializeComponent();
            // Ảnh vừa khung khi chưa phóng to
            imageScroll.SizeChanged += (_, _) => FitImage();
        }

        public void Show(ChatMessage m)
        {
            _message = m;
            txtTitle.Text = m.IsMine ? "Bạn" : m.Sender;
            txtSubtitle.Text = m.LocalTime.ToString("HH:mm dd/MM/yyyy");
            txtError.Visibility = Visibility.Collapsed;
            var isVideo = m.MessageType == "video";
            btnZoomIn.Visibility = btnZoomOut.Visibility = isVideo ? Visibility.Collapsed : Visibility.Visible;

            if (isVideo)
            {
                imageScroll.Visibility = Visibility.Collapsed;
                player.Visibility = Visibility.Visible;
                player.Source = MediaSource.CreateFromUri(new Uri(m.MediaUrl));
                player.MediaPlayer.Play();
            }
            else
            {
                player.Visibility = Visibility.Collapsed;
                imageScroll.Visibility = Visibility.Visible;
                progress.IsActive = true;
                imageScroll.ChangeView(0, 0, 1, true);
                image.Source = new BitmapImage(new Uri(m.MediaUrl));
                FitImage();
            }
            Visibility = Visibility.Visible;
            Focus(FocusState.Programmatic);
        }

        public void Hide()
        {
            if (Visibility == Visibility.Collapsed) return;
            Visibility = Visibility.Collapsed;
            player.MediaPlayer?.Pause();
            player.Source = null;
            image.Source = null;
            progress.IsActive = false;
            _message = null;
        }

        private void FitImage()
        {
            image.MaxWidth = Math.Max(1, imageScroll.ActualWidth - 80);
            image.MaxHeight = Math.Max(1, imageScroll.ActualHeight - 40);
        }

        private void Image_Opened(object sender, RoutedEventArgs e) => progress.IsActive = false;

        private void Image_Failed(object sender, ExceptionRoutedEventArgs e)
        {
            progress.IsActive = false;
            txtError.Text = "Không tải được ảnh (mất kết nối server hoặc ảnh đã bị xoá)";
            txtError.Visibility = Visibility.Visible;
        }

        private void Zoom(float factor)
        {
            var z = Math.Clamp(imageScroll.ZoomFactor * factor, imageScroll.MinZoomFactor, imageScroll.MaxZoomFactor);
            imageScroll.ChangeView(null, null, z);
        }

        private void ZoomIn_Click(object sender, RoutedEventArgs e) => Zoom(1.5f);
        private void ZoomOut_Click(object sender, RoutedEventArgs e) => Zoom(1 / 1.5f);

        // Nhấn đúp: phóng to gấp đôi, nhấn đúp lần nữa thì về vừa khung.
        private void Image_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            if (imageScroll.ZoomFactor > 1.01f) imageScroll.ChangeView(0, 0, 1);
            else imageScroll.ChangeView(null, null, 2);
        }

        private async void Download_Click(object sender, RoutedEventArgs e)
        {
            var m = _message;
            if (m == null) return;
            ShowToast("Đang tải về...");
            var (path, error) = await FileDownloads.DownloadAsync(m);
            ShowToast(error ?? "Đã lưu vào Downloads: " + Path.GetFileName(path));
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Hide();

        private void Viewer_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Escape)
            {
                Hide();
                e.Handled = true;
            }
        }
    }
}
