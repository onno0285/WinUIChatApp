using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIChatApp.Models;

namespace WinUIChatApp.Views
{
    // Chọn mẫu hiển thị cho từng dòng: tin gửi, tin nhận, tin hệ thống, dòng ngày.
    public partial class MessageTemplateSelector : DataTemplateSelector
    {
        public DataTemplate? Sent { get; set; }
        public DataTemplate? Received { get; set; }
        public DataTemplate? System { get; set; }
        public DataTemplate? Date { get; set; }

        protected override DataTemplate? SelectTemplateCore(object item) => item switch
        {
            DateItem => Date,
            ChatMessage { IsSystem: true } => System,
            ChatMessage { IsMine: true } => Sent,
            ChatMessage => Received,
            _ => null,
        };

        protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
    }
}
