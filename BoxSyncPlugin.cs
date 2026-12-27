using System;
using System.Drawing;
using System.Windows;
using Unbroken.LaunchBox.Plugins;

namespace LaunchBoxBoxSyncPlugin
{
    public class BoxSyncPlugin : ISystemMenuItemPlugin
    {
        public string Caption => "BoxSync Plugin";

        public Image IconImage => IconHelper.GetPluginIcon()!;

        public bool ShowInLaunchBox => true;

        public bool ShowInBigBox => false;

        public bool AllowInBigBoxWhenLocked => false;

        public void OnSelected()
        {
            OpenSyncWindow();
        }

        public static void OpenSyncWindow()
        {
            try
            {
                MenuBuilder.SetupSubmenus();

                var window = new SyncWindow();
                if (Application.Current != null && Application.Current.MainWindow != null)
                {
                    window.Owner = Application.Current.MainWindow;
                }
                window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                window.ShowDialog();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to open BoxSync window: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    public class SystemEventsPlugin : ISystemEventsPlugin
    {
        public void OnEventRaised(string eventType)
        {
            if (eventType == "PluginInitialized" ||
                eventType == "LaunchBoxStartupCompleted")
            {
                ConfigManager.EnsureConfigExists();
                LauncherBridgeServer.StartShared();

                if (Application.Current != null)
                {
                    Application.Current.Dispatcher.InvokeAsync(() =>
                    {
                        MenuBuilder.Initialize();
                    });
                }
            }
            else if (eventType == "LaunchBoxShutdownBeginning" ||
                     eventType == "BigBoxShutdownBeginning")
            {
                LauncherBridgeServer.StopShared();
            }
        }
    }
}
