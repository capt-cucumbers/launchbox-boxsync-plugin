using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace LaunchBoxBoxSyncPlugin
{
    public class SourceConfig : INotifyPropertyChanged
    {
        private string _key = string.Empty;
        private int _selectedSyncIndex = 2;
        private string _manifestName = string.Empty;
        private string _manifestPath = string.Empty;
        private string _sourceName = string.Empty;
        private string _sourceId = string.Empty;
        private string _platformName = string.Empty;
        private string _platformId = string.Empty;
        private bool _isValid;
        private int _gameCount;
        private string _validationError = string.Empty;

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        [JsonIgnore]
        public string Key
        {
            get => _key;
            set { _key = value; OnPropertyChanged(nameof(Key)); }
        }

        [JsonIgnore]
        public int SelectedSyncIndex
        {
            get => _selectedSyncIndex;
            set { _selectedSyncIndex = value; OnPropertyChanged(nameof(SelectedSyncIndex)); }
        }

        [JsonPropertyName("manifest_name")]
        public string ManifestName
        {
            get => _manifestName;
            set { _manifestName = value; OnPropertyChanged(nameof(ManifestName)); }
        }

        [JsonPropertyName("manifest_path")]
        public string ManifestPath
        {
            get => _manifestPath;
            set { _manifestPath = value; OnPropertyChanged(nameof(ManifestPath)); }
        }

        [JsonPropertyName("platform_id")]
        public string PlatformId
        {
            get => _platformId;
            set { _platformId = value; OnPropertyChanged(nameof(PlatformId)); }
        }

        [JsonPropertyName("platform_name")]
        public string PlatformName
        {
            get => _platformName;
            set { _platformName = value; OnPropertyChanged(nameof(PlatformName)); }
        }

        [JsonPropertyName("source_id")]
        public string SourceId
        {
            get => _sourceId;
            set { _sourceId = value; OnPropertyChanged(nameof(SourceId)); }
        }

        [JsonPropertyName("source_name")]
        public string SourceName
        {
            get => _sourceName;
            set { _sourceName = value; OnPropertyChanged(nameof(SourceName)); }
        }

        [JsonIgnore]
        public bool IsValid
        {
            get => _isValid;
            set { _isValid = value; OnPropertyChanged(nameof(IsValid)); }
        }

        [JsonIgnore]
        public int GameCount
        {
            get => _gameCount;
            set { _gameCount = value; OnPropertyChanged(nameof(GameCount)); }
        }

        [JsonIgnore]
        public string ValidationError
        {
            get => _validationError;
            set { _validationError = value; OnPropertyChanged(nameof(ValidationError)); }
        }
    }

    public sealed class CompanionConfig
    {
        public const string DefaultHealthPath = "/health";

        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("url")]
        public string Url { get; set; } = string.Empty;

        [JsonPropertyName("health_path")]
        public string HealthPath { get; set; } = DefaultHealthPath;

        public string GetNormalizedUrl()
        {
            return (Url ?? string.Empty).Trim().TrimEnd('/');
        }

        public string GetHealthUrl()
        {
            var baseUrl = GetNormalizedUrl();
            if (string.IsNullOrEmpty(baseUrl)) return string.Empty;
            var path = string.IsNullOrWhiteSpace(HealthPath) ? DefaultHealthPath : HealthPath.Trim();
            if (!path.StartsWith("/", StringComparison.Ordinal))
            {
                path = "/" + path;
            }
            return baseUrl + path;
        }
    }

    public sealed class CompanionStatus
    {
        public string Name { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
        public bool IsConnected { get; set; }
        public string StatusText => IsConnected ? "Connected" : "Offline";
    }

    public sealed class BridgeConfig
    {
        public const int DefaultBridgePort = 58100;
        public const string DefaultBridgeHost = "127.0.0.1";

        [JsonPropertyName("enabled")]
        public bool Enabled { get; set; } = false;

        [JsonPropertyName("host")]
        public string Host { get; set; } = DefaultBridgeHost;

        [JsonPropertyName("port")]
        public int Port { get; set; } = DefaultBridgePort;

        [JsonPropertyName("token")]
        public string Token { get; set; } = string.Empty;

        [JsonPropertyName("companions")]
        public List<CompanionConfig> Companions { get; set; } = new List<CompanionConfig>();

        public string GetBridgeBaseUrl()
        {
            var host = string.IsNullOrWhiteSpace(Host) ? DefaultBridgeHost : Host.Trim();
            var port = Port > 0 && Port <= 65535 ? Port : DefaultBridgePort;
            return $"http://{host}:{port}/";
        }
    }

    public sealed class BoxSyncConfig
    {
        [JsonPropertyName("bridge")]
        public BridgeConfig Bridge { get; set; } = new BridgeConfig();

        [JsonPropertyName("manifests")]
        public Dictionary<string, SourceConfig> Manifests { get; set; } = new Dictionary<string, SourceConfig>(StringComparer.OrdinalIgnoreCase);

        public List<SourceConfig> GetSourceList()
        {
            var list = new List<SourceConfig>(Manifests.Count);
            foreach (var kvp in Manifests)
            {
                if (kvp.Value == null) continue;
                kvp.Value.Key = kvp.Key;
                list.Add(kvp.Value);
            }
            return list;
        }
    }

    public static class ConfigManager
    {
        private static readonly JsonSerializerOptions ReadOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        };

        private static readonly JsonSerializerOptions WriteOptions = new JsonSerializerOptions
        {
            WriteIndented = true
        };

        private static readonly string PluginDir;
        public static readonly string ConfigFilePath;

        static ConfigManager()
        {
            var assemblyPath = Assembly.GetExecutingAssembly().Location;
            PluginDir = Path.GetDirectoryName(assemblyPath) ?? AppDomain.CurrentDomain.BaseDirectory;
            ConfigFilePath = Path.Combine(PluginDir, "config.json");
        }

        public static void EnsureConfigExists()
        {
            EnsureConfigExists(ConfigFilePath, Path.Combine(PluginDir, "config.dist.json"));
        }

        internal static void EnsureConfigExists(string configPath, string distPath)
        {
            try
            {
                if (File.Exists(configPath)) return;
                if (File.Exists(distPath))
                {
                    File.Copy(distPath, configPath, overwrite: false);
                }
            }
            catch
            {
                // Ignore auto-copy failures in restricted environments
            }
        }

        public static BoxSyncConfig LoadConfig()
        {
            return LoadConfig(ConfigFilePath);
        }

        public static BoxSyncConfig LoadConfig(string configPath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath))
                {
                    return new BoxSyncConfig();
                }

                var json = File.ReadAllText(configPath);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return new BoxSyncConfig();
                }

                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    return new BoxSyncConfig();
                }

                var root = doc.RootElement;
                bool hasStructuredSchema = root.TryGetProperty("bridge", out _) || root.TryGetProperty("manifests", out _);
                BoxSyncConfig config;

                if (hasStructuredSchema)
                {
                    config = JsonSerializer.Deserialize<BoxSyncConfig>(json, ReadOptions) ?? new BoxSyncConfig();
                }
                else
                {
                    // Backwards compatibility: flat dictionary of manifest entries
                    var flat = JsonSerializer.Deserialize<Dictionary<string, SourceConfig>>(json, ReadOptions)
                        ?? new Dictionary<string, SourceConfig>(StringComparer.OrdinalIgnoreCase);
                    config = new BoxSyncConfig
                    {
                        Bridge = new BridgeConfig(),
                        Manifests = flat
                    };
                }

                NormalizeConfig(config);
                return config;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to load config.json: {ex.Message}");
                return new BoxSyncConfig();
            }
        }

        public static void SaveConfig(BoxSyncConfig config)
        {
            SaveConfig(ConfigFilePath, config);
        }

        public static void SaveConfig(string configPath, BoxSyncConfig config)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            NormalizeConfig(config);

            var dir = Path.GetDirectoryName(configPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(config, WriteOptions);
            File.WriteAllText(configPath, json);
        }

        public static BridgeConfig LoadBridgeConfig()
        {
            return LoadConfig(ConfigFilePath).Bridge;
        }

        public static List<SourceConfig> LoadSources()
        {
            return LoadConfig(ConfigFilePath).GetSourceList();
        }

        public static List<SourceConfig> LoadSources(string configPath)
        {
            return LoadConfig(configPath).GetSourceList();
        }

        private static void NormalizeConfig(BoxSyncConfig config)
        {
            config.Bridge ??= new BridgeConfig();
            if (string.IsNullOrWhiteSpace(config.Bridge.Host))
            {
                config.Bridge.Host = BridgeConfig.DefaultBridgeHost;
            }
            if (config.Bridge.Port <= 0 || config.Bridge.Port > 65535)
            {
                config.Bridge.Port = BridgeConfig.DefaultBridgePort;
            }
            config.Bridge.Token = (config.Bridge.Token ?? string.Empty).Trim();
            config.Bridge.Companions ??= new List<CompanionConfig>();
            foreach (var companion in config.Bridge.Companions)
            {
                companion.Name = (companion.Name ?? string.Empty).Trim();
                companion.Url = (companion.Url ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(companion.HealthPath))
                {
                    companion.HealthPath = CompanionConfig.DefaultHealthPath;
                }
            }

            config.Manifests ??= new Dictionary<string, SourceConfig>(StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in config.Manifests)
            {
                if (kvp.Value != null)
                {
                    kvp.Value.Key = kvp.Key;
                }
            }
        }

        public static void ValidateManifests(IEnumerable<SourceConfig> sources)
        {
            foreach (var source in sources)
            {
                bool valid = false;
                int count = 0;
                string validationError = string.Empty;

                try
                {
                    if (string.IsNullOrWhiteSpace(source.ManifestPath))
                    {
                        validationError = "Manifest path is not configured.";
                    }
                    else if (!File.Exists(source.ManifestPath))
                    {
                        validationError = "Manifest file not found";
                    }
                    else
                    {
                        var json = File.ReadAllText(source.ManifestPath);
                        var manifest = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json, ReadOptions);
                        if (manifest != null)
                        {
                            valid = true;
                            count = manifest.Count;
                        }
                        else
                        {
                            validationError = "Manifest JSON is empty or invalid.";
                        }
                    }
                }
                catch (Exception ex)
                {
                    validationError = $"Validation failed: {ex.Message}";
                    System.Diagnostics.Debug.WriteLine($"Validation failed for {source.ManifestName}: {ex.Message}");
                }

                source.IsValid = valid;
                source.GameCount = count;
                source.ValidationError = validationError;
            }
        }
    }

    public static class CompanionHealthChecker
    {
        private static readonly HttpClient SharedHttp = new HttpClient
        {
            Timeout = TimeSpan.FromMilliseconds(1500)
        };

        public static async Task<List<CompanionStatus>> CheckAllAsync(
            IEnumerable<CompanionConfig>? companions,
            HttpClient? httpClient = null,
            CancellationToken token = default)
        {
            var results = new List<CompanionStatus>();
            if (companions == null) return results;

            var client = httpClient ?? SharedHttp;
            var tasks = new List<Task<CompanionStatus>>();

            foreach (var comp in companions)
            {
                if (comp == null || string.IsNullOrWhiteSpace(comp.Url)) continue;
                tasks.Add(CheckOneAsync(comp, client, token));
            }

            var statuses = await Task.WhenAll(tasks).ConfigureAwait(false);
            results.AddRange(statuses);
            return results;
        }

        private static async Task<CompanionStatus> CheckOneAsync(
            CompanionConfig comp,
            HttpClient client,
            CancellationToken token)
        {
            var baseUrl = comp.GetNormalizedUrl();
            var healthUrl = comp.GetHealthUrl();
            var name = !string.IsNullOrWhiteSpace(comp.Name) ? comp.Name.Trim() : baseUrl;

            bool connected = false;
            if (!string.IsNullOrEmpty(healthUrl))
            {
                try
                {
                    using var resp = await client.GetAsync(healthUrl, token).ConfigureAwait(false);
                    connected = resp.IsSuccessStatusCode;
                    if (!connected && resp.StatusCode == System.Net.HttpStatusCode.NotFound &&
                        !healthUrl.EndsWith("/health", StringComparison.OrdinalIgnoreCase))
                    {
                        using var fallbackResp = await client.GetAsync(baseUrl + "/health", token).ConfigureAwait(false);
                        connected = fallbackResp.IsSuccessStatusCode;
                    }
                }
                catch
                {
                    connected = false;
                }
            }

            return new CompanionStatus
            {
                Name = name,
                Url = baseUrl,
                IsConnected = connected
            };
        }
    }

    public static class IconHelper
    {
        private static System.Drawing.Image? _cachedIcon;

        public static System.Drawing.Image? GetPluginIcon()
        {
            if (_cachedIcon != null) return _cachedIcon;

            try
            {
                var assemblyPath = Assembly.GetExecutingAssembly().Location;
                var directory = Path.GetDirectoryName(assemblyPath) ?? AppDomain.CurrentDomain.BaseDirectory;
                var iconPath = Path.Combine(directory, "resources", "GameSyncIcon.png");
                if (File.Exists(iconPath))
                {
                    var bytes = File.ReadAllBytes(iconPath);
                    using var stream = new MemoryStream(bytes);
                    using var image = System.Drawing.Image.FromStream(stream);
                    _cachedIcon = new System.Drawing.Bitmap(image);
                }
            }
            catch
            {
                // ignore
            }
            return _cachedIcon;
        }

        private static System.Windows.Media.Imaging.BitmapImage? _cachedBitmapIcon;

        public static System.Windows.Media.Imaging.BitmapImage? GetBitmapIcon()
        {
            if (_cachedBitmapIcon != null) return _cachedBitmapIcon;

            try
            {
                var assemblyPath = Assembly.GetExecutingAssembly().Location;
                var directory = Path.GetDirectoryName(assemblyPath) ?? AppDomain.CurrentDomain.BaseDirectory;
                var iconPath = Path.Combine(directory, "resources", "GameSyncIcon.png");
                if (File.Exists(iconPath))
                {
                    var bytes = File.ReadAllBytes(iconPath);
                    using var stream = new MemoryStream(bytes);
                    var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    bitmap.StreamSource = stream;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    _cachedBitmapIcon = bitmap;
                }
            }
            catch
            {
                // ignore
            }
            return _cachedBitmapIcon;
        }
    }
}
