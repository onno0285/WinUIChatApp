using System.ComponentModel;
using System.Text.Json;
using Microsoft.UI.Xaml.Media;
using WinUIChatApp.Services;

namespace WinUIChatApp.Models
{
    // Một tài khoản khác trên server, kèm trạng thái kết bạn nhìn từ phía mình.
    public class UserInfo
    {
        public string Username { get; set; } = "";
        public bool Online { get; set; }
        // none | sent_pending | received_pending | accepted
        public string Friendship { get; set; } = "none";
        public long AvatarVersion { get; set; }
        public long LastSeen { get; set; }

        public static UserInfo From(JsonElement o) => new()
        {
            Username = o.Str("username"),
            Online = o.Bool("online"),
            Friendship = o.Str("friendship", "none"),
            AvatarVersion = o.Long("avatarVersion"),
            LastSeen = o.Long("lastSeen"),
        };
    }

    // Nhóm mình đang ở, kèm thành viên.
    public class GroupInfo
    {
        public long Id { get; set; }
        public string Name { get; set; } = "";
        public string Owner { get; set; } = "";
        public List<string> Members { get; set; } = new();

        public static GroupInfo From(JsonElement o) => new()
        {
            Id = o.Long("id"),
            Name = o.Str("name"),
            Owner = o.Str("owner"),
            Members = o.TryGetProperty("members", out var m) && m.ValueKind == JsonValueKind.Array
                ? m.EnumerateArray().Select(x => x.GetString() ?? "").ToList()
                : new List<string>(),
        };
    }

    // Lời mời vào nhóm còn hạn của mình.
    public class InviteInfo
    {
        public long Id { get; set; }
        public long GroupId { get; set; }
        public string GroupName { get; set; } = "";
        public string From { get; set; } = "";
        public long CreatedAt { get; set; }
        public long ExpiresAt { get; set; }

        public static InviteInfo Parse(JsonElement o) => new()
        {
            Id = o.Long("id"),
            GroupId = o.Long("groupId"),
            GroupName = o.Str("groupName"),
            From = o.Str("from"),
            CreatedAt = o.Long("createdAt"),
            ExpiresAt = o.Long("expiresAt"),
        };
    }

    // Cuộc trò chuyện đang mở: phòng chung, tin riêng với một người, hoặc một nhóm.
    // Dùng để tạo payload { roomType, target, groupId } gửi lên server.
    public record ChatTarget(string RoomType, string Target = "", long GroupId = 0)
    {
        public static readonly ChatTarget Public = new("public");
        public static ChatTarget Dm(string user) => new("dm", user);
        public static ChatTarget Group(long id) => new("group", "", id);

        public bool IsDm => RoomType == "dm";
        public bool IsGroup => RoomType == "group";
        public bool IsPublic => RoomType == "public";

        // Khoá cuộc trò chuyện, giống server (xem roomKeyOf trong server.js).
        public string RoomKey(string me) => RoomKeyOf(RoomType, me, Target, GroupId);

        public static string RoomKeyOf(string roomType, string a, string b, long groupId)
        {
            if (roomType == "dm")
            {
                // JS sort() so sánh theo mã ký tự, giống CompareOrdinal
                return string.CompareOrdinal(a, b) <= 0 ? $"dm:{a}:{b}" : $"dm:{b}:{a}";
            }
            if (roomType == "group") return "group:" + groupId;
            return "public";
        }

        public Dictionary<string, object> Payload() => new()
        {
            ["roomType"] = RoomType,
            ["target"] = Target,
            ["groupId"] = GroupId,
        };
    }

    // Một tin nhắn nhận từ server (xem toClientMessage trong server.js).
    public class ChatMessage : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        public long Id { get; private set; }
        public string RoomType { get; private set; } = "public";
        public string Sender { get; private set; } = "";
        public string Target { get; private set; } = "";
        public string Text { get; private set; } = "";
        public long Timestamp { get; private set; }
        public string ClientId { get; private set; } = "";
        public string MessageType { get; private set; } = "text";
        public string FileName { get; private set; } = "";
        public long GroupId { get; private set; }
        public long FileSize { get; private set; }
        public bool Edited { get; private set; }
        public bool Recalled { get; private set; }
        public long UpdatedAt { get; private set; }

        // Tin của chính mình (hiện bên phải).
        public bool IsMine { get; private set; }
        public string RoomKey { get; private set; } = "public";

