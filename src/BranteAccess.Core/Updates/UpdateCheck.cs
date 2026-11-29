using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace BranteAccess.Core.Updates
{
    /// <summary>
    /// The launch update check: one background request for the mod's newest GitHub release,
    /// compared to the running version. The host starts it from Plugin.Awake; the module takes the
    /// one pending result at the main menu via <see cref="TakeUpdate"/>. Nothing is pending when
    /// the mod is up to date or ahead of the release (a dev build), or when the check fails - a
    /// failure is a log line only, since the player can do nothing about a network error at launch.
    /// Static and in Core on purpose: Core loads once, so the once-per-process latch and the
    /// pending result survive a module hot reload, which would otherwise re-announce on every F6.
    ///
    /// Transport: Windows' own curl.exe (System32, Windows 10 1803 and later), run hidden. The game
    /// runs Unity 2018.3's Mono, whose managed TLS stack (System.Net over UnityTLS) is the weakest
    /// link here: TLS 1.2 support and certificate verification against the Windows root store were
    /// still being fixed across Unity 2018.x, and GitHub refuses anything below TLS 1.2. curl.exe
    /// uses Schannel and the system root store, the same TLS the OS itself trusts. HttpWebRequest
    /// with TLS 1.2 switched on is the fallback for a Windows without curl.exe.
    /// </summary>
    public static class UpdateCheck
    {
        // The same release feed the installer reads; the tag names the version its zip carries.
        private const string ApiUrl = "https://api.github.com/repos/rashadnaqeeb/brante-access/releases/latest";
        // Generic client name: GitHub requires a User-Agent; nothing about the player is sent.
        private const string UserAgent = "BranteAccess-update-check";
        private const int ConnectTimeoutSeconds = 5;
        private const int MaxTimeSeconds = 10;
        // curl enforces MaxTimeSeconds itself; this is the backstop for a curl that never exits.
        private const int CurlKillMilliseconds = 15000;

        private static readonly Regex TagPattern = new Regex(
            "\"tag_name\"\\s*:\\s*\"([^\"]+)\"", RegexOptions.Compiled);

        private static bool _started;
        // Set once by the worker thread when a strictly newer release exists; consumed once.
        private static volatile string _available;

        /// <summary>Fetch the newest release version in the background and stage it if it is newer
        /// than <paramref name="currentVersion"/>. First call wins for the process.</summary>
        public static void Start(string currentVersion, Action<string> logInfo, Action<string> logWarning)
        {
            if (_started) return;
            _started = true;

            var worker = new Thread(() =>
            {
                try
                {
                    string json = Fetch(logInfo);
                    string latest = ParseLatestVersion(json);
                    if (latest == null)
                        logWarning("Update check: no release tag in the GitHub response");
                    else if (IsNewer(currentVersion, latest))
                    {
                        logInfo("Update check: " + latest + " is available (running " + currentVersion + ")");
                        _available = latest;
                    }
                    else
                        logInfo("Update check: no newer release (running " + currentVersion + ", newest release " + latest + ")");
                }
                catch (Exception ex)
                {
                    logWarning("Update check failed: " + ex.GetType().Name + ": " + ex.Message);
                }
            });
            worker.IsBackground = true;
            worker.Name = "BranteAccess update check";
            worker.Start();
        }

        /// <summary>Hand over the staged newer version exactly once (main thread). Null while the
        /// check is pending, after the handover, and always when no newer release exists.</summary>
        public static string TakeUpdate()
        {
            string version = _available;
            if (version != null) _available = null;
            return version;
        }

        /// <summary>The version the release JSON's tag names ("v1.2.0" and "1.2.0" both read
        /// "1.2.0"), or null when no tag is found.</summary>
        public static string ParseLatestVersion(string releaseJson)
        {
            if (releaseJson == null) return null;
            Match match = TagPattern.Match(releaseJson);
            if (!match.Success) return null;
            string tag = match.Groups[1].Value.Trim();
            if (tag.StartsWith("v", StringComparison.OrdinalIgnoreCase)) tag = tag.Substring(1);
            return tag.Length > 0 ? tag : null;
        }

        /// <summary>Whether <paramref name="latest"/> is strictly newer than
        /// <paramref name="current"/> by semantic-version precedence (numeric parts compared as
        /// numbers, missing parts read as 0, a pre-release below its release, build metadata
        /// ignored). Unparsable on either side is never newer: the check only ever speaks when it
        /// is sure.</summary>
        public static bool IsNewer(string current, string latest)
        {
            if (!SemVer.TryParse(current, out SemVer cur) || !SemVer.TryParse(latest, out SemVer lat))
                return false;
            return lat.CompareTo(cur) > 0;
        }

        private static string Fetch(Action<string> logInfo)
        {
            string curl = Path.Combine(Environment.SystemDirectory, "curl.exe");
            if (File.Exists(curl)) return FetchWithCurl(curl);
            logInfo("Update check: no curl.exe in " + Environment.SystemDirectory + ", using HttpWebRequest");
            return FetchWithWebRequest();
        }

        private static string FetchWithCurl(string curl)
        {
            var info = new ProcessStartInfo
            {
                FileName = curl,
                // -s quiet, -S but still report errors, -f fail on HTTP errors (404 = no release,
                // 403 = rate limited), -L follow a renamed repo's redirect.
                Arguments = "-s -S -f -L"
                    + " --connect-timeout " + ConnectTimeoutSeconds
                    + " --max-time " + MaxTimeSeconds
                    + " -H \"Accept: application/vnd.github+json\""
                    + " -A \"" + UserAgent + "\""
                    + " \"" + ApiUrl + "\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            using (var process = Process.Start(info))
            {
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(CurlKillMilliseconds))
                {
                    process.Kill();
                    throw new TimeoutException("curl.exe did not exit within " + CurlKillMilliseconds + " ms");
                }
                process.WaitForExit(); // drains the redirected streams
                if (process.ExitCode != 0)
                    throw new IOException("curl.exe exit code " + process.ExitCode + ": " + stderr.Result.Trim());
                return stdout.Result;
            }
        }

        private static string FetchWithWebRequest()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var request = (HttpWebRequest)WebRequest.Create(ApiUrl);
            request.UserAgent = UserAgent;
            request.Accept = "application/vnd.github+json";
            request.Timeout = MaxTimeSeconds * 1000;
            request.ReadWriteTimeout = MaxTimeSeconds * 1000;
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                return reader.ReadToEnd();
        }

        /// <summary>A parsed MAJOR.MINOR.PATCH[.n][-pre.release][+build] version.</summary>
        private struct SemVer : IComparable<SemVer>
        {
            private int[] _core;
            private string[] _pre; // null for a release

            public static bool TryParse(string text, out SemVer version)
            {
                version = default(SemVer);
                if (string.IsNullOrEmpty(text)) return false;
                string s = text.Trim();
                if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s.Substring(1);
                int plus = s.IndexOf('+');
                if (plus >= 0) s = s.Substring(0, plus);
                string pre = null;
                int dash = s.IndexOf('-');
                if (dash >= 0)
                {
                    pre = s.Substring(dash + 1);
                    s = s.Substring(0, dash);
                    if (pre.Length == 0) return false;
                }
                string[] parts = s.Split('.');
                if (parts.Length == 0 || parts.Length > 4) return false;
                var core = new int[parts.Length];
                for (int i = 0; i < parts.Length; i++)
                    if (!int.TryParse(parts[i], System.Globalization.NumberStyles.None,
                            System.Globalization.CultureInfo.InvariantCulture, out core[i]))
                        return false;
                version._core = core;
                version._pre = pre?.Split('.');
                return true;
            }

            public int CompareTo(SemVer other)
            {
                int n = Math.Max(_core.Length, other._core.Length);
                for (int i = 0; i < n; i++)
                {
                    int a = i < _core.Length ? _core[i] : 0;
                    int b = i < other._core.Length ? other._core[i] : 0;
                    if (a != b) return a.CompareTo(b);
                }
                if (_pre == null) return other._pre == null ? 0 : 1;
                if (other._pre == null) return -1;
                int m = Math.Min(_pre.Length, other._pre.Length);
                for (int i = 0; i < m; i++)
                {
                    bool aNum = int.TryParse(_pre[i], out int an);
                    bool bNum = int.TryParse(other._pre[i], out int bn);
                    int c = aNum && bNum ? an.CompareTo(bn)
                        : aNum ? -1
                        : bNum ? 1
                        : string.CompareOrdinal(_pre[i], other._pre[i]);
                    if (c != 0) return c;
                }
                return _pre.Length.CompareTo(other._pre.Length);
            }
        }
    }
}
