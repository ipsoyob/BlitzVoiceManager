using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace BlitzVoiceManager
{
    public class AppConfig
    {
        public string GameDataPath { get; set; } = "";
        public string ActiveProfile { get; set; } = "Оригинальная озвучка";
        public List<string> Favorites { get; set; } = new();
        
        public bool IsLightTheme { get; set; } = false;
        public string AccentColor { get; set; } = "#FF8C00";
        public string BackgroundImagePath { get; set; } = "";

    }

    public class VoiceProfileItem
    {
        public string Name { get; set; } = "";
        public string FolderPath { get; set; } = "";
        public bool IsOfficial { get; set; }
        public long FileSizeBytes { get; set; }
        public string Sha256 { get; set; } = "";
        public string PreviewUrl { get; set; } = "";
        public bool IsForBlitz { get; set; }
        public override string ToString() => IsOfficial ? $"★  {Name}" : Name;
    }

    public class RemotePackInfo
    {
        public string name { get; set; } = "";
        public string url { get; set; } = "";
        public string preview_url { get; set; } = "";
        public string source { get; set; } = "";
    }

    public class RemoteAppVersion
    {
        public string version { get; set; } = "";
        public string exe_url { get; set; } = "";
    }


    public partial class MainWindow : Window
    {
        private const string ManifestUrl = "https://github.com/ipsoyob/blitz-voice-packs/raw/main/packs.json";
        private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(25) };

        private const string AppVersion = "1.4";
        private const string AppVersionUrl = "https://github.com/ipsoyob/blitz-voice-packs/raw/refs/heads/main/app_version.json";

        private Button UpdateAppBtn = null!;
        private string? _remoteExeUrl;

        private readonly string _baseDir = AppDomain.CurrentDomain.BaseDirectory;
        private readonly string _profilesRoot;
        private readonly string _backupDir;
        private readonly string _officialDir;
        private readonly string _forBlitzDir;
        private readonly string _customDir;
        private readonly string _configPath;
        private AppConfig _config = new();

        private ListBox ProfilesListBox = null!;
        private string _activeTab = "author";
        private Button TabAuthorBtn = null!;
        private Button TabForBlitzBtn = null!;
        private Border ForBlitzDisclaimerBanner = null!;
        private Border SearchBoxBorder = null!;
        private TextBox SearchBox = null!;
        private TextBlock SearchPlaceholder = null!;
        private TextBlock EmptySearchText = null!;

        private TextBlock GamePathText = null!;
        private TextBlock ActiveStatusText = null!;
        private TextBlock BackupBadgeText = null!;
        private TextBlock StatusLogText = null!;
        private Button InstallButton = null!;
        private Button DeleteButton = null!;
        private Button SyncButton = null!;
        private ProgressBar DownloadProgress = null!;
        private Border MainWindowBorder = null!;
        private Border BgOverlayBorder = null!;
        private Button ThemeBtn = null!;
        private Button AccentBtn = null!;
        private System.Windows.Controls.Primitives.Popup ColorPopup = null!;

        private readonly string _previewsDir;
        private readonly Dictionary<string, string> _previewUrls = new(StringComparer.OrdinalIgnoreCase);
        private readonly MediaPlayer _player = new();
        private Button? _activePlayBtn;
        private string? _playingPackName;

        private Button WallpaperBtn = null!;
        private Button ClearWallpaperBtn = null!;


        public MainWindow()
        {
            InitializeComponent();

            _profilesRoot = Path.Combine(_baseDir, "Profiles");
            _backupDir = Path.Combine(_profilesRoot, "_Original_Backup");
            _officialDir = Path.Combine(_profilesRoot, "Official");
            _forBlitzDir = Path.Combine(_profilesRoot, "ForBlitz");
            _customDir = Path.Combine(_profilesRoot, "Custom");
            _configPath = Path.Combine(_baseDir, "config.json");

            Directory.CreateDirectory(_backupDir);
            Directory.CreateDirectory(_officialDir);
            Directory.CreateDirectory(_customDir);
            Directory.CreateDirectory(_forBlitzDir);

            _previewsDir = Path.Combine(_profilesRoot, "_Previews");
            Directory.CreateDirectory(_previewsDir);
            _player.MediaEnded += (_, _) => StopPreview();


            EnsureOriginalBackup();
            LoadConfig();
            BuildUI();
            ApplyCustomTheme();
            AutoDetectGamePath();
            RefreshProfilesList();
            UpdateStatusUI();
            _ = CheckForNewPacksAsync();
            _ = CheckForAppUpdateAsync();

        }

        private static SolidColorBrush BrushFromHex(string hex) =>
            (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;

        private static System.Windows.Shapes.Path MakeThemeIcon(bool isLight)
        {
            string geo = isLight
                ? "M 12,3 A 9,9 0 1,0 21,15 A 7,7 0 1,1 12,3 Z"
                : "M 12,7 A 5,5 0 1,0 12,17 A 5,5 0 1,0 12,7 Z M 12,1 L 12,4 M 12,20 L 12,23 M 4.22,4.22 L 6.34,6.34 M 17.66,17.66 L 19.78,19.78 M 1,12 L 4,12 M 20,12 L 23,12 M 4.22,19.78 L 6.34,17.66 M 17.66,6.34 L 19.78,4.22";

            var color = BrushFromHex(isLight ? "#3B82F6" : "#FBBF24");
            return new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(geo),
                Fill = isLight ? color : Brushes.Transparent,
                Stroke = color,
                StrokeThickness = 2,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Width = 15,
                Height = 15,
                Stretch = Stretch.Uniform
            };
        }


        private static (long Size, string Hash) GetFileSignature(string filePath)
        {
            var info = new FileInfo(filePath);
            using var sha = SHA256.Create();
            using var stream = File.OpenRead(filePath);
            string hash = Convert.ToHexString(sha.ComputeHash(stream));
            return (info.Length, hash);
        }

        private Button MakeButton(string text, bool accent, RoutedEventHandler onClick)
        {
            string accentHex = string.IsNullOrWhiteSpace(_config.AccentColor) ? "#FF8C00" : _config.AccentColor;
            var btn = new Button
            {
                Content = text,
                Tag = accent ? "accent" : "normal",
                Background = BrushFromHex(accent ? accentHex : "#252A34"),
                Foreground = BrushFromHex(accent ? "#121417" : "#F3F4F6"),
                FontWeight = accent ? FontWeights.Bold : FontWeights.SemiBold,
                FontSize = accent ? 14 : 13,
                Padding = new Thickness(14, 9, 14, 9),
                BorderBrush = BrushFromHex(accent ? accentHex : "#353C4A"),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            btn.Click += onClick;
            return btn;
        }

        private void BuildUI()
        {
            MainWindowBorder = new Border
            {
                Background = BrushFromHex("#121417"),
                BorderBrush = BrushFromHex("#2A2F3A"),
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(14)
            };

            var bgHostGrid = new Grid();
            BgOverlayBorder = new Border
            {
                CornerRadius = new CornerRadius(13),
                Background = Brushes.Transparent
            };
            bgHostGrid.Children.Add(BgOverlayBorder);

            var layout = new Grid();
            layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(46) });
            layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) });

            var header = new Border
            {
                Tag = "header",
                Background = BrushFromHex("#1A1D24"),
                CornerRadius = new CornerRadius(14, 14, 0, 0),
                Padding = new Thickness(18, 0, 12, 0)
            };
            header.MouseLeftButtonDown += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed) DragMove(); };

            var headerGrid = new Grid();
            var titleStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            titleStack.Children.Add(new TextBlock { Text = "⚡ BLITZ VOICE MANAGER", Tag = "title", Foreground = BrushFromHex("#F3F4F6"), FontWeight = FontWeights.Bold, FontSize = 14 });
            titleStack.Children.Add(new TextBlock { Text = "by @putin_blitz", Foreground = BrushFromHex("#6B7280"), FontSize = 12, Margin = new Thickness(10, 2, 0, 0) });

            UpdateAppBtn = new Button
            {
                Content = "↑ Доступна обнова",
                Visibility = Visibility.Collapsed,
                Background = BrushFromHex("#33FF8C00"),
                BorderBrush = BrushFromHex("#FF8C00"),
                BorderThickness = new Thickness(1),
                Foreground = BrushFromHex("#FF9E2C"),
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(12, 0, 0, 0),
                Cursor = Cursors.Hand,
                ToolTip = "Скачать и установить обновление с сохранением всех настроек и паков"
            };
            UpdateAppBtn.Click += UpdateApp_Click;
            titleStack.Children.Add(UpdateAppBtn);

            var winBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };

            ThemeBtn = new Button
            {
                Content = MakeThemeIcon(_config.IsLightTheme),
                Background = Brushes.Transparent,
                Padding = new Thickness(7, 4, 7, 4),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = "Переключить тему (Тёмная / Светлая)"
            };

            ThemeBtn.Click += (_, _) =>
            {
                _config.IsLightTheme = !_config.IsLightTheme;
                SaveConfig();
                ApplyCustomTheme();
            };

            AccentBtn = new Button
            {
                Content = "▼",
                Background = Brushes.Transparent,
                Foreground = BrushFromHex(string.IsNullOrWhiteSpace(_config.AccentColor) ? "#FF8C00" : _config.AccentColor),
                FontSize = 11,
                Padding = new Thickness(7, 2, 7, 2),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = "Выбрать акцентный цвет или задать свой RGB"
            };

            ColorPopup = new System.Windows.Controls.Primitives.Popup
            {
                PlacementTarget = AccentBtn,
                Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
                StaysOpen = false,
                AllowsTransparency = true
            };
            ColorPopup.Opened += (_, _) => AccentBtn.Content = "▲";
            ColorPopup.Closed += (_, _) => AccentBtn.Content = "▼";

            var popupBorder = new Border
            {
                Background = BrushFromHex("#1A1D24"),
                BorderBrush = BrushFromHex("#353C4A"),
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 4, 0, 0)
            };

            var swatchGrid = new System.Windows.Controls.Primitives.UniformGrid { Rows = 2, Columns = 5 };
            string[] presets =
            {
                "#FF7A00", // Ярко-оранжевый (фирменный)
                "#EF4444", // Насыщенный красный
                "#FFE600", // Чистый лимонно-жёлтый (сильно светлее оранжевого)
                "#22C55E", // Сочный зелёный
                "#06B6D4", // Бирюзовый (Cyan)
                "#3B82F6", // Ярко-синий
                "#8B5CF6", // Фиолетовый
                "#EC4899", // Ярко-розовый (Magenta)
                "#E5E7EB"  // Светло-белый / серебряный
            };

            foreach (string hex in presets)
            {
                var colorBox = new Button
                {
                    Width = 22,
                    Height = 22,
                    Margin = new Thickness(3),
                    Background = BrushFromHex(hex),
                    BorderBrush = BrushFromHex("#4B5563"),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    ToolTip = hex
                };
                colorBox.Click += (_, _) =>
                {
                    _config.AccentColor = hex;
                    SaveConfig();
                    ApplyCustomTheme();
                    ColorPopup.IsOpen = false;
                };
                swatchGrid.Children.Add(colorBox);
            }

            var customRgbBtn = new Button
            {
                Content = "...",
                Width = 22,
                Height = 22,
                Margin = new Thickness(3),
                Background = BrushFromHex("#252A34"),
                Foreground = BrushFromHex("#F3F4F6"),
                BorderBrush = BrushFromHex("#4B5563"),
                BorderThickness = new Thickness(1),
                FontWeight = FontWeights.Bold,
                Padding = new Thickness(0, -3, 0, 0),
                Cursor = Cursors.Hand,
                ToolTip = "Задать свой цвет по RGB"
            };
            customRgbBtn.Click += (_, _) =>
            {
                ColorPopup.IsOpen = false;
                ShowCustomRgbDialog();
            };
            swatchGrid.Children.Add(customRgbBtn);

            popupBorder.Child = swatchGrid;
            ColorPopup.Child = popupBorder;

            AccentBtn.Click += (_, _) => ColorPopup.IsOpen = !ColorPopup.IsOpen;

            WallpaperBtn = new Button
            {
                Content = "Обои",
                Background = Brushes.Transparent,
                Foreground = BrushFromHex("#9CA3AF"),
                FontSize = 11,
                Padding = new Thickness(7, 2, 4, 2),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = "Выбрать картинку на фон"
            };
            WallpaperBtn.Click += (_, _) =>
            {
                var dlg = new OpenFileDialog { Filter = "Картинки (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg", Title = "Выбери картинку на фон" };
                if (dlg.ShowDialog() == true)
                {
                    _config.BackgroundImagePath = dlg.FileName;
                    SaveConfig();
                    ApplyCustomTheme();
                    SetLog("Фоновое изображение установлено.");
                }
            };

            ClearWallpaperBtn = new Button
            {
                Content = "🗑",
                Background = Brushes.Transparent,
                Foreground = BrushFromHex("#EF4444"),
                FontSize = 12,
                Padding = new Thickness(3, 1, 6, 2),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = "Удалить обои и вернуть стандартный фон",
                Visibility = !string.IsNullOrEmpty(_config.BackgroundImagePath) && File.Exists(_config.BackgroundImagePath)
                    ? Visibility.Visible
                    : Visibility.Collapsed
            };
            ClearWallpaperBtn.Click += (_, _) =>
            {
                _config.BackgroundImagePath = "";
                SaveConfig();
                ApplyCustomTheme();
                SetLog("Обои удалены, восстановлен стандартный фон.");
            };

            var infoBtn = new Button { Content = "?", Width = 30, Height = 28, Background = Brushes.Transparent, Foreground = BrushFromHex("#9CA3AF"), FontWeight = FontWeights.Bold, BorderThickness = new Thickness(0), Cursor = Cursors.Hand, ToolTip = "О программе и исходный код" };
            infoBtn.Click += About_Click;
            var minBtn = new Button { Content = "—", Width = 30, Height = 28, Background = Brushes.Transparent, Foreground = BrushFromHex("#9CA3AF"), BorderThickness = new Thickness(0), Cursor = Cursors.Hand };
            minBtn.Click += (_, _) => WindowState = WindowState.Minimized;
            var closeBtn = new Button { Content = "✕", Width = 30, Height = 28, Background = Brushes.Transparent, Foreground = BrushFromHex("#9CA3AF"), BorderThickness = new Thickness(0), Cursor = Cursors.Hand };
            closeBtn.Click += (_, _) => Close();

            winBtns.Children.Add(ThemeBtn);
            winBtns.Children.Add(AccentBtn);
            winBtns.Children.Add(ColorPopup);
            winBtns.Children.Add(WallpaperBtn);
            winBtns.Children.Add(ClearWallpaperBtn);
                        winBtns.Children.Add(infoBtn);
            winBtns.Children.Add(minBtn);
            winBtns.Children.Add(closeBtn);

            headerGrid.Children.Add(titleStack);
            headerGrid.Children.Add(winBtns);
            header.Child = headerGrid;
            Grid.SetRow(header, 0);
            layout.Children.Add(header);

            var body = new Grid { Margin = new Thickness(18) };
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(340) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var leftCard = new Border { Tag = "card", Background = BrushFromHex("#1A1D24"), BorderBrush = BrushFromHex("#2A2F3A"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14) };
            var leftGrid = new Grid();
            leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 0: Заголовок
            leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 1: Вкладки
            leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 2: Поиск
            leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 3: Дисклеймер
            leftGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 4: Список
            leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 5: Нижние кнопки



            var libHeader = new Grid { Margin = new Thickness(2, 0, 0, 10) };
            libHeader.Children.Add(new TextBlock { Text = "БИБЛИОТЕКА ОЗВУЧЕК", Foreground = BrushFromHex("#9CA3AF"), FontWeight = FontWeights.Bold, FontSize = 11, VerticalAlignment = VerticalAlignment.Center });
            var openDirBtn = new Button { Content = "Папка", HorizontalAlignment = HorizontalAlignment.Right, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = BrushFromHex("#6B7280"), FontSize = 11, Cursor = Cursors.Hand, ToolTip = "Открыть папку Profiles" };
            openDirBtn.Click += (_, _) => Process.Start(new ProcessStartInfo(_profilesRoot) { UseShellExecute = true });
            libHeader.Children.Add(openDirBtn);
            Grid.SetRow(libHeader, 0);
            leftGrid.Children.Add(libHeader);

                        var tabsGrid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            tabsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tabsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            tabsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            TabAuthorBtn = MakeButton("⚡ Наши озвучки", true, (_, _) => SwitchTab("author"));
            TabAuthorBtn.FontSize = 12;
            TabAuthorBtn.Padding = new Thickness(8, 6, 8, 6);

            TabForBlitzBtn = MakeButton("ForBlitz", false, (_, _) => SwitchTab("forblitz"));
            TabForBlitzBtn.FontSize = 12;
            TabForBlitzBtn.Padding = new Thickness(8, 6, 8, 6);

            Grid.SetColumn(TabAuthorBtn, 0);
            Grid.SetColumn(TabForBlitzBtn, 2);
            tabsGrid.Children.Add(TabAuthorBtn);
            tabsGrid.Children.Add(TabForBlitzBtn);
            Grid.SetRow(tabsGrid, 1);
            leftGrid.Children.Add(tabsGrid);

                        SearchBoxBorder = new Border
            {
                Background = BrushFromHex("#222630"),
                BorderBrush = BrushFromHex("#2E3440"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(9, 5, 9, 5),
                Margin = new Thickness(0, 0, 0, 8)
            };

            var searchGrid = new Grid();
            SearchPlaceholder = new TextBlock
            {
                Text = "🔍 Поиск озвучки...",
                Foreground = BrushFromHex("#6B7280"),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };

            SearchBox = new TextBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = BrushFromHex("#F3F4F6"),
                CaretBrush = BrushFromHex("#FF8C00"),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            };
            SearchBox.TextChanged += (_, _) =>
            {
                SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
                RefreshProfilesList();
            };

            searchGrid.Children.Add(SearchPlaceholder);
            searchGrid.Children.Add(SearchBox);
            SearchBoxBorder.Child = searchGrid;
            Grid.SetRow(SearchBoxBorder, 2);
            leftGrid.Children.Add(SearchBoxBorder);


            ForBlitzDisclaimerBanner = new Border
            {
                Background = BrushFromHex("#2A2117"),
                BorderBrush = BrushFromHex("#78350F"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(9, 7, 9, 7),
                Margin = new Thickness(0, 0, 0, 8),
                Visibility = Visibility.Collapsed,
                Child = new TextBlock
                {
                    Text = "⚠️ Моды взяты с ForBlitz от сторонних авторов. Автор проги не несёт ответственности за баги после обнов игры если что-то пойдёт не так, жми «Сток».",
                    Foreground = BrushFromHex("#FBBF24"),
                    FontSize = 10.5,
                    TextWrapping = TextWrapping.Wrap
                }
            };
            Grid.SetRow(ForBlitzDisclaimerBanner, 3);
            leftGrid.Children.Add(ForBlitzDisclaimerBanner);


            ProfilesListBox = new ListBox { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = BrushFromHex("#F3F4F6"), FontSize = 14 };
            ProfilesListBox.SelectionChanged += (_, _) =>
            {
                string accentHex = string.IsNullOrWhiteSpace(_config.AccentColor) ? "#FF8C00" : _config.AccentColor;
                foreach (ListBoxItem li in ProfilesListBox.Items)
                {
                    if (li.Content is Border b)
                    {
                        b.BorderBrush = BrushFromHex(_config.IsLightTheme ? "#D1D5DB" : "#2E3440");
                        b.BorderThickness = new Thickness(1);
                    }
                }

                if (ProfilesListBox.SelectedItem is ListBoxItem selItem && selItem.Content is Border selBorder)
                {
                    selBorder.BorderBrush = BrushFromHex(accentHex);
                    selBorder.BorderThickness = new Thickness(1.5);
                }

                if ((ProfilesListBox.SelectedItem as ListBoxItem)?.Tag is VoiceProfileItem item)
                {
                    InstallButton.Content = $"УСТАНОВИТЬ: {item.Name.ToUpper()}";
                    InstallButton.IsEnabled = true;
                    DeleteButton.ToolTip = item.IsOfficial ? "Официальный пак (защищён от удаления)" : "Удалить пользовательский мод";
                    DeleteButton.Opacity = item.IsOfficial ? 0.35 : 1.0;
                }
            };

            Grid.SetRow(ProfilesListBox, 4);
            leftGrid.Children.Add(ProfilesListBox);
            EmptySearchText = new TextBlock
            {
                Text = "Ничего не найдено",
                Foreground = BrushFromHex("#6B7280"),
                FontSize = 13,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            Grid.SetRow(EmptySearchText, 4);
            leftGrid.Children.Add(EmptySearchText);

            var bottomLeftStack = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            SyncButton = MakeButton("↻ Обновить паки с GitHub", false, SyncGitHub_Click);
            SyncButton.Margin = new Thickness(0, 0, 0, 8);
            bottomLeftStack.Children.Add(SyncButton);

            var bottomLeftBtns = new Grid();
            bottomLeftBtns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bottomLeftBtns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            bottomLeftBtns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });

            var addZipBtn = MakeButton("+ Добавить свой мод (.zip)", false, AddZip_Click);
            DeleteButton = MakeButton("✕", false, DeleteProfile_Click);
            Grid.SetColumn(addZipBtn, 0);
            Grid.SetColumn(DeleteButton, 2);
            bottomLeftBtns.Children.Add(addZipBtn);
            bottomLeftBtns.Children.Add(DeleteButton);
            bottomLeftStack.Children.Add(bottomLeftBtns);

            Grid.SetRow(bottomLeftStack, 5);
            leftGrid.Children.Add(bottomLeftStack);

            leftCard.Child = leftGrid;
            Grid.SetColumn(leftCard, 0);
            body.Children.Add(leftCard);

            var rightGrid = new Grid();
            rightGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(14) });
            rightGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(14) });
            rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var pathCard = new Border { Tag = "card", Background = BrushFromHex("#1A1D24"), BorderBrush = BrushFromHex("#2A2F3A"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14) };
            var pathStack = new StackPanel();
            pathStack.Children.Add(new TextBlock { Text = "ПАПКА ИГРЫ (TANKS BLITZ / WOT BLITZ)", Foreground = BrushFromHex("#9CA3AF"), FontWeight = FontWeights.Bold, FontSize = 11, Margin = new Thickness(0, 0, 0, 6) });
            var pathRow = new Grid();
            pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            GamePathText = new TextBlock { Text = "Не выбрана", Tag = "title", Foreground = BrushFromHex("#E5E7EB"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 10, 0) };
            var browseBtn = MakeButton("Обзор...", false, SelectGameFolder_Click);
            Grid.SetColumn(GamePathText, 0);
            Grid.SetColumn(browseBtn, 1);
            pathRow.Children.Add(GamePathText);
            pathRow.Children.Add(browseBtn);
            pathStack.Children.Add(pathRow);
            pathCard.Child = pathStack;
            Grid.SetRow(pathCard, 0);
            rightGrid.Children.Add(pathCard);

            var statusCard = new Border { Tag = "card", Background = BrushFromHex("#1A1D24"), BorderBrush = BrushFromHex("#2A2F3A"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(16) };
            var statusStack = new StackPanel();
            var statusTop = new Grid();
            statusTop.Children.Add(new TextBlock { Text = "ТЕКУЩИЙ СТАТУС", Foreground = BrushFromHex("#9CA3AF"), FontWeight = FontWeights.Bold, FontSize = 11 });
            BackupBadgeText = new TextBlock { Text = "Бэкап оригинала: есть", Foreground = BrushFromHex("#10B981"), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right };
            statusTop.Children.Add(BackupBadgeText);
            statusStack.Children.Add(statusTop);
            ActiveStatusText = new TextBlock { Text = "Активно: Оригинальная озвучка", Foreground = BrushFromHex("#10B981"), FontWeight = FontWeights.Bold, FontSize = 18, Margin = new Thickness(0, 6, 0, 0) };
            statusStack.Children.Add(ActiveStatusText);
            statusStack.Children.Add(new TextBlock { Text = "В настройках игры обязательно выключи «Национальную озвучку экипажа» и выбери русский язык.", Foreground = BrushFromHex("#9CA3AF"), FontSize = 12, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap });
            statusCard.Child = statusStack;
            Grid.SetRow(statusCard, 2);
            rightGrid.Children.Add(statusCard);

            var actionCard = new Border { Tag = "card", Background = BrushFromHex("#1A1D24"), BorderBrush = BrushFromHex("#2A2F3A"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(16) };
            var actionStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            InstallButton = MakeButton("УСТАНОВИТЬ ВЫБРАННУЮ ОЗВУЧКУ", true, InstallMod_Click);
            InstallButton.Height = 46;
            var restoreBtn = MakeButton("↺ Вернуть оригинальную озвучку (Сток)", false, RestoreOriginal_Click);
            restoreBtn.Height = 38;
            restoreBtn.Margin = new Thickness(0, 8, 0, 0);
            var launchBtn = MakeButton("▶ Запустить Tanks Blitz", false, LaunchGame_Click);
            launchBtn.Height = 38;
            launchBtn.Margin = new Thickness(0, 8, 0, 0);
            actionStack.Children.Add(InstallButton);
            actionStack.Children.Add(restoreBtn);
            actionStack.Children.Add(launchBtn);
            actionCard.Child = actionStack;
            Grid.SetRow(actionCard, 4);
            rightGrid.Children.Add(actionCard);

            Grid.SetColumn(rightGrid, 2);
            body.Children.Add(rightGrid);
            Grid.SetRow(body, 1);
            layout.Children.Add(body);

            var footer = new Border { Tag = "footer", Background = BrushFromHex("#161920"), CornerRadius = new CornerRadius(0, 0, 14, 14), Padding = new Thickness(18, 0, 18, 0) };
            var footerGrid = new Grid();
                        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });

            var logStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            StatusLogText = new TextBlock { Text = "Готов к работе. Выбери озвучку из списка слева.", Foreground = BrushFromHex("#9CA3AF"), FontSize = 12 };
            DownloadProgress = new ProgressBar
            {
                Height = 4,
                Margin = new Thickness(0, 4, 0, 0),
                Background = BrushFromHex("#1A1D24"),
                Foreground = BrushFromHex("#FF8C00"),
                BorderThickness = new Thickness(0),
                Visibility = Visibility.Collapsed,
                Minimum = 0,
                Maximum = 100
            };
            logStack.Children.Add(StatusLogText);
            logStack.Children.Add(DownloadProgress);
            Grid.SetColumn(logStack, 0);

            var tgLink = new TextBlock { Text = "t.me/putin_blitz", Foreground = BrushFromHex("#6B7280"), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
            tgLink.MouseLeftButtonDown += (_, _) => Process.Start(new ProcessStartInfo("https://t.me/putin_blitz") { UseShellExecute = true });
            Grid.SetColumn(tgLink, 1);

            footerGrid.Children.Add(logStack);
            footerGrid.Children.Add(tgLink);
            footer.Child = footerGrid;
            Grid.SetRow(footer, 2);
            layout.Children.Add(footer);

            bgHostGrid.Children.Add(layout);
            MainWindowBorder.Child = bgHostGrid;
            RootGrid.Children.Add(MainWindowBorder);
        }




        private void About_Click(object sender, RoutedEventArgs e)
        {
            bool light = _config.IsLightTheme;
            string accent = string.IsNullOrWhiteSpace(_config.AccentColor) ? "#FF8C00" : _config.AccentColor;

            var win = new Window
            {
                Width = 440,
                Height = 290,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize
            };

            var card = new Border
            {
                Background = BrushFromHex(light ? "#FFFFFF" : "#1A1D24"),
                BorderBrush = BrushFromHex(light ? "#D1D5DB" : "#353C4A"),
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(20)
            };

            var stack = new StackPanel();

            var top = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            top.Children.Add(new TextBlock { Text = "⚡ О ПРОГРАММЕ: BLITZ VOICE MANAGER", Foreground = BrushFromHex(accent), FontWeight = FontWeights.Bold, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
            var closeX = new Button { Content = "✕", Width = 28, Height = 24, HorizontalAlignment = HorizontalAlignment.Right, Background = Brushes.Transparent, Foreground = BrushFromHex(light ? "#6B7280" : "#9CA3AF"), BorderThickness = new Thickness(0), Cursor = Cursors.Hand };
            closeX.Click += (_, _) => win.Close();
            top.Children.Add(closeX);
            stack.Children.Add(top);

            stack.Children.Add(new TextBlock
            {
                Text = $"Версия {AppVersion} • Автор: @putin_blitz\n\n" +
                       "• Хранит оригинальную озвучку для отката в один клик.\n" +
                       "• Сверяет файлы по размеру и SHA-256 без лишней перезаписи.\n" +
                       "• Проверяет обновы в фоне и скачивает новые паки напрямую с GitHub.",
                Foreground = BrushFromHex(light ? "#111827" : "#E5E7EB"),
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 20,
                Margin = new Thickness(0, 0, 0, 18)
            });

            var btns = new Grid();
            btns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            btns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            btns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });

            var ghBtn = MakeButton("Открыть GitHub", true, (_, _) =>
            {
                Process.Start(new ProcessStartInfo("https://github.com") { UseShellExecute = true });
                win.Close();
            });
            var okBtn = MakeButton("Закрыть", false, (_, _) => win.Close());
            if (light)
            {
                okBtn.Background = BrushFromHex("#E5E7EB");
                okBtn.BorderBrush = BrushFromHex("#D1D5DB");
                okBtn.Foreground = BrushFromHex("#111827");
            }

            Grid.SetColumn(ghBtn, 0);
            Grid.SetColumn(okBtn, 2);
            btns.Children.Add(ghBtn);
            btns.Children.Add(okBtn);
            stack.Children.Add(btns);

            card.Child = stack;
            win.Content = card;
            win.ShowDialog();
        }


        private void LoadConfig()
        {
            if (File.Exists(_configPath))
            {
                try { _config = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(_configPath)) ?? new AppConfig(); }
                catch { _config = new AppConfig(); }
            }
        }

        private void SaveConfig() =>
            File.WriteAllText(_configPath, JsonSerializer.Serialize(_config, new JsonSerializerOptions { WriteIndented = true }));

        private void AutoDetectGamePath()
        {
            if (!string.IsNullOrEmpty(_config.GameDataPath) && Directory.Exists(Path.Combine(_config.GameDataPath, "WwiseSound")))
            {
                GamePathText.Text = _config.GameDataPath;
                return;
            }

            var candidates = new List<string>();

            // 1. Поиск в реестре Windows (Lesta Game Center, Wargaming, Steam и Uninstall-разделы)
            string[] regRoots =
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
            };

            foreach (var rootPath in regRoots)
            {
                foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
                {
                    try
                    {
                        using var rootKey = hive.OpenSubKey(rootPath);
                        if (rootKey == null) continue;

                        foreach (var subName in rootKey.GetSubKeyNames())
                        {
                            using var subKey = rootKey.OpenSubKey(subName);
                            string? displayName = subKey?.GetValue("DisplayName")?.ToString();
                            string? installLoc = subKey?.GetValue("InstallLocation")?.ToString();

                            if (!string.IsNullOrEmpty(installLoc) &&
                                !string.IsNullOrEmpty(displayName) &&
                                (displayName.Contains("Tanks Blitz", StringComparison.OrdinalIgnoreCase) ||
                                 displayName.Contains("World of Tanks Blitz", StringComparison.OrdinalIgnoreCase)))
                            {
                                candidates.Add(Path.Combine(installLoc.Trim('"'), "Data"));
                            }
                        }
                    }
                    catch { }
                }
            }

            // 2. Поиск всех библиотек Steam через реестр и libraryfolders.vdf
            try
            {
                string? steamPath = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null)?.ToString()
                                 ?? Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null)?.ToString();

                if (!string.IsNullOrEmpty(steamPath))
                {
                    steamPath = steamPath.Replace('/', '\\');
                    candidates.Add(Path.Combine(steamPath, @"steamapps\common\Tanks Blitz\Data"));
                    candidates.Add(Path.Combine(steamPath, @"steamapps\common\World of Tanks Blitz\Data"));

                    string vdfPath = Path.Combine(steamPath, @"steamapps\libraryfolders.vdf");
                    if (File.Exists(vdfPath))
                    {
                        foreach (var line in File.ReadAllLines(vdfPath))
                        {
                            if (!line.Contains("\"path\"")) continue;
                            var parts = line.Split('"');
                            if (parts.Length >= 4)
                            {
                                string libRoot = parts[3].Replace(@"\\", @"\");
                                candidates.Add(Path.Combine(libRoot, @"steamapps\common\Tanks Blitz\Data"));
                                candidates.Add(Path.Combine(libRoot, @"steamapps\common\World of Tanks Blitz\Data"));
                            }
                        }
                    }
                }
            }
            catch { }

            // 3. Проверка стандартных путей по всем логическим дискам (C:, D:, E:, F: и т.д.)
            string[] relativeFolders =
            {
                @"Games\Tanks Blitz\Data",
                @"Games\Tanks_Blitz\Data",
                @"Tanks Blitz\Data",
                @"Tanks_Blitz\Data",
                @"Games\World of Tanks Blitz\Data",
                @"World of Tanks Blitz\Data",
                @"Program Files (x86)\Steam\steamapps\common\Tanks Blitz\Data",
                @"Program Files (x86)\Steam\steamapps\common\World of Tanks Blitz\Data",
                @"SteamLibrary\steamapps\common\Tanks Blitz\Data",
                @"SteamLibrary\steamapps\common\World of Tanks Blitz\Data"
            };

            foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
            {
                foreach (var rel in relativeFolders)
                {
                    candidates.Add(Path.Combine(drive.RootDirectory.FullName, rel));
                }
            }

            // Проверяем всех кандидатов и берём первого валидного
            // Проверяем всех кандидатов и берём первого валидного
            foreach (var path in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (Directory.Exists(Path.Combine(path, "WwiseSound")))
                {
                    _config.GameDataPath = path;
                    GamePathText.Text = path;
                    SaveConfig();
                    EnsureOriginalBackup();
                    return;
                }
            }

            // 4. Поиск на глубину до 2 папок на каждом диске (найдёт даже в D:\пенис\Tanks_Blitz)
            string[] targetExes = { "tanksblitz.exe", "wotblitz.exe" };
            foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
            {
                try
                {
                    foreach (var dir1 in Directory.GetDirectories(drive.RootDirectory.FullName))
                    {
                        if (TryMatchGameRoot(dir1, targetExes)) return;
                        try
                        {
                            foreach (var dir2 in Directory.GetDirectories(dir1))
                            {
                                if (TryMatchGameRoot(dir2, targetExes)) return;
                            }
                        }
                        catch { }
                    }
                }
                catch { }
            }
        }

        private void SwitchTab(string tab)
        {
            _activeTab = tab;
            string accent = string.IsNullOrWhiteSpace(_config.AccentColor) ? "#FF8C00" : _config.AccentColor;
            bool light = _config.IsLightTheme;
            bool isAuthor = _activeTab == "author";

            TabAuthorBtn.Tag = isAuthor ? "accent" : "normal";
            TabAuthorBtn.Background = BrushFromHex(isAuthor ? accent : (light ? "#E5E7EB" : "#252A34"));
            TabAuthorBtn.BorderBrush = BrushFromHex(isAuthor ? accent : (light ? "#D1D5DB" : "#353C4A"));
            TabAuthorBtn.Foreground = BrushFromHex(isAuthor ? "#121417" : (light ? "#111827" : "#F3F4F6"));

            TabForBlitzBtn.Tag = !isAuthor ? "accent" : "normal";
            TabForBlitzBtn.Background = BrushFromHex(!isAuthor ? accent : (light ? "#E5E7EB" : "#252A34"));
            TabForBlitzBtn.BorderBrush = BrushFromHex(!isAuthor ? accent : (light ? "#D1D5DB" : "#353C4A"));
            TabForBlitzBtn.Foreground = BrushFromHex(!isAuthor ? "#121417" : (light ? "#111827" : "#F3F4F6"));

            ForBlitzDisclaimerBanner.Visibility = isAuthor ? Visibility.Collapsed : Visibility.Visible;
            RefreshProfilesList();
        }


        private bool TryMatchGameRoot(string folder, string[] targetExes)
        {
            foreach (var exe in targetExes)
            {
                if (File.Exists(Path.Combine(folder, exe)))
                {
                    string dataPath = Path.Combine(folder, "Data");
                    if (Directory.Exists(Path.Combine(dataPath, "WwiseSound")))
                    {
                        _config.GameDataPath = dataPath;
                        GamePathText.Text = dataPath;
                        SaveConfig();
                        EnsureOriginalBackup();
                        return true;
                    }
                }
            }
            return false;
        }


        private void SelectGameFolder_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog { Title = "Выбери папку игры Tanks Blitz (или папку Data)" };
            if (dialog.ShowDialog() == true)
            {
                string selected = dialog.FolderName;
                string dataPath = Directory.Exists(Path.Combine(selected, "Data", "WwiseSound")) ? Path.Combine(selected, "Data") : selected;
                if (!Directory.Exists(Path.Combine(dataPath, "WwiseSound")))
                {
                    SetLog("Ошибка: внутри выбранной папки не найдена папка WwiseSound!", true);
                    return;
                }
                _config.GameDataPath = dataPath;
                GamePathText.Text = dataPath;
                SaveConfig();
                EnsureOriginalBackup();
                UpdateStatusUI();
                SetLog("Папка игры успешно привязана.");
            }
        }

        private string? GetBackupFile() =>
            Directory.Exists(_backupDir)
                ? Directory.GetFiles(_backupDir, "voiceover_crew.bnk.dvpl", SearchOption.AllDirectories).FirstOrDefault()
                : null;

        private bool HasBackup() => GetBackupFile() != null;

        private void EnsureOriginalBackup()
        {
            var assembly = System.Reflection.Assembly.GetExecutingAssembly();

            void ExtractStockResource(string resourceName, string targetRelativePath)
            {
                string destPath = Path.Combine(_backupDir, targetRelativePath);
                if (File.Exists(destPath) && new FileInfo(destPath).Length > 0) return;

                using var stream = assembly.GetManifestResourceStream(resourceName);
                if (stream == null) return;

                Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                using var fs = File.Create(destPath);
                stream.CopyTo(fs);
            }

            ExtractStockResource("Stock.ru.voiceover_crew.bnk.dvpl", Path.Combine("ru", "voiceover_crew.bnk.dvpl"));
            ExtractStockResource("Stock.ru_old.voiceover_crew.bnk.dvpl", Path.Combine("common", "ru_old", "voiceover_crew.bnk.dvpl"));
        }


        private List<VoiceProfileItem> GetAllProfiles()
        {
            var list = new List<VoiceProfileItem>();
            void ScanFolder(string root, bool isOfficial, bool isForBlitz)
            {
                if (!Directory.Exists(root)) return;
                foreach (var dir in Directory.GetDirectories(root).OrderBy(d => d))
                {
                    var dvpl = Directory.GetFiles(dir, "voiceover_crew.bnk.dvpl", SearchOption.AllDirectories).FirstOrDefault();
                    if (dvpl == null) continue;
                    var sig = GetFileSignature(dvpl);
                    list.Add(new VoiceProfileItem
                    {
                        Name = Path.GetFileName(dir),
                        FolderPath = dir,
                        IsOfficial = isOfficial,
                        IsForBlitz = isForBlitz,
                        FileSizeBytes = sig.Size,
                        Sha256 = sig.Hash
                    });
                }
            }
            ScanFolder(_officialDir, true, false);
            ScanFolder(_forBlitzDir, true, true);
            ScanFolder(_customDir, false, false);

            return list
                .OrderByDescending(p => _config.Favorites.Contains(p.Name))
                .ThenByDescending(p => p.IsOfficial)
                .ThenBy(p => p.Name)
                .ToList();
        }

        private void RefreshProfilesList(string? selectName = null)
        {
            string? prevSelected = selectName ?? ((ProfilesListBox.SelectedItem as ListBoxItem)?.Tag is VoiceProfileItem cur ? cur.Name : null);
            ProfilesListBox.Items.Clear();
            var allProfiles = GetAllProfiles();
            var profiles = _activeTab == "forblitz"
                ? allProfiles.Where(p => p.IsForBlitz).ToList()
                : allProfiles.Where(p => !p.IsForBlitz).ToList();
            
            string query = SearchBox?.Text?.Trim() ?? "";
            if (!string.IsNullOrEmpty(query))
            {
                profiles = profiles
                    .Where(p => p.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }

            ListBoxItem? itemToSelect = null;

                        foreach (var p in profiles)
            {
                bool light = _config.IsLightTheme;
                string accent = string.IsNullOrWhiteSpace(_config.AccentColor) ? "#FF8C00" : _config.AccentColor;
                bool isFav = _config.Favorites.Contains(p.Name);

                var rowGrid = new Grid();
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var badgeBorder = new Border
                {
                    Background = BrushFromHex(p.IsOfficial ? $"#26{accent.TrimStart('#')}" : "#226B7280"),
                    BorderBrush = BrushFromHex(p.IsOfficial ? accent : "#4B5563"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(5, 1, 5, 1),
                    Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                badgeBorder.Child = new TextBlock
                {
                    Text = p.IsForBlitz ? "FORBLITZ" : (p.IsOfficial ? "ОФИЦ" : "МОД"),
                    Foreground = BrushFromHex(p.IsOfficial ? accent : "#9CA3AF"),
                    FontSize = 9,
                    FontWeight = FontWeights.Bold
                };

                Grid.SetColumn(badgeBorder, 0);

                var titleText = new TextBlock
                {
                    Text = p.Name,
                    Foreground = BrushFromHex(light ? "#111827" : "#F3F4F6"),
                    FontSize = 13.5,
                    FontWeight = FontWeights.Medium,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                Grid.SetColumn(titleText, 1);

                if (_previewUrls.ContainsKey(p.Name))
                {
                    bool isThisPlaying = _playingPackName == p.Name;
                    var playBtn = new Button
                    {
                        Content = isThisPlaying ? "⏹" : "▶",
                        Foreground = BrushFromHex(isThisPlaying ? accent : "#9CA3AF"),
                        Background = Brushes.Transparent,
                        BorderThickness = new Thickness(0),
                        FontSize = 12,
                        Padding = new Thickness(6, 0, 4, 0),
                        Cursor = Cursors.Hand,
                        ToolTip = "Послушать пример озвучки"
                    };
                    if (isThisPlaying) _activePlayBtn = playBtn;
                    playBtn.Click += async (_, e) =>
                    {
                        e.Handled = true;
                        await TogglePreviewAsync(p, playBtn);
                    };
                    Grid.SetColumn(playBtn, 2);
                    rowGrid.Children.Add(playBtn);
                }

                var favBtn = new Button
                {
                    Content = isFav ? "♥" : "♡",
                    Foreground = BrushFromHex(isFav ? accent : "#6B7280"),
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    FontSize = 15,
                    Padding = new Thickness(6, 0, 2, 0),
                    Cursor = Cursors.Hand,
                    ToolTip = isFav ? "Убрать из избранного" : "Добавить в избранное"
                };
                favBtn.Click += (_, e) =>
                {
                    e.Handled = true;
                    if (_config.Favorites.Contains(p.Name))
                        _config.Favorites.Remove(p.Name);
                    else
                        _config.Favorites.Add(p.Name);

                    SaveConfig();
                    RefreshProfilesList(p.Name);
                };
                Grid.SetColumn(favBtn, 3);

                rowGrid.Children.Add(badgeBorder);
                rowGrid.Children.Add(titleText);
                rowGrid.Children.Add(favBtn);

                var itemCard = new Border
                {
                    Background = BrushFromHex(light ? "#B3F3F4F6" : "#99222630"),
                    BorderBrush = BrushFromHex(light ? "#99D1D5DB" : "#662E3440"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 8, 10, 8),
                    Child = rowGrid
                };

                var lbi = new ListBoxItem
                {
                    Content = itemCard,
                    Tag = p,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(0),
                    Margin = new Thickness(0, 0, 0, 6)
                };

                ProfilesListBox.Items.Add(lbi);
                if (p.Name == prevSelected) itemToSelect = lbi;
            }

                        if (ProfilesListBox.Items.Count > 0)
            {
                if (EmptySearchText != null) EmptySearchText.Visibility = Visibility.Collapsed;
                ProfilesListBox.SelectedItem = itemToSelect ?? ProfilesListBox.Items[0];
                InstallButton.IsEnabled = true;
            }
            else
            {
                if (EmptySearchText != null)
                {
                    EmptySearchText.Text = string.IsNullOrWhiteSpace(SearchBox?.Text)
                        ? "В этом разделе пока пусто"
                        : $"По запросу «{SearchBox.Text.Trim()}» ничего не найдено";
                    EmptySearchText.Visibility = Visibility.Visible;
                }
                InstallButton.Content = "ВЫБЕРИТЕ ОЗВУЧКУ В СПИСКЕ";
                InstallButton.IsEnabled = false;
                DeleteButton.Opacity = 0.35;
            }
        }

        private async Task CheckForNewPacksAsync()
        {
            try
            {
                string json = await _http.GetStringAsync($"{ManifestUrl}?t={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}");
                var remotePacks = JsonSerializer.Deserialize<List<RemotePackInfo>>(json) ?? new();

                int newCount = 0;
                foreach (var pack in remotePacks)
                {
                    if (string.IsNullOrWhiteSpace(pack.name) || string.IsNullOrWhiteSpace(pack.url)) continue;
                    string safeName = string.Concat(pack.name.Trim().Split(Path.GetInvalidFileNameChars()));
                    if (!string.IsNullOrWhiteSpace(pack.preview_url))
                        _previewUrls[safeName] = pack.preview_url.Trim();

                    bool isFb = string.Equals(pack.source?.Trim(), "forblitz", StringComparison.OrdinalIgnoreCase);
                    string destFile = Path.Combine(isFb ? _forBlitzDir : _officialDir, safeName, "voiceover_crew.bnk.dvpl");
                    if (!File.Exists(destFile)) newCount++;
                }

                if (newCount > 0)
                {
                    SyncButton.Content = $"● Доступны новые паки ({newCount}) — Скачать";
                    SyncButton.BorderBrush = BrushFromHex("#FF8C00");
                    SyncButton.Foreground = BrushFromHex("#FF8C00");
                    StatusLogText.Text = $"На GitHub вышли новые озвучки ({newCount} шт.)! Нажми кнопку слева, чтобы скачать.";
                    StatusLogText.Foreground = BrushFromHex("#FF8C00");
                }

                RefreshProfilesList();
            }
            catch (HttpRequestException)
            {
                SetLog("Нет подключения к интернету (проверка новых паков пропущена).", true);
            }
            catch
            {
                SetLog("Нет подключения к интернету (проверка новых паков пропущена).", true);
            }
        }

        private async void SyncGitHub_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn) btn.IsEnabled = false;
            SetLog("Проверяю новые озвучки на GitHub...");

            try
            {
                string json = await _http.GetStringAsync($"{ManifestUrl}?t={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}");
                var remotePacks = JsonSerializer.Deserialize<List<RemotePackInfo>>(json) ?? new();

                if (remotePacks.Count == 0)
                {
                    SetLog("Список паков на сервере пуст.", true);
                    return;
                }

                int added = 0;
                int skipped = 0;

                DownloadProgress.Visibility = Visibility.Visible;
                DownloadProgress.Value = 0;

                int totalCount = remotePacks.Count;
                int currentIndex = 0;

                foreach (var pack in remotePacks)
                {
                    currentIndex++;
                    if (string.IsNullOrWhiteSpace(pack.name) || string.IsNullOrWhiteSpace(pack.url)) continue;

                    string safeName = string.Concat(pack.name.Trim().Split(Path.GetInvalidFileNameChars()));
                    if (!string.IsNullOrWhiteSpace(pack.preview_url))
                    _previewUrls[safeName] = pack.preview_url.Trim();

                    bool isFb = string.Equals(pack.source?.Trim(), "forblitz", StringComparison.OrdinalIgnoreCase);
                    string packDir = Path.Combine(isFb ? _forBlitzDir : _officialDir, safeName);
                    string destFile = Path.Combine(packDir, "voiceover_crew.bnk.dvpl");



                    if (File.Exists(destFile))
                    {
                        skipped++;
                        DownloadProgress.Value = (double)currentIndex / totalCount * 100;
                        continue;
                    }

                    SetLog($"Скачиваю «{safeName}» ({currentIndex}/{totalCount})...");
                    
                    byte[] data;
                    using (var resp = await _http.GetAsync(pack.url.Trim(), HttpCompletionOption.ResponseHeadersRead))
                    {
                        resp.EnsureSuccessStatusCode();
                        var totalBytes = resp.Content.Headers.ContentLength ?? -1L;
                        using var stream = await resp.Content.ReadAsStreamAsync();
                        using var ms = new MemoryStream();
                        var buffer = new byte[8192];
                        long totalRead = 0;
                        int read;
                        while ((read = await stream.ReadAsync(buffer, 0, buffer.Length)) > 0)
                        {
                            await ms.WriteAsync(buffer, 0, read);
                            totalRead += read;
                            if (totalBytes > 0)
                            {
                                double fileProgress = (double)totalRead / totalBytes;
                                double baseProgress = (double)(currentIndex - 1) / totalCount * 100;
                                double spanProgress = (double)1 / totalCount * fileProgress * 100;
                                DownloadProgress.Value = Math.Min(100, baseProgress + spanProgress);
                            }
                        }
                        data = ms.ToArray();
                    }

                    Directory.CreateDirectory(packDir);
                    await File.WriteAllBytesAsync(destFile, data);
                    added++;
                    DownloadProgress.Value = (double)currentIndex / totalCount * 100;
                }

                DownloadProgress.Visibility = Visibility.Collapsed;

                RefreshProfilesList();
                UpdateStatusUI();
                SetLog(added > 0
                    ? $"Готово! Загружено новых паков: {added} (уже было: {skipped})."
                    : $"У вас уже установлены все актуальные паки ({skipped}).");
                
                SyncButton.Content = "↻ Обновить паки с GitHub";
                SyncButton.BorderBrush = BrushFromHex("#353C4A");
                SyncButton.Foreground = BrushFromHex("#F3F4F6");

            }
            catch (Exception ex)
            {
                DownloadProgress.Visibility = Visibility.Collapsed;
                SetLog($"Ошибка загрузки с GitHub: {ex.Message}", true);
            }
            finally
            {
                DownloadProgress.Visibility = Visibility.Collapsed;
                if (sender is Button btn2) btn2.IsEnabled = true;
            }
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                string[]? files = (string[]?)e.Data.GetData(DataFormats.FileDrop);
                if (files == null) return;

                foreach (var file in files)
                {
                    if (Path.GetExtension(file).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                        ImportZipFile(file);
                    else
                        SetLog("Поддерживаются только архивы .zip с озвучкой!", true);
                }
            }
        }

        private void AddZip_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Filter = "Архивы озвучки (*.zip)|*.zip", Title = "Выбери архив с озвучкой (.zip)" };
            if (dialog.ShowDialog() == true)
                ImportZipFile(dialog.FileName);
        }

        private void ImportZipFile(string zipPath)
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "BlitzVoice_" + Guid.NewGuid().ToString("N"));
            try
            {
                ZipFile.ExtractToDirectory(zipPath, tempDir);
                var dvpl = Directory.GetFiles(tempDir, "voiceover_crew.bnk.dvpl", SearchOption.AllDirectories).FirstOrDefault();
                if (dvpl == null)
                {
                    SetLog("Ошибка: внутри архива нет файла voiceover_crew.bnk.dvpl!", true);
                    return;
                }

                var newSig = GetFileSignature(dvpl);

                var backupFile = GetBackupFile();
                if (backupFile != null)
                {
                    var backupSig = GetFileSignature(backupFile);
                    if (backupSig.Size == newSig.Size && backupSig.Hash == newSig.Hash)
                    {
                        SetLog("Этот файл полностью совпадает с оригинальной озвучкой (Сток)!");
                        return;
                    }
                }

                var existing = GetAllProfiles().FirstOrDefault(p => p.FileSizeBytes == newSig.Size && p.Sha256 == newSig.Hash);
                if (existing != null)
                {
                    RefreshProfilesList(existing.Name);
                    SetLog($"Этот мод уже есть в списке как «{existing.Name}» (совпадает вес и хэш).");
                    return;
                }

                string profileName = Path.GetFileNameWithoutExtension(zipPath);
                string targetDir = Path.Combine(_customDir, profileName);
                int counter = 2;
                while (Directory.Exists(targetDir))
                {
                    profileName = $"{Path.GetFileNameWithoutExtension(zipPath)} ({counter++})";
                    targetDir = Path.Combine(_customDir, profileName);
                }

                Directory.CreateDirectory(targetDir);
                File.Copy(dvpl, Path.Combine(targetDir, "voiceover_crew.bnk.dvpl"), true);
                RefreshProfilesList(profileName);
                SetLog($"Добавлен пользовательский мод «{profileName}» ({newSig.Size / 1024} КБ).");
            }
            catch (Exception ex) { SetLog($"Ошибка распаковки: {ex.Message}", true); }
            finally { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); }
        }


        private void DeleteProfile_Click(object sender, RoutedEventArgs e)
        {
            if ((ProfilesListBox.SelectedItem as ListBoxItem)?.Tag is not VoiceProfileItem selected) return; 
            if (selected.IsOfficial)
            {
                SetLog("Встроенные официальные озвучки защищены от удаления.", true);
                return;
            }
            if (Directory.Exists(selected.FolderPath)) Directory.Delete(selected.FolderPath, true);
            RefreshProfilesList();
            SetLog($"Пользовательский мод «{selected.Name}» удалён.");
        }

        private void InstallMod_Click(object sender, RoutedEventArgs e)
        {
            if ((ProfilesListBox.SelectedItem as ListBoxItem)?.Tag is not VoiceProfileItem selected)
            {
                SetLog("Сначала выбери озвучку из списка слева!", true);
                return;
            }
            if (ApplyVoiceFiles(selected.FolderPath, selected.Name))
            {
                _config.ActiveProfile = selected.Name;
                SaveConfig();
                UpdateStatusUI();
                InstallButton.Content = $"УСТАНОВЛЕНО: {selected.Name.ToUpper()}";
            }
        }

        private void RestoreOriginal_Click(object sender, RoutedEventArgs e)
        {
            if (!HasBackup())
            {
                SetLog("Бэкап оригинала не найден в Profiles\\_Original_Backup!", true);
                return;
            }
            if (ApplyVoiceFiles(_backupDir, "Оригинальная озвучка"))
            {
                _config.ActiveProfile = "Оригинальная озвучка";
                SaveConfig();
                UpdateStatusUI();
                if ((ProfilesListBox.SelectedItem as ListBoxItem)?.Tag is VoiceProfileItem selected)
                    InstallButton.Content = $"УСТАНОВИТЬ: {selected.Name.ToUpper()}";
            }
        }

        private void LaunchGame_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_config.GameDataPath) || !Directory.Exists(_config.GameDataPath))
            {
                SetLog("Сначала укажи папку игры через кнопку «Обзор...»!", true);
                return;
            }

            string? gameRoot = Directory.GetParent(_config.GameDataPath)?.FullName;
            if (gameRoot == null) return;

            string[] exeNames = { "tanksblitz.exe", "wotblitz.exe" };
            string? foundExe = exeNames
                .Select(name => Path.Combine(gameRoot, name))
                .FirstOrDefault(File.Exists);

            if (foundExe != null)
            {
                Process.Start(new ProcessStartInfo(foundExe)
                {
                    WorkingDirectory = gameRoot,
                    UseShellExecute = true
                });
                SetLog($"Запускаю {Path.GetFileName(foundExe)}...");
            }
            else
            {
                SetLog("Не найден файл tanksblitz.exe или wotblitz.exe в папке игры!", true);
            }
        }

        private void StopPreview()
        {
            _player.Stop();
            _player.Close();
            if (_activePlayBtn != null)
            {
                _activePlayBtn.Content = "▶";
                _activePlayBtn.Foreground = BrushFromHex("#9CA3AF");
            }
            _activePlayBtn = null;
            _playingPackName = null;
        }

        private async Task TogglePreviewAsync(VoiceProfileItem item, Button playBtn)
        {
            if (_playingPackName == item.Name)
            {
                StopPreview();
                SetLog("Предпрослушка остановлена.");
                return;
            }

            StopPreview();

            if (!_previewUrls.TryGetValue(item.Name, out string? url) || string.IsNullOrWhiteSpace(url))
            {
                SetLog("Для этой озвучки пока нет аудио-примера.", true);
                return;
            }

            try
            {
                playBtn.IsEnabled = false;
                string ext = Path.GetExtension(new Uri(url).AbsolutePath);
                if (string.IsNullOrEmpty(ext)) ext = ".mp3";
                string cacheFile = Path.Combine(_previewsDir, item.Name + ext);

                if (!File.Exists(cacheFile))
                {
                    SetLog($"Загружаю пример озвучки «{item.Name}»...");
                    byte[] audioData = await _http.GetByteArrayAsync(url);
                    await File.WriteAllBytesAsync(cacheFile, audioData);
                }

                _player.Open(new Uri(cacheFile));
                _player.Play();

                _activePlayBtn = playBtn;
                _playingPackName = item.Name;
                playBtn.Content = "⏹";
                playBtn.Foreground = BrushFromHex("#FF8C00");
                SetLog($"Играет пример: {item.Name}");
            }
            catch (Exception ex)
            {
                SetLog($"Ошибка воспроизведения примера: {ex.Message}", true);
            }
            finally
            {
                playBtn.IsEnabled = true;
            }
        }



        private bool ApplyVoiceFiles(string sourceRoot, string displayName)
        {
            if (string.IsNullOrEmpty(_config.GameDataPath) || !Directory.Exists(_config.GameDataPath))
            {
                SetLog("Сначала укажи папку игры через кнопку «Обзор...»!", true);
                return false;
            }

            EnsureOriginalBackup();
            var fallbackFile = Directory.GetFiles(sourceRoot, "voiceover_crew.bnk.dvpl", SearchOption.AllDirectories).FirstOrDefault();
            if (fallbackFile == null)
            {
                SetLog("В выбранном профиле не найден файл voiceover_crew.bnk.dvpl!", true);
                return false;
            }

            string targetWwise = Path.Combine(_config.GameDataPath, "WwiseSound");
            string[] relPaths =
            {
                Path.Combine("ru", "voiceover_crew.bnk.dvpl"),
                Path.Combine("common", "ru", "voiceover_crew.bnk.dvpl"),
                Path.Combine("common", "ru_old", "voiceover_crew.bnk.dvpl")
            };

            try
            {
                int copied = 0;
                int skippedSame = 0;

                foreach (var rel in relPaths)
                {
                    string destFile = Path.Combine(targetWwise, rel);
                    string? destDir = Path.GetDirectoryName(destFile);
                    if (destDir == null || !Directory.Exists(destDir)) continue;

                    string specificSource = Path.Combine(sourceRoot, rel);
                    string altCommonSource = Path.Combine(sourceRoot, "common", rel);
                    string actualSource = File.Exists(specificSource) ? specificSource
                                        : File.Exists(altCommonSource) ? altCommonSource
                                        : fallbackFile;

                    var srcSig = GetFileSignature(actualSource);
                    if (File.Exists(destFile))
                    {
                        var destSig = GetFileSignature(destFile);
                        if (destSig.Size == srcSig.Size && destSig.Hash == srcSig.Hash)
                        {
                            skippedSame++;
                            continue;
                        }
                    }

                    File.Copy(actualSource, destFile, true);
                    copied++;
                }

                if (copied == 0 && skippedSame == 0)
                {
                    SetLog("Не найдены папки ru / common\\ru в WwiseSound!", true);
                    return false;
                }

                SetLog(copied == 0
                    ? $"«{displayName}» уже установлена в игре (файлы идентичны)."
                    : $"Установлено: {displayName}.");
                return true;
            }
            catch (IOException)
            {
                SetLog("Файл заблокирован! Закрой игру перед установкой озвучки.", true);
                return false;
            }
            catch (Exception ex)
            {
                SetLog($"Ошибка копирования: {ex.Message}", true);
                return false;
            }
        }

        private void UpdateStatusUI()
        {
            BackupBadgeText.Text = HasBackup() ? "Бэкап оригинала: есть" : "Бэкап оригинала: не найден";
            BackupBadgeText.Foreground = BrushFromHex(HasBackup() ? "#10B981" : "#EF4444");

            string detectedName = "Неизвестная (сторонний мод)";
            bool isOriginal = false;
            bool isKnownMod = false;

            if (!string.IsNullOrEmpty(_config.GameDataPath) && Directory.Exists(_config.GameDataPath))
            {
                string wwiseDir = Path.Combine(_config.GameDataPath, "WwiseSound");
                string? activeGameFile = new[]
                    {
                    Path.Combine(wwiseDir, "common", "ru", "voiceover_crew.bnk.dvpl"),
                    Path.Combine(wwiseDir, "ru", "voiceover_crew.bnk.dvpl"),
                    Path.Combine(wwiseDir, "common", "ru_old", "voiceover_crew.bnk.dvpl")
                    }.FirstOrDefault(File.Exists);

                if (activeGameFile != null)
                {
                    var gameSig = GetFileSignature(activeGameFile);

                    if (Directory.Exists(_backupDir))
                    {
                        var backupFiles = Directory.GetFiles(_backupDir, "voiceover_crew.bnk.dvpl", SearchOption.AllDirectories);
                        foreach (var bFile in backupFiles)
                        {
                            var bSig = GetFileSignature(bFile);
                            if (bSig.Size == gameSig.Size && bSig.Hash == gameSig.Hash)
                            {
                                detectedName = "Оригинальная озвучка";
                                isOriginal = true;
                                break;
                            }
                        }
                    }

                    if (!isOriginal)
                    {
                        var matchedProfile = GetAllProfiles()
                            .FirstOrDefault(p => p.FileSizeBytes == gameSig.Size && p.Sha256 == gameSig.Hash);

                        if (matchedProfile != null)
                        {
                            detectedName = matchedProfile.Name;
                            isKnownMod = true;
                        }
                    }
                }
                else
                {
                    detectedName = "Файл озвучки не найден в игре";
                }
            }

            _config.ActiveProfile = detectedName;
            ActiveStatusText.Text = $"Активно: {detectedName}";

            if (isOriginal)
                ActiveStatusText.Foreground = BrushFromHex("#10B981");
            else if (isKnownMod)
                ActiveStatusText.Foreground = BrushFromHex("#FF8C00");
            else
                ActiveStatusText.Foreground = BrushFromHex("#F59E0B");
        }

        private async Task CheckForAppUpdateAsync()
        {
            try
            {
                string json = await _http.GetStringAsync($"{AppVersionUrl}?t={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}");
                var info = JsonSerializer.Deserialize<RemoteAppVersion>(json);
                if (info == null || string.IsNullOrWhiteSpace(info.version) || string.IsNullOrWhiteSpace(info.exe_url))
                    return;

                if (Version.TryParse(info.version!.Trim(), out var remoteVer) &&
                    Version.TryParse(AppVersion, out var localVer) &&
                    remoteVer! > localVer!)
                {
                    _remoteExeUrl = info.exe_url!.Trim();
                    UpdateAppBtn.Content = $"↑ Обновить до v{info.version!.Trim()}";
                    UpdateAppBtn.Visibility = Visibility.Visible;
                }
            }
            catch { }
        }


        private async void UpdateApp_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_remoteExeUrl)) return;

            string? currentExe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(currentExe) || !currentExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                SetLog("Автообновление работает только в собранном .exe файле!", true);
                return;
            }

            UpdateAppBtn.IsEnabled = false;
            UpdateAppBtn.Content = "Скачиваю обнову...";
            SetLog("Скачиваю новую версию Blitz Voice Manager...");

            try
            {
                string newExePath = currentExe + ".new";
                byte[] exeBytes = await _http.GetByteArrayAsync(_remoteExeUrl);
                await File.WriteAllBytesAsync(newExePath, exeBytes);

                string batPath = Path.Combine(Path.GetTempPath(), "bvm_updater.bat");
                string exeName = Path.GetFileName(currentExe);
                string batScript =
                    "@echo off\r\n" +
                    "timeout /t 2 /nobreak > nul\r\n" +
                    $"move /y \"{newExePath}\" \"{currentExe}\" > nul\r\n" +
                    $"start \"\" \"{currentExe}\"\r\n" +
                    "del \"%~f0\"\r\n";

                await File.WriteAllTextAsync(batPath, batScript);

                Process.Start(new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c \"{batPath}\"",
                    WindowStyle = ProcessWindowStyle.Hidden,
                    CreateNoWindow = true
                });

                Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                SetLog($"Ошибка обновления: {ex.Message}", true);
                UpdateAppBtn.IsEnabled = true;
                UpdateAppBtn.Content = "↑ Повторить обнову";
            }
        }

        private void ApplyCustomTheme()
        {
            bool light = _config.IsLightTheme;
            string accent = string.IsNullOrWhiteSpace(_config.AccentColor) ? "#FF8C00" : _config.AccentColor;

            ThemeBtn.Content = MakeThemeIcon(light);
            AccentBtn.Foreground = BrushFromHex(accent);
            DownloadProgress.Foreground = BrushFromHex(accent);
            UpdateAppBtn.BorderBrush = BrushFromHex(accent);
            UpdateAppBtn.Foreground = BrushFromHex(accent);

            if (ColorPopup?.Child is Border pb)
            {
                pb.Background = BrushFromHex(light ? "#FFFFFF" : "#1A1D24");
                pb.BorderBrush = BrushFromHex(light ? "#D1D5DB" : "#353C4A");
            }

            MainWindowBorder.BorderBrush = BrushFromHex(light ? "#D1D5DB" : "#2A2F3A");

            bool hasWallpaper = !string.IsNullOrEmpty(_config.BackgroundImagePath) && File.Exists(_config.BackgroundImagePath);
            if (ClearWallpaperBtn != null)
                ClearWallpaperBtn.Visibility = hasWallpaper ? Visibility.Visible : Visibility.Collapsed;

            if (hasWallpaper)
            {
                try
                {
                    var bmp = new System.Windows.Media.Imaging.BitmapImage(new Uri(_config.BackgroundImagePath));
                    MainWindowBorder.Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
                    BgOverlayBorder.Background = BrushFromHex(light ? "#66FFFFFF" : "#660E1015");
                }
                catch
                {
                    MainWindowBorder.Background = BrushFromHex(light ? "#F3F4F6" : "#121417");
                    BgOverlayBorder.Background = Brushes.Transparent;
                }
            }
            else
            {
                MainWindowBorder.Background = BrushFromHex(light ? "#F3F4F6" : "#121417");
                BgOverlayBorder.Background = Brushes.Transparent;
            }

            if (TabAuthorBtn != null && TabForBlitzBtn != null)
            {
                bool isAuthor = _activeTab == "author";
                TabAuthorBtn.Tag = isAuthor ? "accent" : "normal";
                TabForBlitzBtn.Tag = !isAuthor ? "accent" : "normal";
                ApplyThemeRecursive(TabAuthorBtn.Parent, light, accent);
            }

            if (ForBlitzDisclaimerBanner != null)
            {
                ForBlitzDisclaimerBanner.Background = BrushFromHex($"#26{accent.TrimStart('#')}");
                ForBlitzDisclaimerBanner.BorderBrush = BrushFromHex(accent);
                if (ForBlitzDisclaimerBanner.Child is TextBlock tb)
                    tb.Foreground = BrushFromHex(light ? "#111827" : "#F3F4F6");
            }

            if (SearchBoxBorder != null && SearchBox != null)
            {
                SearchBoxBorder.Background = BrushFromHex(light ? "#F3F4F6" : "#222630");
                SearchBoxBorder.BorderBrush = BrushFromHex(light ? "#D1D5DB" : "#2E3440");
                SearchBox.Foreground = BrushFromHex(light ? "#111827" : "#F3F4F6");
                SearchBox.CaretBrush = BrushFromHex(accent);
            }


            ApplyThemeRecursive(RootGrid, light, accent);
            RefreshProfilesList();
            UpdateStatusUI();
        }

        private void ShowCustomRgbDialog()
        {
            bool light = _config.IsLightTheme;
            Color currentCol = (Color)ColorConverter.ConvertFromString(
                string.IsNullOrWhiteSpace(_config.AccentColor) ? "#FF8C00" : _config.AccentColor);

            var win = new Window
            {
                Width = 320,
                Height = 200,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize
            };

            var card = new Border
            {
                Background = BrushFromHex(light ? "#FFFFFF" : "#1A1D24"),
                BorderBrush = BrushFromHex(light ? "#D1D5DB" : "#353C4A"),
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(18)
            };

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = "СВОЙ ЦВЕТ ПО RGB (0 – 255)",
                Foreground = BrushFromHex(light ? "#111827" : "#F3F4F6"),
                FontWeight = FontWeights.Bold,
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 12)
            });

            var previewBox = new Border
            {
                Height = 28,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(currentCol),
                BorderBrush = BrushFromHex("#4B5563"),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 0, 12)
            };

            TextBox MakeChannelBox(byte val) => new TextBox
            {
                Text = val.ToString(),
                MaxLength = 3,
                Height = 28,
                FontSize = 13,
                TextAlignment = TextAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Background = BrushFromHex(light ? "#F3F4F6" : "#252A34"),
                Foreground = BrushFromHex(light ? "#111827" : "#F3F4F6"),
                BorderBrush = BrushFromHex("#4B5563"),
                BorderThickness = new Thickness(1)
            };

            var rBox = MakeChannelBox(currentCol.R);
            var gBox = MakeChannelBox(currentCol.G);
            var bBox = MakeChannelBox(currentCol.B);

            void UpdatePreview()
            {
                byte r = byte.TryParse(rBox.Text, out var rv) ? rv : (byte)0;
                byte g = byte.TryParse(gBox.Text, out var gv) ? gv : (byte)0;
                byte b = byte.TryParse(bBox.Text, out var bv) ? bv : (byte)0;
                previewBox.Background = new SolidColorBrush(Color.FromRgb(r, g, b));
            }

            rBox.TextChanged += (_, _) => UpdatePreview();
            gBox.TextChanged += (_, _) => UpdatePreview();
            bBox.TextChanged += (_, _) => UpdatePreview();

            var rgbGrid = new Grid { Margin = new Thickness(0, 0, 0, 14) };
            for (int i = 0; i < 3; i++)
            {
                rgbGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                if (i < 2) rgbGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            }

            StackPanel WrapWithLabel(string lbl, TextBox tb)
            {
                var sp = new StackPanel();
                sp.Children.Add(new TextBlock { Text = lbl, Foreground = BrushFromHex("#9CA3AF"), FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 2) });
                sp.Children.Add(tb);
                return sp;
            }

            var rWrap = WrapWithLabel("R", rBox);
            var gWrap = WrapWithLabel("G", gBox);
            var bWrap = WrapWithLabel("B", bBox);
            Grid.SetColumn(rWrap, 0);
            Grid.SetColumn(gWrap, 2);
            Grid.SetColumn(bWrap, 4);
            rgbGrid.Children.Add(rWrap);
            rgbGrid.Children.Add(gWrap);
            rgbGrid.Children.Add(bWrap);

            stack.Children.Add(previewBox);
            stack.Children.Add(rgbGrid);

            var btns = new Grid();
            btns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            btns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            btns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(95) });

            var applyBtn = MakeButton("Применить", true, (_, _) =>
            {
                byte r = byte.TryParse(rBox.Text, out var rv) ? rv : (byte)255;
                byte g = byte.TryParse(gBox.Text, out var gv) ? gv : (byte)140;
                byte b = byte.TryParse(bBox.Text, out var bv) ? bv : (byte)0;
                _config.AccentColor = $"#{r:X2}{g:X2}{b:X2}";
                SaveConfig();
                ApplyCustomTheme();
                win.Close();
            });
            applyBtn.Padding = new Thickness(8, 6, 8, 6);

            var cancelBtn = MakeButton("Отмена", false, (_, _) => win.Close());
            cancelBtn.Padding = new Thickness(8, 6, 8, 6);

            Grid.SetColumn(applyBtn, 0);
            Grid.SetColumn(cancelBtn, 2);
            btns.Children.Add(applyBtn);
            btns.Children.Add(cancelBtn);
            stack.Children.Add(btns);

            card.Child = stack;
            win.Content = card;
            win.ShowDialog();
        }

        private void ApplyThemeRecursive(DependencyObject parent, bool light, string accent)
        {
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is Border b)
                {
                    string? tag = b.Tag as string;
                    if (tag == "card")
                    {
                        b.Background = BrushFromHex(light ? "#B8FFFFFF" : "#991A1D24");
                        b.BorderBrush = BrushFromHex(light ? "#80D1D5DB" : "#66353C4A");
                    }
                    else if (tag == "header")
                    {
                        b.Background = BrushFromHex(light ? "#CCFFFFFF" : "#B31A1D24");
                    }
                    else if (tag == "footer")
                    {
                        b.Background = BrushFromHex(light ? "#CCE5E7EB" : "#B3161920");
                    }

                }
                else if (child is Button btn)
                {
                    string? tag = btn.Tag as string;
                    if (tag == "accent")
                    {
                        btn.Background = BrushFromHex(accent);
                        btn.BorderBrush = BrushFromHex(accent);
                        btn.Foreground = BrushFromHex("#121417");
                    }
                    else if (tag == "normal")
                    {
                        btn.Background = BrushFromHex(light ? "#E5E7EB" : "#252A34");
                        btn.BorderBrush = BrushFromHex(light ? "#D1D5DB" : "#353C4A");
                        btn.Foreground = BrushFromHex(light ? "#111827" : "#F3F4F6");
                    }
                }
                else if (child is TextBlock tb && (tb.Tag as string) == "title")
                {
                    tb.Foreground = BrushFromHex(light ? "#111827" : "#F3F4F6");
                }

                ApplyThemeRecursive(child, light, accent);
            }
        }


        private void SetLog(string message, bool isError = false)
        {
            StatusLogText.Text = message;
            StatusLogText.Foreground = BrushFromHex(isError ? "#EF4444" : "#9CA3AF");
        }
    }
}


