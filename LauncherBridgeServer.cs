using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Unbroken.LaunchBox.Plugins;
using Unbroken.LaunchBox.Plugins.Data;

namespace LaunchBoxBoxSyncPlugin
{
    internal sealed class BridgeManifestRequest
    {
        public string? manifest_key { get; set; }
        public string? manifest_path { get; set; }
        public string? platform_id { get; set; }
        public string? platform_name { get; set; }
        public string? source_id { get; set; }
        public string? source_name { get; set; }
        public string? game_id { get; set; }
        public string? client { get; set; }
        public bool? sync_games { get; set; }
        public bool? sync_media { get; set; }
        public JsonElement entries { get; set; }
    }

    internal sealed class BridgeAllRequest
    {
        public string? client { get; set; }
        public bool? sync_games { get; set; }
        public bool? sync_media { get; set; }
    }

    internal sealed class BridgeSyncResponse
    {
        [JsonPropertyName("status")]
        public string Status { get; set; } = "ok";

        [JsonPropertyName("processed")]
        public int Processed { get; set; }

        [JsonPropertyName("added")]
        public int Added { get; set; }

        [JsonPropertyName("updated")]
        public int Updated { get; set; }

        [JsonPropertyName("skipped")]
        public int Skipped { get; set; }

        [JsonPropertyName("logs")]
        public List<string> Logs { get; set; } = new List<string>();

        [JsonPropertyName("errors")]
        public List<string> Errors { get; set; } = new List<string>();
    }

    public sealed class LauncherBridgeServer : IDisposable
    {
        private static readonly object InstanceLock = new object();
        private static LauncherBridgeServer? _sharedInstance;

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        };

        private readonly Func<BoxSyncConfig> _loadConfig;
        private readonly Func<IDataManager>? _dataManagerFactory;
        private readonly Action? _refreshData;
        private readonly Action<Action>? _uiDispatcher;
        private readonly string? _mediaRootOverride;
        private readonly Action? _onConfigReloaded;

        private HttpListener? _listener;
        private CancellationTokenSource? _cts;
        private Task? _listenTask;
        private BoxSyncConfig _activeConfig;
        private bool _disposed;

        public bool IsRunning => _listener != null && _listener.IsListening;
        public string? ListeningPrefix { get; private set; }
        public string? LastStartError { get; private set; }
        public string? LastPushClient { get; private set; }
        public DateTimeOffset? LastPushAt { get; private set; }

        public LauncherBridgeServer(
            Func<BoxSyncConfig>? loadConfig = null,
            Func<IDataManager>? dataManagerFactory = null,
            Action? refreshData = null,
            Action<Action>? uiDispatcher = null,
            string? mediaRootOverride = null,
            Action? onConfigReloaded = null)
        {
            _loadConfig = loadConfig ?? ConfigManager.LoadConfig;
            _dataManagerFactory = dataManagerFactory;
            _refreshData = refreshData;
            _uiDispatcher = uiDispatcher;
            _mediaRootOverride = mediaRootOverride;
            _onConfigReloaded = onConfigReloaded;
            _activeConfig = _loadConfig();
        }

        public static bool IsSharedRunning
        {
            get
            {
                lock (InstanceLock)
                {
                    return _sharedInstance?.IsRunning ?? false;
                }
            }
        }

        public static string? SharedListeningPrefix
        {
            get
            {
                lock (InstanceLock)
                {
                    return _sharedInstance?.ListeningPrefix;
                }
            }
        }

        public static string? SharedLastStartError
        {
            get
            {
                lock (InstanceLock)
                {
                    return _sharedInstance?.LastStartError;
                }
            }
        }

        public static (string? client, DateTimeOffset? at) SharedLastPush
        {
            get
            {
                lock (InstanceLock)
                {
                    return (_sharedInstance?.LastPushClient, _sharedInstance?.LastPushAt);
                }
            }
        }

