using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using WallpaperShowcase.Core;

namespace WallpaperShowcase.UI;

public partial class TestUnlockDialog : Window
{
    private static readonly SolidColorBrush ErrorPillBg = FrozenBrush(0x1A, 0xE3, 0x6B, 0x70);
    private static readonly SolidColorBrush ErrorPillBorder = FrozenBrush(0x45, 0xE3, 0x6B, 0x70);
    private static readonly SolidColorBrush SuccessPillBg = FrozenBrush(0x18, 0x35, 0xBD, 0x78);
    private static readonly SolidColorBrush SuccessPillBorder = FrozenBrush(0x42, 0x35, 0xBD, 0x78);

    private static SolidColorBrush FrozenBrush(byte a, byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        br.Freeze();
        return br;
    }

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
        Activated += (_, _) => UpdateCapsLockIndicator();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Capital)
                Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(UpdateCapsLockIndicator));
        };
        PreviewKeyUp += (_, _) => UpdateCapsLockIndicator();
        Loaded += (_, _) =>
        {
            UpdateCapsLockIndicator();
            if (SystemParameters.ClientAreaAnimation)
            {
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                ease.Freeze();
                Opacity = 0;
                BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(155)) { EasingFunction = ease });
                DialogScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.965, 1.0, TimeSpan.FromMilliseconds(165)) { EasingFunction = ease });
                DialogScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.965, 1.0, TimeSpan.FromMilliseconds(165)) { EasingFunction = ease });
            }
            TestPassword.Focus();
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _rehideTimer.Stop();
        };
    }

    private string CurrentValue => RevealBtn.IsChecked == true ? TestPasswordVisible.Text : TestPassword.Password;

    private void UpdateCapsLockIndicator()
    {
        bool caps = Keyboard.IsKeyToggled(Key.CapsLock) || Console.CapsLock;
        CapsWarningRow.Visibility = caps ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Field_Changed(object sender, RoutedEventArgs e)
    {
        UpdateCapsLockIndicator();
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
        UpdateCapsLockIndicator();
        if (e.Key == Key.Enter && VerifyBtn.IsEnabled) Verify_Click(sender, e);
    }

    private async void Verify_Click(object sender, RoutedEventArgs e)
    {
        if (_verifying) return;
        string attempt = CurrentValue;
        if (attempt.Length == 0) return;

        _verifying = true;
        VerifyBtn.IsEnabled = false;
        VerifyBtn.Content = "Verifying…";
        bool ok = await Task.Run(() => _settings.VerifyPassword(attempt));
        _verifying = false;
        if (_closed) return;

        VerifyBtn.Content = "Verify";
        ResultRow.Visibility = Visibility.Visible;
        if (SystemParameters.ClientAreaAnimation)
        {
            ResultRow.Opacity = 0;
            ResultRow.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(150))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
        }
        else
        {
            ResultRow.Opacity = 1.0;
        }

        if (ok)
        {
            Verified = true;
            ResultRow.Background = SuccessPillBg;
            ResultRow.BorderBrush = SuccessPillBorder;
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
            ResultRow.Background = ErrorPillBg;
            ResultRow.BorderBrush = ErrorPillBorder;
            ResultIcon.Content = (Geometry)FindResource("Icon.XCircle");
            ResultIcon.Foreground = (Brush)FindResource("Brush.Error");
            ResultText.Foreground = (Brush)FindResource("Brush.Error");
            ResultText.Text = Strings.TestUnlockWrong;
            VerifyBtn.IsEnabled = true;
            PlayShake();
            if (RevealBtn.IsChecked == true) { TestPasswordVisible.Focus(); TestPasswordVisible.SelectAll(); }
            else { TestPassword.Focus(); TestPassword.SelectAll(); }
        }
    }

    private void PlayShake()
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        var anim = new DoubleAnimationUsingKeyFrames();
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(-6, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(45))));
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(6, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(95))));
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(-4, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(145))));
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(4, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(195))));
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(-2, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(240))));
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(280))));
        InputShake.BeginAnimation(TranslateTransform.XProperty, anim);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
