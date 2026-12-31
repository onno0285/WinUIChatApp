using WinUIChatApp.Models;

namespace WinUIChatApp.Services
{
    public static class FileDownloads
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };
        private static readonly Dictionary<string, string> Saved = new();

        public static string Folder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

        public static async Task<(string? Path, string? Error)> DownloadAsync(ChatMessage m)
        {
            if (m.FileName == "") return (null, "Tin này không có file");
            if (SavedPath(m) is { } existing) return (existing, null);

            try
            {
                Directory.CreateDirectory(Folder);
                var path = UniquePath(SuggestedName(m));
                using (var res = await Http.GetAsync(m.MediaUrl, HttpCompletionOption.ResponseHeadersRead))
                {
                    if (!res.IsSuccessStatusCode)
                        return (null, res.StatusCode == System.Net.HttpStatusCode.NotFound
                            ? "File không còn trên server"
                            : "Không tải được file (lỗi " + (int)res.StatusCode + ")");
                    await using var input = await res.Content.ReadAsStreamAsync();
                    await using var output = File.Create(path);
                    await input.CopyToAsync(output);
                }
                Saved[m.FileName] = path;
                ChatClient.Instance.Db?.SetDownloaded(m.FileName, path);
                return (path, null);
            }
            catch (HttpRequestException)
            {
                return (null, "Chưa kết nối được server");
            }
            catch (Exception ex)
            {
                return (null, "Không lưu được file: " + ex.Message);
            }
        }

        public static string? SavedPath(ChatMessage m)
        {
            if (m.FileName == "") return null;
            if (!Saved.TryGetValue(m.FileName, out var path))
            {
                try { path = ChatClient.Instance.Db?.DownloadedPath(m.FileName); } catch { path = null; }
                if (path == null) return null;
                Saved[m.FileName] = path;
            }
            return File.Exists(path) ? path : null;
        }

        public static string? Delete(ChatMessage m)
        {
            var path = SavedPath(m);
            try
            {
                if (path != null) File.Delete(path);
            }
            catch (Exception ex)
            {
                return "Không xoá được file: " + ex.Message;
            }
            Saved.Remove(m.FileName);
            try { ChatClient.Instance.Db?.SetDownloaded(m.FileName, null); } catch { }
            return null;
        }

        public static void OpenFolder(string path)
        {
            System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + path + "\"");
        }

        private static string SuggestedName(ChatMessage m)
        {
            var name = m.MessageType == "file" && m.Text != "" ? m.Text : "HelloHAU_" + m.FileName;
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            if (Path.GetExtension(name) == "") name += Path.GetExtension(m.FileName);
            return name;
        }

        private static string UniquePath(string name)
        {
            var path = Path.Combine(Folder, name);
            var stem = Path.GetFileNameWithoutExtension(name);
            var ext = Path.GetExtension(name);
            for (var i = 1; File.Exists(path); i++) path = Path.Combine(Folder, $"{stem} ({i}){ext}");
            return path;
        }
    }
}
