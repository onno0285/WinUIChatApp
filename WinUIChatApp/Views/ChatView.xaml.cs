using System.Collections.ObjectModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Core;
using WinUIChatApp.Models;
using WinUIChatApp.Services;

namespace WinUIChatApp.Views
{
    // Đoạn chat đang mở (tương ứng MainActivity / activity_main.xml):
    // danh sách tin, gửi chữ / ảnh / video / tệp, sửa và thu hồi tin, đang soạn tin, đã xem, tải tin cũ.
    public sealed partial class ChatView : UserControl
    {
        private const long TypingTimeoutMs = 6000;
        private static readonly string[] ImageExt = { ".jpg", ".jpeg", ".png", ".gif", ".webp" };
        private static readonly string[] VideoExt = { ".mp4", ".3gp", ".webm", ".mkv", ".mov" };
        private static readonly string[] FileExt =
        {
            ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt",
            ".zip", ".rar", ".7z", ".mp3", ".m4a", ".wav",
        };
        private const long MaxUploadBytes = 50L * 1024 * 1024;

        // Người dùng bấm đóng đoạn chat.
        public event Action? Closed;
        // Vừa đánh dấu đã đọc (để cập nhật số tin chưa đọc ở danh sách).
        public event Action? RoomRead;
        // Đoạn chat vừa mở (vd. sau khi bấm Tham gia nhóm trong tin mời).
        public event Action<ChatTarget, string>? Opened;
        // Bấm vào ảnh / video: MainPage mở khung xem phủ cả cửa sổ.
        public event Action<ChatMessage>? MediaRequested;

        private ChatTarget? _target;
        private string _roomKey = "";
        private ObservableCollection<object> _items = new();
        private ScrollViewer? _scroll;
        private bool _hasMore = true;
        private bool _loadingOlder;
        // Đang ở cuối đoạn chat: ảnh tải xong (làm tin cao lên) thì cuộn tiếp xuống cuối
        private bool _stickToBottom = true;
        // Số lần còn được cuộn tiếp khi đang tự cuộn xuống cuối
        private int _autoScrollTries;

        // Người đang soạn tin: tên -> thời điểm nhận "typing"
        private readonly Dictionary<string, long> _typingUsers = new();
        private bool _typingSent;
        private long _lastTypingSentAt;
        private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _stopTyping;
        private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _ticker;

        // Ai đã xem tới tin nào: username -> lastId
        private Dictionary<string, long> _reads = new();
        private ChatMessage? _statusMessage;
        private ChatMessage? _editing;

        private ChatClient Chat => ChatClient.Instance;
        private string Me => Chat.Username;

        public string? ActiveRoomKey => _target == null ? null : _roomKey;

        public ChatView()
        {
            InitializeComponent();

            // Báo "đang soạn tin" tự tắt sau 4 giây không gõ
            _stopTyping = DispatcherQueue.CreateTimer();
            _stopTyping.Interval = TimeSpan.FromSeconds(4);
            _stopTyping.IsRepeating = false;
            _stopTyping.Tick += (_, _) => SendTypingStopped();

            // Cập nhật "hoạt động X phút trước" và bỏ "đang soạn tin" đã quá lâu
            _ticker = DispatcherQueue.CreateTimer();
            _ticker.Interval = TimeSpan.FromSeconds(2);
            _ticker.Tick += (_, _) =>
            {
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var stale = _typingUsers.Where(p => now - p.Value > TypingTimeoutMs).Select(p => p.Key).ToList();
                foreach (var k in stale) _typingUsers.Remove(k);
                if (stale.Count > 0) UpdateTypingUi();
                RefreshHeader();
            };

            Chat.MessageAdded += OnMessageAdded;
            Chat.MessageUpdated += OnMessageUpdated;
            Chat.Typing += OnTyping;
            Chat.ReadUpdate += OnReadUpdate;
            Chat.ConnectionChanged += OnConnectionChanged;
            Chat.PendingChanged += OnPendingChanged;

            // Ctrl+F: mở ô tìm tin nhắn
            var find = new KeyboardAccelerator { Key = VirtualKey.F, Modifiers = VirtualKeyModifiers.Control };
            find.Invoked += (_, e) =>
            {
                if (_target == null) return;
                ShowSearch();
                e.Handled = true;
            };
            KeyboardAccelerators.Add(find);
        }

