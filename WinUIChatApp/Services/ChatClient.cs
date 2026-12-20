using System.Text.Json;
using Microsoft.UI.Dispatching;
using SocketIOClient;
using SocketIOClient.Common;
using WinUIChatApp.Models;

namespace WinUIChatApp.Services
{
    // Kết nối Socket.IO tới server chat trong mạng LAN (tương ứng SocketManager bên Android).
    // Giữ danh sách người dùng, nhóm, lời mời và tin nhắn đã nhận trong bộ nhớ.
    // Mọi sự kiện (event) đều được gọi trên luồng giao diện.
    public sealed class ChatClient
    {
        public static ChatClient Instance { get; } = new();

        private SocketIO? _socket;
        private DispatcherQueue? _ui;
        private CancellationTokenSource? _life;
        // Bản sao tin nhắn trên máy (SQLite), null nếu không mở được file
        private ChatDb? _db;
        public ChatDb? Db => _db;

        public string ServerUrl { get; private set; } = AppSettings.ServerUrl;
        public string Username { get; private set; } = "";
        public string Token { get; private set; } = "";
        public long MyAvatarVersion { get; private set; }
        public bool IsConnected => _socket?.Connected == true;

        public List<UserInfo> Users { get; private set; } = new();
        public List<GroupInfo> Groups { get; private set; } = new();
        public List<InviteInfo> Invites { get; private set; } = new();

        // Tin nhắn theo từng cuộc trò chuyện (khoá roomKey), sắp theo id tăng dần
        private readonly Dictionary<string, List<ChatMessage>> _rooms = new();
        private readonly Dictionary<long, ChatMessage> _byId = new();
        // Mốc đồng bộ: id tin lớn nhất và thời điểm sửa / thu hồi mới nhất máy này đã có
        private long _lastId;
        private long _lastUpdate;
        // Tin mình gửi mà server chưa lưu: đang gửi, chờ có mạng, hoặc gửi lỗi
        private readonly List<PendingSend> _pending = new();
        // Quá thời gian này mà server chưa gửi lại tin thì coi là gửi lỗi
        private const int SendTimeoutMs = 15000;

        private sealed class PendingSend
        {
            public required ChatMessage Message { get; init; }
            public required ChatTarget Target { get; init; }
            public required Dictionary<string, object> Payload { get; init; }
            // Ảnh / video / tệp chưa tải lên server: giữ nội dung để gửi lại
            public byte[]? Data { get; set; }
            public string LocalName { get; init; } = "";
            public bool Uploaded { get; set; }
            // Mỗi lần gửi (lại) tăng lên, để bỏ qua bộ đếm giờ của lần gửi trước
            public int Attempt { get; set; }
            public bool Sending { get; set; }
        }

        // SỰ KIỆN CHO GIAO DIỆN
        public event Action<ChatMessage>? MessageAdded;
        public event Action<ChatMessage>? MessageUpdated;
        // Tin chưa gửi được: vừa thêm, đổi trạng thái, hoặc bị bỏ (đã gửi xong / người dùng xoá).
        public event Action<ChatMessage>? PendingChanged;
        // Danh sách người dùng / nhóm / lời mời / ảnh đại diện của mình thay đổi.
        public event Action? DataChanged;
        public event Action<string, string, bool>? Typing;     // roomKey, from, typing
        public event Action<string, string, long>? ReadUpdate; // roomKey, username, lastId
        public event Action<bool>? ConnectionChanged;
        public event Action<string>? AuthError;

        private ChatClient() { }

        // KẾT NỐI

