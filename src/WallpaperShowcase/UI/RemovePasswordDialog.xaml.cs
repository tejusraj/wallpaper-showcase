using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using WallpaperShowcase.Core;

namespace WallpaperShowcase.UI;

public partial class RemovePasswordDialog : Window
{
    private readonly AppSettings _settings;
    private readonly bool _helloAvailable;
    private readonly DispatcherTimer _rehideTimer;
    private bool _touched;
    private bool _verifiedByHello;
    private bool _verifying;
    private bool _closed;

    public bool Confirmed { get; private set; }

    public RemovePasswordDialog(AppSettings settings, bool helloAvailable)
    {
        InitializeComponent();
        _settings = settings;
        _helloAvailable = helloAvailable;

        _rehideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _rehideTimer.Tick += (_, _) =>
        {
            _rehideTimer.Stop();
            RevealBtn.IsChecked = false;
        };

        SourceInitialized += (_, _) => WinTheme.ApplyDarkAppChrome(new WindowInteropHelper(this).Handle);
        Loaded += (_, _) =>
        {
            HelloWarningBox.Visibility = _helloAvailable ? Visibility.Collapsed : Visibility.Visible;
            VerifyHelloBtn.Visibility = _helloAvailable ? Visibility.Visible : Visibility.Collapsed;
            // Cancel is the default focused button per safety specification.
            CancelBtn.Focus();
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _rehideTimer.Stop();
        };
    }

    private string CurrentValue => RevealBtn.IsChecked == true ? CurrentPasswordVisible.Text : CurrentPassword.Password;

    private void CurrentPassword_Changed(object sender, RoutedEventArgs e)
    {
        if (_verifiedByHello) return;
        string val = CurrentValue;
        if (val.Length > 0) _touched = true;
        CurrentPlaceholder.Visibility = val.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (val.Length == 0)
        {
            RemoveBtn.IsEnabled = false;
            if (_touched) ShowFeedback(Strings.RemoveDialogEnterCurrent, isError: true);
            else FeedbackRow.Visibility = Visibility.Collapsed;
        }
        else
        {
            RemoveBtn.IsEnabled = true;
            FeedbackRow.Visibility = Visibility.Collapsed;
        }
    }

    private void Reveal_Changed(object sender, RoutedEventArgs e)
    {
        bool show = RevealBtn.IsChecked == true;
        if (show)
        {
            CurrentPasswordVisible.Text = CurrentPassword.Password;
            CurrentPassword.Visibility = Visibility.Collapsed;
            CurrentPasswordVisible.Visibility = Visibility.Visible;
            CurrentPasswordVisible.Focus();
            CurrentPasswordVisible.CaretIndex = CurrentPasswordVisible.Text.Length;
            _rehideTimer.Stop();
            _rehideTimer.Start();
        }
        else
        {
            _rehideTimer.Stop();
            CurrentPassword.Password = CurrentPasswordVisible.Text;
            CurrentPasswordVisible.Visibility = Visibility.Collapsed;
            CurrentPassword.Visibility = Visibility.Visible;
            CurrentPassword.Focus();
        }
    }

    private void CurrentPassword_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && RemoveBtn.IsEnabled) Remove_Click(sender, e);
    }

    private async void VerifyHello_Click(object sender, RoutedEventArgs e)
    {
        VerifyHelloBtn.IsEnabled = false;
        RemoveBtn.IsEnabled = false;
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            bool ok = await WindowsHello.TestForHandleAsync(hwnd, "Confirm removing unlock password", TimeSpan.FromSeconds(30));
            if (_closed) return;
            if (ok)
            {
                _verifiedByHello = true;
                CurrentPassword.IsEnabled = false;
                CurrentPasswordVisible.IsEnabled = false;
                RevealBtn.IsEnabled = false;
                ShowFeedback(Strings.RemoveDialogHelloVerified, isError: false);
                RemoveBtn.IsEnabled = true;
                RemoveBtn.Focus();
            }
            else
            {
                ShowFeedback("Windows Hello verification was canceled. Enter your current password instead.", isError: true);
                RemoveBtn.IsEnabled = CurrentValue.Length > 0;
            }
        }
        finally
        {
            if (!_closed)
            {
                VerifyHelloBtn.IsEnabled = !_verifiedByHello;
                Activate();
            }
        }
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (_verifying) return;
        if (_verifiedByHello)
        {
            Confirmed = true;
            DialogResult = true;
            Close();
            return;
        }

        string attempt = CurrentValue;
        if (attempt.Length == 0)
        {
            ShowFeedback(Strings.RemoveDialogEnterCurrent, isError: true);
            return;
        }

        _verifying = true;
        RemoveBtn.IsEnabled = false;
        bool ok = await Task.Run(() => _settings.VerifyPassword(attempt));
        _verifying = false;
        if (_closed) return;

        if (ok)
        {
            Confirmed = true;
            DialogResult = true;
            Close();
        }
        else
        {
            ShowFeedback(Strings.RemoveDialogWrongPassword, isError: true);
            RemoveBtn.IsEnabled = true;
            if (RevealBtn.IsChecked == true)
            {
                CurrentPasswordVisible.Focus();
                CurrentPasswordVisible.SelectAll();
            }
            else
            {
                CurrentPassword.Focus();
                CurrentPassword.SelectAll();
            }
        }
    }

    private void ShowFeedback(string message, bool isError)
    {
        FeedbackRow.Visibility = Visibility.Visible;
        FeedbackIcon.Content = (Geometry)FindResource(isError ? "Icon.XCircle" : "Icon.CheckCircle");
        var brush = (Brush)FindResource(isError ? "Brush.Error" : "Brush.Success");
        FeedbackIcon.Foreground = brush;
        FeedbackText.Foreground = brush;
        FeedbackText.Text = message;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        Confirmed = false;
        DialogResult = false;
        Close();
    }
}
