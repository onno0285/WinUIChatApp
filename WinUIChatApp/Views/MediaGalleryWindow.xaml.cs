using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using WinUIChatApp.Models;
using WinUIChatApp.Services;

namespace WinUIChatApp.Views
{
    // Cửa sổ "Ảnh, video và file" của một đoạn chat (ChatFilesSheet bên Android).
    // - File phương tiện: ảnh, GIF, video dạng lưới, chia theo tháng, mới nhất trên cùng. Bấm để xem ngay trong cửa sổ này.
    // - File: các tệp khác (zip, rar, pdf...), tải về thư mục Downloads, mở file, mở thư mục chứa file, xoá khỏi máy.
    // Dữ liệu lấy từ server theo từng trang (sự kiện list_media); mất kết nối thì lấy từ bản sao SQLite trên máy.
    // Mỗi đoạn chat chỉ mở một cửa sổ: bấm lần nữa thì đưa cửa sổ đang mở lên trước.
    public sealed partial class MediaGalleryWindow : Window
    {
        private static readonly Dictionary<string, MediaGalleryWindow> OpenWindows = new();

        private const int MediaPage = 45;
        private const int FilePage = 30;

        private readonly ChatClient _chat = ChatClient.Instance;
        private readonly ChatTarget _target;
        private readonly string _roomKey;

        private readonly ObservableCollection<MediaGroup> _mediaGroups = new();
        private readonly ObservableCollection<FileGroup> _fileGroups = new();
        private bool _filesTab;
        private string _kind = "media";
        private long _beforeId;
        private bool _hasMore = true;
        private bool _loading;
        private int _count;
        // Tăng mỗi lần đổi mục / bộ lọc, để bỏ kết quả của lần tải trước còn đang chạy
        private int _generation;
        private ScrollViewer? _mediaScroll;
        private ScrollViewer? _fileScroll;
        private readonly DispatcherQueueTimer _toastTimer;

        // Mở (hoặc đưa lên trước) cửa sổ kho ảnh của một đoạn chat.
        public static void Open(ChatTarget target, string chatName)
        {
            var key = target.RoomKey(ChatClient.Instance.Username);
            if (!OpenWindows.TryGetValue(key, out var w))
            {
                w = new MediaGalleryWindow(target, chatName);
                OpenWindows[key] = w;
            }
            if (w.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter p &&
                p.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized)
                p.Restore();
            w.Activate();
        }

        // Đóng hết (khi đóng cửa sổ chính hoặc đăng xuất).
        public static void CloseAll()
        {
            foreach (var w in OpenWindows.Values.ToList()) w.Close();
            OpenWindows.Clear();
        }

        private MediaGalleryWindow(ChatTarget target, string chatName)
        {
            _target = target;
            _roomKey = target.RoomKey(_chat.Username);
            InitializeComponent();

            Title = "Ảnh, video và file · " + chatName;
            txtChatName.Text = chatName;
            AppWindow.SetIcon("Assets/AppIcon.ico");
            AppWindow.Resize(new Windows.Graphics.SizeInt32(700, 780));

            mediaSource.Source = _mediaGroups;
            fileSource.Source = _fileGroups;
            offlineBar.IsOpen = false;
            mediaViewer.ShowToast = ShowToast;

            _toastTimer = DispatcherQueue.CreateTimer();
            _toastTimer.Interval = TimeSpan.FromSeconds(3);
            _toastTimer.IsRepeating = false;
            _toastTimer.Tick += (_, _) => toastBar.IsOpen = false;

            gridMedia.Loaded += (_, _) => _mediaScroll = HookScroll(gridMedia);
            listFiles.Loaded += (_, _) => _fileScroll = HookScroll(listFiles);

            Closed += (_, _) =>
            {
                _generation++;
                mediaViewer.Hide();
                if (OpenWindows.TryGetValue(_roomKey, out var w) && w == this) OpenWindows.Remove(_roomKey);
            };

            Reload();
        }

        // TẢI TỪNG TRANG

        private void Reload()
        {
            _generation++;
            _mediaGroups.Clear();
            _fileGroups.Clear();
            _beforeId = 0;
            _hasMore = true;
            _loading = false;
            _count = 0;
            offlineBar.IsOpen = false;
            _ = LoadMoreAsync();
        }

