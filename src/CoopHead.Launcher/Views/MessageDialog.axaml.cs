using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace CoopHead.Launcher.Views
{
    public partial class MessageDialog : Window
    {
        public MessageDialog()
        {
            InitializeComponent();
        }

        public static async Task ShowAlertAsync(Window owner, string title, string message)
        {
            var dlg = new MessageDialog();
            dlg.Title = title;
            dlg.TitleBlock.Text = title;
            dlg.MessageBlock.Text = message;
            dlg.CancelButton.IsVisible = false;
            dlg.ConfirmButton.Content = "OK";
            await dlg.ShowDialog<bool>(owner);
        }

        public static async Task<bool> ShowConfirmAsync(Window owner, string title, string message, string confirmLabel = "Continue")
        {
            var dlg = new MessageDialog();
            dlg.Title = title;
            dlg.TitleBlock.Text = title;
            dlg.MessageBlock.Text = message;
            dlg.CancelButton.IsVisible = true;
            dlg.ConfirmButton.Content = confirmLabel;
            return await dlg.ShowDialog<bool>(owner);
        }

        private void Confirm_Click(object? sender, RoutedEventArgs e) => Close(true);
        private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);
    }
}
