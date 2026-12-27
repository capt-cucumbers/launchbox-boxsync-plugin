using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Unbroken.LaunchBox.Plugins.Data;

namespace LaunchBoxBoxSyncPlugin.Tests
{
    public class BoxSyncTests
    {
        private static int GetFreePort()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        [Fact]
        public void ConfigManager_LoadsStructuredAndLegacyFlatConfig()
        {
            var tmpDir = Path.Combine(Path.GetTempPath(), $"boxsync_cfg_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tmpDir);
            try
            {
                var v2Path = Path.Combine(tmpDir, "v2.json");
                var cfg = new BoxSyncConfig
                {
                    Bridge = new BridgeConfig
                    {
                        Enabled = true,
                        Port = 58199,
                        Token = "secret",
                        Companions = new List<CompanionConfig>
                        {
                            new CompanionConfig { Name = "GameBox", Url = "http://127.0.0.1:58000/" }
                        }
                    },
                    Manifests = new Dictionary<string, SourceConfig>
                    {
                        ["ms-dos_exodos"] = new SourceConfig
                        {
                            ManifestName = "eXoDOS",
                            ManifestPath = "C:\\eXo\\exodos.json",
                            PlatformId = "ms-dos",
                            SourceId = "exodos"
                        }
                    }
                };
                ConfigManager.SaveConfig(v2Path, cfg);

                var loaded = ConfigManager.LoadConfig(v2Path);
                Assert.True(loaded.Bridge.Enabled);
                Assert.Equal(58199, loaded.Bridge.Port);
                Assert.Equal("secret", loaded.Bridge.Token);
                Assert.Single(loaded.Bridge.Companions);
                Assert.Equal("http://127.0.0.1:58000/health", loaded.Bridge.Companions[0].GetHealthUrl());
                Assert.Single(loaded.Manifests);
                Assert.Equal("ms-dos_exodos", loaded.GetSourceList()[0].Key);

                // Legacy flat dict format
                var legacyPath = Path.Combine(tmpDir, "legacy.json");
                File.WriteAllText(legacyPath, @"{
                    ""windows_local"": {
                        ""manifest_name"": ""Windows - Local"",
                        ""manifest_path"": ""C:\\Games\\local.json""
                    }
                }");

                var legacy = ConfigManager.LoadConfig(legacyPath);
                Assert.False(legacy.Bridge.Enabled);
                Assert.Equal(BridgeConfig.DefaultBridgePort, legacy.Bridge.Port);
                Assert.Single(legacy.Manifests);
                Assert.Equal("Windows - Local", legacy.Manifests["windows_local"].ManifestName);
            }
            finally
            {
                Directory.Delete(tmpDir, true);
            }
        }

        [Fact]
        public async Task LauncherBridgeServer_DoesNotStartWhenDisabled()
        {
            var port = GetFreePort();
            using var server = new LauncherBridgeServer(
                loadConfig: () => new BoxSyncConfig
                {
                    Bridge = new BridgeConfig { Enabled = false, Port = port }
                });
            server.Start();
            Assert.False(server.IsRunning);
            await Task.CompletedTask;
        }

        [Fact]
        public async Task LauncherBridgeServer_HealthAuthDirectAndInlineManifestPush()
        {
            var port = GetFreePort();
            var dm = new FakeDataManagerHarness();
            int refreshCount = 0;

            using var server = new LauncherBridgeServer(
                loadConfig: () => new BoxSyncConfig
                {
                    Bridge = new BridgeConfig
                    {
                        Enabled = true,
                        Host = "127.0.0.1",
                        Port = port,
                        Token = "tok123"
                    }
                },
                dataManagerFactory: () => dm.Instance,
                refreshData: () => refreshCount++,
                uiDispatcher: action => action());

            server.Start();
            Assert.True(server.IsRunning);

            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };

            // Health is public
            var healthResp = await http.GetAsync("/health");
            Assert.Equal(HttpStatusCode.OK, healthResp.StatusCode);
            var healthJson = await healthResp.Content.ReadAsStringAsync();
            Assert.Contains("launchbox-boxsync-plugin", healthJson);

            // Unauthorized without token
            var unauth = await http.PostAsync("/sync/direct", new StringContent("{}", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

            // Authorized direct push
            var directPayload = JsonSerializer.Serialize(new
            {
                client = "GameBox",
                manifest_key = "windows_steam",
                source_name = "Steam",
                sync_games = true,
                sync_media = false,
                entry = new
                {
                    game_id = "620",
                    game_name = "Portal 2",
                    platform_id = "windows",
                    platform_name = "Windows",
                    source_id = "steam",
                    source_name = "Steam"
                }
            });
            using var directReq = new HttpRequestMessage(HttpMethod.Post, "/sync/direct")
            {
                Content = new StringContent(directPayload, Encoding.UTF8, "application/json")
            };
            directReq.Headers.Add("X-Bridge-Token", "tok123");
            var directResp = await http.SendAsync(directReq);
            Assert.Equal(HttpStatusCode.OK, directResp.StatusCode);
            Assert.Equal("GameBox", server.LastPushClient);
            Assert.NotNull(server.LastPushAt);
            Assert.Single(dm.Games);
            Assert.Equal("Portal 2", dm.Games[0].Title);
            Assert.True(refreshCount >= 1);

            // Inline manifest push
            var manifestPayload = JsonSerializer.Serialize(new
            {
                client = "RomBox",
                platform_id = "snes",
                platform_name = "Super Nintendo",
                source_id = "rombox",
                source_name = "RomBox",
                sync_games = true,
                sync_media = false,
                entries = new Dictionary<string, object>
                {
                    ["smw"] = new
                    {
                        game_id = "smw",
                        game_name = "Super Mario World",
                        platform_id = "snes",
                        platform_name = "Super Nintendo",
                        source_id = "rombox",
                        source_name = "RomBox"
                    }
                }
            });
            using var manifestReq = new HttpRequestMessage(HttpMethod.Post, "/sync/manifest")
            {
                Content = new StringContent(manifestPayload, Encoding.UTF8, "application/json")
            };
            manifestReq.Headers.Add("Authorization", "Bearer tok123");
            var manifestResp = await http.SendAsync(manifestReq);
            Assert.Equal(HttpStatusCode.OK, manifestResp.StatusCode);
            Assert.Equal("RomBox", server.LastPushClient);
            Assert.Equal(2, dm.Games.Count);
        }

        [Fact]
        public void GameMenuItemPlugin_HiddenWhenNoManifestsConfigured()
        {
            var game = LaunchBoxFakes.CreateGame(title: "Hades");
            game.AddNewCustomField().Name = "Game ID";

            var noManifestsPlugin = new GameMenuItemPlugin(() => new List<SourceConfig>());
            Assert.Empty(noManifestsPlugin.GetMenuItems(new IGame[] { game }));

            var withManifestsPlugin = new GameMenuItemPlugin(() => new List<SourceConfig>
            {
                new SourceConfig { Key = "ms-dos_exodos", ManifestName = "eXoDOS", ManifestPath = "C:\\exodos.json" }
            });
            var items = withManifestsPlugin.GetMenuItems(new IGame[] { game }).ToList();
            Assert.Single(items);
            Assert.Equal("BoxSync Plugin", items[0].Caption);
            Assert.Equal(3, items[0].Children.Count());
        }
    }
}
