using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LaunchBoxBoxSyncPlugin
{
    public partial class SyncWindow : Unbroken.LaunchBox.Windows.Desktop.DialogTheming.Controls.ThemedWindow
    {
        private BoxSyncConfig _config = new BoxSyncConfig();
        private List<SourceConfig> _sources = new List<SourceConfig>();
        private bool _isLoading;
        private bool _hasSelectedInitialTab;

        public SyncWindow()
        {
            InitializeComponent();
            DataContext = this;
            LoadIcons();
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                await LoadDataAsync();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to load BoxSync window: {ex.Message}", "BoxSync Plugin", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async Task LoadDataAsync()
        {
            if (_isLoading) return;
            _isLoading = true;
            BtnRefresh.IsEnabled = false;

            try
            {
                var (loadedConfig, loadedSources) = await Task.Run(() =>
                {
                    var cfg = ConfigManager.LoadConfig();
                    var src = cfg.GetSourceList();
                    ConfigManager.ValidateManifests(src);
                    return (cfg, src);
                });

                _config = loadedConfig;
                _sources = loadedSources;
                LstSources.ItemsSource = _sources;
                TxtNoManifests.Visibility = _sources.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                BtnSyncAll.IsEnabled = _sources.Count > 0;

                if (!_hasSelectedInitialTab)
                {
                    _hasSelectedInitialTab = true;
                    if (_sources.Count == 0 && _config.Bridge.Enabled)
                    {
                        MainTabs.SelectedItem = TabBridge;
                    }
                }

                UpdateBridgeStatusDisplay();

                if (_config.Bridge.Companions.Count > 0)
                {
                    var statuses = await CompanionHealthChecker.CheckAllAsync(_config.Bridge.Companions);
                    LstCompanions.ItemsSource = statuses;
                    bool hasAny = statuses.Count > 0;
                    LstCompanions.Visibility = hasAny ? Visibility.Visible : Visibility.Collapsed;
                    TxtNoCompanions.Visibility = hasAny ? Visibility.Collapsed : Visibility.Visible;
                }
                else
                {
                    LstCompanions.ItemsSource = null;
                    LstCompanions.Visibility = Visibility.Collapsed;
                    TxtNoCompanions.Visibility = Visibility.Visible;
                }
            }
            finally
            {
                BtnRefresh.IsEnabled = true;
                _isLoading = false;
            }
        }

        private void UpdateBridgeStatusDisplay()
        {
            var endpoint = _config.Bridge.GetBridgeBaseUrl().TrimEnd('/');

            if (!_config.Bridge.Enabled)
            {
                ElBridgeDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#7A7A7A"));
                TxtBridgeStatus.Text = "Bridge: Disabled";
                TxtBridgeSubstatus.Visibility = Visibility.Collapsed;
                return;
            }

            if (LauncherBridgeServer.IsSharedRunning)
            {
                var prefix = (LauncherBridgeServer.SharedListeningPrefix ?? _config.Bridge.GetBridgeBaseUrl()).TrimEnd('/');
                ElBridgeDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#00A352"));
                TxtBridgeStatus.Text = $"Bridge: Listening ({prefix})";

                var (lastClient, lastAt) = LauncherBridgeServer.SharedLastPush;
                if (lastAt.HasValue)
                {
                    TxtBridgeSubstatus.Text = $"Last push: {lastClient ?? "External"} at {lastAt.Value.ToLocalTime():t}";
                    TxtBridgeSubstatus.Visibility = Visibility.Visible;
                }
                else
                {
                    TxtBridgeSubstatus.Visibility = Visibility.Collapsed;
                }
            }
            else
            {
                ElBridgeDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FF3B30"));
                TxtBridgeStatus.Text = $"Bridge: Not Running ({endpoint})";
                var err = LauncherBridgeServer.SharedLastStartError;
                if (!string.IsNullOrWhiteSpace(err))
                {
                    TxtBridgeSubstatus.Text = err;
                    TxtBridgeSubstatus.Visibility = Visibility.Visible;
                }
                else
                {
                    TxtBridgeSubstatus.Visibility = Visibility.Collapsed;
                }
            }
        }

        private void LoadIcons()
        {
            var img = IconHelper.GetBitmapIcon();
            if (img != null)
            {
                this.Icon = img;
                ImgBtnRefresh.Source = img;
            }
        }

        internal static (bool syncGames, bool syncMedia, string optionText) ResolveSyncOptions(int selectedSyncIndex)
        {
            bool syncGames = selectedSyncIndex == 0 || selectedSyncIndex == 2;
            bool syncMedia = selectedSyncIndex == 1 || selectedSyncIndex == 2;
            string optionText = selectedSyncIndex switch
            {
                0 => "data",
                1 => "media",
                _ => "data and media"
            };
            return (syncGames, syncMedia, optionText);
        }

        private void BtnOpenCompanion_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is CompanionStatus status && !string.IsNullOrWhiteSpace(status.Url))
            {
                try
                {
                    Process.Start(new ProcessStartInfo(status.Url) { UseShellExecute = true });
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Failed to open {status.Name}: {ex.Message}", "BoxSync Plugin", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void BtnRowSync_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is SourceConfig source)
            {
                var (syncGames, syncMedia, optionText) = ResolveSyncOptions(source.SelectedSyncIndex);
                RunManifestSyncDialog(
                    $"Syncing {source.ManifestName}...",
                    $"Successfully synced game {optionText} for '{source.ManifestName}'",
                    (progress, token) => SyncEngine.SyncSource(source, syncGames, syncMedia, progress, token));
            }
        }

        private void BtnSyncAll_Click(object sender, RoutedEventArgs e)
        {
            if (_sources.Count == 0)
            {
                MessageBox.Show("No local manifest sources are configured.", "BoxSync Plugin", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var (syncGames, syncMedia, optionText) = ResolveSyncOptions(CmbBulkSyncScope.SelectedIndex);
            RunManifestSyncDialog(
                "Syncing All Manifest Sources...",
                $"Successfully synced game {optionText} across all {_sources.Count} sources.",
                (progress, token) => SyncEngine.SyncAll(_sources, syncGames, syncMedia, progress, token));
        }

        private void RunManifestSyncDialog(
            string title,
            string successMessage,
            Action<IProgress<string>, CancellationToken> work)
        {
            var progressWindow = new ProgressWindow(title, async (progress, token) =>
            {
                await Task.Run(() => work(progress, token), token);
            });

            progressWindow.Owner = this;

            if (progressWindow.ShowDialog() == true)
            {
                MessageBox.Show(successMessage, "Sync Complete", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else if (progressWindow.Error != null)
            {
                MessageBox.Show($"Sync failed: {progressWindow.Error.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            else
            {
                MessageBox.Show("Sync was cancelled.", "Cancelled", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            this.Close();
        }

        private async void BtnRefresh_Click(object sender, RoutedEventArgs e)
        {
            await LoadDataAsync();
        }
    }
}