        public static void StartShared()
        {
            lock (InstanceLock)
            {
                if (_sharedInstance != null && _sharedInstance.IsRunning)
                {
                    return;
                }

                _sharedInstance?.Dispose();
                var server = new LauncherBridgeServer();
                server.Start();
                _sharedInstance = server;
            }
        }

        public static void RestartShared()
        {
            lock (InstanceLock)
            {
                var prevClient = _sharedInstance?.LastPushClient;
                var prevAt = _sharedInstance?.LastPushAt;
                _sharedInstance?.Dispose();
                var server = new LauncherBridgeServer
                {
                    LastPushClient = prevClient,
                    LastPushAt = prevAt
                };
                server.Start();
                _sharedInstance = server;
            }
        }

        public static void StopShared()
        {
            lock (InstanceLock)
            {
                _sharedInstance?.Dispose();
                _sharedInstance = null;
            }
        }

        public void Start()
        {
            if (_disposed || IsRunning) return;

            LastStartError = null;
            _activeConfig = _loadConfig();
            if (!_activeConfig.Bridge.Enabled)
            {
                return;
            }

            var prefix = _activeConfig.Bridge.GetBridgeBaseUrl();
            var listener = new HttpListener();
            listener.Prefixes.Add(prefix);
            try
            {
                listener.Start();
            }
            catch (Exception ex)
            {
                LastStartError = ex.Message;
                System.Diagnostics.Debug.WriteLine($"Failed to start BoxSync bridge at {prefix}: {ex.Message}");
                listener.Close();
                return;
            }

            _listener = listener;
            ListeningPrefix = prefix;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _listenTask = Task.Run(() => AcceptLoopAsync(listener, token), token);
        }

