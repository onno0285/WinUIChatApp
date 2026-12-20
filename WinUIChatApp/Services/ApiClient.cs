using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using WinUIChatApp.Models;

namespace WinUIChatApp.Services
{
    // Gọi các API HTTP của server: đăng ký, đăng nhập, tải ảnh đại diện, tải ảnh / video / tệp lên.
    public static class ApiClient
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };

        public record AuthResult(bool Ok, string? Username = null, string? Token = null, string? Error = null);
        public record UploadResult(bool Ok, string? FileName = null, string? Kind = null, long AvatarVersion = 0, string? Error = null);

        // POST /api/login hoặc /api/register với { username, password }.
        public static async Task<AuthResult> AuthAsync(string serverUrl, string username, string password, bool register)
        {
            try
            {
                var body = JsonSerializer.Serialize(new { username, password });
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                var res = await Http.PostAsync(serverUrl + (register ? "/api/register" : "/api/login"),
                    new StringContent(body, Encoding.UTF8, "application/json"), cts.Token);
                var json = JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;
                if (!json.Bool("ok")) return new AuthResult(false, Error: json.Str("error", "Lỗi không xác định"));
                return new AuthResult(true, json.Str("username", username), json.Str("token"));
            }
            catch
            {
                return new AuthResult(false, Error: $"Không kết nối được server {serverUrl}");
            }
        }

        // POST /api/upload (header Authorization: Bearer &lt;token&gt;, X-File-Name: tên file gốc đã encodeURIComponent).
        public static async Task<UploadResult> UploadFileAsync(string serverUrl, string token, string fileName, byte[] data)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, serverUrl + "/api/upload");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                req.Headers.Add("X-File-Name", Uri.EscapeDataString(fileName));
                req.Content = new ByteArrayContent(data);
                req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                var res = await Http.SendAsync(req);
                var json = JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;
                if (!json.Bool("ok")) return new UploadResult(false, Error: json.Str("error", "Không tải file lên được"));
                return new UploadResult(true, json.Str("fileName"), json.Str("kind"));
            }
            catch
            {
                return new UploadResult(false, Error: $"Không kết nối được server {serverUrl}");
            }
        }

        // POST /api/avatar (header Authorization: Bearer &lt;token&gt;, body: ảnh JPEG/PNG, tối đa 2 MB).
        public static async Task<UploadResult> UploadAvatarAsync(string serverUrl, string token, byte[] image)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, serverUrl + "/api/avatar");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                req.Content = new ByteArrayContent(image);
                req.Content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
                var res = await Http.SendAsync(req);
                var json = JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;
                if (!json.Bool("ok")) return new UploadResult(false, Error: json.Str("error", "Không tải ảnh lên được"));
                return new UploadResult(true, AvatarVersion: json.Long("avatarVersion"));
            }
            catch
            {
                return new UploadResult(false, Error: $"Không kết nối được server {serverUrl}");
            }
        }
    }
}
