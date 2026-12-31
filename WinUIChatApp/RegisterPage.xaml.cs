using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using WinUIChatApp.Services;

namespace WinUIChatApp
{
    public sealed partial class RegisterPage : Page
    {
        private string _server = "";

        public RegisterPage()
        {
            InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _server = e.Parameter as string ?? AppSettings.ServerUrl;
            txtServerInfo.Text = "Server: " + _server;
            txtUser.Focus(FocusState.Programmatic);
        }

        private void Register_Click(object sender, RoutedEventArgs e) => _ = RegisterAsync();

        private void Pass2_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Enter) _ = RegisterAsync();
        }

        private void Field_Changed(object sender, RoutedEventArgs e)
        {
            if (sender == txtUser) SetError(errUser, null);
            else if (sender == txtPass) SetError(errPass, null);
            else if (sender == txtPass2) SetError(errPass2, null);
            lblStatus.Text = "";
        }

        private async Task RegisterAsync()
        {
            var user = txtUser.Text.Trim();
            var pass = txtPass.Password;
            var pass2 = txtPass2.Password;

            var ok = true;
            if (user.Length == 0) ok = SetError(errUser, "Vui lòng nhập tên đăng nhập");
            else if (user.StartsWith('#')) ok = SetError(errUser, "Tên đăng nhập không được bắt đầu bằng #");
            if (pass.Length == 0) ok = SetError(errPass, "Vui lòng nhập mật khẩu");
            if (pass2.Length == 0) ok = SetError(errPass2, "Vui lòng nhập lại mật khẩu");
            else if (pass.Length > 0 && pass != pass2) ok = SetError(errPass2, "Mật khẩu nhập lại không khớp!");
            if (!ok) return;

            SetBusy(true);
            var result = await ApiClient.AuthAsync(_server, user, pass, register: true);
            SetBusy(false);
            if (!result.Ok)
            {
                if (result.Error != null && result.Error.Contains("Tên")) SetError(errUser, result.Error);
                else lblStatus.Text = result.Error ?? "Đăng ký thất bại";
                return;
            }

            Frame.Navigate(typeof(LoginPage), new LoginPage.Registered(result.Username ?? user));
        }

        private static bool SetError(TextBlock target, string? message)
        {
            target.Text = message ?? "";
            target.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
            return false;
        }

        private void SetBusy(bool busy)
        {
            progress.IsActive = busy;
            btnRegister.IsEnabled = !busy;
            if (busy) lblStatus.Text = "";
        }

        private void ToLogin_Click(object sender, RoutedEventArgs e) => Frame.Navigate(typeof(LoginPage));
    }
}
