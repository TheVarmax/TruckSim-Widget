using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ETSOverlay
{
    public partial class CustomMessageBox : Window
    {
        public MessageBoxResult Result { get; private set; } = MessageBoxResult.No;
        public bool IsDontAskAgainChecked { get; private set; } = false;

        public CustomMessageBox(string message, string title, string yesText, string noText, bool showCheckbox = false, string checkboxText = "")
        {
            InitializeComponent();
            Title = title;
            TitleBlock.Text = title;

            if (showCheckbox)
            {
                ChkDontAskAgain.Visibility = Visibility.Visible;
                ChkDontAskAgain.Content = checkboxText;
            }

            // Split the message into paragraphs and apply theme-aware formatting
            var paragraphs = message.Split(new[] { "\n\n" }, StringSplitOptions.None);
            for (int i = 0; i < paragraphs.Length; i++)
            {
                var tb = new TextBlock
                {
                    Text = paragraphs[i],
                    TextWrapping = TextWrapping.Wrap,
                    Margin = i == paragraphs.Length - 1 ? new Thickness(0) : new Thickness(0, 0, 0, 10),
                    FontSize = 13
                };

                if (paragraphs.Length == 1)
                {
                    tb.SetResourceReference(TextBlock.ForegroundProperty, "MainTextBrush");
                    tb.Opacity = 0.85;
                }
                else if (i == 0)
                {
                    tb.SetResourceReference(TextBlock.ForegroundProperty, "MainTextBrush");
                    tb.FontWeight = FontWeights.SemiBold;
                }
                else if (i == paragraphs.Length - 1)
                {
                    tb.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
                    tb.FontStyle = FontStyles.Italic;
                }
                else
                {
                    tb.SetResourceReference(TextBlock.ForegroundProperty, "MainTextBrush");
                    tb.Opacity = 0.85;
                }

                MessageContainer.Children.Add(tb);
            }

            BtnYes.Content = yesText;
            if (string.IsNullOrEmpty(noText))
            {
                BtnNo.Visibility = Visibility.Collapsed;
                // Center the Yes button if it's the only one
                BtnYes.Margin = new Thickness(0);
                ButtonsPanel.HorizontalAlignment = HorizontalAlignment.Center;
            }
            else
            {
                BtnNo.Content = noText;
            }

            MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);
            if (e.Key == Key.Escape)
            {
                Result = MessageBoxResult.No;
                IsDontAskAgainChecked = ChkDontAskAgain.IsChecked ?? false;
                Close();
                e.Handled = true;
            }
        }

        private void BtnYes_Click(object sender, RoutedEventArgs e)
        {
            Result = MessageBoxResult.Yes;
            IsDontAskAgainChecked = ChkDontAskAgain.IsChecked ?? false;
            Close();
        }

        private void BtnNo_Click(object sender, RoutedEventArgs e)
        {
            Result = MessageBoxResult.No;
            IsDontAskAgainChecked = ChkDontAskAgain.IsChecked ?? false;
            Close();
        }

        private static Window? GetSafeOwner(Window? candidate)
        {
            try
            {
                if (candidate != null && !(candidate is HudWindow) && candidate.IsLoaded && candidate.IsVisible)
                {
                    var handle = new System.Windows.Interop.WindowInteropHelper(candidate).Handle;
                    if (handle != IntPtr.Zero)
                        return candidate;
                }

                if (Application.Current != null)
                {
                    foreach (Window win in Application.Current.Windows)
                    {
                        if (win != null && !(win is HudWindow) && win.IsLoaded && win.IsVisible)
                        {
                            var handle = new System.Windows.Interop.WindowInteropHelper(win).Handle;
                            if (handle != IntPtr.Zero)
                                return win;
                        }
                    }
                }
            }
            catch
            {
            }

            return null;
        }

        public static MessageBoxResult Show(Window? owner, string message, string title, string yesText, string noText)
        {
            var msgBox = new CustomMessageBox(message, title, yesText, noText);
            var safeOwner = GetSafeOwner(owner);
            if (safeOwner != null)
            {
                try
                {
                    msgBox.Owner = safeOwner;
                }
                catch
                {
                    msgBox.Owner = null;
                    msgBox.ShowInTaskbar = true;
                }
            }
            else
            {
                msgBox.Owner = null;
                msgBox.ShowInTaskbar = true;
                msgBox.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
            msgBox.Loaded += (s, e) =>
            {
                try
                {
                    msgBox.Activate();
                    msgBox.Focus();
                }
                catch
                {
                }
            };
            msgBox.ShowDialog();
            return msgBox.Result;
        }

        public static (MessageBoxResult result, bool isCheckboxChecked) ShowWithCheckbox(Window? owner, string message, string title, string yesText, string noText, string checkboxText)
        {
            var msgBox = new CustomMessageBox(message, title, yesText, noText, true, checkboxText);
            var safeOwner = GetSafeOwner(owner);
            if (safeOwner != null)
            {
                try
                {
                    msgBox.Owner = safeOwner;
                }
                catch
                {
                    msgBox.Owner = null;
                    msgBox.ShowInTaskbar = true;
                }
            }
            else
            {
                msgBox.Owner = null;
                msgBox.ShowInTaskbar = true;
                msgBox.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
            msgBox.Loaded += (s, e) =>
            {
                try
                {
                    msgBox.Activate();
                    msgBox.Focus();
                }
                catch
                {
                }
            };
            msgBox.ShowDialog();
            return (msgBox.Result, msgBox.IsDontAskAgainChecked);
        }
    }
}