        // Tin mình vừa gửi nhưng server chưa lưu (đang gửi, chờ có mạng, hoặc gửi lỗi).
        // Hiện ở cuối đoạn chat cho tới khi server gửi lại tin thật cùng clientId.
        // timestamp: lúc bấm gửi (0 = bây giờ); tin đọc lại từ máy khi mở app thì giữ giờ cũ.
        public static ChatMessage CreatePending(ChatTarget target, string me, string text, string clientId, long timestamp = 0)
        {
            var m = new ChatMessage
            {
                RoomType = target.RoomType,
                Sender = me,
                Target = target.Target,
                GroupId = target.GroupId,
                Text = text,
                ClientId = clientId,
                Timestamp = timestamp > 0 ? timestamp : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                IsMine = true,
                IsPending = true,
            };
            m.RoomKey = target.RoomKey(me);
            return m;
        }

        public static ChatMessage From(JsonElement o, string me)
        {
            var m = new ChatMessage();
            m.Apply(o, me);
            return m;
        }

        // Cập nhật từ dữ liệu server (tin vừa bị sửa / thu hồi).
        public void Apply(JsonElement o, string me)
        {
            Id = o.Long("id");
            RoomType = o.Str("roomType", "public");
            Sender = o.Str("senderName");
            Target = o.Str("target");
            Text = o.Str("message");
            Timestamp = o.Long("timestamp");
            ClientId = o.Str("clientId");
            MessageType = o.Str("messageType", "text");
            FileName = o.Str("fileName");
            GroupId = o.Long("groupId");
            FileSize = o.Long("fileSize");
            Edited = o.Bool("edited");
            Recalled = o.Bool("recalled");
            UpdatedAt = o.Long("updatedAt");
            IsMine = Sender == me;
            RoomKey = ChatTarget.RoomKeyOf(RoomType, Sender, Target, GroupId);
            _image = null;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }

        // THUỘC TÍNH DÙNG ĐỂ HIỂN THỊ

        public bool IsSystem => MessageType == "system";
        public bool IsImage => !Recalled && MessageType == "image" && FileName != "";
        public bool IsAttachment => !Recalled && (MessageType == "video" || MessageType == "file") && FileName != "";
        public bool ShowText => !IsImage && !IsAttachment;

        public string Body => Recalled ? "Tin nhắn đã được thu hồi" : Text;

        // Nội dung xem trước của tin: ảnh / video / tệp / tin đã thu hồi.
        public string Preview
        {
            get
            {
                if (Recalled) return "Tin nhắn đã được thu hồi";
                return MessageType switch
                {
                    "image" => Text == "[GIF]" ? "🖼 GIF" : "🖼 Ảnh",
                    "video" => "🎬 Video",
                    "file" => "📎 " + Text,
                    _ => Text,
                };
            }
        }

        public string AttachmentLabel => MessageType == "video"
            ? "🎬 Video" + SizeText
            : "📎 " + Text + SizeText;

        private string SizeText => FileSize <= 0 ? ""
            : FileSize >= 1024 * 1024 ? $" ({FileSize / 1024.0 / 1024.0:0.0} MB)"
            : $" ({Math.Max(1, FileSize / 1024)} KB)";

        public string MediaUrl => ChatClient.Instance.ServerUrl + "/uploads/" + FileName;

