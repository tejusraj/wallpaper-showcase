using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using WallpaperShowcase.Core;

namespace WallpaperShowcase.UI;

public partial class TestUnlockDialog : Window
{
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _rehideTimer;
    private bool _verifying;
    private bool _closed;

    public bool Verified { get; private set; }

    public TestUnlockDialog(AppSettings settings)
    {
        InitializeComponent();
        _settings = settings;
        _rehideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _rehideTimer.Tick += (_, _) =>
        {
            _rehideTimer.Stop();
            RevealBtn.IsChecked = false;
        };

        SourceInitialized += (_, _) => WinTheme.ApplyDarkAppChrome(new WindowInteropHelper(this).Handle);
        Loaded += (_, _) => TestPassword.Focus();
        Closed += (_, _) =>
        {
            _closed = true;
            _rehideTimer.Stop();
        };
    }

    private string CurrentValue => RevealBtn.IsChecked == true ? TestPasswordVisible.Text : TestPassword.Password;

    private void Field_Changed(object sender, RoutedEventArgs e)
    {
        string val = CurrentValue;
        TestPlaceholder.Visibility = val.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        VerifyBtn.IsEnabled = val.Length > 0 && !_verifying;
        if (val.Length > 0) ResultRow.Visibility = Visibility.Collapsed;
    }

    private void Reveal_Changed(object sender, RoutedEventArgs e)
    {
        if (RevealBtn.IsChecked == true)
        {
            TestPasswordVisible.Text = TestPassword.Password;
            TestPassword.Visibility = Visibility.Collapsed;
            TestPasswordVisible.Visibility = Visibility.Visible;
            TestPasswordVisible.Focus();
            TestPasswordVisible.CaretIndex = TestPasswordVisible.Text.Length;
            _rehideTimer.Stop();
            _rehideTimer.Start();
        }
        else
        {
            _rehideTimer.Stop();
            TestPassword.Password = TestPasswordVisible.Text;
            TestPasswordVisible.Visibility = Visibility.Collapsed;
            TestPassword.Visibility = Visibility.Visible;
            TestPassword.Focus();
        }
    }

    private void Field_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && VerifyBtn.IsEnabled) Verify_Click(sender, e);
    }

    private async void Verify_Click(object sender, RoutedEventArgs e)
    {
        if (_verifying) return;
        string attempt = CurrentValue;
        if (attempt.Length == 0) return;

        _verifying = true;
        VerifyBtn.IsEnabled = false;
        bool ok = await Task.Run(() => _settings.VerifyPassword(attempt));
        _verifying = false;
        if (_closed) return;

        ResultRow.Visibility = Visibility.Visible;
        if (ok)
        {
            Verified = true;
            ResultIcon.Content = (Geometry)FindResource("Icon.CheckCircle");
            ResultIcon.Foreground = (Brush)FindResource("Brush.Success");
            ResultText.Foreground = (Brush)FindResource("Brush.Success");
            ResultText.Text = Strings.TestUnlockMatched;
            TestPassword.Clear();
            TestPasswordVisible.Clear();
            TestPlaceholder.Visibility = Visibility.Visible;
            VerifyBtn.IsEnabled = false;
        }
        else
        {
            ResultIcon.Content = (Geometry)FindResource("Icon.XCircle");
            ResultIcon.Foreground = (Brush)FindResource("Brush.Error");
            ResultText.Foreground = (Brush)FindResource("Brush.Error");
            ResultText.Text = Strings.TestUnlockWrong;
            VerifyBtn.IsEnabled = true;
            if (RevealBtn.IsChecked == true) { TestPasswordVisible.Focus(); TestPasswordVisible.SelectAll(); }
            else { TestPassword.Focus(); TestPassword.SelectAll(); }
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