        private async Task LoadMoreAsync()
        {
            if (_loading || !_hasMore) return;
            _loading = true;
            var generation = _generation;
            var files = _filesTab;
            UpdateLoadingUi();

            var (items, more, offline) = await _chat.ListMediaAsync(
                _target, files ? "file" : _kind, _beforeId, files ? FilePage : MediaPage);
            if (generation != _generation) return; // đã đổi mục / đóng cửa sổ

            _loading = false;
            offlineBar.IsOpen = offline;
            foreach (var m in items)
            {
                if (files) AddFile(m);
                else AddMedia(m);
            }
            _count += items.Count;
            if (items.Count > 0) _beforeId = items.Min(m => m.Id);
            _hasMore = more && items.Count > 0;
            UpdateLoadingUi();

            // Trang đầu chưa đầy cửa sổ thì tải tiếp luôn
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                var sv = _filesTab ? _fileScroll : _mediaScroll;
                if (generation == _generation && _hasMore && !_loading && sv != null && sv.ScrollableHeight < 40)
                    _ = LoadMoreAsync();
            });
        }

        private void AddMedia(ChatMessage m)
        {
            var (key, label) = MonthOf(m);
            var group = _mediaGroups.LastOrDefault();
            if (group == null || group.Key != key)
            {
                group = new MediaGroup { Key = key, Label = label };
                _mediaGroups.Add(group);
            }
            group.Add(new MediaTile(m));
        }

        private void AddFile(ChatMessage m)
        {
            var (key, label) = MonthOf(m);
            var group = _fileGroups.LastOrDefault();
            if (group == null || group.Key != key)
            {
                group = new FileGroup { Key = key, Label = label };
                _fileGroups.Add(group);
            }
            group.Add(new FileRow(m));
        }

        // "Tháng 12" (năm nay) hoặc "Tháng 12, 2025".
        private static (int Key, string Label) MonthOf(ChatMessage m)
        {
            var t = m.LocalTime;
            var label = t.Year == DateTime.Now.Year ? $"Tháng {t.Month}" : $"Tháng {t.Month}, {t.Year}";
            return (t.Year * 12 + t.Month, label);
        }

        private void UpdateLoadingUi()
        {
            var first = _count == 0;
            progress.IsActive = _loading && first;
            progressMore.Visibility = _loading && !first ? Visibility.Visible : Visibility.Collapsed;
            var empty = !_loading && first;
            emptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            if (empty)
            {
                iconEmpty.Glyph = _filesTab ? "\uE8A5" : "\uE8B9";
                txtEmpty.Text = _filesTab ? "Chưa có file nào trong đoạn chat"
                    : _kind == "image" ? "Chưa có ảnh nào trong đoạn chat"
                    : _kind == "video" ? "Chưa có video nào trong đoạn chat"
                    : "Chưa có ảnh hoặc video nào trong đoạn chat";
            }
        }

        // Cuộn gần tới cuối thì tải trang tiếp theo.
        private ScrollViewer? HookScroll(DependencyObject list)
        {
            var sv = FindScrollViewer(list);
            if (sv != null)
            {
                sv.ViewChanged += (_, _) =>
                {
                    if (sv.VerticalOffset >= sv.ScrollableHeight - 300) _ = LoadMoreAsync();
                };
            }
            return sv;
        }

        private static ScrollViewer? FindScrollViewer(DependencyObject d)
        {
            if (d is ScrollViewer sv) return sv;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var found = FindScrollViewer(VisualTreeHelper.GetChild(d, i));
                if (found != null) return found;
            }
            return null;
        }

        // ĐỔI MỤC / BỘ LỌC

        private void Tabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
        {
            var files = sender.SelectedItem == tabFiles;
            if (files == _filesTab) return;
            _filesTab = files;
            gridMedia.Visibility = files ? Visibility.Collapsed : Visibility.Visible;
            listFiles.Visibility = files ? Visibility.Visible : Visibility.Collapsed;
            cboKind.Visibility = files ? Visibility.Collapsed : Visibility.Visible;
            Reload();
        }

        private void Kind_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var kind = (cboKind.SelectedItem as ComboBoxItem)?.Tag as string ?? "media";
            if (kind == _kind) return;
            _kind = kind;
            if (!_filesTab) Reload();
        }

        private void Refresh_Click(object sender, RoutedEventArgs e) => Reload();

        // XEM ẢNH / VIDEO

        private void Media_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is MediaTile tile) mediaViewer.Show(tile.Message);
        }

        // TỆP: TẢI VỀ / MỞ / XOÁ

        private static FileRow? RowOf(object sender) => (sender as FrameworkElement)?.DataContext as FileRow;

        private async void FileDownload_Click(object sender, RoutedEventArgs e)
        {
            if (RowOf(sender) is not { } row || row.Downloading) return;
            row.Downloading = true;
            var (path, error) = await FileDownloads.DownloadAsync(row.Message);
            row.Downloading = false;
            row.Path = path;
            ShowToast(error ?? "Đã lưu vào Downloads: " + System.IO.Path.GetFileName(path));
        }

        private void FileOpen_Click(object sender, RoutedEventArgs e)
        {
            if (RowOf(sender) is not { } row) return;
            if (FileDownloads.SavedPath(row.Message) is not { } path)
            {
                row.Path = null; // file đã bị xoá / di chuyển bên ngoài app
                ShowToast("Không thấy file trên máy, hãy tải lại");
                return;
            }
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch
            {
                ShowToast("Không có ứng dụng nào mở được loại file này");
            }
        }

        private void FileFolder_Click(object sender, RoutedEventArgs e)
        {
            if (RowOf(sender) is not { } row) return;
            if (FileDownloads.SavedPath(row.Message) is { } path) FileDownloads.OpenFolder(path);
            else
            {
                row.Path = null;
                ShowToast("Không thấy file trên máy, hãy tải lại");
            }
        }

        private async void FileDelete_Click(object sender, RoutedEventArgs e)
        {
            if (RowOf(sender) is not { } row || row.Path is not { } path) return;
            var ok = await UiHelpers.ConfirmAsync(root.XamlRoot, "Xoá khỏi máy",
                $"Xoá \"{row.Name}\" khỏi máy?\n\n{path}\n\nFile vẫn còn trong đoạn chat, có thể tải lại sau.", "Xoá");
            if (!ok) return;
            var error = FileDownloads.Delete(row.Message);
            if (error == null) row.Path = null;
            ShowToast(error ?? "Đã xoá khỏi máy");
        }

        private void ShowToast(string text)
        {
            toastBar.Message = text;
            toastBar.IsOpen = true;
            _toastTimer.Stop();
            _toastTimer.Start();
        }
    }

    // Một tháng trong lưới ảnh / video.
    public sealed class MediaGroup : ObservableCollection<MediaTile>
    {
        public int Key { get; init; }
        public string Label { get; init; } = "";
    }

    // Một tháng trong danh sách tệp.
    public sealed class FileGroup : ObservableCollection<FileRow>
    {
        public int Key { get; init; }
        public string Label { get; init; } = "";
    }

    // Một ô trong lưới ảnh / video.
    public sealed class MediaTile
    {
        public MediaTile(ChatMessage m)
        {
            Message = m;
            IsVideo = m.MessageType == "video";
            // Ảnh nhỏ: giải mã ở 280px cho nhẹ (ô chỉ 136px)
            if (!IsVideo) Thumb = new BitmapImage(new Uri(m.MediaUrl)) { DecodePixelWidth = 280 };
            Tooltip = (m.IsMine ? "Bạn" : m.Sender) + " · " + m.LocalTime.ToString("HH:mm dd/MM/yyyy");
        }

        public ChatMessage Message { get; }
        public bool IsVideo { get; }
        public ImageSource? Thumb { get; }
        public string Tooltip { get; }

        // Tên đọc cho trình đọc màn hình
        public override string ToString() => (IsVideo ? "Video · " : "Ảnh · ") + Tooltip;
    }

    // Một dòng trong danh sách tệp.
    public sealed class FileRow : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        public FileRow(ChatMessage m)
        {
            Message = m;
            Name = m.Text != "" ? m.Text : m.FileName;
            var ext = System.IO.Path.GetExtension(Name).TrimStart('.').ToUpperInvariant();
            Ext = ext == "" ? "FILE" : ext.Length > 4 ? ext[..4] : ext;
            var size = m.FileSize <= 0 ? ""
                : m.FileSize >= 1024 * 1024 ? $"{m.FileSize / 1024.0 / 1024.0:0.0} MB · "
                : $"{Math.Max(1, m.FileSize / 1024)} KB · ";
            Info = size + (m.IsMine ? "Bạn" : m.Sender) + " · " + m.LocalTime.ToString("dd/MM/yyyy");
            _path = FileDownloads.SavedPath(m);
        }

        public ChatMessage Message { get; }
        public string Name { get; }
        public string Ext { get; }
        public string Info { get; }

        private string? _path;
        // Đường dẫn đã lưu trên máy (null = chưa tải).
        public string? Path
        {
            get => _path;
            set { _path = value; Changed(); }
        }

        private bool _downloading;
        public bool Downloading
        {
            get => _downloading;
            set { _downloading = value; Changed(); }
        }

        public bool Saved => _path != null;
        public bool NotSaved => _path == null;
        public bool CanDownload => !_downloading;
        public string DownloadText => _downloading ? "Đang tải..." : "Tải về";
        public bool HasState => _path != null;
        public string StateText => _path == null ? "" : "Đã tải: " + _path;

        public override string ToString() => Name;

        private void Changed() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }
}
