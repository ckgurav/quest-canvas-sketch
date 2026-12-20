using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace CanvasTrace.Networking
{
    [Serializable]
    public class SyncedSketchDto
    {
        public string id;
        public string title;
        public int width;
        public int height;
        public float aspectRatio;
        public int revision;
        public string sketchUrl;
        public string referenceUrl;
    }

    [Serializable]
    public class LatestSketchResponse
    {
        public int revision;
        public SyncedSketchDto sketch;
    }

    [Serializable]
    public class DiscoveryPacket
    {
        public string service;
        public string hostname;
        public int httpPort;
        public int revision;
        public string latestId;
    }

    [Serializable]
    public class CompanionBuildInfo
    {
        public string defaultServerUrl;
    }

    /// <summary>
    /// Bulletproof Quest 3S <-> Companion Web Portal Sync:
    /// 1. Pre-seeded with Mac's Wi-Fi IP at build time (CompanionBuildInfo.json) so it connects immediately.
    /// 2. Listens on UDP 41234 for subnet beacons AND sends broadcast discovery probes.
    /// 3. Performs fast parallel /24 Wi-Fi subnet sweep if IP ever changes and router drops UDP broadcast.
    /// 4. Also watches persistentDataPath/Sketches/companion_live.json for instant USB-C ADB fallback.
    /// </summary>
    public class CompanionSyncClient : MonoBehaviour
    {
        private const string PrefCompanionEndpoint = "CanvasTrace_CompanionEndpoint_v2";
        private const int DefaultHttpPort = 8787;
        private const int DefaultUdpPort = 41234;

        [SerializeField] private string serverBaseUrl = "";
        [SerializeField] private bool autoPollWhenUnlocked = true;
        [SerializeField] private float pollIntervalSeconds = 2.0f;

        private UdpClient _udpListener;
        private int _lastSyncedRevision = -1;
        private string _lastSyncedSketchId = string.Empty;
        private int _lastUsbPushRevision = -1;
        private bool _isDownloading;
        private bool _isScanningSubnet;
        private float _pollTimer;
        private bool _pollingPaused;

        public string ServerBaseUrl => serverBaseUrl;
        public bool IsConnected { get; private set; }
        public event Action<string> OnStatusMessage;
        public event Action<Texture2D, SyncedSketchDto> OnSketchReceived;

        private void Awake()
        {
            string saved = PlayerPrefs.GetString(PrefCompanionEndpoint, string.Empty);
            string baked = LoadBakedServerUrl();
            serverBaseUrl = !string.IsNullOrEmpty(saved) ? saved : baked;
        }

        private static string LoadBakedServerUrl()
        {
            var asset = Resources.Load<TextAsset>("CompanionBuildInfo");
            if (asset == null || string.IsNullOrEmpty(asset.text)) return string.Empty;
            try
            {
                var info = JsonUtility.FromJson<CompanionBuildInfo>(asset.text);
                return info != null && !string.IsNullOrEmpty(info.defaultServerUrl)
                    ? info.defaultServerUrl.Trim().TrimEnd('/')
                    : string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private void OnEnable()
        {
            StartUdpListener();
            if (!string.IsNullOrEmpty(serverBaseUrl))
            {
                PullLatestSketch(forceDownload: true);
            }
            else
            {
                DiscoverAndSyncNow();
            }
        }

        private void OnDisable()
        {
            StopUdpListener();
        }

        public void SetPollingPaused(bool paused)
        {
            _pollingPaused = paused;
        }

        public void SetManualServerAddress(string hostOrUrl)
        {
            if (string.IsNullOrWhiteSpace(hostOrUrl)) return;
            string trimmed = hostOrUrl.Trim().TrimEnd('/');
            if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                if (!trimmed.Contains(":")) trimmed += ":" + DefaultHttpPort;
                trimmed = "http://" + trimmed;
            }
            serverBaseUrl = trimmed;
            PlayerPrefs.SetString(PrefCompanionEndpoint, serverBaseUrl);
            PlayerPrefs.Save();
            OnStatusMessage?.Invoke($"Testing {serverBaseUrl}...");
            PullLatestSketch(forceDownload: true);
        }

        /// <summary>
        /// Cycles last octet or triggers full Wi-Fi subnet auto-scan + immediate pull.
        /// </summary>
        public void DiscoverAndSyncNow()
        {
            CheckUsbPushedSketch(forceLoad: true);
            SendDiscoveryBroadcast();

            if (!string.IsNullOrEmpty(serverBaseUrl))
            {
                StartCoroutine(VerifyOrScanRoutine());
            }
            else if (!_isScanningSubnet)
            {
                StartCoroutine(ScanLocalSubnetForCompanionRoutine());
            }
        }

        private IEnumerator VerifyOrScanRoutine()
        {
            bool reachable = false;
            using (UnityWebRequest req = UnityWebRequest.Get($"{serverBaseUrl}/api/status"))
            {
                req.timeout = 2;
                yield return req.SendWebRequest();
                reachable = req.result == UnityWebRequest.Result.Success;
            }

            if (reachable)
            {
                IsConnected = true;
                PullLatestSketch(forceDownload: true);
            }
            else if (!_isScanningSubnet)
            {
                IsConnected = false;
                StartCoroutine(ScanLocalSubnetForCompanionRoutine());
            }
        }

        private void Update()
        {
            PumpUdpMessages();

            if (_pollingPaused) return;

            _pollTimer += Time.deltaTime;
            if (_pollTimer >= pollIntervalSeconds)
            {
                _pollTimer = 0f;
                CheckUsbPushedSketch(forceLoad: false);

                if (autoPollWhenUnlocked && !_isDownloading && !_isScanningSubnet)
                {
                    if (string.IsNullOrEmpty(serverBaseUrl))
                    {
                        SendDiscoveryBroadcast();
                    }
                    else
                    {
                        PullLatestSketch(forceDownload: false);
                    }
                }
            }
        }

        private void StartUdpListener()
        {
            try
            {
                // Bind to DefaultUdpPort (41234) so we hear server.js's 2.5s subnet broadcast beacons!
                _udpListener = new UdpClient();
                _udpListener.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _udpListener.Client.Bind(new IPEndPoint(IPAddress.Any, DefaultUdpPort));
                _udpListener.EnableBroadcast = true;
                SendDiscoveryBroadcast();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[CanvasTrace] UDP 41234 bind fallback: {ex.Message}");
                try
                {
                    _udpListener = new UdpClient(0) { EnableBroadcast = true };
                    SendDiscoveryBroadcast();
                }
                catch { /* ignore */ }
            }
        }

        private void StopUdpListener()
        {
            if (_udpListener != null)
            {
                try { _udpListener.Close(); } catch { /* ignore */ }
                _udpListener = null;
            }
        }

        private void SendDiscoveryBroadcast()
        {
            if (_udpListener == null) return;
            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes("CANVASTRACE_DISCOVER");
                _udpListener.Send(bytes, bytes.Length, new IPEndPoint(IPAddress.Broadcast, DefaultUdpPort));

                string subnetPrefix = GetQuestLocalSubnetPrefix();
                if (!string.IsNullOrEmpty(subnetPrefix))
                {
                    _udpListener.Send(bytes, bytes.Length, new IPEndPoint(IPAddress.Parse(subnetPrefix + ".255"), DefaultUdpPort));
                }
            }
            catch { /* ignore */ }
        }

        private void PumpUdpMessages()
        {
            if (_udpListener == null) return;
            try
            {
                while (_udpListener.Available > 0)
                {
                    IPEndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                    byte[] data = _udpListener.Receive(ref remote);
                    string text = Encoding.UTF8.GetString(data);
                    if (!text.StartsWith("{")) continue;

                    var pkt = JsonUtility.FromJson<DiscoveryPacket>(text);
                    if (pkt != null && pkt.service == "CanvasTraceCompanion")
                    {
                        int port = pkt.httpPort > 0 ? pkt.httpPort : DefaultHttpPort;
                        string discoveredUrl = $"http://{remote.Address}:{port}";
                        IsConnected = true;

                        if (serverBaseUrl != discoveredUrl)
                        {
                            serverBaseUrl = discoveredUrl;
                            PlayerPrefs.SetString(PrefCompanionEndpoint, serverBaseUrl);
                            PlayerPrefs.Save();
                            OnStatusMessage?.Invoke($"Connected: {remote.Address}:{port}");
                        }

                        if (pkt.revision > _lastSyncedRevision || pkt.latestId != _lastSyncedSketchId)
                        {
                            PullLatestSketch(forceDownload: false);
                        }
                    }
                }
            }
            catch { /* ignore */ }
        }

        private IEnumerator ScanLocalSubnetForCompanionRoutine()
        {
            _isScanningSubnet = true;
            string prefix = GetQuestLocalSubnetPrefix();
            string bakedUrl = LoadBakedServerUrl();

            var candidateUrls = new List<string>();
            if (!string.IsNullOrEmpty(bakedUrl)) candidateUrls.Add(bakedUrl);
            if (!string.IsNullOrEmpty(prefix))
            {
                for (int host = 1; host <= 254; host++)
                {
                    string url = $"http://{prefix}.{host}:{DefaultHttpPort}";
                    if (!candidateUrls.Contains(url)) candidateUrls.Add(url);
                }
            }

            OnStatusMessage?.Invoke($"Scanning Wi-Fi ({prefix ?? "LAN"}.*) for Web Portal...");

            const int batchSize = 32;
            string foundUrl = null;

            for (int i = 0; i < candidateUrls.Count && foundUrl == null; i += batchSize)
            {
                var activeRequests = new List<UnityWebRequest>();
                var batchUrls = new List<string>();

                int count = Mathf.Min(batchSize, candidateUrls.Count - i);
                for (int j = 0; j < count; j++)
                {
                    string url = candidateUrls[i + j];
                    var req = UnityWebRequest.Get($"{url}/api/status");
                    req.timeout = 1;
                    req.SendWebRequest();
                    activeRequests.Add(req);
                    batchUrls.Add(url);
                }

                float elapsed = 0f;
                while (elapsed < 1.15f && foundUrl == null)
                {
                    bool allDone = true;
                    for (int j = 0; j < activeRequests.Count; j++)
                    {
                        var r = activeRequests[j];
                        if (!r.isDone)
                        {
                            allDone = false;
                            continue;
                        }
                        if (r.result == UnityWebRequest.Result.Success &&
                            r.downloadHandler.text != null &&
                            r.downloadHandler.text.Contains("CanvasTraceCompanion"))
                        {
                            foundUrl = batchUrls[j];
                            break;
                        }
                    }
                    if (allDone) break;
                    elapsed += Time.deltaTime;
                    yield return null;
                }

                foreach (var r in activeRequests)
                {
                    r.Dispose();
                }
            }

            _isScanningSubnet = false;

            if (!string.IsNullOrEmpty(foundUrl))
            {
                IsConnected = true;
                serverBaseUrl = foundUrl;
                PlayerPrefs.SetString(PrefCompanionEndpoint, serverBaseUrl);
                PlayerPrefs.Save();
                OnStatusMessage?.Invoke($"Found Portal at {serverBaseUrl}!");
                PullLatestSketch(forceDownload: true);
            }
            else
            {
                OnStatusMessage?.Invoke("Portal not reachable on Wi-Fi — check Mac 'npm start' or Mac Firewall");
            }
        }

        private static string GetQuestLocalSubnetPrefix()
        {
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (UnicastIPAddressInformation ip in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ip.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        string s = ip.Address.ToString();
                        if (s.StartsWith("127.") || s.StartsWith("169.254.")) continue;
                        int lastDot = s.LastIndexOf('.');
                        if (lastDot > 0) return s.Substring(0, lastDot);
                    }
                }
            }
            catch { /* ignore */ }
            return "192.168.1";
        }

        public void PullLatestSketch(bool forceDownload)
        {
            if (string.IsNullOrEmpty(serverBaseUrl) || _isDownloading) return;
            StartCoroutine(FetchLatestSketchRoutine(forceDownload));
        }

        private IEnumerator FetchLatestSketchRoutine(bool forceDownload)
        {
            _isDownloading = true;
            string metaUrl = $"{serverBaseUrl}/api/latest";

            using (UnityWebRequest req = UnityWebRequest.Get(metaUrl))
            {
                req.timeout = 4;
                yield return req.SendWebRequest();

                if (req.result != UnityWebRequest.Result.Success)
                {
                    IsConnected = false;
                    if (forceDownload)
                    {
                        OnStatusMessage?.Invoke($"Cannot reach {serverBaseUrl} ({req.error})");
                    }
                    _isDownloading = false;
                    yield break;
                }

                IsConnected = true;
                LatestSketchResponse latest = JsonUtility.FromJson<LatestSketchResponse>(req.downloadHandler.text);
                if (latest == null || latest.sketch == null || string.IsNullOrEmpty(latest.sketch.id))
                {
                    if (forceDownload)
                    {
                        OnStatusMessage?.Invoke("Connected! Click 'Send to Meta Quest 3S' on Web Portal.");
                    }
                    _isDownloading = false;
                    yield break;
                }

                bool alreadyUpToDate =
                    !forceDownload &&
                    latest.revision == _lastSyncedRevision &&
                    latest.sketch.id == _lastSyncedSketchId;

                if (alreadyUpToDate)
                {
                    _isDownloading = false;
                    yield break;
                }

                // Always build image URL using the proven reachable serverBaseUrl (avoids VPN IP mismatches!)
                string directPngUrl = $"{serverBaseUrl}/storage/{latest.sketch.id}/sketch.png";

                using (UnityWebRequest texReq = UnityWebRequestTexture.GetTexture(directPngUrl, nonReadable: false))
                {
                    texReq.timeout = 10;
                    yield return texReq.SendWebRequest();

                    if (texReq.result != UnityWebRequest.Result.Success)
                    {
                        OnStatusMessage?.Invoke($"Image download failed: {texReq.error}");
                        _isDownloading = false;
                        yield break;
                    }

                    Texture2D downloadedTex = DownloadHandlerTexture.GetContent(texReq);
                    downloadedTex.wrapMode = TextureWrapMode.Clamp;
                    downloadedTex.filterMode = FilterMode.Bilinear;

                    _lastSyncedRevision = latest.revision;
                    _lastSyncedSketchId = latest.sketch.id;

                    CacheSketchOffline(downloadedTex, latest.sketch);
                    OnStatusMessage?.Invoke($"Synced '{latest.sketch.title}' ({downloadedTex.width}x{downloadedTex.height})");
                    OnSketchReceived?.Invoke(downloadedTex, latest.sketch);
                }
            }

            _isDownloading = false;
        }

        private void CheckUsbPushedSketch(bool forceLoad)
        {
            try
            {
                string dir = Path.Combine(Application.persistentDataPath, "Sketches");
                string metaPath = Path.Combine(dir, "companion_live.json");
                string pngPath = Path.Combine(dir, "companion_live.png");
                if (!File.Exists(metaPath) || !File.Exists(pngPath)) return;

                var dto = JsonUtility.FromJson<SyncedSketchDto>(File.ReadAllText(metaPath));
                if (dto == null) return;
                if (!forceLoad && dto.revision <= _lastUsbPushRevision && dto.id == _lastSyncedSketchId) return;

                byte[] bytes = File.ReadAllBytes(pngPath);
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!tex.LoadImage(bytes))
                {
                    Destroy(tex);
                    return;
                }
                tex.wrapMode = TextureWrapMode.Clamp;
                tex.filterMode = FilterMode.Bilinear;

                _lastUsbPushRevision = dto.revision;
                _lastSyncedSketchId = dto.id;
                OnStatusMessage?.Invoke($"Loaded '{dto.title}' via Direct Sync");
                OnSketchReceived?.Invoke(tex, dto);
            }
            catch { /* ignore */ }
        }

        private static void CacheSketchOffline(Texture2D tex, SyncedSketchDto meta)
        {
            try
            {
                string cacheDir = Path.Combine(Application.persistentDataPath, "Sketches");
                Directory.CreateDirectory(cacheDir);
                File.WriteAllBytes(Path.Combine(cacheDir, $"synced_{meta.id}.png"), tex.EncodeToPNG());
            }
            catch { /* ignore */ }
        }
    }
}
