using System.Text.Json;

namespace WinUIChatApp.Services
{
    // Lưu cài đặt trên máy (giống SharedPreferences bên Android):
    // địa chỉ server, phiên đăng nhập, cuộc trò chuyện đã ghim, mốc đã đọc.
    // File nằm ở %LOCALAPPDATA%\HelloHAU\settings.json.
    public static class AppSettings
    {
        public const string DefaultServerUrl = "http://192.168.110.55:3000";

        private static readonly string Folder =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HelloHAU");
        private static readonly string FilePath = Path.Combine(Folder, "settings.json");
        private static Dictionary<string, string>? _data;
        private static readonly object Lock = new();

        private static Dictionary<string, string> Data
        {
            get
            {
                if (_data != null) return _data;
                try
                {
                    _data = File.Exists(FilePath)
                        ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FilePath)) ?? new()
                        : new();
                }
                catch
                {
                    _data = new();
                }
                return _data;
            }
        }

        public static string? Get(string key)
        {
            lock (Lock) return Data.TryGetValue(key, out var v) ? v : null;
        }

        public static void Set(string key, string? value)
        {
            lock (Lock)
            {
                if (value == null) Data.Remove(key);
                else Data[key] = value;
                try
                {
                    Directory.CreateDirectory(Folder);
                    File.WriteAllText(FilePath, JsonSerializer.Serialize(Data));
                }
                catch
                {
                    // Không ghi được file cài đặt: bỏ qua, lần sau vẫn chạy được
                }
            }
        }

        public static string ServerUrl
        {
            get => Get("server_url") ?? DefaultServerUrl;
            set => Set("server_url", value);
        }

        // Chuẩn hoá địa chỉ server người dùng nhập: "192.168.1.5", "192.168.1.5:3000",
        // "http://192.168.1.5:3000" đều thành "http://192.168.1.5:3000". Sai định dạng thì trả về null.
        public static string? NormalizeServerUrl(string input)
        {
            var text = input.Trim().TrimEnd('/');
            if (text.Length == 0) return null;
            if (!text.StartsWith("http://") && !text.StartsWith("https://")) text = "http://" + text;
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host)) return null;
            // Không ghi cổng thì dùng cổng mặc định của server (3000)
            var port = uri.IsDefaultPort ? 3000 : uri.Port;
            return $"{uri.Scheme}://{uri.Host}:{port}";
        }

        // PHIÊN ĐĂNG NHẬP

        public static string? SavedUsername => Get("username");
        public static string? SavedToken => Get("token");

        public static void SaveSession(string username, string token)
        {
            Set("username", username);
            Set("token", token);
        }

        public static void ClearSession()
        {
            Set("username", null);
            Set("token", null);
        }

        // SHORTCUT: CÁC CUỘC TRÒ CHUYỆN ĐÃ GHIM LÊN THANH BÊN TRÁI

        private static string PinKey(string me) => $"pins_{ServerUrl}_{me}";

        public static List<string> Pinned(string me) =>
            (Get(PinKey(me)) ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();

        public static bool IsPinned(string me, string key) => Pinned(me).Contains(key);

        public static void SetPinned(string me, string key, bool pinned)
        {
            var list = Pinned(me);
            list.Remove(key);
            if (pinned) list.Add(key);
            Set(PinKey(me), string.Join('\n', list));
        }

        // MỐC ĐÃ ĐỌC CỦA TỪNG CUỘC TRÒ CHUYỆN (ĐỂ ĐẾM TIN CHƯA ĐỌC)

        public static long? LastRead(string me, string roomKey) =>
            long.TryParse(Get($"read_{ServerUrl}_{me}_{roomKey}"), out var v) ? v : null;

        public static void SetLastRead(string me, string roomKey, long id)
        {
            if (id > (LastRead(me, roomKey) ?? 0)) Set($"read_{ServerUrl}_{me}_{roomKey}", id.ToString());
        }
    }
}
