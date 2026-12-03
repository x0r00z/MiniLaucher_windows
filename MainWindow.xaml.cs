using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using System.Windows.Threading;
using System.Runtime.InteropServices;

namespace MiniLauncher
{
    public class ShortcutItem
    {
        public string Name { get; set; } = string.Empty;
        public string Path { get; set; } = string.Empty;
        [System.Xml.Serialization.XmlIgnore]
        public ImageSource Icon { get; set; }
    }

    public class GroupPair
    {
        public string Key { get; set; }
        public GroupConfig Config { get; set; }
    }

    public class GroupListItem
    {
        public string Key { get; set; }
        public string Name { get; set; }
        public string CountText { get; set; }
    }

    public class AppConfig
    {
        [System.Xml.Serialization.XmlIgnore]
        public Dictionary<string, GroupConfig> Groups { get; set; } = new Dictionary<string, GroupConfig>();

        [System.Xml.Serialization.XmlArray("Groups")]
        [System.Xml.Serialization.XmlArrayItem("Group")]
        public List<GroupPair> GroupsSerializable
        {
            get => Groups.Select(kv => new GroupPair { Key = kv.Key, Config = kv.Value }).ToList();
            set => Groups = (value ?? new List<GroupPair>()).ToDictionary(p => p.Key, p => p.Config);
        }
    }
    public class GroupConfig
    {
        public string Name { get; set; } = string.Empty;
        public List<ShortcutItem> Items { get; set; } = new List<ShortcutItem>();
        public double Width { get; set; }
        public double Height { get; set; }
        public double Left { get; set; }
        public double Top { get; set; }
        public bool IsMaximized { get; set; }
    }

    public partial class MainWindow : Window
    {
        private AppConfig _config = new AppConfig();
        private ObservableCollection<ShortcutItem> _currentShortcuts = new ObservableCollection<ShortcutItem>();
        private string _currentGroupId = string.Empty;
        private readonly string _configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "app_config.xml");

