using Microsoft.UI.Xaml;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace WinUIChatApp
{
    // Provides application-specific behavior to supplement the default Application class.
    public partial class App : Application
    {
        // Cửa sổ chính, dùng cho hộp thoại chọn file (cần handle của cửa sổ).
        public static Window? MainWindow { get; private set; }


        // Initializes the singleton application object.  This is the first line of authored code
        // executed, and as such is the logical equivalent of main() or WinMain().
        public App()
        {
            InitializeComponent();
        }

        // Invoked when the application is launched.
        // args: Details about the launch request and process.
        protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
        {
            MainWindow = new MainWindow();
            MainWindow.Closed += (_, _) =>
            {
                // Đóng cửa sổ chính thì đóng luôn các cửa sổ kho ảnh, ghi nốt dữ liệu xuống máy
                Views.MediaGalleryWindow.CloseAll();
                Services.ChatClient.Instance.Db?.Flush();
            };
            MainWindow.Activate();
        }
    }
}