        public void Start(string serverUrl, string username, string token, DispatcherQueue ui)
        {
            Stop();
            ServerUrl = serverUrl;
            Username = username;
            Token = token;
            _ui = ui;
            _life = new CancellationTokenSource();

            // Mở bản sao trên máy: hiện ngay tin cũ, danh sách bạn bè / nhóm kể cả khi chưa kết nối được
            try
            {
                _db = new ChatDb(serverUrl, username);
                LoadCache();
            }
            catch
            {
                _db?.Dispose();
                _db = null;
            }

            var s = new SocketIO(new Uri(serverUrl), new SocketIOOptions
            {
                Transport = TransportProtocol.WebSocket,
                // Tự kết nối lại bằng ConnectLoopAsync bên dưới; để thư viện cũng tự kết nối lại
                // thì hai bên tranh nhau, kết nối liên tục bị ngắt
                Reconnection = false,
                ConnectionTimeout = TimeSpan.FromSeconds(8),
            });
            _socket = s;

            // Gửi "hello" mỗi lần kết nối (kể cả tự kết nối lại) để nhận tin bị lỡ
            s.OnConnected += (_, _) =>
            {
                _ = s.EmitAsync("hello", new object[]
                {
                    new Dictionary<string, object> { ["token"] = Token, ["lastId"] = _lastId, ["lastUpdate"] = _lastUpdate },
                });
                Ui(() =>
                {
                    ConnectionChanged?.Invoke(true);
                    FlushPending();
                });
            };
            s.OnDisconnected += (_, reason) =>
            {
                Ui(() =>
                {
                    ConnectionChanged?.Invoke(false);
                    // "Đang gửi..." thành "Đang chờ kết nối..."
                    foreach (var p in _pending) p.Message.Refresh();
                });
                // Mất kết nối ngoài ý muốn: thử kết nối lại
                if (reason != "io client disconnect") _ = ConnectLoopAsync(s, _life.Token, 2000);
            };

            On(s, "receive_message", e => AddMessage(e, isHistory: false));
            On(s, "message_updated", e => AddMessage(e, isHistory: false));
            On(s, "sync_messages", e =>
            {
                if (e.ValueKind != JsonValueKind.Array) return;
                var touched = new HashSet<string>();
                foreach (var m in e.EnumerateArray())
                {
                    var msg = AddMessage(m, isHistory: false);
                    if (msg != null) touched.Add(msg.RoomKey);
                }
                // Cuộc trò chuyện chưa có mốc đã đọc trên máy này: coi như đã đọc hết
                foreach (var key in touched)
                {
                    if (AppSettings.LastRead(Username, key) == null && _rooms.TryGetValue(key, out var list) && list.Count > 0)
                        AppSettings.SetLastRead(Username, key, list[^1].Id);
                }
                DataChanged?.Invoke();
            });
            On(s, "users", e =>
            {
                Users = e.ValueKind == JsonValueKind.Array ? e.EnumerateArray().Select(UserInfo.From).ToList() : new();
                SaveSnapshot("users", e);
                DataChanged?.Invoke();
            });
            On(s, "groups", e =>
            {
                Groups = e.ValueKind == JsonValueKind.Array ? e.EnumerateArray().Select(GroupInfo.From).ToList() : new();
                SaveSnapshot("groups", e);
                DataChanged?.Invoke();
            });
            On(s, "invites", e =>
            {
                Invites = e.ValueKind == JsonValueKind.Array ? e.EnumerateArray().Select(InviteInfo.Parse).ToList() : new();
                SaveSnapshot("invites", e);
                // Nút Tham gia / Từ chối trong tin mời vào nhóm cần cập nhật lại
                foreach (var list in _rooms.Values)
                    foreach (var m in list.Where(m => m.IsInvite)) m.Refresh();
                DataChanged?.Invoke();
            });
            On(s, "me", e =>
            {
                MyAvatarVersion = e.Long("avatarVersion");
                SaveSnapshot("me", e);
                DataChanged?.Invoke();
            });
            On(s, "typing", e => Typing?.Invoke(e.Str("roomKey"), e.Str("from"), e.Bool("typing")));
            On(s, "read_update", e => ReadUpdate?.Invoke(e.Str("roomKey"), e.Str("username"), e.Long("lastId")));
            // Server không nhận phiên đăng nhập (vd. đã xoá dữ liệu server): quay về màn hình đăng nhập
            On(s, "auth_error", e => AuthError?.Invoke(e.Str("error", "Phiên đăng nhập không hợp lệ, vui lòng đăng nhập lại")));

            _ = ConnectLoopAsync(s, _life.Token, 0);
        }