        public MainWindow()
        {
            InitializeComponent();
            LoadConfig();

            ApplySystemTheme();
            SystemEvents.UserPreferenceChanged += SystemEvents_UserPreferenceChanged;

            // Read args
            string[] args = Environment.GetCommandLineArgs();

            if (args.Length > 1)
            {
                string rawArg = args[1];
                _currentGroupId = rawArg.Trim('"');

                AppendLog($"Start with rawArg=[{rawArg}] trimmed=[{_currentGroupId}] argsCount={args.Length}");
                AppendLog($"Config path: {Path.GetFullPath(_configPath)}");
                AppendLog($"Loaded groups count: {_config.Groups?.Count ?? 0}");
                if (_config.Groups != null)
                {
                    foreach (var k in _config.Groups.Keys)
                        AppendLog($" - key: [{k}] (len={k?.Length ?? 0})");
                }

                if (_config.Groups.ContainsKey(_currentGroupId))
                {
                    CreateGroupGrid.Visibility = Visibility.Collapsed;
                    MainLauncherGrid.Visibility = Visibility.Visible;

                    var group = _config.Groups[_currentGroupId];
                    // Заголовок: показываем подсказку только если в группе нет ярлыков
                    // Остальное время отображаем только имя группы
                    _currentShortcuts.Clear();
                    foreach (var item in group.Items)
                    {
                        item.Icon = GetFileIcon(item.Path);
                        _currentShortcuts.Add(item);
                    }
                    ShortcutsListBox.ItemsSource = _currentShortcuts;
                    UpdateTitleText();

                    // Apply geometry
                    try
                    {
                        if (group.Width > 0) this.Width = group.Width;
                        if (group.Height > 0) this.Height = group.Height;

                        bool hasSavedPosition = !(double.IsNaN(group.Left) || Math.Abs(group.Left) < 0.01) || !(double.IsNaN(group.Top) || Math.Abs(group.Top) < 0.01);
                        if (hasSavedPosition)
                        {
                            this.Left = group.Left;
                            this.Top = group.Top;
                        }
                        else
                        {
                            try
                            {
                                POINT pt;
                                if (GetCursorPos(out pt))
                                {
                                    var screenPoint = new System.Windows.Point(pt.X, pt.Y);
                                    var source = PresentationSource.FromVisual(this);
                                    if (source != null)
                                    {
                                        var transform = source.CompositionTarget.TransformFromDevice;
                                        var wpfPoint = transform.Transform(screenPoint);
                                        this.Left = Math.Max(0, wpfPoint.X - this.Width / 2);
                                        this.Top = Math.Max(0, wpfPoint.Y + 20);
                                    }
                                    else
                                    {
                                        this.Left = Math.Max(0, pt.X - (int)(this.Width / 2));
                                        this.Top = Math.Max(0, pt.Y + 20);
                                    }
                                }
                            }
                            catch (Exception ex) { AppendLog($"PositionUnderCursor ERROR: {ex.Message}"); }
                        }

                        if (group.IsMaximized) this.WindowState = WindowState.Maximized;
                    }
                    catch (Exception ex) { AppendLog($"ApplyGeometry ERROR: {ex.Message}"); }

                    this.LocationChanged += (s, ev) => SaveWindowGeometry();
                    this.SizeChanged += (s, ev) => SaveWindowGeometry();
                    this.StateChanged += (s, ev) => SaveWindowGeometry();
                }
                else
                {
                    AppendLog($"Group with key [{_currentGroupId}] not found in loaded config.");
                    MessageBox.Show("Указанная группа не найдена в конфигурации.", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
                    Close();
                }
            }
            else
            {
                MainLauncherGrid.Visibility = Visibility.Collapsed;
                CreateGroupGrid.Visibility = Visibility.Visible;
                RefreshGroupsList();
            }

            this.Closed += (s, e) => { try { SystemEvents.UserPreferenceChanged -= SystemEvents_UserPreferenceChanged; } catch { } };
        }

        // Create group
        private void CreateGroup_Click(object sender, RoutedEventArgs e)
        {
            string groupName = GroupNameInput.Text.Trim();
            if (string.IsNullOrEmpty(groupName))
            {
                MessageBox.Show("Введите корректное имя группы.", "Внимание", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string newId = "group_" + DateTime.Now.Ticks.ToString();
            _config.Groups[newId] = new GroupConfig { Name = groupName, Items = new List<ShortcutItem>() };
            bool saved = SaveConfig();
            if (!saved)
            {
                MessageBox.Show("Не удалось сохранить конфигурацию. Проверьте права на запись и повторите попытку.", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            try
            {
                CreateDesktopShortcut(groupName, newId);

                MessageBox.Show($"Панель '{groupName}' успешно создана!", "Успех", MessageBoxButton.OK, MessageBoxImage.Information);
                AppendLog($"CreateGroup: name={groupName} id={newId} configFile={Path.GetFullPath(_configPath)} saved={saved}");
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка при создании ярлыка на десктопе:\n{ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private static string GetShortcutLocation(string groupName)
        {
            string desktopPath = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            return Path.Combine(desktopPath, $"{groupName}.lnk");
        }

        private void CreateDesktopShortcut(string groupName, string groupId)
        {
            string currentExePath = Assembly.GetEntryAssembly()?.Location ?? Assembly.GetExecutingAssembly().Location;

            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) throw new InvalidOperationException("WScript.Shell недоступен.");

            dynamic shell = Activator.CreateInstance(shellType);
            dynamic shortcut = shell.CreateShortcut(GetShortcutLocation(groupName));
            shortcut.TargetPath = currentExePath;
            shortcut.Arguments = groupId;
            shortcut.WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory;
            shortcut.Description = $"Панель ярлыков для группы {groupName}";
            shortcut.Save();
        }

        // Deletes the desktop shortcut only if it points to this group
        private void DeleteDesktopShortcut(string groupName, string groupId)
        {
            try
            {
                string location = GetShortcutLocation(groupName);
                if (!File.Exists(location)) return;

                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return;
                dynamic shell = Activator.CreateInstance(shellType);
                dynamic shortcut = shell.CreateShortcut(location);
                string args = ((string)shortcut.Arguments ?? string.Empty).Trim().Trim('"');
                if (args == groupId) File.Delete(location);
            }
            catch (Exception ex) { AppendLog($"DeleteDesktopShortcut ERROR: {ex.Message}"); }
        }

        private void RefreshGroupsList()
        {
            var items = _config.Groups
                .Select(kv => new GroupListItem
                {
                    Key = kv.Key,
                    Name = kv.Value.Name,
                    CountText = $"({kv.Value.Items?.Count ?? 0})"
                })
                .OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            ExistingGroupsListBox.ItemsSource = items;
            var visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            ExistingGroupsHeader.Visibility = visibility;
            ExistingGroupsListBox.Visibility = visibility;
        }

        private void RecreateShortcut_Click(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.Tag is string key) || !_config.Groups.TryGetValue(key, out var group)) return;
            try
            {
                CreateDesktopShortcut(group.Name, key);
                AppendLog($"RecreateShortcut: name={group.Name} id={key}");
                MessageBox.Show($"Ярлык '{group.Name}' создан на рабочем столе.", "Успех", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка при создании ярлыка на десктопе:\n{ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void DeleteGroup_Click(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.Tag is string key) || !_config.Groups.TryGetValue(key, out var group)) return;

            var answer = MessageBox.Show($"Удалить группу '{group.Name}' и её ярлык на рабочем столе?", "Подтверждение", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;

            _config.Groups.Remove(key);
            if (!SaveConfig())
            {
                _config.Groups[key] = group;
                MessageBox.Show("Не удалось сохранить конфигурацию. Проверьте права на запись и повторите попытку.", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            DeleteDesktopShortcut(group.Name, key);
            AppendLog($"DeleteGroup: name={group.Name} id={key}");
            RefreshGroupsList();
        }

        private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left) DragMove();
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            if (string.IsNullOrEmpty(_currentGroupId)) { e.Effects = DragDropEffects.None; return; }
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (string.IsNullOrEmpty(_currentGroupId)) return;

            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                string[] files = (string[])e.Data.GetData(DataFormats.FileDrop);
                foreach (string file in files)
                {
                    if (_currentShortcuts.Any(s => s.Path.Equals(file, StringComparison.OrdinalIgnoreCase))) continue;

                    var item = new ShortcutItem
                    {
                        Name = Path.GetFileNameWithoutExtension(file),
                        Path = file,
                        Icon = GetFileIcon(file)
                    };
                    _currentShortcuts.Add(item);
                }

                _config.Groups[_currentGroupId].Items = _currentShortcuts.ToList();
                SaveConfig();
                UpdateTitleText();
            }
        }

        private void Shortcut_Click(object sender, MouseButtonEventArgs e)
        {
            if (ShortcutsListBox.SelectedItem is ShortcutItem selectedItem)
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = selectedItem.Path,
                        UseShellExecute = true
                    });
                    Close();
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Не удалось запустить:\n{ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void DeleteMenu_Click(object sender, RoutedEventArgs e)
        {
            if (ShortcutsListBox.SelectedItem is ShortcutItem selectedItem && !string.IsNullOrEmpty(_currentGroupId))
            {
                _currentShortcuts.Remove(selectedItem);
                _config.Groups[_currentGroupId].Items = _currentShortcuts.ToList();
                SaveConfig();
                UpdateTitleText();
            }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, out SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
            public string szTypeName;
        }

        private const uint SHGFI_ICON = 0x000000100;
        private const uint SHGFI_SMALLICON = 0x000000001;
        private const uint SHGFI_LARGEICON = 0x000000000;

        private ImageSource GetFileIcon(string path)
        {
            try
            {
                SHFILEINFO shfi;
                IntPtr res = SHGetFileInfo(path, 0, out shfi, (uint)Marshal.SizeOf(typeof(SHFILEINFO)), SHGFI_ICON /*| SHGFI_LARGEICON*/);
                if (res != IntPtr.Zero && shfi.hIcon != IntPtr.Zero)
                {
                    try
                    {
                        return System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(shfi.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    }
                    finally
                    {
                        DestroyIcon(shfi.hIcon);
                    }
                }
            }
            catch { }
            return null;
        }

        private void SaveWindowGeometry()
        {
            try
            {
                if (string.IsNullOrEmpty(_currentGroupId)) return;
                if (!_config.Groups.ContainsKey(_currentGroupId)) return;
                var cfg = _config.Groups[_currentGroupId];
                cfg.Width = this.Width;
                cfg.Height = this.Height;
                cfg.Left = this.Left;
                cfg.Top = this.Top;
                cfg.IsMaximized = (this.WindowState == WindowState.Maximized);
                SaveConfig();
                AppendLog($"SaveWindowGeometry: group={_currentGroupId} W={cfg.Width} H={cfg.Height} L={cfg.Left} T={cfg.Top} Max={cfg.IsMaximized}");
            }
            catch (Exception ex)
            {
                AppendLog($"SaveWindowGeometry ERROR: {ex.Message}");
            }
        }

        private void AppendLog(string message)
        {
            System.Diagnostics.Debug.WriteLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}");
        }

        private void UpdateTitleText()
        {
            try
            {
                if (string.IsNullOrEmpty(_currentGroupId) || !_config.Groups.ContainsKey(_currentGroupId))
                {
                    if (TitleText != null) TitleText.Text = string.Empty;
                    return;
                }

                var group = _config.Groups[_currentGroupId];
                int count = _currentShortcuts?.Count ?? group.Items?.Count ?? 0;
                if (TitleText != null)
                {
                    TitleText.Text = count == 0 ? $"{group.Name} • Перетащите файлы сюда" : group.Name;
                }
            }
            catch (Exception ex)
            {
                AppendLog($"UpdateTitleText ERROR: {ex.Message}");
            }
        }

        private bool SaveConfig()
        {
            try
            {
                var root = new System.Xml.Linq.XElement("AppConfig",
                    new System.Xml.Linq.XElement("Groups",
                        _config.Groups.Select(kv =>
                            new System.Xml.Linq.XElement("Group",
                                new System.Xml.Linq.XElement("Key", kv.Key),
                                new System.Xml.Linq.XElement("Config",
                                    new System.Xml.Linq.XElement("Name", kv.Value.Name ?? string.Empty),
                                    new System.Xml.Linq.XElement("Width", kv.Value.Width.ToString(CultureInfo.InvariantCulture)),
                                    new System.Xml.Linq.XElement("Height", kv.Value.Height.ToString(CultureInfo.InvariantCulture)),
                                    new System.Xml.Linq.XElement("Left", kv.Value.Left.ToString(CultureInfo.InvariantCulture)),
                                    new System.Xml.Linq.XElement("Top", kv.Value.Top.ToString(CultureInfo.InvariantCulture)),
                                    new System.Xml.Linq.XElement("IsMaximized", kv.Value.IsMaximized.ToString()),
                                    new System.Xml.Linq.XElement("Items",
                                        kv.Value.Items.Select(it =>
                                            new System.Xml.Linq.XElement("Shortcut",
                                                new System.Xml.Linq.XElement("Name", it.Name ?? string.Empty),
                                                new System.Xml.Linq.XElement("Path", it.Path ?? string.Empty)
                                            ))
                                    )
                                )
                            )
                        )
                    )
                );

                var doc = new System.Xml.Linq.XDocument(new System.Xml.Linq.XDeclaration("1.0", "utf-8", null), root);
                doc.Save(_configPath);
                AppendLog($"SaveConfig: saved file {Path.GetFullPath(_configPath)} GroupsCount={_config.Groups?.Count ?? 0}");
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex.Message);
                AppendLog($"SaveConfig ERROR: {ex.Message}");
                return false;
            }
        }

        private void LoadConfig()
        {
            if (!File.Exists(_configPath))
            {
                AppendLog($"LoadConfig: file not found {Path.GetFullPath(_configPath)}");
                return;
            }
            try
            {
                var doc = System.Xml.Linq.XDocument.Load(_configPath);
                var groupsNode = doc.Root?.Element("Groups");
                var dict = new Dictionary<string, GroupConfig>();
                if (groupsNode != null)
                {
                    foreach (var g in groupsNode.Elements("Group"))
                    {
                        var keyEl = g.Element("Key");
                        var cfgEl = g.Element("Config");
                        if (keyEl == null || cfgEl == null) continue;
                        string key = (keyEl.Value ?? string.Empty).Trim();
                        string name = cfgEl.Element("Name")?.Value ?? string.Empty;
                        double w = 0, h = 0, left = 0, top = 0;
                        bool isMax = false;
                        double.TryParse(cfgEl.Element("Width")?.Value ?? "0", NumberStyles.Any, CultureInfo.InvariantCulture, out w);
                        double.TryParse(cfgEl.Element("Height")?.Value ?? "0", NumberStyles.Any, CultureInfo.InvariantCulture, out h);
                        double.TryParse(cfgEl.Element("Left")?.Value ?? "0", NumberStyles.Any, CultureInfo.InvariantCulture, out left);
                        double.TryParse(cfgEl.Element("Top")?.Value ?? "0", NumberStyles.Any, CultureInfo.InvariantCulture, out top);
                        bool.TryParse(cfgEl.Element("IsMaximized")?.Value ?? "false", out isMax);
                        var itemsList = new List<ShortcutItem>();
                        var itemsEl = cfgEl.Element("Items");
                        if (itemsEl != null)
                        {
                            foreach (var s in itemsEl.Elements("Shortcut"))
                            {
                                var n = s.Element("Name")?.Value ?? string.Empty;
                                var p = s.Element("Path")?.Value ?? string.Empty;
                                itemsList.Add(new ShortcutItem { Name = n, Path = p, Icon = GetFileIcon(p) });
                            }
                        }
                        dict[key] = new GroupConfig { Name = name, Items = itemsList, Width = w, Height = h, Left = left, Top = top, IsMaximized = isMax };
                    }
                }
                _config.Groups = dict;
                AppendLog($"LoadConfig: file={Path.GetFullPath(_configPath)} Groups={_config.Groups.Count} Keys=[{string.Join(", ", _config.Groups.Keys)}]");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex.Message);
                AppendLog($"LoadConfig ERROR: {ex.Message}");
            }
        }

        private void ApplySystemTheme()
        {
            try
            {
                bool isLight = true;
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize"))
                    {
                        if (key != null)
                        {
                            var v = key.GetValue("AppsUseLightTheme");
                            if (v is int iv) isLight = iv != 0;
                            else if (v is string sv && int.TryParse(sv, out var pv)) isLight = pv != 0;
                        }
                    }
                }
                catch (Exception ex) { AppendLog($"ApplySystemTheme: registry read error: {ex.Message}"); }

                if (isLight)
                {
                    // update resource brushes for light theme so controls using DynamicResource update automatically
                    this.Resources["PrimaryForeground"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#333333"));
                    this.Resources["SecondaryForeground"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#666666"));
                    this.Resources["BorderBrushColor"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#CCCCCC"));
                    this.Resources["WindowBackgroundColor"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F9F9F9"));
                    // also set window background for compatibility
                    this.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F3F3F3"));
                    if (RootBorder != null) RootBorder.Background = (Brush)this.Resources["WindowBackgroundColor"];
                    if (TitleText != null) TitleText.Foreground = (Brush)this.Resources["SecondaryForeground"];
                }
                else
                {
                    // dark theme - set contrasting colors for readability
                    this.Resources["PrimaryForeground"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E6E6E6"));
                    this.Resources["SecondaryForeground"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#BBBBBB"));
                    this.Resources["BorderBrushColor"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#3C3C3C"));
                    this.Resources["WindowBackgroundColor"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#2D2D30"));
                    this.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1E1E1E"));
                    if (RootBorder != null) RootBorder.Background = (Brush)this.Resources["WindowBackgroundColor"];
                    if (TitleText != null) TitleText.Foreground = (Brush)this.Resources["PrimaryForeground"];
                }
                AppendLog($"ApplySystemTheme: isLight={isLight}");
            }
            catch (Exception ex) { AppendLog($"ApplySystemTheme ERROR: {ex.Message}"); }
        }

        private void SystemEvents_UserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            try { this.Dispatcher.BeginInvoke((Action)(() => ApplySystemTheme()), DispatcherPriority.Background); }
            catch { }
        }
    }
}
