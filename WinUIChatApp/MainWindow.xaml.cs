using Microsoft.UI.Xaml;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace WinUIChatApp
{
    // The application window. This hosts a Frame that displays pages. Add your
    // UI and logic to MainPage.xaml / MainPage.xaml.cs instead of here so you
    // can use Page features such as navigation events and the Loaded lifecycle.
    public sealed partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();

            ExtendsContentIntoTitleBar = true;
            SetTitleBar(AppTitleBar);

            AppWindow.SetIcon("Assets/AppIcon.ico");

            // Màn hình máy tính rộng: mở sẵn cửa sổ đủ chỗ cho 3 cột (thanh bên, danh sách, đoạn chat)
            AppWindow.Resize(new Windows.Graphics.SizeInt32(1280, 800));

            // Navigate the root frame to the main page on startup.
            RootFrame.Navigate(typeof(LoginPage));
        }
    }
}