        // Đọc bản sao trên máy lúc mở app: tin nhắn, tin chưa gửi được, người dùng / nhóm / lời mời.
        // Mốc đồng bộ (_lastId, _lastUpdate) lấy theo tin đã có, nên server chỉ gửi bù phần còn thiếu.
        private void LoadCache()
        {
            if (_db == null) return;
            foreach (var e in _db.LoadMessages()) AddMessage(e, isHistory: false, save: false);

            if (_db.LoadSnapshot("users") is { ValueKind: JsonValueKind.Array } users)
                Users = users.EnumerateArray().Select(UserInfo.From).ToList();
            if (_db.LoadSnapshot("groups") is { ValueKind: JsonValueKind.Array } groups)
                Groups = groups.EnumerateArray().Select(GroupInfo.From).ToList();
            if (_db.LoadSnapshot("invites") is { ValueKind: JsonValueKind.Array } invites)
                Invites = invites.EnumerateArray().Select(InviteInfo.Parse).ToList();
            if (_db.LoadSnapshot("me") is { ValueKind: JsonValueKind.Object } me)
                MyAvatarVersion = me.Long("avatarVersion");

            foreach (var row in _db.LoadPending())
            {
                try
                {
                    var t = JsonDocument.Parse(row.Target).RootElement;
                    var target = new ChatTarget(t.Str("roomType", "public"), t.Str("target"), t.Long("groupId"));
                    var payload = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(row.Payload)!
                        .ToDictionary(kv => kv.Key, kv => (object)kv.Value);
                    var m = ChatMessage.CreatePending(target, Username, row.Label, row.ClientId, row.CreatedAt);
                    m.IsFailed = row.Failed;
                    _pending.Add(new PendingSend
                    {
                        Message = m,
                        Target = target,
                        Payload = payload,
                        Data = row.Data,
                        LocalName = row.LocalName,
                        Uploaded = row.Uploaded,
                    });
                }
                catch
                {
                    _db.DeletePending(row.ClientId); // dữ liệu hỏng: bỏ
                }
            }
        }

        private void SaveSnapshot(string name, JsonElement e)
        {
            if (e.ValueKind is JsonValueKind.Array or JsonValueKind.Object) _db?.SaveSnapshot(name, e);
        }

        // Ghi tin chưa gửi được xuống máy, để tắt app mở lại vẫn còn (và tự gửi khi có mạng).
        private void SavePending(PendingSend p)
        {
            if (_db == null) return;
            try
            {
                var m = p.Message;
                _db.SavePending(new ChatDb.PendingRow(
                    m.ClientId, m.RoomKey,
                    JsonSerializer.Serialize(new { roomType = p.Target.RoomType, target = p.Target.Target, groupId = p.Target.GroupId }),
                    JsonSerializer.Serialize(p.Payload), m.Text, p.LocalName, p.Data, p.Uploaded, m.IsFailed, m.Timestamp));
            }
            catch
            {
                // Không ghi được thì tin vẫn còn trong bộ nhớ cho tới khi tắt app
            }
        }

