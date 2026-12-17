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
    }

    public class VoiceProfileItem
    {
        public string Name { get; set; } = "";
        public string FolderPath { get; set; } = "";
        public bool IsOfficial { get; set; }
        public long FileSizeBytes { get; set; }
        public string Sha256 { get; set; } = "";
        public override string ToString() => IsOfficial ? $"★  {Name}" : Name;
    }

    public class RemotePackInfo
    {
        public string name { get; set; } = "";
        public string url { get; set; } = "";
    }

    public partial class MainWindow : Window
    {
        private const string ManifestUrl = "https://github.com/ipsoyob/blitz-voice-packs/raw/main/packs.json";
        private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(25) };

        private readonly string _baseDir = AppDomain.CurrentDomain.BaseDirectory;
        private readonly string _profilesRoot;
        private readonly string _backupDir;
        private readonly string _officialDir;
        private readonly string _customDir;
        private readonly string _configPath;
        private AppConfig _config = new();

        private ListBox ProfilesListBox = null!;
        private TextBlock GamePathText = null!;
        private TextBlock ActiveStatusText = null!;
        private TextBlock BackupBadgeText = null!;
        private TextBlock StatusLogText = null!;
        private Button InstallButton = null!;
        private Button DeleteButton = null!;

        public MainWindow()
        {
            InitializeComponent();

            _profilesRoot = Path.Combine(_baseDir, "Profiles");
            _backupDir = Path.Combine(_profilesRoot, "_Original_Backup");
            _officialDir = Path.Combine(_profilesRoot, "Official");
            _customDir = Path.Combine(_profilesRoot, "Custom");
            _configPath = Path.Combine(_baseDir, "config.json");

            Directory.CreateDirectory(_backupDir);
            Directory.CreateDirectory(_officialDir);
            Directory.CreateDirectory(_customDir);

            EnsureOriginalBackup();
            BuildUI();
            LoadConfig();
            AutoDetectGamePath();
            RefreshProfilesList();
            UpdateStatusUI();
        }

        private static SolidColorBrush BrushFromHex(string hex) =>
            (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;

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
            var btn = new Button
            {
                Content = text,
                Background = BrushFromHex(accent ? "#FF8C00" : "#252A34"),
                Foreground = BrushFromHex(accent ? "#121417" : "#F3F4F6"),
                FontWeight = accent ? FontWeights.Bold : FontWeights.SemiBold,
                FontSize = accent ? 14 : 13,
                Padding = new Thickness(14, 9, 14, 9),
                BorderBrush = BrushFromHex(accent ? "#FF8C00" : "#353C4A"),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            btn.Click += onClick;
            return btn;
        }
        private void BuildUI()
        {
            var mainBorder = new Border
            {
                Background = BrushFromHex("#121417"),
                BorderBrush = BrushFromHex("#2A2F3A"),
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(14)
            };

            var layout = new Grid();
            layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(46) });
            layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) });

            var header = new Border
            {
                Background = BrushFromHex("#1A1D24"),
                CornerRadius = new CornerRadius(14, 14, 0, 0),
                Padding = new Thickness(18, 0, 12, 0)
            };
            header.MouseLeftButtonDown += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed) DragMove(); };

            var headerGrid = new Grid();
            var titleStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            titleStack.Children.Add(new TextBlock { Text = "⚡ BLITZ VOICE MANAGER", Foreground = BrushFromHex("#F3F4F6"), FontWeight = FontWeights.Bold, FontSize = 14 });
            titleStack.Children.Add(new TextBlock { Text = "by @putin_blitz", Foreground = BrushFromHex("#6B7280"), FontSize = 12, Margin = new Thickness(10, 2, 0, 0) });

            var winBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            var infoBtn = new Button { Content = "?", Width = 32, Height = 28, Background = Brushes.Transparent, Foreground = BrushFromHex("#9CA3AF"), FontWeight = FontWeights.Bold, BorderThickness = new Thickness(0), Cursor = Cursors.Hand, ToolTip = "О программе и исходный код" };
            infoBtn.Click += About_Click;
            var minBtn = new Button { Content = "—", Width = 32, Height = 28, Background = Brushes.Transparent, Foreground = BrushFromHex("#9CA3AF"), BorderThickness = new Thickness(0), Cursor = Cursors.Hand };
            minBtn.Click += (_, _) => WindowState = WindowState.Minimized;
            var closeBtn = new Button { Content = "✕", Width = 32, Height = 28, Background = Brushes.Transparent, Foreground = BrushFromHex("#9CA3AF"), BorderThickness = new Thickness(0), Cursor = Cursors.Hand };
            closeBtn.Click += (_, _) => Close();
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

            var leftCard = new Border { Background = BrushFromHex("#1A1D24"), BorderBrush = BrushFromHex("#2A2F3A"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14) };
            var leftGrid = new Grid();
            leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            leftGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var libHeader = new Grid { Margin = new Thickness(2, 0, 0, 10) };
            libHeader.Children.Add(new TextBlock { Text = "БИБЛИОТЕКА ОЗВУЧЕК (★ ОФИЦ.)", Foreground = BrushFromHex("#9CA3AF"), FontWeight = FontWeights.Bold, FontSize = 11, VerticalAlignment = VerticalAlignment.Center });
            var openDirBtn = new Button { Content = "📁", HorizontalAlignment = HorizontalAlignment.Right, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = BrushFromHex("#9CA3AF"), Cursor = Cursors.Hand, ToolTip = "Открыть папку Profiles" };
            openDirBtn.Click += (_, _) => Process.Start(new ProcessStartInfo(_profilesRoot) { UseShellExecute = true });
            libHeader.Children.Add(openDirBtn);
            Grid.SetRow(libHeader, 0);
            leftGrid.Children.Add(libHeader);

            ProfilesListBox = new ListBox { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = BrushFromHex("#F3F4F6"), FontSize = 14 };
            ProfilesListBox.SelectionChanged += (_, _) =>
            {
                if (ProfilesListBox.SelectedItem is VoiceProfileItem item)
                {
                    InstallButton.Content = $"УСТАНОВИТЬ: {item.Name.ToUpper()}";
                    InstallButton.IsEnabled = true;
                    DeleteButton.ToolTip = item.IsOfficial ? "Официальный пак (защищён от удаления)" : "Удалить пользовательский мод";
                    DeleteButton.Opacity = item.IsOfficial ? 0.35 : 1.0;
                }
            };
            Grid.SetRow(ProfilesListBox, 1);
            leftGrid.Children.Add(ProfilesListBox);

            var bottomLeftStack = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            var syncBtn = MakeButton("🔄 Обновить паки с GitHub", false, SyncGitHub_Click);
            syncBtn.Margin = new Thickness(0, 0, 0, 8);
            bottomLeftStack.Children.Add(syncBtn);

            var bottomLeftBtns = new Grid();
            bottomLeftBtns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bottomLeftBtns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            bottomLeftBtns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });

            var addZipBtn = MakeButton("+ Добавить свой мод (.zip)", false, AddZip_Click);
            DeleteButton = MakeButton("🗑", false, DeleteProfile_Click);
            Grid.SetColumn(addZipBtn, 0);
            Grid.SetColumn(DeleteButton, 2);
            bottomLeftBtns.Children.Add(addZipBtn);
            bottomLeftBtns.Children.Add(DeleteButton);
            bottomLeftStack.Children.Add(bottomLeftBtns);

            Grid.SetRow(bottomLeftStack, 2);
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

            var pathCard = new Border { Background = BrushFromHex("#1A1D24"), BorderBrush = BrushFromHex("#2A2F3A"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14) };
            var pathStack = new StackPanel();
            pathStack.Children.Add(new TextBlock { Text = "ПАПКА ИГРЫ (TANKS BLITZ / WOT BLITZ)", Foreground = BrushFromHex("#9CA3AF"), FontWeight = FontWeights.Bold, FontSize = 11, Margin = new Thickness(0, 0, 0, 6) });
            var pathRow = new Grid();
            pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            GamePathText = new TextBlock { Text = "Не выбрана", Foreground = BrushFromHex("#E5E7EB"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 10, 0) };
            var browseBtn = MakeButton("Обзор...", false, SelectGameFolder_Click);
            Grid.SetColumn(GamePathText, 0);
            Grid.SetColumn(browseBtn, 1);
            pathRow.Children.Add(GamePathText);
            pathRow.Children.Add(browseBtn);
            pathStack.Children.Add(pathRow);
            pathCard.Child = pathStack;
            Grid.SetRow(pathCard, 0);
            rightGrid.Children.Add(pathCard);


            var statusCard = new Border { Background = BrushFromHex("#1A1D24"), BorderBrush = BrushFromHex("#2A2F3A"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(16) };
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

            var actionCard = new Border { Background = BrushFromHex("#1A1D24"), BorderBrush = BrushFromHex("#2A2F3A"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(16) };
            var actionStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            InstallButton = MakeButton("УСТАНОВИТЬ ВЫБРАННУЮ ОЗВУЧКУ", true, InstallMod_Click);
            InstallButton.Height = 46;
            var restoreBtn = MakeButton("↺ Вернуть оригинальную озвучку (Сток)", false, RestoreOriginal_Click);
            restoreBtn.Height = 40;
            restoreBtn.Margin = new Thickness(0, 10, 0, 0);
            actionStack.Children.Add(InstallButton);
            actionStack.Children.Add(restoreBtn);
            actionCard.Child = actionStack;
            Grid.SetRow(actionCard, 4);
            rightGrid.Children.Add(actionCard);

            Grid.SetColumn(rightGrid, 2);
            body.Children.Add(rightGrid);
            Grid.SetRow(body, 1);
            layout.Children.Add(body);

            var footer = new Border { Background = BrushFromHex("#161920"), CornerRadius = new CornerRadius(0, 0, 14, 14), Padding = new Thickness(18, 0, 18, 0) };
            var footerGrid = new Grid();
            StatusLogText = new TextBlock { Text = "Готов к работе. Выбери озвучку из списка слева.", Foreground = BrushFromHex("#9CA3AF"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            var tgLink = new TextBlock { Text = "t.me/putin_blitz", Foreground = BrushFromHex("#6B7280"), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
            tgLink.MouseLeftButtonDown += (_, _) => Process.Start(new ProcessStartInfo("https://t.me/putin_blitz") { UseShellExecute = true });
            footerGrid.Children.Add(StatusLogText);
            footerGrid.Children.Add(tgLink);
            footer.Child = footerGrid;
            Grid.SetRow(footer, 2);
            layout.Children.Add(footer);

            mainBorder.Child = layout;
            RootGrid.Children.Add(mainBorder);
        }
        private void About_Click(object sender, RoutedEventArgs e)
        {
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
                Background = BrushFromHex("#1A1D24"),
                BorderBrush = BrushFromHex("#353C4A"),
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(20)
            };

            var stack = new StackPanel();

            var top = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            top.Children.Add(new TextBlock { Text = "⚡ О ПРОГРАММЕ: BLITZ VOICE MANAGER", Foreground = BrushFromHex("#FF8C00"), FontWeight = FontWeights.Bold, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
            var closeX = new Button { Content = "✕", Width = 28, Height = 24, HorizontalAlignment = HorizontalAlignment.Right, Background = Brushes.Transparent, Foreground = BrushFromHex("#9CA3AF"), BorderThickness = new Thickness(0), Cursor = Cursors.Hand };
            closeX.Click += (_, _) => win.Close();
            top.Children.Add(closeX);
            stack.Children.Add(top);

            stack.Children.Add(new TextBlock
            {
                Text = "Версия 1.0 • Автор: @putin_blitz\n\n" +
                       "• Хранит оригинальную озвучку для отката в один клик.\n" +
                       "• Сверяет файлы по размеру и SHA-256 без лишней перезаписи.\n" +
                       "• Скачивает новые официальные паки напрямую с GitHub.",
                Foreground = BrushFromHex("#E5E7EB"),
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
                Process.Start(new ProcessStartInfo("https://github.com/ipsoyob/BlitzVoiceManager") { UseShellExecute = true });
                win.Close();
            });
            var okBtn = MakeButton("Закрыть", false, (_, _) => win.Close());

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
            if (!string.IsNullOrEmpty(_config.GameDataPath) && Directory.Exists(_config.GameDataPath))
            {
                GamePathText.Text = _config.GameDataPath;
                return;
            }

            string[] candidates =
            {
                @"C:\Games\Tanks Blitz\Data",
                @"D:\Games\Tanks Blitz\Data",
                @"E:\Games\Tanks Blitz\Data",
                @"C:\Program Files (x86)\Steam\steamapps\common\World of Tanks Blitz\Data",
                @"D:\SteamLibrary\steamapps\common\World of Tanks Blitz\Data"
            };

            foreach (var path in candidates)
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
            void ScanFolder(string root, bool isOfficial)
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
                        FileSizeBytes = sig.Size,
                        Sha256 = sig.Hash
                    });
                }
            }
            ScanFolder(_officialDir, true);
            ScanFolder(_customDir, false);
            return list;
        }

        private void RefreshProfilesList(string? selectName = null)
        {
            ProfilesListBox.Items.Clear();
            var profiles = GetAllProfiles();
            foreach (var p in profiles) ProfilesListBox.Items.Add(p);

            if (profiles.Count > 0)
            {
                var toSelect = profiles.FirstOrDefault(p => p.Name == selectName) ?? profiles[0];
                ProfilesListBox.SelectedItem = toSelect;
                InstallButton.IsEnabled = true;
            }
            else
            {
                InstallButton.Content = "ДОБАВЬТЕ ОЗВУЧКУ В СПИСОК";
                InstallButton.IsEnabled = false;
                DeleteButton.Opacity = 0.35;
            }
        }
                private async void SyncGitHub_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn) btn.IsEnabled = false;
            SetLog("Проверяю новые озвучки на GitHub...");

            try
            {
                string json = await _http.GetStringAsync(ManifestUrl);
                var remotePacks = JsonSerializer.Deserialize<List<RemotePackInfo>>(json) ?? new();

                if (remotePacks.Count == 0)
                {
                    SetLog("Список паков на сервере пуст.", true);
                    return;
                }

                int added = 0;
                int skipped = 0;

                foreach (var pack in remotePacks)
                {
                    if (string.IsNullOrWhiteSpace(pack.name) || string.IsNullOrWhiteSpace(pack.url)) continue;

                    string safeName = string.Concat(pack.name.Trim().Split(Path.GetInvalidFileNameChars()));
                    string packDir = Path.Combine(_officialDir, safeName);
                    string destFile = Path.Combine(packDir, "voiceover_crew.bnk.dvpl");

                    if (File.Exists(destFile))
                    {
                        skipped++;
                        continue;
                    }

                    SetLog($"Скачиваю «{safeName}»...");
                    byte[] data = await _http.GetByteArrayAsync(pack.url.Trim());

                    Directory.CreateDirectory(packDir);
                    await File.WriteAllBytesAsync(destFile, data);
                    added++;
                }

                RefreshProfilesList();
                UpdateStatusUI();
                SetLog(added > 0
                    ? $"Готово! Загружено новых паков: {added} (уже было: {skipped})."
                    : $"У вас уже установлены все актуальные паки ({skipped}).");
            }
            catch (Exception ex)
            {
                SetLog($"Ошибка загрузки с GitHub: {ex.Message}", true);
            }
            finally
                {
                    if (sender is Button btn2) btn2.IsEnabled = true;
                }

        }

        private void AddZip_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Filter = "Архивы озвучки (*.zip)|*.zip", Title = "Выбери архив с озвучкой (.zip)" };
            if (dialog.ShowDialog() != true) return;

            string tempDir = Path.Combine(Path.GetTempPath(), "BlitzVoice_" + Guid.NewGuid().ToString("N"));
            try
            {
                ZipFile.ExtractToDirectory(dialog.FileName, tempDir);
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

                string profileName = Path.GetFileNameWithoutExtension(dialog.FileName);
                string targetDir = Path.Combine(_customDir, profileName);
                int counter = 2;
                while (Directory.Exists(targetDir))
                {
                    profileName = $"{Path.GetFileNameWithoutExtension(dialog.FileName)} ({counter++})";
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
            if (ProfilesListBox.SelectedItem is not VoiceProfileItem selected) return;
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
            if (ProfilesListBox.SelectedItem is not VoiceProfileItem selected)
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
                if (ProfilesListBox.SelectedItem is VoiceProfileItem selected)
                    InstallButton.Content = $"УСТАНОВИТЬ: {selected.Name.ToUpper()}";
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


        private void SetLog(string message, bool isError = false)
        {
            StatusLogText.Text = message;
            StatusLogText.Foreground = BrushFromHex(isError ? "#EF4444" : "#9CA3AF");
        }
    }
}


