using Microsoft.Win32;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Parami;

public partial class MainWindow : Window
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".wdp", ".jxr"
    };

    private const int DecodeWidth = 2600;
    private static readonly int DecodeConcurrency = Math.Clamp(Environment.ProcessorCount - 1, 2, 8);
    private const uint MonitorDefaultToNearest = 2;
    private const uint SetWindowFrameChanged = 0x0020;
    private const uint SetWindowShow = 0x0040;
    private static readonly IntPtr HwndTopMost = new(-1);
    private static readonly IntPtr HwndNotTopMost = new(-2);

    private readonly SemaphoreSlim _decodeSlots = new(DecodeConcurrency);
    private readonly Dictionary<string, BitmapSource> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<BitmapSource>> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly ScaleTransform _imageScale = new();
    private readonly TranslateTransform _imageTranslation = new();
    private readonly TransformGroup _imageTransform = new();
    private List<string> _files = [];
    private string _folder = "";
    private double _zoom = 1.0;
    private Point _dragStart;
    private Point _dragStartOffset;
    private int _index;
    private int _folderVersion;
    private int _selectionVersion;
    private bool _isFullScreen;
    private Rect _windowedBounds;
    private NativeRect _windowedNativeBounds;
    private WindowState _windowedState;
    private WindowStyle _windowedStyle;
    private ResizeMode _windowedResizeMode;
    private bool _windowedTopmost;
    private bool _isDraggingImage;

    public MainWindow()
    {
        InitializeComponent();
        var version = typeof(MainWindow).Assembly.GetName().Version;
        VersionText.Text = version is null ? "" : $"v{version.ToString(3)}";
        _imageTransform.Children.Add(_imageScale);
        _imageTransform.Children.Add(_imageTranslation);
        CurrentImage.RenderTransform = _imageTransform;
        CurrentImage.RenderTransformOrigin = new Point(0.5, 0.5);
    }

    private async void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "ぱら見 - 画像フォルダーを選択",
            Multiselect = false
        };
        if (Directory.Exists(_folder))
            dialog.InitialDirectory = _folder;

        if (dialog.ShowDialog(this) == true)
            await LoadFolderAsync(dialog.FolderName);
    }

    private async Task LoadFolderAsync(string folder)
    {
        OpenFolderButton.IsEnabled = false;
        try
        {
            var files = await Task.Run(() => Directory.EnumerateFiles(folder)
                .Where(file => ImageExtensions.Contains(Path.GetExtension(file)))
                .OrderBy(file => Path.GetFileName(file), StringComparer.OrdinalIgnoreCase)
                .ToList());

            _folderVersion++;
            _selectionVersion++;
            _folder = folder;
            _files = files;
            _index = 0;
            _cache.Clear();
            _pending.Clear();
            FolderText.Text = folder;
            CacheStatusText.Text = "";
            CurrentImage.Source = null;
            UpdateNavigation();

            if (_files.Count == 0)
            {
                EmptyMessage.Text = "対応する画像が見つかりません";
                EmptyDetail.Text = folder;
                StatusText.Text = "画像がありません";
                EmptyState.Visibility = Visibility.Visible;
                return;
            }

            _ = WarmFolderCacheAsync(_folderVersion, files.ToArray());
            await ShowCurrentAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "フォルダーを開けません", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            OpenFolderButton.IsEnabled = true;
        }
    }

    private async void Previous_Click(object sender, RoutedEventArgs e) => await MoveSelectionAsync(-1);

    private async void Next_Click(object sender, RoutedEventArgs e) => await MoveSelectionAsync(1);

    private async void First_Click(object sender, RoutedEventArgs e) => await MoveToIndexAsync(0);

    private async void Last_Click(object sender, RoutedEventArgs e) => await MoveToIndexAsync(_files.Count - 1);

    private void FullScreen_Click(object sender, RoutedEventArgs e) => ToggleFullScreen();

    private async Task MoveSelectionAsync(int direction)
    {
        if (_files.Count == 0)
            return;

        await MoveToIndexAsync(Math.Clamp(_index + direction, 0, _files.Count - 1));
    }

    private async Task MoveToIndexAsync(int index)
    {
        if (_files.Count == 0 || index == _index)
            return;

        _index = index;
        UpdateNavigation();
        await ShowCurrentAsync();
    }

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11 && !e.IsRepeat)
        {
            e.Handled = true;
            ToggleFullScreen();
            return;
        }

        if (e.Key == Key.Escape && _isFullScreen)
        {
            e.Handled = true;
            ToggleFullScreen();
            return;
        }

        if (_files.Count == 0)
            return;

        if (e.Key is Key.Right or Key.Down or Key.PageDown)
        {
            e.Handled = true;
            await MoveSelectionAsync(1);
        }
        else if (e.Key is Key.Left or Key.Up or Key.PageUp)
        {
            e.Handled = true;
            await MoveSelectionAsync(-1);
        }
    }

    private async void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            e.Handled = true;
            SetZoom(_zoom * Math.Pow(1.2, e.Delta / 120.0));
            return;
        }

        if (_files.Count == 0)
            return;

        e.Handled = true;
        await MoveSelectionAsync(e.Delta > 0 ? -1 : 1);
    }

    private void Window_MouseMove(object sender, MouseEventArgs e)
    {
        TopBar.Visibility = e.GetPosition(this).Y <= 68 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ToggleFullScreen()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (!_isFullScreen)
        {
            var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
            var monitorInfo = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref monitorInfo) || !GetWindowRect(hwnd, out var windowBounds))
                return;

            _windowedBounds = RestoreBounds;
            _windowedNativeBounds = windowBounds;
            _windowedState = WindowState;
            _windowedStyle = WindowStyle;
            _windowedResizeMode = ResizeMode;
            _windowedTopmost = Topmost;
            WindowStyle = System.Windows.WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
            if (!SetWindowPos(hwnd, HwndTopMost, monitorInfo.Monitor.Left, monitorInfo.Monitor.Top,
                    monitorInfo.Monitor.Right - monitorInfo.Monitor.Left,
                    monitorInfo.Monitor.Bottom - monitorInfo.Monitor.Top,
                    SetWindowFrameChanged | SetWindowShow))
            {
                Topmost = _windowedTopmost;
                WindowStyle = _windowedStyle;
                ResizeMode = _windowedResizeMode;
                return;
            }

            _isFullScreen = true;
        }
        else
        {
            WindowStyle = _windowedStyle;
            ResizeMode = _windowedResizeMode;
            Topmost = _windowedTopmost;
            if (_windowedState != WindowState)
                WindowState = _windowedState;

            var insertAfter = _windowedTopmost ? HwndTopMost : HwndNotTopMost;
            if (!SetWindowPos(hwnd, insertAfter, _windowedNativeBounds.Left, _windowedNativeBounds.Top,
                    _windowedNativeBounds.Right - _windowedNativeBounds.Left,
                    _windowedNativeBounds.Bottom - _windowedNativeBounds.Top,
                    SetWindowFrameChanged | SetWindowShow))
            {
                Left = _windowedBounds.Left;
                Top = _windowedBounds.Top;
                Width = _windowedBounds.Width;
                Height = _windowedBounds.Height;
            }
            _isFullScreen = false;
        }

        FullScreenButton.Content = _isFullScreen ? "全画面を終了 (Esc)" : "全画面 (F11)";
    }

    private void SetZoom(double scale)
    {
        _zoom = Math.Clamp(scale, 0.2, 8.0);
        _imageScale.ScaleX = _zoom;
        _imageScale.ScaleY = _zoom;
        if (_zoom <= 1.0)
        {
            _imageTranslation.X = 0;
            _imageTranslation.Y = 0;
        }
        else
        {
            ClampPan();
        }

        CurrentImage.Cursor = _zoom > 1.0 ? Cursors.Hand : Cursors.Arrow;
    }

    private void ClampPan()
    {
        if (CurrentImage.Source is not BitmapSource source || CurrentImage.ActualWidth <= 0 || CurrentImage.ActualHeight <= 0)
            return;

        var fit = Math.Min(CurrentImage.ActualWidth / source.Width, CurrentImage.ActualHeight / source.Height);
        var width = source.Width * fit * _zoom;
        var height = source.Height * fit * _zoom;
        var maxX = Math.Max(0, (width - CurrentImage.ActualWidth) / 2);
        var maxY = Math.Max(0, (height - CurrentImage.ActualHeight) / 2);
        _imageTranslation.X = Math.Clamp(_imageTranslation.X, -maxX, maxX);
        _imageTranslation.Y = Math.Clamp(_imageTranslation.Y, -maxY, maxY);
    }

    private void CurrentImage_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_zoom <= 1.0 || CurrentImage.Source is null)
            return;

        _isDraggingImage = true;
        _dragStart = e.GetPosition(this);
        _dragStartOffset = new Point(_imageTranslation.X, _imageTranslation.Y);
        CurrentImage.CaptureMouse();
        CurrentImage.Cursor = Cursors.SizeAll;
        e.Handled = true;
    }

    private void CurrentImage_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingImage)
        {
            CurrentImage.Cursor = _zoom > 1.0 ? Cursors.Hand : Cursors.Arrow;
            return;
        }

        var position = e.GetPosition(this);
        _imageTranslation.X = _dragStartOffset.X + position.X - _dragStart.X;
        _imageTranslation.Y = _dragStartOffset.Y + position.Y - _dragStart.Y;
        ClampPan();
        e.Handled = true;
    }

    private void CurrentImage_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingImage)
            return;

        _isDraggingImage = false;
        CurrentImage.ReleaseMouseCapture();
        CurrentImage.Cursor = _zoom > 1.0 ? Cursors.Hand : Cursors.Arrow;
        e.Handled = true;
    }

    private async Task ShowCurrentAsync()
    {
        var request = ++_selectionVersion;
        var path = _files[_index];
        SetZoom(1.0);
        _isDraggingImage = false;
        CurrentImage.ReleaseMouseCapture();
        StatusText.Text = Path.GetFileName(path);
        EmptyMessage.Text = "読み込み中…";
        EmptyDetail.Text = "";
        EmptyState.Visibility = Visibility.Visible;
        CurrentImage.Source = null;

        try
        {
            var image = await GetImageAsync(path);
            if (request != _selectionVersion)
                return;

            CurrentImage.Source = image;
            EmptyState.Visibility = Visibility.Collapsed;
            PrefetchNeighbors(_index);
        }
        catch (Exception ex)
        {
            if (request != _selectionVersion)
                return;

            EmptyMessage.Text = "この画像を表示できません";
            EmptyDetail.Text = ex.Message;
        }
    }

    private async Task WarmFolderCacheAsync(int folderVersion, string[] files)
    {
        CacheStatusText.Text = $"先読み 0 / {files.Length}";
        var next = 0;
        var completed = 0;

        async Task LoadNextAsync()
        {
            while (folderVersion == _folderVersion)
            {
                var index = next++;
                if (index >= files.Length)
                    return;

                try
                {
                    await GetImageAsync(files[index]);
                }
                catch (Exception)
                {
                    // A corrupt or unreadable file should not stop preloading the rest of the folder.
                }

                if (folderVersion != _folderVersion)
                    return;

                completed++;
                CacheStatusText.Text = $"先読み {completed} / {files.Length}";
            }
        }

        await Task.WhenAll(Enumerable.Range(0, Math.Min(DecodeConcurrency, files.Length)).Select(_ => LoadNextAsync()));
        if (folderVersion == _folderVersion)
            CacheStatusText.Text = "先読み完了";
    }

    private Task<BitmapSource> GetImageAsync(string path)
    {
        if (_cache.TryGetValue(path, out var cached))
            return Task.FromResult(cached);

        if (_pending.TryGetValue(path, out var pending))
            return pending;

        var folderVersion = _folderVersion;
        var task = Task.Run(async () =>
        {
            await _decodeSlots.WaitAsync();
            try
            {
                return Decode(path);
            }
            finally
            {
                _decodeSlots.Release();
            }
        });

        _pending[path] = task;
        _ = CacheWhenReadyAsync(path, task, folderVersion);
        return task;
    }

    private async Task CacheWhenReadyAsync(string path, Task<BitmapSource> task, int folderVersion)
    {
        try
        {
            var image = await task;
            if (folderVersion != _folderVersion)
                return;

            _cache[path] = image;
        }
        catch (Exception)
        {
            // The selected image reports decode errors; failed preloads are retried when selected.
        }
        finally
        {
            if (_pending.TryGetValue(path, out var current) && ReferenceEquals(current, task))
                _pending.Remove(path);
        }
    }

    private void PrefetchNeighbors(int current)
    {
        if (_files.Count < 2)
            return;

        if (current + 1 < _files.Count)
            _ = GetImageAsync(_files[current + 1]);
        if (current > 0)
            _ = GetImageAsync(_files[current - 1]);
    }

    private static BitmapSource Decode(string path)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
        // shortcut: WIC scales JPEG/PNG during decode; upgrade codecs only if other formats prove slow.
        bitmap.DecodePixelWidth = DecodeWidth;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private void UpdateNavigation()
    {
        var hasImages = _files.Count > 0;
        FirstButton.IsEnabled = hasImages && _index > 0;
        PreviousButton.IsEnabled = hasImages && _index > 0;
        NextButton.IsEnabled = hasImages && _index < _files.Count - 1;
        LastButton.IsEnabled = hasImages && _index < _files.Count - 1;
        CounterText.Text = hasImages ? $"{_index + 1} / {_files.Count}" : "0 / 0";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