        private ImageSource? _image;
        public ImageSource? Image => IsImage
            ? _image ??= new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(MediaUrl))
            : null;

        public DateTime LocalTime => DateTimeOffset.FromUnixTimeMilliseconds(Timestamp).LocalDateTime;
        public string TimeText => IsFailed ? "Gửi lỗi · chuột phải để gửi lại hoặc xoá"
            : IsPending ? (ChatClient.Instance.IsConnected ? "Đang gửi..." : "Đang chờ kết nối...")
            : LocalTime.ToString("HH:mm") + (Edited && !Recalled ? " · đã sửa" : "");

        // TIN CHƯA GỬI ĐƯỢC

        private bool _isPending;
        private bool _isFailed;
        public bool IsPending
        {
            get => _isPending;
            set { _isPending = value; Refresh(); }
        }
        public bool IsFailed
        {
            get => _isFailed;
            set { _isFailed = value; Refresh(); }
        }
        public double BubbleOpacity => IsPending && !IsFailed ? 0.6 : 1.0;
        public Brush TimeBrush => (Brush)Microsoft.UI.Xaml.Application.Current.Resources[IsFailed ? "ErrorBrush" : "TextSecondaryBrush"];

        // LÀM NỔI TIN KHI BẤM VÀO KẾT QUẢ TÌM KIẾM

        private bool _highlighted;
        public bool Highlighted
        {
            get => _highlighted;
            set
            {
                _highlighted = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HighlightBrush)));
            }
        }
        public Brush HighlightBrush => _highlighted
            ? (Brush)Microsoft.UI.Xaml.Application.Current.Resources["BrandSoftBrush"]
            : new SolidColorBrush(Microsoft.UI.Colors.Transparent);

        // Dùng trong danh sách kết quả tìm kiếm.
        public string SearchSender => IsMine ? "Bạn" : Sender;
        public string SearchTime => LocalTime.ToString("HH:mm dd/MM/yyyy");

        // Tin trong nhóm / phòng chung: hiện tên người gửi phía trên.
        public bool ShowSenderName => !IsMine && RoomType != "dm";

        public ImageSource? SenderAvatar => AvatarCache.Get(Sender);
        public string SenderInitial => Sender;

        // Lời mời vào nhóm trong tin riêng, kèm nút Tham gia / Từ chối.
        public bool IsInvite => MessageType == "group_invite";
        public long InviteId => long.TryParse(FileName, out var v) ? v : 0;
        public bool InviteActive => IsInvite && !IsMine && ChatClient.Instance.Invites.Any(i => i.Id == InviteId);

        private string _status = "";
        // "Đã gửi" / "Đã xem" dưới tin cuối cùng của mình.
        public string Status
        {
            get => _status;
            set
            {
                if (_status == value) return;
                _status = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasStatus)));
            }
        }
        public bool HasStatus => _status != "";

        public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    // Dòng ngày ("Hôm nay", "Hôm qua", "12/12/2026") giữa các tin.
    public class DateItem
    {
        public string Label { get; set; } = "";
    }

    // Một dòng trong danh sách trò chuyện ở trang Home.
    public class ConversationItem
    {
        public ChatTarget Target { get; set; } = ChatTarget.Public;
        public string Key { get; set; } = "";
        public string Name { get; set; } = "";
        public string Preview { get; set; } = "";
        public string Time { get; set; } = "";
        public bool IsOnline { get; set; }
        public int Unread { get; set; }
        public long SortTime { get; set; }
        public bool IsPinned { get; set; }
        public ImageSource? Avatar { get; set; }
        // Phòng chung / nhóm không có ảnh: hiện biểu tượng nhóm.
        public bool IsGroupLike => !Target.IsDm;
        public bool HasUnread => Unread > 0;
        public string UnreadText => Unread > 99 ? "99+" : Unread.ToString();
        public bool HasAvatar => Target.IsDm;
        public override string ToString() => Name;
    }

    // Một người trong trang Bạn bè.
    public class FriendItem
    {
        public string Name { get; set; } = "";
        public string Status { get; set; } = "";
        public bool IsOnline { get; set; }
        public string Friendship { get; set; } = "none";
        public ImageSource? Avatar { get; set; }

        public string ActionText => Friendship switch
        {
            "none" => "Kết bạn",
            "received_pending" => "Đồng ý",
            "sent_pending" => "Huỷ lời mời",
            _ => "Huỷ kết bạn",
        };
        public bool IsAccent => Friendship is "none" or "received_pending";
        public override string ToString() => Name;
    }

    // Thông báo: lời mời kết bạn hoặc lời mời vào nhóm.
    public class NoticeItem
    {
        public string Text { get; set; } = "";
        public string Sub { get; set; } = "";
        public string AcceptText { get; set; } = "Đồng ý";
        public ImageSource? Avatar { get; set; }
        public string DisplayName { get; set; } = "";
        public bool IsGroup { get; set; }
        public string? FriendFrom { get; set; }
        public InviteInfo? Invite { get; set; }
    }

    // Đọc JSON an toàn khi trường bị thiếu hoặc sai kiểu.
    public static class JsonExt
    {
        public static string Str(this JsonElement o, string name, string fallback = "")
        {
            if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty(name, out var v)) return fallback;
            return v.ValueKind switch
            {
                JsonValueKind.String => v.GetString() ?? fallback,
                JsonValueKind.Number => v.GetRawText(),
                JsonValueKind.Null => fallback,
                _ => v.GetRawText(),
            };
        }

        public static long Long(this JsonElement o, string name)
        {
            if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty(name, out var v)) return 0;
            if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l)) return l;
            if (v.ValueKind == JsonValueKind.Number) return (long)v.GetDouble();
            if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), out var s)) return s;
            return 0;
        }

        public static bool Bool(this JsonElement o, string name)
        {
            if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty(name, out var v)) return false;
            return v.ValueKind == JsonValueKind.True;
        }
    }
}