        // Thử kết nối cho tới khi được (server chưa bật, mất mạng...).
        private async Task ConnectLoopAsync(SocketIO s, CancellationToken stop, int firstDelay)
        {
            // Chỉ một vòng thử kết nối chạy tại một thời điểm
            if (Interlocked.Exchange(ref _connectingFor, s) == s) return;
            try
            {
                if (firstDelay > 0) await Task.Delay(firstDelay, stop).ConfigureAwait(false);
                while (!stop.IsCancellationRequested && _socket == s && !s.Connected)
                {
                    try
                    {
                        await s.ConnectAsync(stop).ConfigureAwait(false);
                    }
                    catch
                    {
                        // Không kết nối được: đợi rồi thử lại
                    }
                    if (s.Connected) return;
                    await Task.Delay(3000, stop).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Đăng xuất: thôi thử
            }
            finally
            {
                Interlocked.CompareExchange(ref _connectingFor, null, s);
            }
        }

        // Socket đang có vòng thử kết nối chạy (đăng nhập lại tạo socket mới thì được chạy vòng mới)
        private SocketIO? _connectingFor;

        // Ngắt kết nối và xoá dữ liệu trong bộ nhớ (khi đăng xuất).
        public void Stop()
        {
            _life?.Cancel();
            var s = _socket;
            _socket = null;
            if (s != null)
            {
                _ = Task.Run(async () =>
                {
                    try { await s.DisconnectAsync(); } catch { }
                    s.Dispose();
                });
            }
            _db?.Dispose();
            _db = null;
            _rooms.Clear();
            _byId.Clear();
            _pending.Clear();
            _lastId = 0;
            _lastUpdate = 0;
            Users = new();
            Groups = new();
            Invites = new();
            MyAvatarVersion = 0;
            AvatarCache.Clear();
        }

        private void On(SocketIO s, string ev, Action<JsonElement> handler)
        {
            s.On(ev, ctx =>
            {
                JsonElement data;
                try { data = ctx.GetValue<JsonElement>(0).Clone(); }
                catch { data = default; }
                Ui(() =>
                {
                    if (_socket == s) handler(data);
                });
                return Task.CompletedTask;
            });
        }

        private void Ui(Action a)
        {
            if (_ui == null) return;
            if (_ui.HasThreadAccess) a();
            else _ui.TryEnqueue(() => a());
        }

        private Task Emit(string ev, object payload)
        {
            var s = _socket;
            if (s == null || !s.Connected) return Task.CompletedTask;
            return s.EmitAsync(ev, new[] { payload });
        }

        // Gửi sự kiện có ack của server. Trả về null nếu mất kết nối hoặc quá 10 giây.
        private async Task<JsonElement?> RequestAsync(string ev, object payload)
        {
            var s = _socket;
            if (s == null || !s.Connected) return null;
            var tcs = new TaskCompletionSource<JsonElement?>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                await s.EmitAsync(ev, new[] { payload }, ack =>
                {
                    try { tcs.TrySetResult(ack.GetValue<JsonElement>(0).Clone()); }
                    catch { tcs.TrySetResult(null); }
                    return Task.CompletedTask;
                });
            }
            catch
            {
                return null;
            }
            var done = await Task.WhenAny(tcs.Task, Task.Delay(10000));
            return done == tcs.Task ? tcs.Task.Result : null;
        }

        // TIN NHẮN

        // Thêm tin mới, hoặc cập nhật tin đã có (bị sửa / thu hồi).
        // save = false khi đọc từ bản sao trên máy (đã có trong SQLite rồi).
        private ChatMessage? AddMessage(JsonElement e, bool isHistory, bool save = true)
        {
            if (e.ValueKind != JsonValueKind.Object) return null;
            var id = e.Long("id");
            if (id <= 0) return null;
            if (save) _db?.SaveMessage(id, ChatTarget.RoomKeyOf(e.Str("roomType", "public"), e.Str("senderName"), e.Str("target"), e.Long("groupId")), e);

            if (_byId.TryGetValue(id, out var existing))
            {
                existing.Apply(e, Username);
                if (!isHistory) _lastUpdate = Math.Max(_lastUpdate, existing.UpdatedAt);
                MessageUpdated?.Invoke(existing);
                return existing;
            }

            var msg = ChatMessage.From(e, Username);
            _byId[id] = msg;
            // Tin mình gửi đã được server lưu: bỏ bản "đang gửi"
            if (msg.IsMine && msg.ClientId != "")
            {
                var done = _pending.FirstOrDefault(p => p.Message.ClientId == msg.ClientId);
                if (done != null)
                {
                    _pending.Remove(done);
                    _db?.DeletePending(done.Message.ClientId);
                    done.Message.IsPending = false;
                    PendingChanged?.Invoke(done.Message);
                }
            }
            if (!_rooms.TryGetValue(msg.RoomKey, out var list))
            {
                list = new List<ChatMessage>();
                _rooms[msg.RoomKey] = list;
            }
            // Chèn đúng vị trí theo id (tin cũ tải khi cuộn lên nằm ở đầu)
            var index = list.Count;
            while (index > 0 && list[index - 1].Id > id) index--;
            list.Insert(index, msg);

            _lastId = Math.Max(_lastId, id);
            // Tin cũ tải khi cuộn lên không làm thay đổi mốc đồng bộ
            if (!isHistory) _lastUpdate = Math.Max(_lastUpdate, msg.UpdatedAt);
            // Tin của mình luôn coi là đã đọc
            if (msg.IsMine) AppSettings.SetLastRead(Username, msg.RoomKey, id);
            MessageAdded?.Invoke(msg);
            return msg;
        }

        public IReadOnlyList<ChatMessage> MessagesOf(string roomKey) =>
            _rooms.TryGetValue(roomKey, out var list) ? list : Array.Empty<ChatMessage>();

