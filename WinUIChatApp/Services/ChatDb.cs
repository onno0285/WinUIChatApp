using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace WinUIChatApp.Services
{
    // Lưu bản sao tin nhắn trên máy bằng SQLite (tương ứng ChatDBHelper bên Android):
    // mở app là thấy ngay tin cũ, mất kết nối server vẫn xem được, lần sau chỉ cần tải bù tin mới.
    // Tài khoản, bạn bè và tin nhắn gốc vẫn nằm trên server; đây chỉ là bản sao.
    //
    // File: %LOCALAPPDATA%\HelloHAU\chat.db (app đóng gói MSIX nên Windows đặt nó trong
    // %LOCALAPPDATA%\Packages\<tên gói>\LocalCache\Local\HelloHAU\chat.db).
    //
    // Mỗi dữ liệu gắn với (server, tài khoản), để đổi server hoặc đổi tài khoản không bị lẫn.
    public sealed class ChatDb : IDisposable
    {
        private readonly SqliteConnection _db;
        private readonly string _server;
        private readonly string _owner;
        private readonly object _lock = new();

        // Ghi gộp: tin mới được xếp hàng rồi ghi một lần trong một transaction (đồng bộ hàng trăm tin vẫn nhanh)
        private readonly List<(long Id, string RoomKey, string Json)> _queue = new();
        private readonly Timer _flushTimer;

        public static string FilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HelloHAU", "chat.db");

        public ChatDb(string server, string owner)
        {
            _server = server;
            _owner = owner;
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            _db = new SqliteConnection("Data Source=" + FilePath);
            _db.Open();
            Exec("PRAGMA journal_mode=WAL;");
            Exec(@"
                -- Tin nhắn: giữ nguyên JSON server gửi (xem toClientMessage trong server.js)
                CREATE TABLE IF NOT EXISTS messages (
                    server   TEXT NOT NULL,
                    owner    TEXT NOT NULL,
                    id       INTEGER NOT NULL,
                    room_key TEXT NOT NULL,
                    json     TEXT NOT NULL,
                    PRIMARY KEY (server, owner, id)
                );
                CREATE INDEX IF NOT EXISTS idx_messages_room ON messages (server, owner, room_key, id);

                -- Tin mình gửi mà server chưa lưu (đang gửi / chờ mạng / gửi lỗi): tắt app mở lại vẫn còn
                CREATE TABLE IF NOT EXISTS pending (
                    server     TEXT NOT NULL,
                    owner      TEXT NOT NULL,
                    client_id  TEXT NOT NULL,
                    room_key   TEXT NOT NULL,
                    target     TEXT NOT NULL,    -- JSON { roomType, target, groupId }
                    payload    TEXT NOT NULL,    -- JSON gửi lên server (send_message)
                    label      TEXT NOT NULL,    -- chữ hiện trong bong bóng
                    local_name TEXT NOT NULL,    -- tên file (ảnh / video / tệp chưa tải lên)
                    data       BLOB,             -- nội dung file chưa tải lên
                    uploaded   INTEGER NOT NULL,
                    failed     INTEGER NOT NULL,
                    created_at INTEGER NOT NULL,
                    PRIMARY KEY (server, owner, client_id)
                );

                -- File trong tin nhắn đã tải về máy: tên file trên server -> đường dẫn đã lưu
                CREATE TABLE IF NOT EXISTS downloads (
                    server    TEXT NOT NULL,
                    owner     TEXT NOT NULL,
                    file_name TEXT NOT NULL,
                    path      TEXT NOT NULL,
                    PRIMARY KEY (server, owner, file_name)
                );

                -- Danh sách người dùng, nhóm, lời mời lần gần nhất (mở app khi mất mạng vẫn hiện)
                CREATE TABLE IF NOT EXISTS snapshot (
                    server TEXT NOT NULL,
                    owner  TEXT NOT NULL,
                    name   TEXT NOT NULL,
                    json   TEXT NOT NULL,
                    PRIMARY KEY (server, owner, name)
                );");
            _flushTimer = new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
        }

        private void Exec(string sql)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        private SqliteCommand Cmd(string sql)
        {
            var cmd = _db.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("$server", _server);
            cmd.Parameters.AddWithValue("$owner", _owner);
            return cmd;
        }

        // TIN NHẮN

        // Lưu (hoặc cập nhật khi bị sửa / thu hồi) một tin. Ghi thật sau khoảng 300 ms.
        public void SaveMessage(long id, string roomKey, JsonElement json)
        {
            lock (_lock)
            {
                _queue.Add((id, roomKey, json.GetRawText()));
                _flushTimer.Change(300, Timeout.Infinite);
            }
        }

        public void Flush()
        {
            lock (_lock)
            {
                if (_queue.Count == 0) return;
                try
                {
                    using var tx = _db.BeginTransaction();
                    using var cmd = Cmd(@"INSERT OR REPLACE INTO messages (server, owner, id, room_key, json)
                                          VALUES ($server, $owner, $id, $room, $json)");
                    var pId = cmd.Parameters.Add("$id", SqliteType.Integer);
                    var pRoom = cmd.Parameters.Add("$room", SqliteType.Text);
                    var pJson = cmd.Parameters.Add("$json", SqliteType.Text);
                    foreach (var (id, room, json) in _queue)
                    {
                        pId.Value = id;
                        pRoom.Value = room;
                        pJson.Value = json;
                        cmd.ExecuteNonQuery();
                    }
                    tx.Commit();
                }
                catch
                {
                    // Lỗi ghi (ổ đầy, file bị khoá...): bỏ qua, lần đồng bộ sau server gửi lại
                }
                _queue.Clear();
            }
        }

        // Các tin đã lưu, mỗi cuộc trò chuyện lấy tối đa perRoom tin mới nhất (cuộn lên sẽ tải thêm từ server).
        public List<JsonElement> LoadMessages(int perRoom = 200)
        {
            var result = new List<JsonElement>();
            lock (_lock)
            {
                using var cmd = Cmd(@"
                    SELECT json FROM (
                        SELECT json, id, ROW_NUMBER() OVER (PARTITION BY room_key ORDER BY id DESC) AS rn
                        FROM messages WHERE server = $server AND owner = $owner
                    ) WHERE rn <= $n ORDER BY id");
                cmd.Parameters.AddWithValue("$n", perRoom);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    using var doc = JsonDocument.Parse(r.GetString(0));
                    result.Add(doc.RootElement.Clone());
                }
            }
            return result;
        }

        // Tin cũ hơn beforeId đã có trên máy (cuộn lên khi mất kết nối).
        public List<JsonElement> LoadOlder(string roomKey, long beforeId, int limit)
        {
            var result = new List<JsonElement>();
            lock (_lock)
            {
                using var cmd = Cmd(@"
                    SELECT json FROM messages
                    WHERE server = $server AND owner = $owner AND room_key = $room AND id < $before
                    ORDER BY id DESC LIMIT $limit");
                cmd.Parameters.AddWithValue("$room", roomKey);
                cmd.Parameters.AddWithValue("$before", beforeId <= 0 ? long.MaxValue : beforeId);
                cmd.Parameters.AddWithValue("$limit", limit);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    using var doc = JsonDocument.Parse(r.GetString(0));
                    result.Add(doc.RootElement.Clone());
                }
            }
            result.Reverse();
            return result;
        }

        // Ảnh / video / tệp đã lưu trên máy của một cuộc trò chuyện (kho ảnh khi mất kết nối), mới nhất trước.
        public List<JsonElement> LoadMedia(string roomKey, string[] types, long beforeId, int limit)
        {
            var result = new List<JsonElement>();
            lock (_lock)
            {
                Flush();
                using var cmd = Cmd($@"
                    SELECT json FROM messages
                    WHERE server = $server AND owner = $owner AND room_key = $room AND id < $before
                      AND json_extract(json, '$.messageType') IN ({string.Join(", ", types.Select((_, i) => "$t" + i))})
                      AND IFNULL(json_extract(json, '$.recalled'), 0) = 0
                      AND IFNULL(json_extract(json, '$.fileName'), '') != ''
                    ORDER BY id DESC LIMIT $limit");
                cmd.Parameters.AddWithValue("$room", roomKey);
                cmd.Parameters.AddWithValue("$before", beforeId <= 0 ? long.MaxValue : beforeId);
                cmd.Parameters.AddWithValue("$limit", limit);
                for (var i = 0; i < types.Length; i++) cmd.Parameters.AddWithValue("$t" + i, types[i]);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    using var doc = JsonDocument.Parse(r.GetString(0));
                    result.Add(doc.RootElement.Clone());
                }
            }
            return result;
        }

        // FILE ĐÃ TẢI VỀ MÁY

        // Đường dẫn đã lưu của một file trên server (null nếu chưa tải hoặc đã bị xoá khỏi máy).
        public string? DownloadedPath(string fileName)
        {
            lock (_lock)
            {
                using var cmd = Cmd("SELECT path FROM downloads WHERE server = $server AND owner = $owner AND file_name = $file");
                cmd.Parameters.AddWithValue("$file", fileName);
                return cmd.ExecuteScalar() as string;
            }
        }

        public void SetDownloaded(string fileName, string? path)
        {
            lock (_lock)
            {
                using var cmd = Cmd(path == null
                    ? "DELETE FROM downloads WHERE server = $server AND owner = $owner AND file_name = $file"
                    : "INSERT OR REPLACE INTO downloads (server, owner, file_name, path) VALUES ($server, $owner, $file, $path)");
                cmd.Parameters.AddWithValue("$file", fileName);
                if (path != null) cmd.Parameters.AddWithValue("$path", path);
                cmd.ExecuteNonQuery();
            }
        }

        // TIN CHƯA GỬI ĐƯỢC

        public sealed record PendingRow(
            string ClientId, string RoomKey, string Target, string Payload, string Label,
            string LocalName, byte[]? Data, bool Uploaded, bool Failed, long CreatedAt);

        public void SavePending(PendingRow p)
        {
            lock (_lock)
            {
                using var cmd = Cmd(@"
                    INSERT OR REPLACE INTO pending
                        (server, owner, client_id, room_key, target, payload, label, local_name, data, uploaded, failed, created_at)
                    VALUES ($server, $owner, $cid, $room, $target, $payload, $label, $name, $data, $uploaded, $failed, $created)");
                cmd.Parameters.AddWithValue("$cid", p.ClientId);
                cmd.Parameters.AddWithValue("$room", p.RoomKey);
                cmd.Parameters.AddWithValue("$target", p.Target);
                cmd.Parameters.AddWithValue("$payload", p.Payload);
                cmd.Parameters.AddWithValue("$label", p.Label);
                cmd.Parameters.AddWithValue("$name", p.LocalName);
                cmd.Parameters.AddWithValue("$data", (object?)p.Data ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$uploaded", p.Uploaded ? 1 : 0);
                cmd.Parameters.AddWithValue("$failed", p.Failed ? 1 : 0);
                cmd.Parameters.AddWithValue("$created", p.CreatedAt);
                cmd.ExecuteNonQuery();
            }
        }

        public void DeletePending(string clientId)
        {
            lock (_lock)
            {
                using var cmd = Cmd("DELETE FROM pending WHERE server = $server AND owner = $owner AND client_id = $cid");
                cmd.Parameters.AddWithValue("$cid", clientId);
                cmd.ExecuteNonQuery();
            }
        }

        public List<PendingRow> LoadPending()
        {
            var result = new List<PendingRow>();
            lock (_lock)
            {
                using var cmd = Cmd(@"
                    SELECT client_id, room_key, target, payload, label, local_name, data, uploaded, failed, created_at
                    FROM pending WHERE server = $server AND owner = $owner ORDER BY created_at");
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    result.Add(new PendingRow(
                        r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5),
                        r.IsDBNull(6) ? null : (byte[])r.GetValue(6),
                        r.GetInt64(7) == 1, r.GetInt64(8) == 1, r.GetInt64(9)));
                }
            }
            return result;
        }

        // NGƯỜI DÙNG / NHÓM / LỜI MỜI

        // name: "users" | "groups" | "invites" | "me"
        public void SaveSnapshot(string name, JsonElement json)
        {
            lock (_lock)
            {
                using var cmd = Cmd("INSERT OR REPLACE INTO snapshot (server, owner, name, json) VALUES ($server, $owner, $name, $json)");
                cmd.Parameters.AddWithValue("$name", name);
                cmd.Parameters.AddWithValue("$json", json.GetRawText());
                cmd.ExecuteNonQuery();
            }
        }

        public JsonElement? LoadSnapshot(string name)
        {
            lock (_lock)
            {
                using var cmd = Cmd("SELECT json FROM snapshot WHERE server = $server AND owner = $owner AND name = $name");
                cmd.Parameters.AddWithValue("$name", name);
                if (cmd.ExecuteScalar() is not string text) return null;
                using var doc = JsonDocument.Parse(text);
                return doc.RootElement.Clone();
            }
        }

        public void Dispose()
        {
            _flushTimer.Dispose();
            Flush();
            lock (_lock)
            {
                _db.Dispose();
            }
        }
    }
}
