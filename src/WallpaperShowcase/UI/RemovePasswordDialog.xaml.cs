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

public partial class RemovePasswordDialog : Window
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
        Activated += (_, _) => UpdateCapsLockIndicator();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Capital)
                Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(UpdateCapsLockIndicator));
        };
        PreviewKeyUp += (_, _) => UpdateCapsLockIndicator();
        Loaded += (_, _) =>
        {
            HelloWarningBox.Visibility = _helloAvailable ? Visibility.Collapsed : Visibility.Visible;
            HelloDivider.Visibility = _helloAvailable ? Visibility.Visible : Visibility.Collapsed;
            VerifyHelloBtn.Visibility = _helloAvailable ? Visibility.Visible : Visibility.Collapsed;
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

    private void UpdateCapsLockIndicator()
    {
        if (_verifiedByHello)
        {
            CapsWarningRow.Visibility = Visibility.Collapsed;
            return;
        }
        bool caps = Keyboard.IsKeyToggled(Key.CapsLock) || Console.CapsLock;
        CapsWarningRow.Visibility = caps ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CurrentPassword_Changed(object sender, RoutedEventArgs e)
    {
        if (_verifiedByHello) return;
        UpdateCapsLockIndicator();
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
        UpdateCapsLockIndicator();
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
                InputWrap.Opacity = 0.45;
                HelloDivider.Visibility = Visibility.Collapsed;
                VerifyHelloBtn.Visibility = Visibility.Collapsed;
                CapsWarningRow.Visibility = Visibility.Collapsed;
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
        RemoveBtn.Content = "Verifying…";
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
            RemoveBtn.Content = "Remove password";
            ShowFeedback(Strings.RemoveDialogWrongPassword, isError: true);
            RemoveBtn.IsEnabled = true;
            PlayShake();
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
        FeedbackRow.Background = isError ? ErrorPillBg : SuccessPillBg;
        FeedbackRow.BorderBrush = isError ? ErrorPillBorder : SuccessPillBorder;
        FeedbackIcon.Content = (Geometry)FindResource(isError ? "Icon.XCircle" : "Icon.CheckCircle");
        var brush = (Brush)FindResource(isError ? "Brush.Error" : "Brush.Success");
        FeedbackIcon.Foreground = brush;
        FeedbackText.Foreground = brush;
        FeedbackText.Text = message;
        if (SystemParameters.ClientAreaAnimation)
        {
            FeedbackRow.Opacity = 0;
            FeedbackRow.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(150))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
        }
        else
        {
            FeedbackRow.Opacity = 1.0;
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

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        Confirmed = false;
        DialogResult = false;
        Close();
    }
}