        public ChatMessage? LastMessageOf(string roomKey) =>
            _rooms.TryGetValue(roomKey, out var list) && list.Count > 0 ? list[^1] : null;

        public int UnreadCount(string roomKey)
        {
            if (!_rooms.TryGetValue(roomKey, out var list)) return 0;
            var read = AppSettings.LastRead(Username, roomKey) ?? 0;
            return list.Count(m => m.Id > read && !m.IsMine && !m.IsSystem);
        }

        // Tin chưa gửi được của một cuộc trò chuyện (hiện ở cuối đoạn chat).
        public IEnumerable<ChatMessage> PendingOf(string roomKey) =>
            _pending.Where(p => p.Message.RoomKey == roomKey).Select(p => p.Message);

        // Gửi tin chữ. Tin hiện ngay với trạng thái "Đang gửi...";
        // khi server lưu xong và gửi lại (receive_message) thì thành tin thật.
        // Mất kết nối thì chờ, có mạng sẽ tự gửi. Trả về false nếu đang mất kết nối.
        public bool SendText(ChatTarget target, string text)
        {
            var clientId = Guid.NewGuid().ToString("N");
            var payload = target.Payload();
            payload["message"] = text;
            payload["clientId"] = clientId;
            payload["messageType"] = "text";
            var p = new PendingSend { Message = ChatMessage.CreatePending(target, Username, text, clientId), Target = target, Payload = payload, Uploaded = true };
            _pending.Add(p);
            SavePending(p);
            PendingChanged?.Invoke(p.Message);
            _ = ProcessAsync(p);
            return IsConnected;
        }

        // Gửi ảnh / video / tệp: tải file lên server rồi gửi tin trỏ tới file đó.
        // Tải lên lỗi thì tin hiện "Gửi lỗi" để người dùng gửi lại. Trả về false nếu đang mất kết nối.
        public bool SendFile(ChatTarget target, string fileName, byte[] data)
        {
            var clientId = Guid.NewGuid().ToString("N");
            var ext = Path.GetExtension(fileName).ToLowerInvariant();
            var label = ext is ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" ? "🖼 " + fileName
                : ext is ".mp4" or ".3gp" or ".webm" or ".mkv" or ".mov" ? "🎬 " + fileName
                : "📎 " + fileName;
            var payload = target.Payload();
            payload["clientId"] = clientId;
            var p = new PendingSend
            {
                Message = ChatMessage.CreatePending(target, Username, label, clientId),
                Target = target,
                Payload = payload,
                Data = data,
                LocalName = fileName,
            };
            _pending.Add(p);
            SavePending(p);
            PendingChanged?.Invoke(p.Message);
            _ = ProcessAsync(p);
            return IsConnected;
        }

        // Gửi lại một tin bị lỗi.
        public void Resend(ChatMessage m)
        {
            var p = _pending.FirstOrDefault(x => x.Message == m);
            if (p == null) return;
            m.IsFailed = false;
            SavePending(p);
            PendingChanged?.Invoke(m);
            _ = ProcessAsync(p);
        }

        // Xoá một tin chưa gửi được.
        public void DeletePending(ChatMessage m)
        {
            var p = _pending.FirstOrDefault(x => x.Message == m);
            if (p == null) return;
            _pending.Remove(p);
            _db?.DeletePending(m.ClientId);
            p.Attempt++;
            m.IsPending = false;
            PendingChanged?.Invoke(m);
        }

        // Có mạng lại: gửi các tin đang chờ (tin đã báo lỗi thì để người dùng tự bấm gửi lại).
        private void FlushPending()
        {
            foreach (var p in _pending.Where(p => !p.Message.IsFailed && !p.Sending).ToList()) _ = ProcessAsync(p);
        }

