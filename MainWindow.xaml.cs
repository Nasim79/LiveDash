using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using System.Windows.Threading;

namespace LiveDash
{
    public partial class MainWindow : Window
    {
        private const string WEB_APP_URL = "https://script.google.com/macros/s/AKfycbxKUgdzIEiguWBc9v5CIfO6O3eHNWwtw2tihATJi4NGa-7GZ92Z3jEmwT3d_FXMbRbt/exec";

        private static readonly HttpClient _http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(10)
        };

        private readonly DispatcherTimer _refreshTimer = new DispatcherTimer();
        private readonly DispatcherTimer _closeTimer = new DispatcherTimer();
        private readonly NotifyIcon _trayIcon = new NotifyIcon();
        private readonly string _configPath;
        private readonly DateTime _createdAt = DateTime.UtcNow;
        private string _selectedAgent = "";
        private bool _isExiting = false;

        public MainWindow()
        {
            try
            {
                InitializeComponent();

                string appDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "LiveDash");
                Directory.CreateDirectory(appDir);
                _configPath = Path.Combine(appDir, "selected_agent.txt");

                var trayMenu = new ContextMenuStrip();
                trayMenu.Items.Add("Show / Hide Stats", null, (s, e) => ToggleStatsWindow());
                trayMenu.Items.Add("Quit", null, (s, e) => QuitApp());

                _trayIcon.Icon = SystemIcons.Information;
                _trayIcon.Text = "LiveDash - Starting...";
                _trayIcon.ContextMenuStrip = trayMenu;
                _trayIcon.Visible = true;
                _trayIcon.MouseClick += TrayIcon_MouseClick;
                _trayIcon.MouseMove += TrayIcon_MouseMove;

                _refreshTimer.Interval = TimeSpan.FromSeconds(30);
                _refreshTimer.Tick += async (s, e) => await RefreshStatsAsync();

                _closeTimer.Interval = TimeSpan.FromMilliseconds(400);
                _closeTimer.Tick += (s, e) =>
                {
                    _closeTimer.Stop();
                    if (!IsMouseOver && !AgentComboBox.IsDropDownOpen && !_isExiting)
                    {
                        Hide();
                    }
                };

                _ = LoadAgentListAsync();
                _refreshTimer.Start();
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"Startup error: {ex.Message}", "LiveDash");
            }
        }

        private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            if (!_isExiting)
            {
                e.Cancel = true;
                Hide();
            }
            else
            {
                _closeTimer.Stop();
                _refreshTimer.Stop();
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
            }
        }

        private void Window_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
        {
            _closeTimer.Stop();
            _closeTimer.Start();
        }

        private void TrayIcon_MouseClick(object? sender, System.Windows.Forms.MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                ToggleStatsWindow();
            }
        }

        private void TrayIcon_MouseMove(object? sender, System.Windows.Forms.MouseEventArgs e)
        {
            if ((DateTime.UtcNow - _createdAt).TotalSeconds < 2)
            {
                return;
            }

            _closeTimer.Stop();
            if (!IsVisible)
            {
                ShowStatsWindow();
            }
        }

        private void ToggleStatsWindow()
        {
            if (IsVisible)
            {
                Hide();
            }
            else
            {
                ShowStatsWindow();
            }
        }

        private void ShowStatsWindow()
        {
            var workArea = SystemParameters.WorkArea;
            Left = Math.Max(workArea.Left + 10, workArea.Right - Width - 16);
            Top = Math.Max(workArea.Top + 10, workArea.Bottom - 430);
            Show();
            Activate();
        }

        private async Task LoadAgentListAsync()
        {
            try
            {
                LastUpdatedText.Text = "Loading agents...";
                _trayIcon.Text = "LiveDash - Loading agents...";

                var payload = JsonSerializer.Serialize(new { action = "getAgentList" });
                var response = await PostToAppsScriptAsync(payload);
                var data = JsonSerializer.Deserialize<AgentListResponse>(response);

                if (data != null && data.Success && data.Agents != null)
                {
                    AgentComboBox.ItemsSource = data.Agents;

                    if (File.Exists(_configPath))
                    {
                        string saved = File.ReadAllText(_configPath).Trim();
                        if (data.Agents.Contains(saved))
                        {
                            AgentComboBox.SelectedItem = saved;
                            return;
                        }
                    }

                    LastUpdatedText.Text = "Hover or click tray icon";
                    _trayIcon.Text = "LiveDash - Select agent";
                }
                else
                {
                    LastUpdatedText.Text = "Failed to load agent list";
                    _trayIcon.Text = "LiveDash - List error";
                }
            }
            catch
            {
                LastUpdatedText.Text = "Connection error";
                _trayIcon.Text = "LiveDash - Connection error";
            }
        }

        private async void AgentComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (AgentComboBox.SelectedItem is string agent && !string.IsNullOrWhiteSpace(agent))
            {
                _selectedAgent = agent;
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
                    string shortSummary =
                        $"LiveDash | Rank: {stats.Rank} | Orders: {stats.Summary.TotalOrders} | Conv: {stats.Summary.Conversion}";

                    _trayIcon.Text = shortSummary.Length > 125
                        ? shortSummary.Substring(0, 125)
                        : shortSummary;

                    PopupAgentName.Text = stats.Agent;
                    PopupRank.Text = $"Rank: {stats.Rank}";
                    StatOrders.Text = stats.Summary.TotalOrders;
                    StatValue.Text = stats.Summary.OrderValue;
                    StatQuery.Text = stats.Summary.Query;
                    StatConversion.Text = stats.Summary.Conversion;
                    StatProjected.Text = stats.Summary.ProjectedOrders;

                    HourlyList.ItemsSource = stats.Hourly?
                        .Where(h => !string.IsNullOrWhiteSpace(h.Orders) && h.Orders != "0")
                        .ToList();

                    LastUpdatedText.Text = $"Updated: {DateTime.Now:hh:mm:ss tt}";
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
            QuitApp();
        }

        private void QuitApp()
        {
            _isExiting = true;
            _closeTimer.Stop();
            _refreshTimer.Stop();
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            System.Windows.Application.Current.Shutdown();
        }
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
