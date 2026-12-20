using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using WinUIChatApp.Services;

namespace WinUIChatApp
{
    // Màn hình đăng nhập / đăng ký (tương ứng LoginActivity + RegisterActivity bên Android).
    // Đã đăng nhập từ trước thì vào thẳng màn hình chính.
    public sealed partial class LoginPage : Page
    {
        public LoginPage()
        {
            InitializeComponent();
        }

        private void Page_Loaded(object sender, RoutedEventArgs e)
        {
            txtServer.Text = AppSettings.ServerUrl;
            txtUser.Text = AppSettings.SavedUsername ?? "";

            // Đã có phiên đăng nhập lưu trên máy: vào thẳng màn hình chính
            if (AppSettings.SavedUsername != null && AppSettings.SavedToken != null)
            {
                Frame.Navigate(typeof(MainPage));
            }
        }

        private void Login_Click(object sender, RoutedEventArgs e) => _ = AuthAsync(register: false);

        private void Register_Click(object sender, RoutedEventArgs e) => _ = AuthAsync(register: true);

        private void Pass_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Enter) _ = AuthAsync(register: false);
        }

        private async Task AuthAsync(bool register)
        {
            var server = AppSettings.NormalizeServerUrl(txtServer.Text);
            var user = txtUser.Text.Trim();
            var pass = txtPass.Password;
            if (server == null)
            {
                lblStatus.Text = "Địa chỉ server không hợp lệ";
                return;
            }
            if (user.Length == 0 || pass.Length == 0)
            {
                lblStatus.Text = "Vui lòng nhập đầy đủ thông tin";
                return;
            }

            SetBusy(true);
            AppSettings.ServerUrl = server;
            txtServer.Text = server;

            if (register)
            {
                var reg = await ApiClient.AuthAsync(server, user, pass, register: true);
                if (!reg.Ok)
                {
                    SetBusy(false);
                    lblStatus.Text = reg.Error;
                    return;
                }
            }

            // Đăng ký xong thì đăng nhập luôn
            var result = await ApiClient.AuthAsync(server, user, pass, register: false);
            SetBusy(false);
            if (!result.Ok || result.Token == null || result.Username == null)
            {
                lblStatus.Text = result.Error;
                return;
            }
            AppSettings.SaveSession(result.Username, result.Token);
            txtPass.Password = "";
            Frame.Navigate(typeof(MainPage));
        }

        private void SetBusy(bool busy)
        {
            progress.IsActive = busy;
            btnLogin.IsEnabled = !busy;
            btnRegister.IsEnabled = !busy;
            if (busy) lblStatus.Text = "";
        }
    }
}