        private async Task ProcessAsync(PendingSend p)
        {
            if (!IsConnected || p.Sending) return; // chờ có mạng (FlushPending)
            var attempt = ++p.Attempt;
            p.Sending = true;
            p.Message.Refresh();
            try
            {
                if (!p.Uploaded)
                {
                    var result = await ApiClient.UploadFileAsync(ServerUrl, Token, p.LocalName, p.Data!);
                    if (attempt != p.Attempt || !_pending.Contains(p)) return; // đã bị xoá
                    if (!result.Ok)
                    {
                        Fail(p, result.Error);
                        return;
                    }
                    var ext = Path.GetExtension(p.LocalName).TrimStart('.').ToLowerInvariant();
                    p.Payload["message"] = result.Kind switch
                    {
                        "image" => ext == "gif" ? "[GIF]" : "[Ảnh]",
                        "video" => "[Video]",
                        _ => p.LocalName,
                    };
                    p.Payload["messageType"] = result.Kind ?? "file";
                    p.Payload["fileName"] = result.FileName ?? "";
                    p.Uploaded = true;
                    p.Data = null; // đã lên server, không cần giữ nữa
                    SavePending(p);
                }
                // Server bỏ qua tin trùng clientId nên gửi lại nhiều lần cũng không bị lặp
                await Emit("send_message", p.Payload);
            }
            finally
            {
                p.Sending = false;
            }

            await Task.Delay(SendTimeoutMs);
            // Vẫn chưa thấy server gửi lại: báo lỗi (nếu đang mất mạng thì để chờ kết nối lại)
            if (attempt == p.Attempt && _pending.Contains(p) && IsConnected) Fail(p, null);
        }

        private void Fail(PendingSend p, string? error)
        {
            p.Message.IsFailed = true;
            SavePending(p);
            PendingChanged?.Invoke(p.Message);
            if (error != null) UiHelpers.Toast(error);
        }

        // Sửa tin chữ của chính mình. Trả về lỗi hoặc null.
        public async Task<string?> EditMessageAsync(long id, string text)
        {
            var res = await RequestAsync("message_edit", new Dictionary<string, object> { ["id"] = id, ["message"] = text });
            if (res == null) return "Chưa kết nối được server";
            return res.Value.Bool("ok") ? null : res.Value.Str("error", "Không sửa được tin này");
        }

        // Thu hồi tin của chính mình (mọi người đều thấy "Tin nhắn đã được thu hồi").
        public async Task<string?> RecallMessageAsync(long id)
        {
            var res = await RequestAsync("message_recall", new Dictionary<string, object> { ["id"] = id });
            if (res == null) return "Chưa kết nối được server";
            return res.Value.Bool("ok") ? null : res.Value.Str("error", "Không thu hồi được tin này");
        }

        // Báo "đang soạn tin" cho người khác trong cuộc trò chuyện.
        public void SendTyping(ChatTarget target, bool typing)
        {
            var p = target.Payload();
            p["typing"] = typing;
            _ = Emit("typing", p);
        }

        // Đã xem tới tin lastId.
        public void MarkRead(ChatTarget target, long lastId)
        {
            if (lastId <= 0) return;
            AppSettings.SetLastRead(Username, target.RoomKey(Username), lastId);
            var p = target.Payload();
            p["lastId"] = lastId;
            _ = Emit("mark_read", p);
        }

        // Ai đã xem tới đâu trong cuộc trò chuyện.
        public async Task<Dictionary<string, long>?> GetReadsAsync(ChatTarget target)
        {
            var res = await RequestAsync("get_reads", target.Payload());
            if (res == null || !res.Value.Bool("ok") || !res.Value.TryGetProperty("reads", out var reads)) return null;
            var map = new Dictionary<string, long>();
            foreach (var p in reads.EnumerateObject())
                if (p.Value.TryGetInt64(out var v)) map[p.Name] = v;
            return map;
        }

        // Tải tin cũ hơn (cuộn lên). Trả về (số tin, còn nữa không); số tin = -1 nếu mất kết nối.
        // sinceId > 0: tải hết các tin từ sinceId tới beforeId (dùng khi bấm vào kết quả tìm kiếm).
        public async Task<(int Count, bool HasMore)> LoadHistoryAsync(ChatTarget target, long beforeId, long sinceId = 0)
        {
            var p = target.Payload();
            p["beforeId"] = beforeId;
            if (sinceId > 0) p["sinceId"] = sinceId;
            var res = await RequestAsync("load_history", p);
            if (res == null)
            {
                // Mất kết nối: lấy tin cũ hơn đã lưu trên máy (nếu có)
                var local = _db?.LoadOlder(target.RoomKey(Username), beforeId, 30) ?? new();
                var added = 0;
                foreach (var m in local)
                {
                    if (_byId.ContainsKey(m.Long("id"))) continue;
                    AddMessage(m, isHistory: true, save: false);
                    added++;
                }
                return added > 0 ? (added, true) : (-1, true);
            }
            var count = 0;
            if (res.Value.TryGetProperty("messages", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var m in list.EnumerateArray())
                {
                    if (!_byId.ContainsKey(m.Long("id"))) count++;
                    AddMessage(m, isHistory: true);
                }
            }
            return (count, res.Value.Bool("hasMore"));
        }