        public void Stop()
        {
            try
            {
                _cts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            if (_listener != null)
            {
                try
                {
                    if (_listener.IsListening)
                    {
                        _listener.Stop();
                    }
                    _listener.Close();
                }
                catch
                {
                }
                _listener = null;
            }

            if (_listenTask != null)
            {
                try
                {
                    _listenTask.Wait(TimeSpan.FromSeconds(2));
                }
                catch
                {
                }
                _listenTask = null;
            }

            _cts?.Dispose();
            _cts = null;
            ListeningPrefix = null;
        }

        private async Task AcceptLoopAsync(HttpListener listener, CancellationToken token)
        {
            while (!token.IsCancellationRequested && listener.IsListening)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await listener.GetContextAsync().ConfigureAwait(false);
                }
                catch (HttpListenerException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Bridge accept error: {ex.Message}");
                    continue;
                }

                _ = Task.Run(() => HandleContextAsync(ctx, token), token);
            }
        }

        private void RecordPush(HttpListenerRequest request, string? explicitClient)
        {
            var client = !string.IsNullOrWhiteSpace(explicitClient)
                ? explicitClient.Trim()
                : request.Headers["X-BoxSync-Client"]?.Trim();
            LastPushClient = string.IsNullOrWhiteSpace(client) ? "External client" : client;
            LastPushAt = DateTimeOffset.UtcNow;
        }

        private async Task HandleContextAsync(HttpListenerContext context, CancellationToken token)
        {
            var request = context.Request;
            var response = context.Response;

            try
            {
                var path = request.Url?.AbsolutePath?.TrimEnd('/') ?? string.Empty;
                if (string.IsNullOrEmpty(path)) path = "/";
                var method = request.HttpMethod?.ToUpperInvariant() ?? "GET";

                if (method == "GET" && path == "/health")
                {
                    await WriteJsonAsync(response, HttpStatusCode.OK, new
                    {
                        status = "ok",
                        app = "launchbox-boxsync-plugin",
                        launcher = "launchbox",
                        version = "1.0.0",
                        busy = SyncEngine.IsSyncBusy,
                        last_push_client = LastPushClient,
                        last_push_at = LastPushAt?.ToString("O")
                    }).ConfigureAwait(false);
                    return;
                }

                if (!IsAuthorized(request))
                {
                    await WriteErrorAsync(response, HttpStatusCode.Unauthorized, "Unauthorized bridge request.").ConfigureAwait(false);
                    return;
                }

                var bodyText = await ReadBodyAsync(request).ConfigureAwait(false);

                if (method == "POST" && path == "/reload-config")
                {
                    _activeConfig = _loadConfig();
                    _onConfigReloaded?.Invoke();
                    await WriteJsonAsync(response, HttpStatusCode.OK, new
                    {
                        status = "ok",
                        bridge_enabled = _activeConfig.Bridge.Enabled,
                        manifest_count = _activeConfig.Manifests.Count
                    }).ConfigureAwait(false);
                    return;
                }

                if (method == "POST" && path == "/sync/all")
                {
                    var req = ParseOptionalJson<BridgeAllRequest>(bodyText, out var parseError);
                    if (parseError != null)
                    {
                        await WriteErrorAsync(response, HttpStatusCode.BadRequest, parseError).ConfigureAwait(false);
                        return;
                    }

                    bool syncGames = req?.sync_games ?? true;
                    bool syncMedia = req?.sync_media ?? true;
                    _activeConfig = _loadConfig();
                    var sources = _activeConfig.GetSourceList();
                    RecordPush(request, req?.client);

                    var result = SyncEngine.SyncAllWithResult(
                        sources,
                        syncGames,
                        syncMedia,
                        progress: null,
                        token,
                        ResolveDataManager(),
                        ResolveRefreshAction(),
                        ResolveUiDispatcher(),
                        _mediaRootOverride);

                    await WriteSyncResultAsync(response, result).ConfigureAwait(false);
                    return;
                }

                if (method == "POST" && path == "/sync/manifest")
                {
                    var req = ParseOptionalJson<BridgeManifestRequest>(bodyText, out var parseError);
                    if (parseError != null || req == null)
                    {
                        await WriteErrorAsync(response, HttpStatusCode.BadRequest, parseError ?? "Request JSON body is required.").ConfigureAwait(false);
                        return;
                    }

                    bool syncGames = req.sync_games ?? true;
                    bool syncMedia = req.sync_media ?? true;
                    var resolvedSourceId = ResolveSourceId(req);
                    var sourceCtx = new SourceConfig
                    {
                        Key = req.manifest_key?.Trim() ?? string.Empty,
                        ManifestPath = req.manifest_path?.Trim() ?? string.Empty,
                        PlatformId = req.platform_id?.Trim() ?? string.Empty,
                        PlatformName = req.platform_name?.Trim() ?? string.Empty,
                        SourceId = resolvedSourceId,
                        SourceName = req.source_name?.Trim() ?? string.Empty
                    };

                    if (TryParseEntriesElement(req.entries, out var inlineEntries, out var entriesError))
                    {
                        if (entriesError != null)
                        {
                            await WriteErrorAsync(response, HttpStatusCode.BadRequest, entriesError).ConfigureAwait(false);
                            return;
                        }

                        RecordPush(request, req.client);
                        var inlineResult = SyncEngine.SyncEntriesWithResult(
                            inlineEntries,
                            sourceCtx,
                            syncGames,
                            syncMedia,
                            progress: null,
                            token,
                            ResolveDataManager(),
                            ResolveRefreshAction(),
                            ResolveUiDispatcher(),
                            _mediaRootOverride,
                            targetGameId: req.game_id);

                        var inlineStatus = inlineResult.Errors.Count > 0 && inlineResult.Processed == 0
                            ? HttpStatusCode.NotFound
                            : HttpStatusCode.OK;
                        await WriteSyncResultAsync(response, inlineResult, inlineStatus).ConfigureAwait(false);
                        return;
                    }

                    // Fallback: sync from an explicit manifest_path or configured manifest_key in config.json
                    _activeConfig = _loadConfig();
                    SourceConfig? matchedSource = null;
                    if (!string.IsNullOrWhiteSpace(req.manifest_path))
                    {
                        matchedSource = sourceCtx;
                        if (string.IsNullOrWhiteSpace(matchedSource.ManifestName))
                        {
                            matchedSource.ManifestName = Path.GetFileNameWithoutExtension(req.manifest_path);
                        }
                    }
                    else if (!string.IsNullOrWhiteSpace(req.manifest_key) &&
                             _activeConfig.Manifests.TryGetValue(req.manifest_key.Trim(), out var configured))
                    {
                        matchedSource = configured;
                    }

                    if (matchedSource == null || string.IsNullOrWhiteSpace(matchedSource.ManifestPath))
                    {
                        await WriteErrorAsync(
                            response,
                            HttpStatusCode.BadRequest,
                            "Provide inline 'entries', a 'manifest_path', or a configured 'manifest_key'.").ConfigureAwait(false);
                        return;
                    }

                    if (!File.Exists(matchedSource.ManifestPath))
                    {
                        await WriteErrorAsync(
                            response,
                            HttpStatusCode.NotFound,
                            $"Manifest file not found: {matchedSource.ManifestPath}").ConfigureAwait(false);
                        return;
                    }

                    RecordPush(request, req.client);
                    var fileEntries = SyncEngine.LoadManifest(matchedSource.ManifestPath);
                    var fileResult = SyncEngine.SyncEntriesWithResult(
                        fileEntries,
                        matchedSource,
                        syncGames,
                        syncMedia,
                        progress: null,
                        token,
                        ResolveDataManager(),
                        ResolveRefreshAction(),
                        ResolveUiDispatcher(),
                        _mediaRootOverride,
                        targetGameId: req.game_id);

                    var fileStatus = fileResult.Errors.Count > 0 && fileResult.Processed == 0
                        ? HttpStatusCode.NotFound
                        : HttpStatusCode.OK;
                    await WriteSyncResultAsync(response, fileResult, fileStatus).ConfigureAwait(false);
                    return;
                }

                if (method == "POST" && path == "/sync/direct")
                {
                    if (!TryParseDirectRequest(bodyText, out var entry, out var manifestKey, out var sourceName, out var clientName, out var syncGames, out var syncMedia, out var parseError) || entry == null)
                    {
                        await WriteErrorAsync(response, HttpStatusCode.BadRequest, parseError ?? "Invalid direct sync payload.").ConfigureAwait(false);
                        return;
                    }

                    if (string.IsNullOrWhiteSpace(entry.game_id) && string.IsNullOrWhiteSpace(entry.game_name))
                    {
                        await WriteErrorAsync(response, HttpStatusCode.BadRequest, "Direct sync payload requires 'game_id' or 'game_name'.").ConfigureAwait(false);
                        return;
                    }

                    RecordPush(request, clientName);
                    var sourceCtx = new SourceConfig
                    {
                        Key = manifestKey?.Trim() ?? string.Empty,
                        PlatformId = entry.platform_id?.Trim() ?? string.Empty,
                        PlatformName = entry.platform_name?.Trim() ?? string.Empty,
                        SourceId = entry.source_id?.Trim() ?? string.Empty,
                        SourceName = sourceName?.Trim() ?? entry.source_name?.Trim() ?? string.Empty
                    };
                    var result = SyncEngine.SyncDirect(
                        entry,
                        sourceCtx,
                        syncGames,
                        syncMedia,
                        progress: null,
                        token,
                        ResolveDataManager(),
                        ResolveRefreshAction(),
                        ResolveUiDispatcher(),
                        _mediaRootOverride);

                    await WriteSyncResultAsync(response, result).ConfigureAwait(false);
                    return;
                }

                await WriteErrorAsync(response, HttpStatusCode.NotFound, $"Unknown route '{method} {path}'.").ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await WriteErrorAsync(response, HttpStatusCode.ServiceUnavailable, "Bridge request cancelled.").ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await WriteErrorAsync(response, HttpStatusCode.InternalServerError, ex.Message).ConfigureAwait(false);
            }
        }

        private bool IsAuthorized(HttpListenerRequest request)
        {
            var expected = _activeConfig.Bridge.Token?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(expected))
            {
                return true;
            }

            string? provided = request.Headers["X-Bridge-Token"];
            if (string.IsNullOrWhiteSpace(provided))
            {
                var auth = request.Headers["Authorization"];
                if (!string.IsNullOrWhiteSpace(auth) && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                {
                    provided = auth.Substring("Bearer ".Length).Trim();
                }
            }

            if (string.IsNullOrEmpty(provided))
            {
                return false;
            }

            var expectedBytes = Encoding.UTF8.GetBytes(expected);
            var providedBytes = Encoding.UTF8.GetBytes(provided);
            return expectedBytes.Length == providedBytes.Length &&
                   CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
        }

        private IDataManager ResolveDataManager()
        {
            return _dataManagerFactory != null ? _dataManagerFactory() : PluginHelper.DataManager;
        }

        private Action ResolveRefreshAction()
        {
            return _refreshData ?? (() => PluginHelper.LaunchBoxMainViewModel?.RefreshData());
        }

        private Action<Action> ResolveUiDispatcher()
        {
            return _uiDispatcher ?? SyncEngine.InvokeOnUiThread;
        }

        private static string ResolveSourceId(BridgeManifestRequest req)
        {
            if (!string.IsNullOrWhiteSpace(req.source_id))
            {
                return req.source_id.Trim().ToLowerInvariant();
            }
            if (!string.IsNullOrWhiteSpace(req.manifest_key))
            {
                var raw = req.manifest_key.Trim().ToLowerInvariant();
                int dotIdx = raw.IndexOf('.');
                if (dotIdx >= 0 && dotIdx + 1 < raw.Length)
                {
                    return raw.Substring(dotIdx + 1);
                }
                var normalized = raw.Replace('-', '_');
                if (normalized.StartsWith("windows_", StringComparison.Ordinal))
                {
                    return normalized.Substring("windows_".Length);
                }
                if (normalized.StartsWith("ms_dos_", StringComparison.Ordinal))
                {
                    return normalized.Substring("ms_dos_".Length);
                }
                return normalized;
            }
            return string.Empty;
        }

        private static bool TryParseEntriesElement(
            JsonElement entriesElement,
            out Dictionary<string, ManifestEntry> parsed,
            out string? error)
        {
            parsed = new Dictionary<string, ManifestEntry>(StringComparer.OrdinalIgnoreCase);
            error = null;

            if (entriesElement.ValueKind == JsonValueKind.Undefined || entriesElement.ValueKind == JsonValueKind.Null)
            {
                return false;
            }

            try
            {
                if (entriesElement.ValueKind == JsonValueKind.Object)
                {
                    var dict = JsonSerializer.Deserialize<Dictionary<string, ManifestEntry>>(entriesElement.GetRawText(), JsonOptions);
                    if (dict != null)
                    {
                        foreach (var kvp in dict)
                        {
                            if (kvp.Value != null)
                            {
                                parsed[kvp.Key] = kvp.Value;
                            }
                        }
                    }
                    return true;
                }

                if (entriesElement.ValueKind == JsonValueKind.Array)
                {
                    var list = JsonSerializer.Deserialize<List<ManifestEntry>>(entriesElement.GetRawText(), JsonOptions);
                    if (list != null)
                    {
                        foreach (var item in list)
                        {
                            if (item == null) continue;
                            var key = !string.IsNullOrWhiteSpace(item.game_id) ? item.game_id! : item.global_id ?? Guid.NewGuid().ToString("N");
                            parsed[key] = item;
                        }
                    }
                    return true;
                }

                error = "'entries' must be a JSON object mapping game_id to entry, or an array of entries.";
                return true;
            }
            catch (JsonException ex)
            {
                error = $"Invalid 'entries' payload: {ex.Message}";
                return true;
            }
        }

        private static bool TryParseDirectRequest(
            string bodyText,
            out ManifestEntry? entry,
            out string? manifestKey,
            out string? sourceName,
            out string? clientName,
            out bool syncGames,
            out bool syncMedia,
            out string? error)
        {
            entry = null;
            manifestKey = null;
            sourceName = null;
            clientName = null;
            syncGames = true;
            syncMedia = true;
            error = null;

            if (string.IsNullOrWhiteSpace(bodyText))
            {
                error = "Request JSON body is required.";
                return false;
            }

            try
            {
                using var doc = JsonDocument.Parse(bodyText);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    error = "JSON body must be an object.";
                    return false;
                }

                var root = doc.RootElement;
                if (root.TryGetProperty("sync_games", out var sgProp) && sgProp.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    syncGames = sgProp.GetBoolean();
                }
                if (root.TryGetProperty("sync_media", out var smProp) && smProp.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    syncMedia = smProp.GetBoolean();
                }
                if (root.TryGetProperty("manifest_key", out var mkProp) && mkProp.ValueKind == JsonValueKind.String)
                {
                    manifestKey = mkProp.GetString();
                }
                if (root.TryGetProperty("source_name", out var snProp) && snProp.ValueKind == JsonValueKind.String)
                {
                    sourceName = snProp.GetString();
                }
                if (root.TryGetProperty("client", out var clProp) && clProp.ValueKind == JsonValueKind.String)
                {
                    clientName = clProp.GetString();
                }

                if (root.TryGetProperty("entry", out var entryElement))
                {
                    if (entryElement.ValueKind != JsonValueKind.Object)
                    {
                        error = "'entry' must be a JSON object.";
                        return false;
                    }
                    entry = JsonSerializer.Deserialize<ManifestEntry>(entryElement.GetRawText(), JsonOptions);
                }
                else
                {
                    entry = JsonSerializer.Deserialize<ManifestEntry>(bodyText, JsonOptions);
                }

                if (entry == null)
                {
                    error = "Failed to deserialize manifest entry.";
                    return false;
                }
                return true;
            }
            catch (JsonException ex)
            {
                error = $"Invalid JSON payload: {ex.Message}";
                return false;
            }
        }

        private static T? ParseOptionalJson<T>(string bodyText, out string? error) where T : class
        {
            error = null;
            if (string.IsNullOrWhiteSpace(bodyText))
            {
                return null;
            }

            try
            {
                return JsonSerializer.Deserialize<T>(bodyText, JsonOptions);
            }
            catch (JsonException ex)
            {
                error = $"Invalid JSON payload: {ex.Message}";
                return null;
            }
        }

        private static async Task<string> ReadBodyAsync(HttpListenerRequest request)
        {
            if (!request.HasEntityBody) return string.Empty;
            using var reader = new StreamReader(request.InputStream, request.ContentEncoding ?? Encoding.UTF8);
            return await reader.ReadToEndAsync().ConfigureAwait(false);
        }

        private static Task WriteSyncResultAsync(
            HttpListenerResponse response,
            SyncResult result,
            HttpStatusCode statusCode = HttpStatusCode.OK)
        {
            var payload = new BridgeSyncResponse
            {
                Status = result.Errors.Count > 0 && result.Processed == 0 ? "error" : "ok",
                Processed = result.Processed,
                Added = result.Added,
                Updated = result.Updated,
                Skipped = result.Skipped,
                Logs = result.Logs,
                Errors = result.Errors
            };
            return WriteJsonAsync(response, statusCode, payload);
        }

        private static Task WriteErrorAsync(HttpListenerResponse response, HttpStatusCode statusCode, string message)
        {
            return WriteJsonAsync(response, statusCode, new
            {
                status = "error",
                error = message
            });
        }

        private static async Task WriteJsonAsync(HttpListenerResponse response, HttpStatusCode statusCode, object payload)
        {
            try
            {
                var json = JsonSerializer.Serialize(payload);
                var bytes = Encoding.UTF8.GetBytes(json);
                response.StatusCode = (int)statusCode;
                response.ContentType = "application/json; charset=utf-8";
                response.ContentLength64 = bytes.Length;
                await response.OutputStream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
            }
            catch
            {
            }
            finally
            {
                try
                {
                    response.Close();
                }
                catch
                {
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
        }
    }
}
