using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;

namespace LiveDash
{
    public partial class MainWindow : Window
    {
        private const string WEB_APP_URL = "https://script.google.com/macros/s/AKfycbxKUgdzIEiguWBc9v5CIfO6O3eHNWwtw2tihATJi4NGa-7GZ92Z3jEmwT3d_FXMbRbt/exec";
        private const string RUN_KEY_PATH = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string APP_RUN_NAME = "LiveDash";
        private const double COMPACT_HEIGHT = 72;
        private const double EXPANDED_HEIGHT = 435;

        private static readonly HttpClient _http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(10)
        };

        private readonly DispatcherTimer _refreshTimer = new DispatcherTimer();
        private readonly DispatcherTimer _collapseTimer = new DispatcherTimer();
        private readonly string _configPath;
        private readonly string _settingsPath;

        private string _selectedAgent = "";
        private string _lastOrdersValue = "";
        private string _currentRank = "";
        private bool _pinnedOpen = false;
        private bool _isExpanded = false;
        private bool _hasInitialPosition = false;
        private bool _isInitializingUi = true;
        private System.Windows.Point _pressPoint;
        private bool _isDraggingCandidate = false;

        private AppSettings _settings = new AppSettings();
        private Storyboard? _glowStoryboard;

        public MainWindow()
        {
            InitializeComponent();

            string appDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LiveDash");
            Directory.CreateDirectory(appDir);
            _configPath = Path.Combine(appDir, "selected_agent.txt");
            _settingsPath = Path.Combine(appDir, "settings.json");

            EnsureAutostartEnabled();
            LoadSettings();

            _isInitializingUi = false;
            ApplyTheme(_settings.Theme);
            UpdateTop3Glow();

            SetExpanded(false);

            _refreshTimer.Interval = TimeSpan.FromSeconds(10);
            _refreshTimer.Tick += async (s, e) => await TickSyncAsync();

            _collapseTimer.Interval = TimeSpan.FromMilliseconds(350);
            _collapseTimer.Tick += (s, e) =>
            {
                _collapseTimer.Stop();
                if (!_pinnedOpen && !IsMouseOver && !AgentComboBox.IsDropDownOpen && !ThemeComboBox.IsDropDownOpen && !AnimationComboBox.IsDropDownOpen)
                {
                    SetExpanded(false);
                }
            };

            _ = TickSyncAsync();
            _refreshTimer.Start();
        }