        // Tìm tin chữ / tệp có chứa query trong cuộc trò chuyện (server trả tối đa 50 tin, mới nhất trước).
        // Trả về null nếu mất kết nối.
        public async Task<List<ChatMessage>?> SearchMessagesAsync(ChatTarget target, string query)
        {
            var p = target.Payload();
            p["query"] = query;
            var res = await RequestAsync("search_messages", p);
            if (res == null || !res.Value.TryGetProperty("messages", out var list) || list.ValueKind != JsonValueKind.Array) return null;
            return list.EnumerateArray().Select(m => ChatMessage.From(m, Username)).ToList();
        }

        // Ảnh / video / tệp của cuộc trò chuyện, mới nhất trước, từng trang (id < beforeId).
        // kind: "media", "image", "video" hoặc "file". Mất kết nối thì lấy những gì đã lưu trên máy (Offline = true).
        public async Task<(List<ChatMessage> Items, bool HasMore, bool Offline)> ListMediaAsync(ChatTarget target, string kind, long beforeId, int limit)
        {
            var p = target.Payload();
            p["kind"] = kind;
            p["beforeId"] = beforeId;
            p["limit"] = limit;
            var res = await RequestAsync("list_media", p);
            if (res != null && res.Value.Bool("ok") && res.Value.TryGetProperty("items", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                var items = list.EnumerateArray().Select(m => ChatMessage.From(m, Username)).ToList();
                return (items, res.Value.Bool("hasMore"), false);
            }
            var types = kind switch
            {
                "file" => new[] { "file" },
                "image" => new[] { "image" },
                "video" => new[] { "video" },
                _ => new[] { "image", "video" },
            };
            var local = _db?.LoadMedia(target.RoomKey(Username), types, beforeId, limit) ?? new();
            return (local.Select(m => ChatMessage.From(m, Username)).ToList(), local.Count == limit, true);
        }

        // BẠN BÈ, NHÓM

        // action: "request" | "cancel" | "accept"
        public bool FriendAction(string target, string action)
        {
            if (!IsConnected) return false;
            _ = Emit("friend_action", new Dictionary<string, object> { ["target"] = target, ["action"] = action });
            return true;
        }

        public Task<JsonElement?> CreateGroupAsync(string name, List<string> members) =>
            RequestAsync("group_create", new Dictionary<string, object> { ["name"] = name, ["members"] = members });

        public Task<JsonElement?> InviteToGroupAsync(long groupId, List<string> members) =>
            RequestAsync("group_invite", new Dictionary<string, object> { ["groupId"] = groupId, ["members"] = members });

        public Task<JsonElement?> RespondInviteAsync(long inviteId, bool accept) =>
            RequestAsync("group_invite_respond", new Dictionary<string, object> { ["inviteId"] = inviteId, ["accept"] = accept });

        public Task<JsonElement?> LeaveGroupAsync(long groupId) =>
            RequestAsync("group_leave", new Dictionary<string, object> { ["groupId"] = groupId });

        public GroupInfo? GroupById(long id) => Groups.FirstOrDefault(g => g.Id == id);
        public UserInfo? UserByName(string name) => Users.FirstOrDefault(u => u.Username == name);

        public long AvatarVersionOf(string name) =>
            name == Username ? MyAvatarVersion : UserByName(name)?.AvatarVersion ?? 0;

        public void SetMyAvatarVersion(long version)
        {
            MyAvatarVersion = version;
            DataChanged?.Invoke();
        }

        // Số thông báo chưa xử lý: lời mời kết bạn + lời mời vào nhóm còn hạn.
        public int NoticeCount
        {
            get
            {
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                return Users.Count(u => u.Friendship == "received_pending") + Invites.Count(i => i.ExpiresAt > now);
            }
        }
    }
}
