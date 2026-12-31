using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using WinUIChatApp.Services;

namespace WinUIChatApp
{
    public sealed partial class LoginPage : Page
    {
        public sealed record Registered(string Username);

        private Registered? _registered;

        public LoginPage()
        {
            InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _registered = e.Parameter as Registered;
        }

        private void Page_Loaded(object sender, RoutedEventArgs e)
        {
            txtServer.Text = AppSettings.ServerUrl;
            txtUser.Text = AppSettings.SavedUsername ?? "";

            if (_registered != null)
            {
                txtUser.Text = _registered.Username;
                lblSuccess.Text = "Đăng ký thành công! Vui lòng đăng nhập";
                lblSuccess.Visibility = Visibility.Visible;
                txtPass.Focus(FocusState.Programmatic);
                return;
            }

            if (AppSettings.SavedUsername != null && AppSettings.SavedToken != null)
            {
                Frame.Navigate(typeof(MainPage));
            }
        }

        private void Login_Click(object sender, RoutedEventArgs e) => _ = LoginAsync();

        private void Pass_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Enter) _ = LoginAsync();
        }

        private void ToRegister_Click(object sender, RoutedEventArgs e)
        {
            var server = AppSettings.NormalizeServerUrl(txtServer.Text);
            if (server == null)
            {
                lblStatus.Text = "Nhập đúng địa chỉ server trước khi đăng ký";
                return;
            }
            AppSettings.ServerUrl = server;
            Frame.Navigate(typeof(RegisterPage), server);
        }

        private async Task LoginAsync()
        {
            var server = AppSettings.NormalizeServerUrl(txtServer.Text);
            var user = txtUser.Text.Trim();
            var pass = txtPass.Password;
            lblSuccess.Visibility = Visibility.Collapsed;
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
            btnToRegister.IsEnabled = !busy;
            if (busy) lblStatus.Text = "";
        }
    }
}