        public void Detach()
        {
            Chat.MessageAdded -= OnMessageAdded;
            Chat.MessageUpdated -= OnMessageUpdated;
            Chat.Typing -= OnTyping;
            Chat.ReadUpdate -= OnReadUpdate;
            Chat.ConnectionChanged -= OnConnectionChanged;
            Chat.PendingChanged -= OnPendingChanged;
            _ticker.Stop();
            _stopTyping.Stop();
        }

        // MỞ / ĐÓNG ĐOẠN CHAT

        public void Open(ChatTarget target, string name)
        {
            var key = target.RoomKey(Me);
            if (_target != null && key == _roomKey) return;

            SendTypingStopped();
            CancelEdit();
            _target = target;
            _roomKey = key;
            _hasMore = true;
            _typingUsers.Clear();
            _reads = new();
            _statusMessage = null;

            emptyState.Visibility = Visibility.Collapsed;
            chatRoot.Visibility = Visibility.Visible;
            layoutTyping.Visibility = Visibility.Collapsed;
            txtMessage.Text = "";
            HideSearch();
            SetupHeader(name);

            _items = new ObservableCollection<object>(BuildItems(AllMessages()));
            listMessages.ItemsSource = _items;
            UpdateEmpty();
            ScrollToBottom();
            MarkRead();
            _ = RefreshReadsAsync();
            _ticker.Start();
            txtMessage.Focus(FocusState.Programmatic);

            // Máy mới đăng nhập chỉ có ít tin gần nhất: tải thêm tin cũ cho đầy màn hình
            if (Chat.MessagesOf(_roomKey).Count < 20) _ = LoadOlderAsync();
        }

