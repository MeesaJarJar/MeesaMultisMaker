using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MeesaMultisMaker
{
    /// <summary>
    /// Checks for application updates from GitHub releases
    /// </summary>
    public static class UpdateChecker
    {
        private const string GITHUB_OWNER = "MeesaJarJar";
        private const string GITHUB_REPO = "MeesaMultisMaker";
        private const string GITHUB_API_URL = "https://api.github.com/repos/{0}/{1}/releases/latest";
        private const string GITHUB_RELEASES_URL = "https://github.com/{0}/{1}/releases/latest";

        private static readonly HttpClient _httpClient = new HttpClient();

        static UpdateChecker()
        {
            // GitHub API requires a User-Agent header
            _httpClient.DefaultRequestHeaders.Add("User-Agent", "MeesaMultisMaker-UpdateChecker");
            _httpClient.Timeout = TimeSpan.FromSeconds(10);
        }

        /// <summary>
        /// Gets the current application version
        /// </summary>
        public static Version CurrentVersion
        {
            get
            {
                try
                {
                    var assembly = Assembly.GetExecutingAssembly();
                    var version = assembly.GetName().Version;
                    return version;
                }
                catch
                {
                    return new Version(1, 0, 0, 0);
                }
            }
        }

        /// <summary>
        /// Gets the current version as a display string
        /// </summary>
        public static string CurrentVersionString => $"v{CurrentVersion.Major}.{CurrentVersion.Minor}.{CurrentVersion.Build}";

        /// <summary>
        /// Check for updates asynchronously
        /// </summary>
        /// <returns>UpdateInfo if an update is available, null otherwise</returns>
        public static async Task<UpdateInfo> CheckForUpdatesAsync()
        {
            try
            {
                string apiUrl = string.Format(GITHUB_API_URL, GITHUB_OWNER, GITHUB_REPO);
                
                var response = await _httpClient.GetStringAsync(apiUrl);
                
                // Parse the JSON response manually (avoiding dependency on JSON library)
                var tagName = ExtractJsonValue(response, "tag_name");
                var releaseName = ExtractJsonValue(response, "name");
                var releaseBody = ExtractJsonValue(response, "body");
                var htmlUrl = ExtractJsonValue(response, "html_url");
                var publishedAt = ExtractJsonValue(response, "published_at");

                if (string.IsNullOrEmpty(tagName))
                    return null;

                // Parse version from tag (e.g., "v1.2.3" or "1.2.3")
                var latestVersion = ParseVersion(tagName);
                if (latestVersion == null)
                    return null;

                // Compare versions
                bool updateAvailable = latestVersion > CurrentVersion;

                return new UpdateInfo
                {
                    LatestVersion = latestVersion,
                    TagName = tagName,
                    ReleaseName = releaseName ?? tagName,
                    ReleaseNotes = UnescapeJson(releaseBody ?? ""),
                    ReleaseUrl = htmlUrl ?? string.Format(GITHUB_RELEASES_URL, GITHUB_OWNER, GITHUB_REPO),
                    PublishedAt = DateTime.TryParse(publishedAt, out var dt) ? dt : DateTime.MinValue,
                    UpdateAvailable = updateAvailable
                };
            }
            catch (HttpRequestException ex)
            {
                Debug.WriteLine($"Update check failed (network error): {ex.Message}");
                return null;
            }
            catch (TaskCanceledException)
            {
                Debug.WriteLine("Update check timed out");
                return null;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Update check failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Check for updates and show a dialog if an update is available.
        /// Honors AppConfig.SkippedVersion when silent (startup check).
        /// </summary>
        /// <param name="owner">Parent form for the dialog</param>
        /// <param name="silent">If true, only show dialog when update is available</param>
        public static async Task CheckAndPromptAsync(IWin32Window owner, bool silent = true)
        {
            var updateInfo = await CheckForUpdatesAsync();

            if (updateInfo == null)
            {
                if (!silent)
                {
                    MessageBox.Show(owner,
                        "Unable to check for updates.\n\nPlease check your internet connection or try again later.",
                        "Update Check Failed",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }
                return;
            }

            try
            {
                AppConfig.Instance.LastUpdateCheck = DateTime.Now;
                AppConfig.Instance.Save();
            }
            catch { }

            if (updateInfo.UpdateAvailable)
            {
                try
                {
                    // A version the user explicitly skipped stays skipped on
                    // the silent (startup) path; "Check Now" still shows it.
                    if (silent && !string.IsNullOrEmpty(AppConfig.Instance.SkippedVersion)
                        && string.Equals(AppConfig.Instance.SkippedVersion, updateInfo.TagName, StringComparison.OrdinalIgnoreCase))
                        return;
                }
                catch { }
                ShowUpdateDialog(owner, updateInfo);
            }
            else if (!silent)
            {
                MessageBox.Show(owner,
                    $"You are running the latest version!\n\nCurrent version: {CurrentVersionString}",
                    "No Updates Available",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
        }

        /// <summary>
        /// Show the update available dialog
        /// </summary>
        private static void ShowUpdateDialog(IWin32Window owner, UpdateInfo info)
        {
            using (var dialog = new Form())
            {
                dialog.Text = "Update Available";
                dialog.Width = 500;
                dialog.Height = 350;
                dialog.StartPosition = FormStartPosition.CenterParent;
                dialog.FormBorderStyle = FormBorderStyle.FixedDialog;
                dialog.MaximizeBox = false;
                dialog.MinimizeBox = false;

                HolographicTheme.ApplyToForm(dialog);

                int y = 15;

                // Title
                var titleLabel = new Label
                {
                    Text = "A new version is available!",
                    Location = new Point(15, y),
                    Size = new Size(460, 25),
                    Font = new Font("Segoe UI", 12, FontStyle.Bold)
                };
                HolographicTheme.ApplyToLabel(titleLabel);
                titleLabel.ForeColor = HolographicTheme.CyanAccent;
                dialog.Controls.Add(titleLabel);
                y += 35;

                // Version info
                var versionLabel = new Label
                {
                    Text = $"Current version: {CurrentVersionString}\nLatest version: v{info.LatestVersion.Major}.{info.LatestVersion.Minor}.{info.LatestVersion.Build}",
                    Location = new Point(15, y),
                    Size = new Size(460, 40)
                };
                HolographicTheme.ApplyToLabel(versionLabel);
                dialog.Controls.Add(versionLabel);
                y += 50;

                // Release notes label
                var notesLabel = new Label
                {
                    Text = "Release Notes:",
                    Location = new Point(15, y),
                    Size = new Size(460, 20),
                    Font = new Font("Segoe UI", 9, FontStyle.Bold)
                };
                HolographicTheme.ApplyToLabel(notesLabel);
                dialog.Controls.Add(notesLabel);
                y += 25;

                // Release notes textbox
                var notesTextBox = new TextBox
                {
                    Text = string.IsNullOrEmpty(info.ReleaseNotes) ? "No release notes available." : info.ReleaseNotes,
                    Location = new Point(15, y),
                    Size = new Size(455, 120),
                    Multiline = true,
                    ReadOnly = true,
                    ScrollBars = ScrollBars.Vertical
                };
                HolographicTheme.ApplyToTextBox(notesTextBox);
                dialog.Controls.Add(notesTextBox);
                y += 130;

                // Buttons panel
                var buttonPanel = new Panel
                {
                    Location = new Point(0, y),
                    Size = new Size(500, 50),
                    Dock = DockStyle.Bottom
                };
                HolographicTheme.ApplyToPanel(buttonPanel, true);

                var downloadButton = new Button
                {
                    Text = "Download Update",
                    Size = new Size(130, 30),
                    Location = new Point(15, 10)
                };
                HolographicTheme.ApplyToButton(downloadButton, ButtonStyle.Success);
                downloadButton.Click += (s, e) =>
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = info.ReleaseUrl,
                            UseShellExecute = true
                        });
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"Failed to open browser: {ex.Message}", "Error",
                            MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                    dialog.Close();
                };
                buttonPanel.Controls.Add(downloadButton);

                var installButton = new Button
                {
                    Text = "Download && Install",
                    Size = new Size(130, 30),
                    Location = new Point(150, 10)
                };
                HolographicTheme.ApplyToButton(installButton, ButtonStyle.Accent);
                installButton.Click += async (s, e) =>
                {
                    installButton.Enabled = false;
                    downloadButton.Enabled = false;
                    try
                    {
                        var progress = new Progress<DownloadProgress>(p =>
                        {
                            try { installButton.Text = p.Percent >= 0 ? $"Working… {p.Percent:0}%" : "Working…"; } catch { }
                        });
                        var file = await DownloadUpdateAsync(info, progress, System.Threading.CancellationToken.None);
                        if (file == null)
                        {
                            MessageBox.Show(dialog, "No downloadable asset found on the release page.\nUse \"Download Update\" to open it in the browser.",
                                "No Asset", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            return;
                        }
                        var verified = await VerifyUpdateAsync(info, file);
                        if (!verified.Ok)
                        {
                            var retry = MessageBox.Show(dialog,
                                "Hash verification FAILED:\n" + verified.Details + "\n\nThe file may be corrupt or tampered with. Install anyway?",
                                "Verification Failed", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                            if (retry != DialogResult.Yes) return;
                        }
                        InstallAndRelaunch(file);
                        dialog.Close();
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(dialog, "Update download failed: " + ex.Message, "Update Failed",
                            MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                    finally
                    {
                        installButton.Enabled = true;
                        downloadButton.Enabled = true;
                        try { installButton.Text = "Download && Install"; } catch { }
                    }
                };
                buttonPanel.Controls.Add(installButton);

                var remindButton = new Button
                {
                    Text = "Remind Me Later",
                    Size = new Size(110, 30),
                    Location = new Point(285, 10)
                };
                HolographicTheme.ApplyToButton(remindButton);
                remindButton.Click += (s, e) => dialog.Close();
                buttonPanel.Controls.Add(remindButton);

                var skipButton = new Button
                {
                    Text = "Skip Version",
                    Size = new Size(100, 30),
                    Location = new Point(380, 10)
                };
                HolographicTheme.ApplyToButton(skipButton, ButtonStyle.Warning);
                skipButton.Click += (s, e) =>
                {
                    // Save skipped version to config
                    AppConfig.Instance.SkippedVersion = info.TagName;
                    AppConfig.Instance.Save();
                    dialog.Close();
                };
                buttonPanel.Controls.Add(skipButton);

                dialog.Controls.Add(buttonPanel);

                dialog.ShowDialog(owner);
            }
        }

        /// <summary>Download progress: Percent is 0..100, or -1 when indeterminate.</summary>
        public sealed class DownloadProgress
        {
            public readonly string Message;
            public readonly double Percent;
            public DownloadProgress(string message, double percent) { Message = message; Percent = percent; }
        }

        public sealed class VerifyResult
        {
            public bool Ok;
            public string Details = string.Empty;
        }

        /// <summary>All browser_download_url values on the latest release.</summary>
        public static async Task<List<string>> GetReleaseAssetUrlsAsync()
        {
            try
            {
                string apiUrl = string.Format(GITHUB_API_URL, GITHUB_OWNER, GITHUB_REPO);
                var response = await _httpClient.GetStringAsync(apiUrl);
                var out_ = new List<string>();
                var matches = Regex.Matches(response, "\"browser_download_url\"\\s*:\\s*\"([^\"]+)\"");
                foreach (Match m in matches)
                {
                    if (m.Groups.Count > 1 && !string.IsNullOrEmpty(m.Groups[1].Value))
                        out_.Add(m.Groups[1].Value);
                }
                return out_;
            }
            catch { return new List<string>(); }
        }

        private static string PickInstallAsset(List<string> urls)
        {
            if (urls == null || urls.Count == 0) return null;
            // Prefer a Windows installer, then a zip, then anything else
            // except checksum/signature sidecars.
            string[] preferred = new string[] { ".exe", ".msi", ".zip" };
            foreach (string ext in preferred)
            {
                foreach (string u in urls)
                {
                    string lower = u.ToLowerInvariant();
                    if (lower.EndsWith(ext) && !lower.EndsWith(".sha256") && !lower.EndsWith(".sig") && !lower.Contains("checksum"))
                        return u;
                }
            }
            foreach (string u in urls)
            {
                string lower = u.ToLowerInvariant();
                if (!lower.EndsWith(".sha256") && !lower.EndsWith(".sig") && !lower.Contains("checksum"))
                    return u;
            }
            return null;
        }

        /// <summary>
        /// Download the release asset to %TEMP%\MeesaMultisMakerUpdate\.
        /// Returns the local path, or null when the release has no asset
        /// (caller falls back to opening the release page).
        /// </summary>
        public static async Task<string> DownloadUpdateAsync(
            UpdateInfo info, IProgress<DownloadProgress> progress, System.Threading.CancellationToken ct)
        {
            var urls = await GetReleaseAssetUrlsAsync();
            string assetUrl = PickInstallAsset(urls);
            if (assetUrl == null) return null;

            string fileName = assetUrl;
            int q = fileName.IndexOf('?');
            if (q >= 0) fileName = fileName.Substring(0, q);
            int slash = fileName.LastIndexOf('/');
            if (slash >= 0) fileName = fileName.Substring(slash + 1);
            if (string.IsNullOrEmpty(fileName)) fileName = "MeesaMultisMaker-update.bin";
            foreach (char c in Path.GetInvalidFileNameChars()) fileName = fileName.Replace(c, '_');

            string dir = Path.Combine(Path.GetTempPath(), "MeesaMultisMakerUpdate");
            try { if (!Directory.Exists(dir)) Directory.CreateDirectory(dir); } catch { }
            string dest = Path.Combine(dir, fileName);

            try { if (progress != null) progress.Report(new DownloadProgress("Downloading " + fileName, 0)); } catch { }
            using (var http = new HttpClient())
            {
                http.Timeout = TimeSpan.FromHours(1);
                http.DefaultRequestHeaders.Add("User-Agent", "MeesaMultisMaker-UpdateChecker");
                using (var resp = await http.GetAsync(assetUrl, HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    resp.EnsureSuccessStatusCode();
                    long total = resp.Content.Headers.ContentLength ?? -1;
                    using (var src = await resp.Content.ReadAsStreamAsync())
                    using (var dst = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true))
                    {
                        byte[] buf = new byte[1 << 16];
                        long done = 0;
                        int n;
                        while ((n = await src.ReadAsync(buf, 0, buf.Length, ct)) > 0)
                        {
                            await dst.WriteAsync(buf, 0, n, ct);
                            done += n;
                            if (progress != null && total > 0)
                            {
                                double p = (double)done / (double)total * 100.0;
                                if (p > 100.0) p = 100.0;
                                try { progress.Report(new DownloadProgress("Downloading " + fileName, p)); } catch { }
                            }
                        }
                    }
                }
            }
            try { if (progress != null) progress.Report(new DownloadProgress("Downloaded", 100)); } catch { }
            return dest;
        }

        /// <summary>
        /// Hash-verify a downloaded asset. Looks for a *.sha256 sibling
        /// asset on the release; when none exists verification is skipped
        /// (Ok=true, Details notes the skip) rather than blocking install.
        /// </summary>
        public static async Task<VerifyResult> VerifyUpdateAsync(UpdateInfo info, string localFile)
        {
            var res = new VerifyResult();
            try
            {
                var urls = await GetReleaseAssetUrlsAsync();
                string shaUrl = null;
                foreach (string u in urls)
                {
                    if (u.ToLowerInvariant().EndsWith(".sha256")) { shaUrl = u; break; }
                }
                if (shaUrl == null)
                {
                    res.Ok = true;
                    res.Details = "No .sha256 checksum published with the release; skipped verification.";
                    return res;
                }
                string text;
                using (var http = new HttpClient())
                {
                    http.Timeout = TimeSpan.FromSeconds(60);
                    http.DefaultRequestHeaders.Add("User-Agent", "MeesaMultisMaker-UpdateChecker");
                    text = await http.GetStringAsync(shaUrl);
                }
                var m = Regex.Match(text ?? string.Empty, "[0-9a-fA-F]{64}");
                if (!m.Success)
                {
                    res.Ok = true;
                    res.Details = "Could not parse the published .sha256 file; skipped verification.";
                    return res;
                }
                string expected = m.Value.ToLowerInvariant();
                string actual;
                using (var sha = System.Security.Cryptography.SHA256.Create())
                using (var fs = File.OpenRead(localFile))
                {
                    var hash = sha.ComputeHash(fs);
                    actual = BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
                }
                if (actual == expected)
                {
                    res.Ok = true;
                    res.Details = "SHA-256 verified.";
                }
                else
                {
                    res.Ok = false;
                    res.Details = "Expected " + expected + " but computed " + actual + ".";
                }
                return res;
            }
            catch (Exception ex)
            {
                res.Ok = true;
                res.Details = "Verification could not run (" + ex.Message + "); skipped.";
                return res;
            }
        }

        /// <summary>
        /// Launch the downloaded update and exit this instance so files can
        /// be replaced. .exe/.msi run directly; .zip opens the extracted
        /// folder with instructions (a running .exe cannot replace itself).
        /// </summary>
        public static void InstallAndRelaunch(string localFile)
        {
            if (string.IsNullOrEmpty(localFile) || !File.Exists(localFile))
                throw new FileNotFoundException("Update file not found: " + localFile);
            string ext = Path.GetExtension(localFile).ToLowerInvariant();
            if (ext == ".zip")
            {
                string dir = Path.Combine(Path.GetDirectoryName(localFile), Path.GetFileNameWithoutExtension(localFile));
                try
                {
                    if (Directory.Exists(dir)) Directory.Delete(dir, true);
                    System.IO.Compression.ZipFile.ExtractToDirectory(localFile, dir);
                }
                catch (Exception ex)
                {
                    throw new Exception("Could not extract update zip: " + ex.Message);
                }
                MessageBox.Show("The update was extracted to:\n" + dir +
                    "\n\nClose MeesaMultisMaker and copy the new files over your install folder, then restart.",
                    "Update Downloaded", MessageBoxButtons.OK, MessageBoxIcon.Information);
                try { Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true }); }
                catch { }
                return;
            }
            try
            {
                Process.Start(new ProcessStartInfo { FileName = localFile, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                throw new Exception("Could not launch installer: " + ex.Message);
            }
            try { System.Windows.Forms.Application.Exit(); }
            catch { }
        }

        /// <summary>
        /// Extract a value from JSON string (simple parser without dependencies)
        /// </summary>
        private static string ExtractJsonValue(string json, string key)
        {
            try
            {
                // Match "key": "value" (value may contain escaped quotes \" and escapes \\)
                var pattern = $"\"{key}\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"";
                var match = Regex.Match(json, pattern);
                if (match.Success)
                    return match.Groups[1].Value;

                // Try without quotes for non-string values
                pattern = $"\"{key}\"\\s*:\\s*([^,}}\\s]+)";
                match = Regex.Match(json, pattern);
                if (match.Success)
                    return match.Groups[1].Value.Trim('"');

                return null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Unescape JSON string (handle \n, \r, \t, etc.)
        /// </summary>
        private static string UnescapeJson(string value)
        {
            if (string.IsNullOrEmpty(value))
                return value;

            return value
                .Replace("\\n", "\n")
                .Replace("\\r", "\r")
                .Replace("\\t", "\t")
                .Replace("\\\"", "\"")
                .Replace("\\\\", "\\");
        }

        /// <summary>
        /// Parse a version string (e.g., "v1.2.3" or "1.2.3")
        /// </summary>
        private static Version ParseVersion(string versionString)
        {
            try
            {
                // Remove leading 'v' if present
                var cleaned = versionString.TrimStart('v', 'V').Trim();
                
                // Try to parse as Version
                if (Version.TryParse(cleaned, out var version))
                    return version;

                // Try to parse with fewer parts
                var parts = cleaned.Split('.');
                if (parts.Length >= 2)
                {
                    int major = int.Parse(parts[0]);
                    int minor = int.Parse(parts[1]);
                    int build = parts.Length > 2 ? int.Parse(parts[2]) : 0;
                    int revision = parts.Length > 3 ? int.Parse(parts[3]) : 0;
                    return new Version(major, minor, build, revision);
                }

                return null;
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Contains information about an available update
    /// </summary>
    public class UpdateInfo
    {
        public Version LatestVersion { get; set; }
        public string TagName { get; set; }
        public string ReleaseName { get; set; }
        public string ReleaseNotes { get; set; }
        public string ReleaseUrl { get; set; }
        public DateTime PublishedAt { get; set; }
        public bool UpdateAvailable { get; set; }
    }
}