        private void EnsureAutostartEnabled()
        {
            try
            {
                string? exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath)) return;

                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RUN_KEY_PATH, writable: true);
                if (key != null)
                {
                    string expected = $"\"{exePath}\"";
                    string? current = key.GetValue(APP_RUN_NAME) as string;
                    if (!string.Equals(current, expected, StringComparison.OrdinalIgnoreCase))
                    {
                        key.SetValue(APP_RUN_NAME, expected);
                    }
                }
            }
            catch
            {
            }
        }

        private void LoadSettings()
        {
            try
            {
                if (File.Exists(_settingsPath))
                {
                    string json = File.ReadAllText(_settingsPath);
                    var loaded = JsonSerializer.Deserialize<AppSettings>(json);
                    if (loaded != null) _settings = loaded;
                }
            }
            catch
            {
                _settings = new AppSettings();
            }

            SelectComboByText(ThemeComboBox, _settings.Theme, 0);
            SelectComboByText(AnimationComboBox, _settings.Animation, 1);
        }

        private void SaveSettings()
        {
            try
            {
                string json = JsonSerializer.Serialize(_settings, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(_settingsPath, json);
            }
            catch
            {
            }
        }

        private static void SelectComboByText(System.Windows.Controls.ComboBox combo, string value, int fallbackIndex)
        {
            for (int i = 0; i < combo.Items.Count; i++)
            {
                if (combo.Items[i] is ComboBoxItem item &&
                    string.Equals(item.Content?.ToString(), value, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedIndex = i;
                    return;
                }
            }
            combo.SelectedIndex = fallbackIndex;
        }

        private void SetExpanded(bool expand)
        {
            var workArea = SystemParameters.WorkArea;
            double targetHeight = expand ? EXPANDED_HEIGHT : COMPACT_HEIGHT;

            if (!_hasInitialPosition)
            {
                double w = ActualWidth > 0 ? ActualWidth : Width;
                Left = Math.Max(workArea.Left + 8, workArea.Right - w - 12);
                Top = Math.Max(workArea.Top + 8, workArea.Bottom - targetHeight - 8);
                Height = targetHeight;
                _hasInitialPosition = true;
            }
            else if (_isExpanded != expand)
            {
                // Anchor bottom edge so it ALWAYS expands upward
                double currentHeight = ActualHeight > 0 ? ActualHeight : Height;
                double anchorBottom = Top + currentHeight;
                double newTop = anchorBottom - targetHeight;

                if (newTop < workArea.Top + 4)
                {
                    newTop = workArea.Top + 4;
                }

                Top = newTop;
                Height = targetHeight;
            }

            _isExpanded = expand;
            FullStatsPanel.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Window_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
        {
            _collapseTimer.Stop();
            SetExpanded(true);
        }

        private void Window_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (!_pinnedOpen && !IsMouseOver && !AgentComboBox.IsDropDownOpen && !ThemeComboBox.IsDropDownOpen && !AnimationComboBox.IsDropDownOpen)
            {
                _collapseTimer.Stop();
                _collapseTimer.Start();
            }
        }

        private void CompactBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _pressPoint = e.GetPosition(this);
            _isDraggingCandidate = true;
        }

        protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_isDraggingCandidate && e.LeftButton == MouseButtonState.Pressed)
            {
                System.Windows.Point current = e.GetPosition(this);
                if (Math.Abs(current.X - _pressPoint.X) > 4 || Math.Abs(current.Y - _pressPoint.Y) > 4)
                {
                    _isDraggingCandidate = false;
                    try
                    {
                        DragMove();
                    }
                    catch
                    {
                    }
                }
            }
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (_isDraggingCandidate)
            {
                _isDraggingCandidate = false;
                _pinnedOpen = !_pinnedOpen;
                SetExpanded(_pinnedOpen || IsMouseOver);
            }
        }

        private void SettingsToggleBtn_Click(object sender, RoutedEventArgs e)
        {
            bool openingSettings = SettingsPanel.Visibility != Visibility.Visible;
            SettingsPanel.Visibility = openingSettings ? Visibility.Visible : Visibility.Collapsed;
            StatsContentPanel.Visibility = openingSettings ? Visibility.Collapsed : Visibility.Visible;
        }

        private void ThemeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializingUi) return;
            if (ThemeComboBox.SelectedItem is ComboBoxItem item && item.Content != null)
            {
                _settings.Theme = item.Content.ToString()!;
                SaveSettings();
                ApplyTheme(_settings.Theme);
            }
        }

        private void AnimationComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializingUi) return;
            if (AnimationComboBox.SelectedItem is ComboBoxItem item && item.Content != null)
            {
                _settings.Animation = item.Content.ToString()!;
                SaveSettings();
                _ = TriggerUpdateAnimationAsync();
            }
        }

        private void ApplyTheme(string themeName)
        {
            string bg = "#181825";
            string subBg = "#11111B";
            string badgeBg = "#24273A";
            string border = "#313244";
            string muted = "#A6ADC8";
            string accent1 = "#89B4FA";
            string accent2 = "#A6E3A1";
            string textMain = "#FFFFFF";

            switch (themeName)
            {
                case "Cyberpunk 2077":
                    bg = "#0D0221";
                    subBg = "#070112";
                    badgeBg = "#240046";
                    border = "#FF007F";
                    muted = "#00F5D4";
                    accent1 = "#FCE803";
                    accent2 = "#FF007F";
                    textMain = "#00F5D4";
                    break;

                case "Emerald Matrix":
                    bg = "#07140C";
                    subBg = "#030A06";
                    badgeBg = "#0D2B18";
                    border = "#00FF66";
                    muted = "#6EE7B7";
                    accent1 = "#00FF66";
                    accent2 = "#A7F3D0";
                    textMain = "#ECFDF5";
                    break;

                case "Royal Crimson":
                    bg = "#1A090D";
                    subBg = "#0F0407";
                    badgeBg = "#33111A";
                    border = "#F43F5E";
                    muted = "#FDA4AF";
                    accent1 = "#FB7185";
                    accent2 = "#FBBF24";
                    textMain = "#FFF1F2";
                    break;

                case "Arctic Frost":
                    bg = "#0F172A";
                    subBg = "#090E1A";
                    badgeBg = "#1E293B";
                    border = "#38BDF8";
                    muted = "#94A3B8";
                    accent1 = "#38BDF8";
                    accent2 = "#7DD3FC";
                    textMain = "#F8FAFC";
                    break;
            }

            var bgBrush = BrushFromHex(bg);
            var subBrush = BrushFromHex(subBg);
            var badgeBrush = BrushFromHex(badgeBg);
            var borderBrush = BrushFromHex(border);
            var mutedBrush = BrushFromHex(muted);
            var acc1Brush = BrushFromHex(accent1);
            var acc2Brush = BrushFromHex(accent2);
            var mainBrush = BrushFromHex(textMain);

            Background = bgBrush;
            RootGrid.Background = bgBrush;
            MainCardBorder.Background = bgBrush;
            MainCardBorder.BorderBrush = borderBrush;
            RankBadgeBorder.Background = badgeBrush;
            HourlyBoxBorder.Background = subBrush;
            SettingsPanel.Background = subBrush;
            SettingsPanel.BorderBrush = borderBrush;
            AboutBox.Background = bgBrush;
            Sep1.Background = borderBrush;
            Sep2.Background = borderBrush;

            LblOrdersHeader.Foreground = mutedBrush;
            LblValueHeader.Foreground = mutedBrush;
            LblSelectAgent.Foreground = mutedBrush;
            LblStatOrders.Foreground = mutedBrush;
            LblStatValue.Foreground = mutedBrush;
            LblStatQuery.Foreground = mutedBrush;
            LblStatConv.Foreground = mutedBrush;
            LblStatProj.Foreground = mutedBrush;
            LblHourly.Foreground = mutedBrush;
            LastUpdatedText.Foreground = mutedBrush;

            BarOrders.Foreground = mainBrush;
            StatOrders.Foreground = mainBrush;
            StatValue.Foreground = mainBrush;
            StatQuery.Foreground = mainBrush;

            BarValue.Foreground = acc1Brush;
            PopupAgentName.Foreground = acc1Brush;
            BarRank.Foreground = acc2Brush;
            PopupRank.Foreground = acc2Brush;
        }

        private void UpdateTop3Glow()
        {
            int rankNum = ParseRankNumber(_currentRank);
            if (rankNum < 1 || rankNum > 3)
            {
                GlowBackdropBorder.Visibility = Visibility.Collapsed;
                GlowRingBorder.Visibility = Visibility.Collapsed;
                _glowStoryboard?.Stop();
                return;
            }

            // Chasing purple & blue neon frame palette (high contrast on both dark & white backgrounds)
            System.Windows.Media.Color purpleLead;
            System.Windows.Media.Color blueSweep;
            System.Windows.Media.Color purpleMid;
            System.Windows.Media.Color blueTrail;

            if (rankNum == 1)
            {
                purpleLead = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#A855F7");
                blueSweep = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#2563EB");
                purpleMid = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#D8B4FE");
                blueTrail = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#38BDF8");
            }
            else if (rankNum == 2)
            {
                purpleLead = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#7E22CE");
                blueSweep = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#3B82F6");
                purpleMid = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#C084FC");
                blueTrail = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#60A5FA");
            }
            else
            {
                purpleLead = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#6B21A8");
                blueSweep = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#1D4ED8");
                purpleMid = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#A855F7");
                blueTrail = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#0284C7");
            }

            GlowStop1.Color = purpleLead;
            GlowStop2.Color = blueSweep;
            GlowStop3.Color = purpleMid;
            GlowStop4.Color = blueTrail;

            GlowBackdropBorder.Visibility = Visibility.Visible;
            GlowRingBorder.Visibility = Visibility.Visible;

            if (_glowStoryboard == null)
            {
                var anim = new DoubleAnimation
                {
                    From = 0,
                    To = 360,
                    Duration = TimeSpan.FromSeconds(2.4),
                    RepeatBehavior = RepeatBehavior.Forever
                };
                Storyboard.SetTarget(anim, GlowRotateTransform);
                Storyboard.SetTargetProperty(anim, new PropertyPath(RotateTransform.AngleProperty));

                _glowStoryboard = new Storyboard();
                _glowStoryboard.Children.Add(anim);
            }

            _glowStoryboard.Begin(this, true);
        }

        private static int ParseRankNumber(string rankText)
        {
            if (string.IsNullOrWhiteSpace(rankText)) return 0;
            string digits = new string(rankText.Where(char.IsDigit).ToArray());
            return int.TryParse(digits, out int r) ? r : 0;
        }

        private async Task TriggerUpdateAnimationAsync()
        {
            string mode = _settings.Animation;
            if (string.IsNullOrWhiteSpace(mode) || mode == "No Animation") return;

            var originalBg = MainCardBorder.Background;

            try
            {
                if (mode == "Cyberpunk Glitch")
                {
                    var neonPink = BrushFromHex("#FF007F");
                    var neonCyan = BrushFromHex("#00F5D4");
                    var neonYellow = BrushFromHex("#FCE803");

                    for (int i = 0; i < 6; i++)
                    {
                        CardShakeTransform.X = (i % 2 == 0) ? 4 : -4;
                        MainCardBorder.BorderBrush = (i % 2 == 0) ? neonPink : neonCyan;
                        MainCardBorder.Background = (i % 3 == 0) ? BrushFromHex("#240046") : originalBg;
                        BarOrders.Foreground = neonYellow;
                        await Task.Delay(80);
                    }
                }
                else if (mode == "Neon Pulse")
                {
                    MainCardBorder.BorderBrush = BrushFromHex("#00F5D4");
                    MainCardBorder.Background = BrushFromHex("#132A3A");
                    await Task.Delay(250);
                    MainCardBorder.BorderBrush = BrushFromHex("#89B4FA");
                    await Task.Delay(250);
                }
                else if (mode == "Matrix Surge")
                {
                    MainCardBorder.BorderBrush = BrushFromHex("#00FF66");
                    MainCardBorder.Background = BrushFromHex("#062914");
                    BarOrders.Foreground = BrushFromHex("#00FF66");
                    await Task.Delay(500);
                }
                else if (mode == "Shockwave Flash")
                {
                    MainCardBorder.BorderBrush = BrushFromHex("#FFD700");
                    MainCardBorder.Background = BrushFromHex("#3A2E08");
                    await Task.Delay(500);
                }
            }
            finally
            {
                CardShakeTransform.X = 0;
                CardShakeTransform.Y = 0;
                ApplyTheme(_settings.Theme);
            }
        }

        private static SolidColorBrush BrushFromHex(string hex)
        {
            return (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        }

        private async void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            LastUpdatedText.Text = "Refreshing...";
            await TickSyncAsync();
        }

        private async Task TickSyncAsync()
        {
            await LoadAgentListAsync();
            if (!string.IsNullOrWhiteSpace(_selectedAgent))
            {
                await RefreshStatsAsync();
            }
        }

        private async Task LoadAgentListAsync()
        {
            try
            {
                var payload = JsonSerializer.Serialize(new { action = "getAgentList" });
                var response = await PostToAppsScriptAsync(payload);
                var data = JsonSerializer.Deserialize<AgentListResponse>(response);

                if (data != null && data.Success && data.Agents != null)
                {
                    string previousSelection = !string.IsNullOrWhiteSpace(_selectedAgent)
                        ? _selectedAgent
                        : (File.Exists(_configPath) ? File.ReadAllText(_configPath).Trim() : "");

                    List<string> currentItems = AgentComboBox.ItemsSource is IEnumerable<string> existing
                        ? existing.ToList()
                        : new List<string>();

                    if (!currentItems.SequenceEqual(data.Agents))
                    {
                        AgentComboBox.ItemsSource = data.Agents;
                    }

                    if (!string.IsNullOrWhiteSpace(previousSelection) && data.Agents.Contains(previousSelection))
                    {
                        if (!Equals(AgentComboBox.SelectedItem, previousSelection))
                        {
                            AgentComboBox.SelectedItem = previousSelection;
                        }
                        _selectedAgent = previousSelection;
                    }
                    else if (string.IsNullOrWhiteSpace(_selectedAgent))
                    {
                        LastUpdatedText.Text = "Hover or click to choose agent";
                    }
                }
                else if (string.IsNullOrWhiteSpace(_selectedAgent))
                {
                    LastUpdatedText.Text = "Failed to load agent list";
                }
            }
            catch
            {
                if (string.IsNullOrWhiteSpace(_selectedAgent))
                {
                    LastUpdatedText.Text = "Connection error";
                }
            }
        }

        private async void AgentComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (AgentComboBox.SelectedItem is string agent && !string.IsNullOrWhiteSpace(agent))
            {
                _selectedAgent = agent;
                _lastOrdersValue = "";
                File.WriteAllText(_configPath, _selectedAgent);
                await RefreshStatsAsync();
            }
        }

        private async Task RefreshStatsAsync()
        {
            if (string.IsNullOrWhiteSpace(_selectedAgent)) return;

            try
            {
                var payload = JsonSerializer.Serialize(new
                {
                    action = "getAgentStats",
                    agent = _selectedAgent
                });

                var response = await PostToAppsScriptAsync(payload);
                var stats = JsonSerializer.Deserialize<AgentStatsResponse>(response);

                if (stats != null && stats.Success && stats.Summary != null)
                {
                    string newOrders = stats.Summary.TotalOrders;
                    bool ordersChanged = !string.IsNullOrEmpty(_lastOrdersValue) &&
                                         !string.Equals(_lastOrdersValue, newOrders, StringComparison.OrdinalIgnoreCase);

                    _lastOrdersValue = newOrders;
                    _currentRank = stats.Rank;

                    BarOrders.Text = newOrders;
                    BarRank.Text = $"Rank: {stats.Rank}";
                    BarValue.Text = stats.Summary.OrderValue;

                    PopupAgentName.Text = stats.Agent;
                    PopupRank.Text = $"Rank: {stats.Rank}";
                    StatOrders.Text = newOrders;
                    StatValue.Text = stats.Summary.OrderValue;
                    StatQuery.Text = stats.Summary.Query;
                    StatConversion.Text = stats.Summary.Conversion;
                    StatProjected.Text = stats.Summary.ProjectedOrders;

                    HourlyList.ItemsSource = stats.Hourly?
                        .Where(h => !string.IsNullOrWhiteSpace(h.Orders) && h.Orders != "0")
                        .ToList();

                    LastUpdatedText.Text = $"Updated: {DateTime.Now:hh:mm:ss tt}";

                    UpdateTop3Glow();

                    if (ordersChanged)
                    {
                        await TriggerUpdateAnimationAsync();
                    }
                }
                else
                {
                    LastUpdatedText.Text = stats?.Message ?? "No stats found";
                }
            }
            catch
            {
                LastUpdatedText.Text = "Sync error (retrying...)";
            }
        }

        private async Task<string> PostToAppsScriptAsync(string jsonPayload)
        {
            var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
            var response = await _http.PostAsync(WEB_APP_URL, content);
            return await response.Content.ReadAsStringAsync();
        }

        private void QuitApp_Click(object sender, RoutedEventArgs e)
        {
            _collapseTimer.Stop();
            _refreshTimer.Stop();
            System.Windows.Application.Current.Shutdown();
        }
    }

    public class AppSettings
    {
        public string Theme { get; set; } = "Original (Catppuccin Dark)";
        public string Animation { get; set; } = "Cyberpunk Glitch";
    }

    public class AgentListResponse
    {
        [JsonPropertyName("success")] public bool Success { get; set; }
        [JsonPropertyName("agents")] public List<string>? Agents { get; set; }
    }

    public class AgentStatsResponse
    {
        [JsonPropertyName("success")] public bool Success { get; set; }
        [JsonPropertyName("message")] public string Message { get; set; } = "";
        [JsonPropertyName("agent")] public string Agent { get; set; } = "";
        [JsonPropertyName("rank")] public string Rank { get; set; } = "";
        [JsonPropertyName("summary")] public SummaryMetrics? Summary { get; set; }
        [JsonPropertyName("hourly")] public List<HourlyMetric>? Hourly { get; set; }
    }

    public class SummaryMetrics
    {
        [JsonPropertyName("totalOrders")] public string TotalOrders { get; set; } = "-";
        [JsonPropertyName("orderValue")] public string OrderValue { get; set; } = "-";
        [JsonPropertyName("query")] public string Query { get; set; } = "-";
        [JsonPropertyName("conversion")] public string Conversion { get; set; } = "-";
        [JsonPropertyName("projectedOrders")] public string ProjectedOrders { get; set; } = "-";
    }

    public class HourlyMetric
    {
        [JsonPropertyName("hour")] public string Hour { get; set; } = "";
        [JsonPropertyName("orders")] public string Orders { get; set; } = "";
    }
}
