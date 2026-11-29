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
using System.Windows.Threading;

namespace LiveDash
{
    public partial class MainWindow : Window
    {
        private const string WEB_APP_URL = "https://script.google.com/macros/s/AKfycbxKUgdzIEiguWBc9v5CIfO6O3eHNWwtw2tihATJi4NGa-7GZ92Z3jEmwT3d_FXMbRbt/exec";
        private const double COMPACT_HEIGHT = 72;
        private const double EXPANDED_HEIGHT = 430;

        private static readonly HttpClient _http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(10)
        };

        private readonly DispatcherTimer _refreshTimer = new DispatcherTimer();
        private readonly DispatcherTimer _collapseTimer = new DispatcherTimer();
        private readonly string _configPath;
        private string _selectedAgent = "";
        private bool _pinnedOpen = false;

        public MainWindow()
        {
            InitializeComponent();

            string appDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LiveDash");
            Directory.CreateDirectory(appDir);
            _configPath = Path.Combine(appDir, "selected_agent.txt");

            SetExpanded(false);

            _refreshTimer.Interval = TimeSpan.FromSeconds(30);
            _refreshTimer.Tick += async (s, e) => await RefreshStatsAsync();

            _collapseTimer.Interval = TimeSpan.FromMilliseconds(350);
            _collapseTimer.Tick += (s, e) =>
            {
                _collapseTimer.Stop();
                if (!_pinnedOpen && !IsMouseOver && !AgentComboBox.IsDropDownOpen)
                {
                    SetExpanded(false);
                }
            };

            _ = LoadAgentListAsync();
            _refreshTimer.Start();
        }

        private void PositionBottomRight()
        {
            var workArea = SystemParameters.WorkArea;
            double w = Width > 0 ? Width : 320;
            double h = Height > 0 ? Height : COMPACT_HEIGHT;
            Left = Math.Max(workArea.Left + 8, workArea.Right - w - 12);
            Top = Math.Max(workArea.Top + 8, workArea.Bottom - h - 8);
        }

        private void SetExpanded(bool expand)
        {
            Height = expand ? EXPANDED_HEIGHT : COMPACT_HEIGHT;
            FullStatsPanel.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
            PositionBottomRight();
        }

        private void Window_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
        {
            _collapseTimer.Stop();
            SetExpanded(true);
        }

        private void Window_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (!_pinnedOpen && !AgentComboBox.IsDropDownOpen)
            {
                _collapseTimer.Stop();
                _collapseTimer.Start();
            }
        }

        private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _pinnedOpen = !_pinnedOpen;
            SetExpanded(_pinnedOpen || IsMouseOver);
        }

        private async Task LoadAgentListAsync()
        {
            try
            {
                LastUpdatedText.Text = "Loading agents...";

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

                    LastUpdatedText.Text = "Hover or click to choose agent";
                }
                else
                {
                    LastUpdatedText.Text = "Failed to load agent list";
                }
            }
            catch
            {
                LastUpdatedText.Text = "Connection error";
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
                    BarOrders.Text = stats.Summary.TotalOrders;
                    BarRank.Text = $"Rank: {stats.Rank}";
                    BarValue.Text = stats.Summary.OrderValue;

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
            _collapseTimer.Stop();
            _refreshTimer.Stop();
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
