using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LaunchBoxBoxSyncPlugin
{
    public static class MenuBuilder
    {
        private static readonly Brush SubmenuBackgroundBrush = CreateSubmenuBackgroundBrush();
        private static System.Windows.Threading.DispatcherTimer? timer;
        private static int attempts;
        private static bool isToolsHooked;

        private static Brush CreateSubmenuBackgroundBrush()
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#2D2D2D"));
            brush.Freeze();
            return brush;
        }

        public static void Initialize()
        {
            if (isToolsHooked) return;

            timer?.Stop();
            timer = null;

            attempts = 0;
            timer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            timer.Tick += (s, e) =>
            {
                attempts++;
                if (HookToolsMenu() || attempts > 30)
                {
                    timer?.Stop();
                    timer = null;
                }
            };
            timer.Start();
        }

        public static bool HookToolsMenu()
        {
            if (isToolsHooked) return true;

            var mainWindow = Application.Current?.MainWindow;
            if (mainWindow == null) return false;

            var toolsMenu = FindToolsMenu(mainWindow) ?? FindToolsMenuLogical(mainWindow);
            if (toolsMenu == null) return false;

            toolsMenu.SubmenuOpened += ToolsMenu_SubmenuOpened;
            isToolsHooked = true;
            return true;
        }

        private static void ToolsMenu_SubmenuOpened(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem toolsMenu)
            {
                Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    PopulateSubmenus(toolsMenu);
                }, System.Windows.Threading.DispatcherPriority.Input);
            }
        }

        public static bool SetupSubmenus()
        {
            var mainWindow = Application.Current?.MainWindow;
            if (mainWindow == null) return false;

            var toolsMenu = FindToolsMenu(mainWindow) ?? FindToolsMenuLogical(mainWindow);
            if (toolsMenu == null) return false;

            PopulateSubmenus(toolsMenu);
            return true;
        }

        private static void PopulateSubmenus(MenuItem toolsMenu)
        {
            MenuItem? pluginMenuItem = null;

            foreach (var item in toolsMenu.Items)
            {
                if (item is MenuItem mi && IsHeaderMatch(mi.Header, "BoxSync Plugin"))
                {
                    pluginMenuItem = mi;
                    break;
                }

                if (toolsMenu.ItemContainerGenerator.ContainerFromItem(item) is MenuItem container &&
                    IsHeaderMatch(container.Header, "BoxSync Plugin"))
                {
                    pluginMenuItem = container;
                    break;
                }
            }

            if (pluginMenuItem == null)
            {
                return;
            }

            try
            {
                pluginMenuItem.Items.Clear();

                var openItem = new MenuItem
                {
                    Header = "Open BoxSync...",
                    Background = SubmenuBackgroundBrush,
                    Foreground = Brushes.White,
                    FontWeight = FontWeights.SemiBold
                };
                openItem.Click += (s, e) => BoxSyncPlugin.OpenSyncWindow();
                pluginMenuItem.Items.Add(openItem);

                var sources = ConfigManager.LoadSources();
                if (sources.Count > 0)
                {
                    pluginMenuItem.Items.Add(new Separator());

                    foreach (var source in sources)
                    {
                        var sourceItem = new MenuItem
                        {
                            Header = $"Sync {source.ManifestName} Games",
                            Background = SubmenuBackgroundBrush,
                            Foreground = Brushes.White
                        };
                        var capturedSource = source;
                        sourceItem.Click += (s, e) =>
                        {
                            var progressWindow = new ProgressWindow($"Syncing {capturedSource.ManifestName} Games...", async (progress, token) =>
                            {
                                await Task.Run(() => SyncEngine.SyncSource(capturedSource, true, true, progress, token), token);
                            });

                            if (Application.Current != null && Application.Current.MainWindow != null)
                            {
                                progressWindow.Owner = Application.Current.MainWindow;
                            }

                            if (progressWindow.ShowDialog() == true)
                            {
                                MessageBox.Show($"Successfully synced source '{capturedSource.ManifestName}'!", "Sync Complete", MessageBoxButton.OK, MessageBoxImage.Information);
                            }
                            else if (progressWindow.Error != null)
                            {
                                MessageBox.Show($"Sync failed: {progressWindow.Error.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                            }
                        };
                        pluginMenuItem.Items.Add(sourceItem);
                    }

                    pluginMenuItem.Items.Add(new Separator());

                    var syncAllItem = new MenuItem
                    {
                        Header = "Sync ALL Manifests",
                        Background = SubmenuBackgroundBrush,
                        Foreground = Brushes.White,
                        FontWeight = FontWeights.Bold
                    };
                    syncAllItem.Click += (s, e) =>
                    {
                        var progressWindow = new ProgressWindow("Syncing ALL Manifests...", async (progress, token) =>
                        {
                            await Task.Run(() => SyncEngine.SyncAll(sources, progress, token), token);
                        });

                        if (Application.Current != null && Application.Current.MainWindow != null)
                        {
                            progressWindow.Owner = Application.Current.MainWindow;
                        }

                        if (progressWindow.ShowDialog() == true)
                        {
                            MessageBox.Show("Successfully synced all manifest sources!", "Sync Complete", MessageBoxButton.OK, MessageBoxImage.Information);
                        }
                        else if (progressWindow.Error != null)
                        {
                            MessageBox.Show($"Sync failed: {progressWindow.Error.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                        }
                    };
                    pluginMenuItem.Items.Add(syncAllItem);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error building submenus: {ex.Message}");
            }
        }

        private static MenuItem? FindToolsMenu(DependencyObject parent)
        {
            if (parent == null) return null;

            int childCount = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < childCount; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is MenuItem menuItem && IsHeaderMatch(menuItem.Header, "Tools"))
                {
                    return menuItem;
                }

                var found = FindToolsMenu(child);
                if (found != null) return found;
            }

            return null;
        }

        private static MenuItem? FindToolsMenuLogical(DependencyObject parent)
        {
            if (parent == null) return null;

            foreach (var child in LogicalTreeHelper.GetChildren(parent))
            {
                if (child is DependencyObject depObj)
                {
                    if (depObj is MenuItem menuItem && IsHeaderMatch(menuItem.Header, "Tools"))
                    {
                        return menuItem;
                    }

                    var found = FindToolsMenuLogical(depObj);
                    if (found != null) return found;
                }
            }

            return null;
        }

        private static bool IsHeaderMatch(object? header, string targetText)
        {
            if (header == null) return false;

            string headerStr = header is TextBlock tb
                ? tb.Text
                : header.ToString() ?? "";

            headerStr = headerStr.Replace("_", "");
            return string.Equals(headerStr.Trim(), targetText.Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }
}
