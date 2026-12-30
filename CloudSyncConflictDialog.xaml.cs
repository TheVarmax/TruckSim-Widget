using System.Windows;
using System.Windows.Input;

namespace ETSOverlay
{
    public partial class CloudSyncConflictDialog : Window
    {
        public enum ConflictResult
        {
            Download,
            Overwrite,
            Cancel
        }

        public ConflictResult Result { get; private set; } = ConflictResult.Cancel;

        public CloudSyncConflictDialog() : this("en") { }

        public CloudSyncConflictDialog(string? uiLanguage)
        {
            InitializeComponent();
            ApplyLocalization(uiLanguage == "uk");
            MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        }

        private void ApplyLocalization(bool uk)
        {
            if (uk)
            {
                Title = "Конфлікт хмарної синхронізації";
                TitleBlock.Text = "Конфлікт хмарної синхронізації";
                BodyBlock.Text = "Хмарні налаштування були змінені на іншому пристрої. Що ви хочете зробити?";
                BtnDownload.Content = "Завантажити налаштування з хмари";
                BtnOverwrite.Content = "Перезаписати хмару з цього ПК";
                BtnCancel.Content = "Скасувати";
            }
            else
            {
                Title = "Cloud Sync Conflict";
                TitleBlock.Text = "Cloud Sync Conflict";
                BodyBlock.Text = "Cloud settings were changed on another device. What do you want to do?";
                BtnDownload.Content = "Download cloud settings";
                BtnOverwrite.Content = "Overwrite cloud with this PC";
                BtnCancel.Content = "Cancel";
            }
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Result = ConflictResult.Cancel;
                DialogResult = false;
                e.Handled = true;
                return;
            }
            base.OnPreviewKeyDown(e);
        }

        private void BtnDownload_Click(object sender, RoutedEventArgs e)
        {
            Result = ConflictResult.Download;
            DialogResult = true;
        }

        private void BtnOverwrite_Click(object sender, RoutedEventArgs e)
        {
            Result = ConflictResult.Overwrite;
            DialogResult = true;
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            Result = ConflictResult.Cancel;
            DialogResult = false;
        }
    }
}