        public void Close()
        {
            SendTypingStopped();
            CancelEdit();
            HideSearch();
            _target = null;
            _roomKey = "";
            _ticker.Stop();
            chatRoot.Visibility = Visibility.Collapsed;
            emptyState.Visibility = Visibility.Visible;
            listMessages.ItemsSource = null;
            Closed?.Invoke();
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        // HEADER

        private void SetupHeader(string name)
        {
            var t = _target!;
            txtChatTitle.Text = t.IsPublic ? "Phòng hoạt động chung" : name;
            btnGroupMenu.Visibility = t.IsGroup ? Visibility.Visible : Visibility.Collapsed;
            groupIcon.Visibility = t.IsDm ? Visibility.Collapsed : Visibility.Visible;
            imgChatAvatar.Visibility = t.IsDm ? Visibility.Visible : Visibility.Collapsed;
            if (t.IsDm)
            {
                imgChatAvatar.DisplayName = t.Target;
                imgChatAvatar.ProfilePicture = AvatarCache.Get(t.Target);
            }
            RefreshHeader();
        }

        // Dòng trạng thái dưới tên: đang hoạt động / hoạt động X phút trước / đang soạn tin / số thành viên.
        public void RefreshHeader()
        {
            var t = _target;
            if (t == null) return;
            if (t.IsGroup)
            {
                var group = Chat.GroupById(t.GroupId);
                if (group != null)
                {
                    txtChatTitle.Text = group.Name;
                    var online = group.Members.Count(n => n == Me || Chat.UserByName(n)?.Online == true);
                    txtChatStatus.Text = $"{group.Members.Count} thành viên · {online} đang online";
                }
                else
                {
                    txtChatStatus.Text = "Bạn không còn ở trong nhóm này";
                }
                dotChatOnline.Visibility = Visibility.Collapsed;
            }
            else if (t.IsDm)
            {
                var user = Chat.UserByName(t.Target);
                dotChatOnline.Visibility = user?.Online == true ? Visibility.Visible : Visibility.Collapsed;
                imgChatAvatar.ProfilePicture = AvatarCache.Get(t.Target);
                txtChatStatus.Text = _typingUsers.Count > 0 ? "đang soạn tin..."
                    : user == null ? ""
                    : user.Online ? "Đang hoạt động"
                    : user.LastSeen > 0 ? "Hoạt động " + UiHelpers.RelativeTime(user.LastSeen)
                    : "Không hoạt động";
            }
            else
            {
                dotChatOnline.Visibility = Visibility.Collapsed;
                txtChatStatus.Text = $"{Chat.Users.Count(u => u.Online) + 1} người đang online";
            }
            if (!Chat.IsConnected) txtChatStatus.Text = "Đang kết nối lại...";
        }

        private void OnConnectionChanged(bool connected)
        {
            RefreshHeader();
            if (connected && _target != null) _ = RefreshReadsAsync();
        }

        // DANH SÁCH TIN

        // Tạo các dòng hiển thị, chèn dòng ngày khi sang ngày mới.
        private static List<object> BuildItems(IEnumerable<ChatMessage> messages, DateTime? previousDay = null)
        {
            var result = new List<object>();
            var day = previousDay;
            foreach (var m in messages)
            {
                var d = m.LocalTime.Date;
                if (day != d)
                {
                    result.Add(new DateItem { Label = DateLabel(d) });
                    day = d;
                }
                result.Add(m);
            }
            return result;
        }

        private static string DateLabel(DateTime d)
        {
            if (d == DateTime.Today) return "Hôm nay";
            if (d == DateTime.Today.AddDays(-1)) return "Hôm qua";
            return d.ToString("dd/MM/yyyy");
        }

        // Tin đã lưu trên server, rồi tới các tin chưa gửi được (luôn nằm cuối).
        private IEnumerable<ChatMessage> AllMessages() => Chat.MessagesOf(_roomKey).Concat(Chat.PendingOf(_roomKey));

        private ChatMessage? LastShown => _items.OfType<ChatMessage>().LastOrDefault(m => !m.IsPending);
        private ChatMessage? FirstShown => _items.OfType<ChatMessage>().FirstOrDefault(m => !m.IsPending);

        // Vị trí tin chưa gửi đầu tiên (tin mới từ server được chèn trước nó).
        private int FirstPendingIndex()
        {
            for (var i = 0; i < _items.Count; i++)
                if (_items[i] is ChatMessage { IsPending: true })
                    return i > 0 && _items[i - 1] is DateItem ? i - 1 : i;
            return _items.Count;
        }

        // Chèn tin vào vị trí index, thêm dòng ngày nếu khác ngày với tin đứng trước.
        private void InsertWithDate(int index, ChatMessage m)
        {
            var before = _items.Take(index).OfType<ChatMessage>().LastOrDefault();
            if (before == null || before.LocalTime.Date != m.LocalTime.Date)
                _items.Insert(index++, new DateItem { Label = DateLabel(m.LocalTime.Date) });
            _items.Insert(index, m);
            // Tin đứng sau cùng ngày mà có dòng ngày lặp: bỏ dòng đó
            if (index + 2 < _items.Count && _items[index + 1] is DateItem && _items[index + 2] is ChatMessage next
                && next.LocalTime.Date == m.LocalTime.Date)
                _items.RemoveAt(index + 1);
        }

        private void OnMessageAdded(ChatMessage m)
        {
            if (_target == null || m.RoomKey != _roomKey) return;
            var last = LastShown;
            // Tin cũ tải khi cuộn lên được LoadOlderAsync chèn lên đầu
            if (last != null && m.Id < last.Id) return;

            var nearBottom = IsNearBottom();
            InsertWithDate(FirstPendingIndex(), m);
            UpdateEmpty();

            // Người kia gửi tin thì thôi hiện "đang soạn tin"
            if (_typingUsers.Remove(m.Sender)) UpdateTypingUi();
            if (nearBottom || m.IsMine) ScrollToBottom();
            MarkRead();
            ApplyStatuses();
        }

        private void OnMessageUpdated(ChatMessage m)
        {
            // Tin đã hiện trên màn hình tự cập nhật (ChatMessage báo PropertyChanged);
            // chỉ cần thôi sửa nếu tin đang sửa vừa bị thu hồi
            if (_editing == m && m.Recalled) CancelEdit();
        }

        // Tin chưa gửi: vừa gửi thì hiện ở cuối; gửi xong hoặc bị xoá thì bỏ khỏi danh sách.
        private void OnPendingChanged(ChatMessage m)
        {
            if (_target == null || m.RoomKey != _roomKey) return;
            var index = _items.IndexOf(m);
            if (m.IsPending)
            {
                if (index >= 0) return; // chỉ đổi trạng thái: tin tự cập nhật
                InsertWithDate(_items.Count, m);
                UpdateEmpty();
                ScrollToBottom();
                return;
            }
            if (index < 0) return;
            _items.RemoveAt(index);
            // Dòng ngày không còn tin nào phía sau: bỏ luôn
            if (index > 0 && _items[index - 1] is DateItem && (index == _items.Count || _items[index] is DateItem))
                _items.RemoveAt(index - 1);
            UpdateEmpty();
        }

        private void UpdateEmpty() =>
            layoutEmpty.Visibility = _items.Count == 0 && !_loadingOlder ? Visibility.Visible : Visibility.Collapsed;

        private void ListMessages_Loaded(object sender, RoutedEventArgs e) => EnsureScroll();

        // Lấy ScrollViewer bên trong danh sách tin. Lúc trang mới mở, khung chat còn ẩn nên
        // danh sách chưa dựng xong: phải tìm lại khi đã hiện.
        private void EnsureScroll()
        {
            if (_scroll != null) return;
            _scroll = FindChild<ScrollViewer>(listMessages);
            if (_scroll != null) _scroll.ViewChanged += Scroll_ViewChanged;
        }

        private void Scroll_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
        {
            if (_scroll == null) return;
            btnScrollDown.Visibility = _scroll.ScrollableHeight - _scroll.VerticalOffset > 400
                ? Visibility.Visible : Visibility.Collapsed;
            if (!e.IsIntermediate && _autoScrollTries == 0) _stickToBottom = IsNearBottom();
            // Cuộn gần lên đầu: tải tin cũ hơn
            if (_scroll.VerticalOffset < 80 && _hasMore && !_loadingOlder && _target != null) _ = LoadOlderAsync();
        }

        private bool IsNearBottom() => _scroll == null || _scroll.ScrollableHeight - _scroll.VerticalOffset < 150;

        private void ScrollToBottom()
        {
            _stickToBottom = true;
            var start = _autoScrollTries == 0;
            _autoScrollTries = 40;
            if (start) ScrollToBottomStep();
        }

        // Danh sách chỉ đo chiều cao tin khi tin hiện ra, nên cuộn một lần có thể chưa tới cuối:
        // đợi danh sách vẽ xong rồi cuộn tiếp cho tới khi chạm cuối.
        private void ScrollToBottomStep()
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (_items.Count == 0 || _autoScrollTries <= 0)
                {
                    _autoScrollTries = 0;
                    return;
                }
                _autoScrollTries--;
                listMessages.UpdateLayout();
                EnsureScroll();
                if (_scroll == null)
                {
                    listMessages.ScrollIntoView(_items[^1]);
                    _autoScrollTries = 0;
                    return;
                }
                _scroll.ChangeView(null, _scroll.ScrollableHeight, null, true);
                if (_scroll.ScrollableHeight - _scroll.VerticalOffset > 2) ScrollToBottomStep();
                else _autoScrollTries = 0;
            });
        }

        private void ScrollDown_Click(object sender, RoutedEventArgs e) => ScrollToBottom();

        private void Image_Opened(object sender, RoutedEventArgs e)
        {
            if (_stickToBottom) ScrollToBottom();
        }

        // Tải tin cũ hơn tin đầu tiên đang hiện (cuộn lên).
        private async Task LoadOlderAsync()
        {
            var target = _target;
            if (target == null || _loadingOlder || !_hasMore) return;
            _loadingOlder = true;
            progressOlder.IsActive = true;
            var first = FirstShown;
            var (count, hasMore) = await Chat.LoadHistoryAsync(target, first?.Id ?? 0);
            progressOlder.IsActive = false;
            _loadingOlder = false;
            if (_target != target) return;
            if (count < 0)
            {
                UpdateEmpty();
                return; // mất kết nối: lần cuộn sau thử lại
            }
            _hasMore = hasMore;

            // Các tin mới tải về nằm trước tin đầu tiên đang hiện
            var older = Chat.MessagesOf(_roomKey).Where(m => first == null || m.Id < first.Id).ToList();
            if (first == null)
            {
                var index = FirstPendingIndex();
                foreach (var item in BuildItems(Chat.MessagesOf(_roomKey).Where(m => !_items.Contains(m)))) _items.Insert(index++, item);
                ScrollToBottom();
            }
            else if (older.Count > 0)
            {
                var batch = BuildItems(older);
                // Ngày cuối của phần mới tải trùng ngày đầu đang hiện: bỏ dòng ngày bị lặp
                if (_items.Count > 0 && _items[0] is DateItem && older[^1].LocalTime.Date == first.LocalTime.Date)
                    _items.RemoveAt(0);
                for (var i = batch.Count - 1; i >= 0; i--) _items.Insert(0, batch[i]);
            }
            UpdateEmpty();
            ApplyStatuses();
        }

        // ĐÃ XEM

        // Đã xem tới tin cuối cùng của cuộc trò chuyện.
        private void MarkRead()
        {
            if (_target == null) return;
            var last = Chat.LastMessageOf(_roomKey);
            if (last == null) return;
            Chat.MarkRead(_target, last.Id);
            RoomRead?.Invoke();
        }

        private async Task RefreshReadsAsync()
        {
            var target = _target;
            if (target == null || target.IsPublic) return;
            var reads = await Chat.GetReadsAsync(target);
            if (reads == null || _target != target) return;
            _reads = reads;
            ApplyStatuses();
        }

        private void OnReadUpdate(string roomKey, string username, long lastId)
        {
            if (_target == null || roomKey != _roomKey) return;
            _reads[username] = Math.Max(lastId, _reads.GetValueOrDefault(username));
            ApplyStatuses();
        }

        // "Đã gửi" / "Đã xem" dưới tin cuối cùng của mình (phòng chung đông người: không báo).
        private void ApplyStatuses()
        {
            if (_target == null || _target.IsPublic) return;
            var mine = _items.OfType<ChatMessage>().LastOrDefault(m => m.IsMine && !m.IsSystem && !m.IsPending);
            if (_statusMessage != null && _statusMessage != mine) _statusMessage.Status = "";
            _statusMessage = mine;
            if (mine == null) return;
            if (_target.IsDm)
            {
                mine.Status = _reads.GetValueOrDefault(_target.Target) >= mine.Id ? "Đã xem" : "Đã gửi";
            }
            else
            {
                var seen = _reads.Count(p => p.Key != Me && p.Value >= mine.Id);
                mine.Status = seen > 0 ? $"Đã xem bởi {seen} người" : "Đã gửi";
            }
        }

        // ĐANG SOẠN TIN

        private void OnTyping(string roomKey, string from, bool typing)
        {
            if (_target == null || roomKey != _roomKey || from == Me) return;
            if (typing) _typingUsers[from] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            else _typingUsers.Remove(from);
            UpdateTypingUi();
        }

        private void UpdateTypingUi()
        {
            if (_typingUsers.Count == 0)
            {
                layoutTyping.Visibility = Visibility.Collapsed;
            }
            else
            {
                var names = _typingUsers.Keys.ToList();
                txtTyping.Text = _target?.IsDm == true ? "đang soạn tin"
                    : names.Count == 1 ? $"{names[0]} đang soạn tin"
                    : $"{names[0]} và {names.Count - 1} người khác đang soạn tin";
                layoutTyping.Visibility = Visibility.Visible;
            }
            RefreshHeader();
        }

        // Ô NHẬP TIN

        private void Message_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_editing != null || _target == null) return;
            if (string.IsNullOrWhiteSpace(txtMessage.Text))
            {
                SendTypingStopped();
                return;
            }
            // Báo "đang soạn tin" cho người kia, tự tắt sau 4 giây không gõ
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (!_typingSent || now - _lastTypingSentAt > 3000)
            {
                Chat.SendTyping(_target, true);
                _typingSent = true;
                _lastTypingSentAt = now;
            }
            _stopTyping.Stop();
            _stopTyping.Start();
        }

        private void SendTypingStopped()
        {
            _stopTyping.Stop();
            if (_typingSent && _target != null) Chat.SendTyping(_target, false);
            _typingSent = false;
        }

        // Enter để gửi, Shift+Enter để xuống dòng, Esc để huỷ sửa.
        private void Message_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Escape && _editing != null)
            {
                CancelEdit();
                e.Handled = true;
                return;
            }
            if (e.Key != VirtualKey.Enter) return;
            var shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down);
            if (shift) return;
            e.Handled = true;
            _ = SendAsync();
        }

        private void Send_Click(object sender, RoutedEventArgs e) => _ = SendAsync();

        private async Task SendAsync()
        {
            var target = _target;
            var text = txtMessage.Text.Trim();
            if (target == null || text.Length == 0) return;

            var edit = _editing;
            if (edit != null)
            {
                var error = await Chat.EditMessageAsync(edit.Id, text);
                if (error != null) UiHelpers.Toast(error);
                else CancelEdit();
                return;
            }

            SendTypingStopped();
            // Có mạng thì gửi ngay; khi server lưu xong và gửi lại, tin hiện lên danh sách
            var sentNow = Chat.SendText(target, text);
            txtMessage.Text = "";
            if (!sentNow) UiHelpers.Toast("Đang mất kết nối, tin sẽ tự gửi khi có mạng");
        }

        // GỬI ẢNH / VIDEO / TỆP

        private void AttachImage_Click(object sender, RoutedEventArgs e) => _ = AttachAsync(ImageExt);
        private void AttachVideo_Click(object sender, RoutedEventArgs e) => _ = AttachAsync(VideoExt);
        private void AttachFile_Click(object sender, RoutedEventArgs e) => _ = AttachAsync(FileExt);

        private async Task AttachAsync(string[] filters)
        {
            var target = _target;
            if (target == null) return;
            var file = await UiHelpers.PickFileAsync(filters);
            if (file == null) return;
            var props = await file.GetBasicPropertiesAsync();
            if (props.Size > (ulong)MaxUploadBytes)
            {
                UiHelpers.Toast("File quá lớn (tối đa 50 MB)");
                return;
            }
            var data = await UiHelpers.ReadAllBytesAsync(file);
            // Tin hiện ngay với "Đang gửi..."; tải lên lỗi thì thành "Gửi lỗi" để gửi lại
            if (!Chat.SendFile(target, file.Name, data)) UiHelpers.Toast("Đang mất kết nối, file sẽ tự gửi khi có mạng");
        }

        // XEM ẢNH / VIDEO, TẢI TỆP

        // Bấm vào ảnh / video: xem ngay trong app. Bấm vào tệp: tải về Downloads rồi mở.
        private void Attachment_Click(object sender, RoutedEventArgs e) => OpenMedia(sender);

        private void OpenMedia(object sender)
        {
            if ((sender as FrameworkElement)?.DataContext is ChatMessage m) OpenMedia(m);
        }

        private void OpenMedia(ChatMessage m)
        {
            if (m.FileName == "" || m.Recalled) return;
            if (m.MessageType is "image" or "video") MediaRequested?.Invoke(m);
            else _ = DownloadAsync(m, open: true);
        }

        private static async Task DownloadAsync(ChatMessage m, bool open)
        {
            UiHelpers.Toast("Đang tải về...");
            var (path, error) = await FileDownloads.DownloadAsync(m);
            if (error != null)
            {
                UiHelpers.Toast(error);
                return;
            }
            UiHelpers.Toast("Đã lưu vào Downloads: " + Path.GetFileName(path));
            if (!open) return;
            // Mở bằng ứng dụng phù hợp trên máy (Word, PDF...)
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
            if (!await Launcher.LaunchFileAsync(file)) UiHelpers.Toast("Không có ứng dụng nào mở được loại tệp này");
        }

        // TÌM TIN NHẮN

        // Kho ảnh / video / file của đoạn chat (ChatFilesSheet bên Android), mở trong cửa sổ Windows riêng.
        private void Gallery_Click(object sender, RoutedEventArgs e)
        {
            if (_target != null) MediaGalleryWindow.Open(_target, txtChatTitle.Text);
        }

        private void Search_Click(object sender, RoutedEventArgs e)
        {
            if (layoutSearch.Visibility == Visibility.Visible) HideSearch();
            else ShowSearch();
        }

        private void ShowSearch()
        {
            layoutSearch.Visibility = Visibility.Visible;
            txtSearch.Focus(FocusState.Programmatic);
            txtSearch.SelectAll();
        }

        private void HideSearch()
        {
            layoutSearch.Visibility = Visibility.Collapsed;
            searchResults.Visibility = Visibility.Collapsed;
            listSearch.ItemsSource = null;
            txtSearch.Text = "";
        }

        private void SearchClose_Click(object sender, RoutedEventArgs e) => HideSearch();
        private void SearchGo_Click(object sender, RoutedEventArgs e) => _ = RunSearchAsync(txtSearch.Text.Trim());

        // Enter để tìm, Esc để đóng.
        private void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Escape)
            {
                HideSearch();
                txtMessage.Focus(FocusState.Programmatic);
                e.Handled = true;
            }
            else if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                _ = RunSearchAsync(txtSearch.Text.Trim());
            }
        }

        // Tìm trên server (giống Android): tin chữ và tên tệp, tối đa 50 kết quả mới nhất.
        private async Task RunSearchAsync(string query)
        {
            var target = _target;
            if (target == null || query.Length == 0) return;
            var results = await Chat.SearchMessagesAsync(target, query);
            if (_target != target) return;
            if (results == null)
            {
                UiHelpers.Toast("Cần kết nối server để tìm kiếm");
                return;
            }
            txtSearchTitle.Text = results.Count == 0
                ? $"Không tìm thấy tin nào có “{query}”"
                : $"{results.Count} kết quả cho “{query}”";
            listSearch.ItemsSource = results;
            searchResults.Visibility = Visibility.Visible;
        }

        private void SearchResult_Click(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is not ChatMessage r) return;
            searchResults.Visibility = Visibility.Collapsed;
            _ = JumpToAsync(r.Id);
        }

        // Cuộn tới tin có id này (tải thêm tin cũ nếu chưa có) và làm nổi tin đó.
        private async Task JumpToAsync(long id)
        {
            var target = _target;
            if (target == null) return;
            if (!_items.OfType<ChatMessage>().Any(m => m.Id == id))
            {
                var (count, _) = await Chat.LoadHistoryAsync(target, FirstShown?.Id ?? 0, sinceId: id);
                if (_target != target) return;
                if (count < 0)
                {
                    UiHelpers.Toast("Chưa kết nối được server");
                    return;
                }
                _items = new ObservableCollection<object>(BuildItems(AllMessages()));
                listMessages.ItemsSource = _items;
                ApplyStatuses();
            }
            var msg = _items.OfType<ChatMessage>().FirstOrDefault(m => m.Id == id);
            if (msg == null)
            {
                UiHelpers.Toast("Không tìm thấy tin này");
                return;
            }
            _stickToBottom = false;
            _autoScrollTries = 0;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                listMessages.UpdateLayout();
                listMessages.ScrollIntoView(msg, ScrollIntoViewAlignment.Leading);
            });
            msg.Highlighted = true;
            await Task.Delay(1800);
            msg.Highlighted = false;
        }

        // SỬA / THU HỒI / SAO CHÉP

        private void Message_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not ChatMessage m) return;
            if (m.IsSystem || m.Recalled) return;

            var menu = new MenuFlyout();
            void Add(string text, string glyph, Action run)
            {
                var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
                item.Click += (_, _) => run();
                menu.Items.Add(item);
            }
            void CopyText()
            {
                var data = new DataPackage();
                data.SetText(m.Text);
                Clipboard.SetContent(data);
                UiHelpers.Toast("Đã sao chép");
            }

            if (m.IsPending)
            {
                // Tin chưa gửi được (bottom_sheet_message_actions bên Android)
                if (m.MessageType == "text") Add("Sao chép", "\uE8C8", CopyText);
                if (m.IsFailed) Add("Gửi lại", "\uE72C", () => Chat.Resend(m));
                Add("Xoá tin chưa gửi", "\uE74D", () => Chat.DeletePending(m));
            }
            else
            {
                if (m.MessageType is "text" or "file" or "group_invite") Add("Sao chép", "\uE8C8", CopyText);
                if (m.IsImage || m.IsAttachment)
                {
                    Add("Mở", "\uE8A7", () => OpenMedia(m));
                    Add("Tải về", "\uE896", () => _ = DownloadAsync(m, open: false));
                }
                if (m.IsMine && m.MessageType == "text") Add("Sửa", "\uE70F", () => StartEdit(m));
                if (m.IsMine) Add("Thu hồi", "\uE7A7", () => _ = ConfirmRecallAsync(m));
            }

            if (menu.Items.Count == 0) return;
            menu.ShowAt((FrameworkElement)sender, e.GetPosition((FrameworkElement)sender));
            e.Handled = true;
        }

        private void StartEdit(ChatMessage m)
        {
            _editing = m;
            SendTypingStopped();
            layoutEditBar.Visibility = Visibility.Visible;
            txtEditPreview.Text = m.Text;
            txtMessage.Text = m.Text;
            txtMessage.SelectionStart = txtMessage.Text.Length;
            txtMessage.Focus(FocusState.Programmatic);
        }

        private void CancelEdit()
        {
            if (_editing == null) return;
            _editing = null;
            layoutEditBar.Visibility = Visibility.Collapsed;
            txtMessage.Text = "";
        }

        private void EditCancel_Click(object sender, RoutedEventArgs e) => CancelEdit();

        private async Task ConfirmRecallAsync(ChatMessage m)
        {
            if (!await UiHelpers.ConfirmAsync(XamlRoot, "Thu hồi tin nhắn",
                    "Tin nhắn sẽ bị thu hồi với mọi người trong cuộc trò chuyện.", "Thu hồi")) return;
            var error = await Chat.RecallMessageAsync(m.Id);
            if (error != null) UiHelpers.Toast(error);
        }

        // LỜI MỜI VÀO NHÓM TRONG TIN RIÊNG

        private void InviteAccept_Click(object sender, RoutedEventArgs e) => _ = AnswerInviteAsync(sender, true);
        private void InviteDecline_Click(object sender, RoutedEventArgs e) => _ = AnswerInviteAsync(sender, false);

        // Bấm Tham gia / Từ chối trên lời mời vào nhóm trong tin nhắn riêng.
        private async Task AnswerInviteAsync(object sender, bool accept)
        {
            if ((sender as FrameworkElement)?.DataContext is not ChatMessage m) return;
            var invite = Chat.Invites.FirstOrDefault(i => i.Id == m.InviteId);
            var res = await Chat.RespondInviteAsync(m.InviteId, accept);
            if (res == null || !res.Value.Bool("ok"))
            {
                UiHelpers.Toast(res?.Str("error") is { Length: > 0 } err ? err : "Chưa kết nối được server");
                return;
            }
            if (!accept)
            {
                UiHelpers.Toast("Đã từ chối lời mời");
                return;
            }
            var groupId = res.Value.Long("groupId");
            var name = invite?.GroupName ?? "Nhóm";
            Open(ChatTarget.Group(groupId), name);
            Opened?.Invoke(ChatTarget.Group(groupId), name);
        }

        // MENU NHÓM

        // Thành viên nhóm (trưởng nhóm, mình, người đang online lên đầu), mời thêm, rời nhóm.
        private void GroupMenu_Click(object sender, RoutedEventArgs e)
        {
            if (_target?.IsGroup != true) return;
            var group = Chat.GroupById(_target.GroupId);
            if (group == null)
            {
                UiHelpers.Toast("Bạn không còn ở trong nhóm này");
                return;
            }

            var online = group.Members.Count(n => n == Me || Chat.UserByName(n)?.Online == true);
            var panel = new StackPanel { Width = 300, Spacing = 6 };
            panel.Children.Add(new TextBlock { Text = group.Name, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.Bold });
            panel.Children.Add(new TextBlock
            {
                Text = $"{group.Members.Count} thành viên · {online} đang online",
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["TextSecondaryBrush"],
                Margin = new Thickness(0, 0, 0, 6),
            });

            var members = group.Members
                .OrderBy(n => n != group.Owner)
                .ThenBy(n => n != Me)
                .ThenBy(n => Chat.UserByName(n)?.Online != true)
                .ThenBy(n => n.ToLowerInvariant());
            var list = new StackPanel { Spacing = 8 };
            foreach (var name in members)
            {
                var user = Chat.UserByName(name);
                var isOnline = name == Me || user?.Online == true;
                var row = new Grid { ColumnSpacing = 10 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(new PersonPicture { Width = 36, Height = 36, DisplayName = name, ProfilePicture = AvatarCache.Get(name) });
                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                info.Children.Add(new TextBlock
                {
                    Text = (name == Me ? $"{name} (bạn)" : name) + (name == group.Owner ? " · Trưởng nhóm" : ""),
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                });
                info.Children.Add(new TextBlock
                {
                    Text = isOnline ? "Đang hoạt động"
                        : (user?.LastSeen ?? 0) > 0 ? "Hoạt động " + UiHelpers.RelativeTime(user!.LastSeen)
                        : "Không hoạt động",
                    FontSize = 12,
                    Foreground = (Brush)Application.Current.Resources[isOnline ? "OnlineBrush" : "TextSecondaryBrush"],
                });
                Grid.SetColumn(info, 1);
                row.Children.Add(info);
                list.Children.Add(row);
            }
            panel.Children.Add(new ScrollViewer { Content = list, MaxHeight = 320 });

            var flyout = new Flyout { Content = panel };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 10, 0, 0) };
            var invite = new Button { Content = "Mời thêm", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
            invite.Click += async (_, _) =>
            {
                flyout.Hide();
                await GroupDialogs.InviteAsync(XamlRoot, group.Id);
            };
            var leave = new Button { Content = "Rời nhóm", Foreground = (Brush)Application.Current.Resources["ErrorBrush"] };
            leave.Click += async (_, _) =>
            {
                flyout.Hide();
                await ConfirmLeaveAsync(group);
            };
            buttons.Children.Add(invite);
            buttons.Children.Add(leave);
            panel.Children.Add(buttons);
            flyout.ShowAt(btnGroupMenu);
        }

        private async Task ConfirmLeaveAsync(GroupInfo group)
        {
            var note = group.Members.Count <= 1 ? "\n\nBạn là người cuối cùng: nhóm và toàn bộ tin nhắn sẽ bị xoá." : "";
            if (!await UiHelpers.ConfirmAsync(XamlRoot, "Rời nhóm", $"Rời khỏi nhóm \"{group.Name}\"?{note}", "Rời nhóm", "Không")) return;
            var res = await Chat.LeaveGroupAsync(group.Id);
            if (res == null || !res.Value.Bool("ok"))
            {
                UiHelpers.Toast("Chưa kết nối được server");
                return;
            }
            UiHelpers.Toast("Đã rời nhóm");
            Close();
        }

        private static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T found) return found;
                var deeper = FindChild<T>(child);
                if (deeper != null) return deeper;
            }
            return null;
        }
    }
}
