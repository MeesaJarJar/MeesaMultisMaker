using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MeesaMultisMaker.Utils
{
    /// <summary>
    /// Progress report for <see cref="ComfyNodeInstaller"/>. Fraction is
    /// 0..1 while a download runs, -1 when the step is indeterminate
    /// (git clone, pip install, waiting on the server).
    /// </summary>
    public sealed class NodeInstallProgress
    {
        public readonly string Message;
        public readonly double Fraction;
        public NodeInstallProgress(string message, double fraction)
        {
            Message = message;
            Fraction = fraction;
        }
    }

    /// <summary>Outcome of <see cref="ComfyNodeInstaller.InstallAsync"/>.</summary>
    public sealed class NodeInstallResult
    {
        /// <summary>Node-pack files (+ weights, if any) are in place server-side.</summary>
        public bool Success;
        /// <summary>A re-probe found one of the pack's loader nodes (no restart needed).</summary>
        public bool LoaderDetected;
        /// <summary>Files are in but the running server has not loaded them yet.</summary>
        public bool RestartRequired;
        /// <summary>Server is not on this machine: no local file ops were possible.</summary>
        public bool IsRemote;
        /// <summary>Human-readable log tail / manual steps when not successful.</summary>
        public string Details = string.Empty;
    }

    /// <summary>
    /// Describes one installable ComfyUI custom-node pack: which node
    /// classes it provides (for probing), where to fetch it (Manager
    /// keyword and/or git repo), and any pip requirements / weight files.
    /// Packs with no RepoUrl are Manager-only (install via the Manager
    /// API or manually by title).
    /// </summary>
    public sealed class NodePackSpec
    {
        public string Id;
        public string DisplayName;
        public string[] LoaderNodeClasses = new string[0];
        public string RepoUrl;
        public string DirName;
        public string ManagerTitle;
        public string RequirementsFile = "requirements.txt";
        public string WeightsUrl;
        public string WeightsSubdir = "";
        public string WeightsFileName = "";
        public long WeightsBytes;
    }

    /// <summary>
    /// Generalized one-click installer for ComfyUI custom-node packs.
    /// Same pattern as <see cref="ComfySamInstaller"/>: (a) ComfyUI-Manager
    /// API best-effort, (b) git clone into the local server's custom_nodes
    /// + pip install requirements, (c) optional weights download with
    /// .part + atomic move, (d) re-probe and report whether a server
    /// restart is still needed. Remote servers get manual steps (no local
    /// file access). All failures are returned as data, never thrown,
    /// except cancellation / unreachable server.
    /// </summary>
    public static class ComfyNodeInstaller
    {
        /// <summary>
        /// Required packs. RepoUrl is set only where the upstream repo is
        /// well-known; otherwise install goes through ComfyUI-Manager by
        /// title and the manual steps name that title.
        /// </summary>
        public static readonly List<NodePackSpec> RequiredPacks = new List<NodePackSpec>
        {
            new NodePackSpec
            {
                Id = "sam",
                DisplayName = "SAM (comfyui_segment_anything)",
                LoaderNodeClasses = ComfySamInstaller.LoaderNodeClasses,
                RepoUrl = ComfySamInstaller.PackRepoUrl,
                DirName = ComfySamInstaller.PackDirName,
                ManagerTitle = "comfyui_segment_anything",
                WeightsUrl = ComfySamInstaller.SamVitBUrl,
                WeightsSubdir = "sams",
                WeightsFileName = ComfySamInstaller.SamVitBFileName,
                WeightsBytes = ComfySamInstaller.SamVitBBytes,
            },
            new NodePackSpec
            {
                Id = "triposplat",
                DisplayName = "TripoSplat (ComfyUI-3D-Pack)",
                LoaderNodeClasses = new string[] { "TripoSplat", "TripoSG", "TripoSR", "TripoSRModelLoader" },
                RepoUrl = "https://github.com/MrForExample/ComfyUI-3D-Pack",
                DirName = "ComfyUI-3D-Pack",
                ManagerTitle = "ComfyUI-3D-Pack",
            },
            new NodePackSpec
            {
                Id = "hy3d",
                DisplayName = "Hy3D (ComfyUI-Hunyuan3DWrapper)",
                LoaderNodeClasses = new string[] { "Hy3DLoader", "Hunyuan3DLoader", "Hy3DModelLoader", "LoadHy3DModel" },
                RepoUrl = "https://github.com/kijai/ComfyUI-Hunyuan3DWrapper",
                DirName = "ComfyUI-Hunyuan3DWrapper",
                ManagerTitle = "ComfyUI-Hunyuan3DWrapper",
            },
            new NodePackSpec
            {
                Id = "unirig",
                DisplayName = "UniRig (ComfyUI-3D-Pack)",
                LoaderNodeClasses = new string[] { "UniRig", "UniRigLoader", "AutoRig" },
                RepoUrl = "https://github.com/MrForExample/ComfyUI-3D-Pack",
                DirName = "ComfyUI-3D-Pack",
                ManagerTitle = "ComfyUI-3D-Pack",
            },
            new NodePackSpec
            {
                Id = "flux2",
                DisplayName = "Flux 2 (GGUF / core update)",
                LoaderNodeClasses = new string[] { "UNETLoader", "Flux2Scheduler", "EmptyFlux2LatentImage", "Flux2Kontext" },
                RepoUrl = "https://github.com/city96/ComfyUI-GGUF",
                DirName = "ComfyUI-GGUF",
                ManagerTitle = "ComfyUI-GGUF",
            },
            new NodePackSpec
            {
                Id = "qwen-tts",
                DisplayName = "Qwen-TTS voice nodes",
                LoaderNodeClasses = new string[] { "Qwen3Loader", "Qwen3ASRLoader", "Qwen3ASRTranscribe", "Qwen3VoiceClone", "Qwen3VoiceDesign" },
                RepoUrl = "",
                DirName = "",
                ManagerTitle = "Qwen TTS / Qwen3 speech nodes",
            },
            new NodePackSpec
            {
                Id = "mtb",
                DisplayName = "mtb seamless nodes (comfy_mtb)",
                LoaderNodeClasses = new string[] { "SeamlessTile", "MTB_" },
                RepoUrl = "https://github.com/melMass/comfy_mtb",
                DirName = "comfy_mtb",
                ManagerTitle = "comfy_mtb",
            },
            new NodePackSpec
            {
                Id = "dlss",
                DisplayName = "DLSS nodes",
                LoaderNodeClasses = new string[] { "DLSS", "DlssUpscaler" },
                RepoUrl = "",
                DirName = "",
                ManagerTitle = "DLSS",
            },
            new NodePackSpec
            {
                Id = "autosegment",
                DisplayName = "autosegment nodes",
                LoaderNodeClasses = new string[] { "AutoSegment", "Auto_Segment" },
                RepoUrl = "",
                DirName = "",
                ManagerTitle = "autosegment",
            },
            new NodePackSpec
            {
                Id = "lora-trainer",
                DisplayName = "LoRA trainer (musubi-tuner)",
                LoaderNodeClasses = new string[] { "MusubiFluxKleinLoraTrainer", "LoraTrainer", "LoRATrainer" },
                RepoUrl = "",
                DirName = "",
                ManagerTitle = "LoRA trainer (musubi-tuner)",
            },
            new NodePackSpec
            {
                Id = "ollama",
                DisplayName = "Ollama nodes (comfyui-ollama)",
                LoaderNodeClasses = new string[] { "OllamaGenerateV2", "OllamaConnectivityV2", "OllamaOptionsV2", "OllamaGenerate" },
                RepoUrl = "https://github.com/stavsap/comfyui-ollama",
                DirName = "comfyui-ollama",
                ManagerTitle = "comfyui-ollama",
            },
        };

        public static NodePackSpec FindPack(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (var p in RequiredPacks)
            {
                if (string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) return p;
            }
            return null;
        }

        private static void Say(IProgress<NodeInstallProgress> progress, string message, double fraction)
        {
            try { if (progress != null) progress.Report(new NodeInstallProgress(message, fraction)); }
            catch { }
        }

        private static string NormBase(string baseUrl)
        {
            string b = (baseUrl ?? string.Empty).Trim().TrimEnd('/');
            if (b.Length == 0) b = AppConfig.ResolveComfyUrl(null);
            return b;
        }

        /// <summary>True when the URL points at this machine (so local file ops apply).</summary>
        public static bool IsLocalServer(string baseUrl)
        {
            return ComfySamInstaller.IsLocalServer(NormBase(baseUrl));
        }

        /// <summary>First loader class the server reports via /object_info, else null.</summary>
        public static async Task<string> ProbePackAsync(string baseUrl, NodePackSpec pack, CancellationToken ct)
        {
            if (pack == null) return null;
            string b = NormBase(baseUrl);
            using (var http = new HttpClient())
            {
                http.Timeout = TimeSpan.FromSeconds(10);
                foreach (string c in pack.LoaderNodeClasses)
                {
                    ct.ThrowIfCancellationRequested();
                    if (string.IsNullOrEmpty(c)) continue;
                    try
                    {
                        using (var r = await http.GetAsync(b + "/object_info/" + c, ct).ConfigureAwait(false))
                        {
                            if (!r.IsSuccessStatusCode) continue;
                            string body = await r.Content.ReadAsStringAsync().ConfigureAwait(false);
                            if (!string.IsNullOrEmpty(body) && body.IndexOf("\"" + c + "\"", StringComparison.Ordinal) >= 0)
                                return c;
                        }
                    }
                    catch { }
                }
            }
            // Prefix-style entries (e.g. "MTB_") match any reported class.
            try
            {
                using (var http = new HttpClient())
                {
                    http.Timeout = TimeSpan.FromSeconds(10);
                    using (var r = await http.GetAsync(b + "/object_info", ct).ConfigureAwait(false))
                    {
                        if (!r.IsSuccessStatusCode) return null;
                        string body = await r.Content.ReadAsStringAsync().ConfigureAwait(false);
                        if (string.IsNullOrEmpty(body)) return null;
                        foreach (string c in pack.LoaderNodeClasses)
                        {
                            if (string.IsNullOrEmpty(c)) continue;
                            if (c.EndsWith("_", StringComparison.Ordinal))
                            {
                                int i = body.IndexOf("\"" + c, StringComparison.Ordinal);
                                if (i >= 0) return c.TrimEnd('_') + "…";
                            }
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Full install flow for one pack. Throws only when the server is
        /// unreachable or the operation is cancelled; every install-step
        /// failure is folded into the returned result with manual steps.
        /// </summary>
        public static async Task<NodeInstallResult> InstallAsync(
            string baseUrl, NodePackSpec pack, IProgress<NodeInstallProgress> progress, CancellationToken ct)
        {
            var res = new NodeInstallResult();
            var log = new StringBuilder();
            if (pack == null)
            {
                res.Details = "Unknown node pack.";
                return res;
            }
            string b = NormBase(baseUrl);

            Say(progress, "Probing server…", -1);
            if (!await ServerReachableAsync(b, ct).ConfigureAwait(false))
            {
                res.Details = "ComfyUI is not reachable at " + b + ". Start the server first, then retry.";
                return res;
            }

            string already = await ProbePackAsync(b, pack, ct).ConfigureAwait(false);
            if (already != null)
            {
                res.Success = true;
                res.LoaderDetected = true;
                res.Details = "Found '" + already + "' (" + pack.DisplayName + " already installed).";
                return res;
            }

            // (a) ComfyUI-Manager API, best effort.
            bool managerTried = false;
            try { managerTried = await TryManagerInstallAsync(b, pack, progress, ct).ConfigureAwait(false); }
            catch { managerTried = false; }
            if (managerTried)
            {
                string via = await ProbePackAsync(b, pack, ct).ConfigureAwait(false);
                if (via != null)
                {
                    res.Success = true;
                    res.LoaderDetected = true;
                    res.Details = "Installed " + pack.DisplayName + " via ComfyUI-Manager; found '" + via + "'.";
                    return res;
                }
                log.AppendLine("ComfyUI-Manager accepted the install request but no loader is visible yet.");
            }

            bool local = IsLocalServer(b);
            res.IsRemote = !local;
            bool canGit = !string.IsNullOrEmpty(pack.RepoUrl) && !string.IsNullOrEmpty(pack.DirName);
            if (!local || !canGit)
            {
                res.Details = (!local
                        ? "The server (" + b + ") is not on this machine, so files cannot be installed automatically.\n\n"
                        : pack.DisplayName + " has no direct git source configured; install it through ComfyUI-Manager.\n\n")
                    + ManualStepsText(pack, !local);
                return res;
            }

            // (b) Local file install: resolve server root.
            Say(progress, "Installing " + pack.DisplayName + "…", -1);
            string root = await ComfySamInstaller.ResolveServerRootAsync(b, ct).ConfigureAwait(false);
            if (root == null)
            {
                res.Details = "Could not locate the local ComfyUI folder.\n\n" + ManualStepsText(pack, false);
                return res;
            }
            log.AppendLine("Server root: " + root);

            string packDir = Path.Combine(root, "custom_nodes", pack.DirName);
            if (!Directory.Exists(packDir))
            {
                Say(progress, "Installing " + pack.DisplayName + "… (cloning node pack)", -1);
                ProcOutcome clone = await GitCloneAsync(pack.RepoUrl, packDir, ct).ConfigureAwait(false);
                if (!clone.Ok)
                {
                    res.Details = "git clone failed" + (string.IsNullOrEmpty(clone.Error) ? "." : ": " + clone.Error)
                        + "\n\n" + ManualStepsText(pack, false);
                    return res;
                }
                log.AppendLine("Cloned " + pack.RepoUrl + ".");
            }
            else
            {
                log.AppendLine("Node pack already present: " + packDir);
            }

            string reqName = string.IsNullOrEmpty(pack.RequirementsFile) ? "requirements.txt" : pack.RequirementsFile;
            string req = Path.Combine(packDir, reqName);
            if (File.Exists(req))
            {
                Say(progress, "Installing " + pack.DisplayName + "… (python requirements)", -1);
                ProcOutcome pip = await PipInstallRequirementsAsync(root, req, ct).ConfigureAwait(false);
                if (!pip.Ok)
                {
                    // Non-fatal: deps may already be installed. The loader
                    // probe + restart prompt below is the real gate.
                    log.AppendLine("WARNING: pip install reported failure: " + pip.Error);
                }
                else
                {
                    log.AppendLine(reqName + " installed.");
                }
            }

            // (c) Optional weights.
            if (!string.IsNullOrEmpty(pack.WeightsUrl) && !string.IsNullOrEmpty(pack.WeightsFileName))
            {
                string modelsDir = Path.Combine(root, "models", pack.WeightsSubdir ?? string.Empty);
                string dest = Path.Combine(modelsDir, pack.WeightsFileName);
                bool haveWeights = false;
                try { haveWeights = File.Exists(dest) && new FileInfo(dest).Length > 10L * 1024L * 1024L; }
                catch { haveWeights = false; }
                if (!haveWeights)
                {
                    var frac = new Progress<double>(f => Say(progress, "Downloading " + pack.WeightsFileName + "…", f));
                    Say(progress, "Downloading " + pack.WeightsFileName + "…", 0);
                    try
                    {
                        await DownloadFileAsync(pack.WeightsUrl, dest, pack.WeightsBytes, frac, ct).ConfigureAwait(false);
                        log.AppendLine("Downloaded " + pack.WeightsFileName + ".");
                    }
                    catch (Exception ex)
                    {
                        res.Details = "Weights download failed: " + ex.Message + "\n\n" + ManualStepsText(pack, false);
                        return res;
                    }
                }
                else
                {
                    log.AppendLine("Weights already present: " + dest);
                }
            }

            // (d) Re-probe: a running server will not see new nodes until restart.
            Say(progress, "Probing server…", -1);
            string after = await ProbePackAsync(b, pack, ct).ConfigureAwait(false);
            res.Success = true;
            if (after != null)
            {
                res.LoaderDetected = true;
                res.Details = "Installed " + pack.DisplayName + "; found '" + after + "'. " + log;
            }
            else
            {
                res.RestartRequired = true;
                res.Details = "Restart the ComfyUI server to load " + pack.DisplayName + ".\n" + log;
            }
            return res;
        }

        /// <summary>
        /// Probe every required pack; install each missing one in order.
        /// Returns one result per pack that was attempted (installed packs
        /// are reported as successful without work).
        /// </summary>
        public static async Task<Dictionary<string, NodeInstallResult>> InstallAllMissingAsync(
            string baseUrl, IProgress<NodeInstallProgress> progress, CancellationToken ct)
        {
            var out_ = new Dictionary<string, NodeInstallResult>(StringComparer.OrdinalIgnoreCase);
            foreach (var pack in RequiredPacks)
            {
                ct.ThrowIfCancellationRequested();
                string found = null;
                try { found = await ProbePackAsync(baseUrl, pack, ct).ConfigureAwait(false); }
                catch { found = null; }
                if (found != null)
                {
                    out_[pack.Id] = new NodeInstallResult
                    {
                        Success = true,
                        LoaderDetected = true,
                        Details = "Found '" + found + "' (already installed)."
                    };
                    continue;
                }
                out_[pack.Id] = await InstallAsync(baseUrl, pack, progress, ct).ConfigureAwait(false);
            }
            return out_;
        }

        /// <summary>
        /// Poll until one of the pack's loaders appears (use after the user
        /// restarts the server). Returns the loader class name, or null on
        /// timeout/cancel.
        /// </summary>
        public static async Task<string> WaitForLoaderAsync(
            string baseUrl, NodePackSpec pack, int timeoutMs, IProgress<NodeInstallProgress> progress, CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                ct.ThrowIfCancellationRequested();
                string l = null;
                try { l = await ProbePackAsync(baseUrl, pack, ct).ConfigureAwait(false); }
                catch { l = null; }
                if (l != null) return l;
                Say(progress, "Waiting for server… (restart ComfyUI to load " + pack.DisplayName + ")", -1);
                try { await Task.Delay(2000, ct).ConfigureAwait(false); }
                catch { break; }
            }
            return null;
        }

        /// <summary>Copy-paste fallback for offline / remote / no-git cases.</summary>
        public static string ManualStepsText(NodePackSpec pack, bool isRemote)
        {
            var sb = new StringBuilder();
            if (isRemote)
                sb.AppendLine("The ComfyUI server is not on this machine, so install it there:");
            else
                sb.AppendLine("Install " + pack.DisplayName + " manually:");
            sb.AppendLine("1. In ComfyUI-Manager (\"Manager\" button), search for \"" + pack.ManagerTitle + "\" and Install.");
            if (!string.IsNullOrEmpty(pack.RepoUrl) && !string.IsNullOrEmpty(pack.DirName))
            {
                sb.AppendLine("   Or from a terminal in the ComfyUI folder:");
                sb.AppendLine("   git clone " + pack.RepoUrl + " custom_nodes\\" + pack.DirName);
                if (!string.IsNullOrEmpty(pack.RequirementsFile))
                    sb.AppendLine("   python_embeded\\python.exe -m pip install -r custom_nodes\\" + pack.DirName + "\\" + pack.RequirementsFile);
            }
            if (!string.IsNullOrEmpty(pack.WeightsUrl) && !string.IsNullOrEmpty(pack.WeightsFileName))
            {
                sb.AppendLine("2. Download weights:");
                sb.AppendLine("   " + pack.WeightsUrl);
                sb.AppendLine("   into ComfyUI\\models\\" + (pack.WeightsSubdir ?? string.Empty) + "\\" + pack.WeightsFileName);
            }
            sb.AppendLine("3. Restart the ComfyUI server, then retry the queued prompt.");
            return sb.ToString();
        }

        #region Steps

        private static async Task<bool> ServerReachableAsync(string baseUrl, CancellationToken ct)
        {
            try
            {
                using (var http = new HttpClient())
                {
                    http.Timeout = TimeSpan.FromSeconds(8);
                    using (var r = await http.GetAsync(baseUrl + "/system_stats", ct).ConfigureAwait(false))
                        return r.IsSuccessStatusCode;
                }
            }
            catch { return false; }
        }

        private sealed class ProcOutcome
        {
            public bool Ok;
            public string Error = string.Empty;
        }

        private static async Task<bool> TryManagerInstallAsync(
            string baseUrl, NodePackSpec pack, IProgress<NodeInstallProgress> progress, CancellationToken ct)
        {
            bool present = false;
            try
            {
                using (var http = new HttpClient())
                {
                    http.Timeout = TimeSpan.FromSeconds(5);
                    using (var r = await http.GetAsync(baseUrl + "/manager", ct).ConfigureAwait(false))
                        present = r.IsSuccessStatusCode;
                }
            }
            catch { return false; }
            if (!present) return false;

            Say(progress, "Installing " + pack.DisplayName + "… (via ComfyUI-Manager)", -1);
            string[] routes = new string[]
            {
                "/manager/install",
                "/manager/action",
                "/manager/customnode/install",
            };
            string[] payloads;
            if (!string.IsNullOrEmpty(pack.RepoUrl))
            {
                payloads = new string[]
                {
                    "{\"url\":\"" + pack.RepoUrl + "\"}",
                    "{\"repo_url\":\"" + pack.RepoUrl + "\",\"title\":\"" + pack.ManagerTitle + "\"}",
                };
            }
            else
            {
                payloads = new string[]
                {
                    "{\"title\":\"" + pack.ManagerTitle + "\"}",
                };
            }
            foreach (string route in routes)
            {
                foreach (string payload in payloads)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        using (var http = new HttpClient())
                        {
                            http.Timeout = TimeSpan.FromSeconds(90);
                            using (var content = new StringContent(payload, Encoding.UTF8, "application/json"))
                            using (var resp = await http.PostAsync(baseUrl + route, content, ct).ConfigureAwait(false))
                            {
                                if (resp.IsSuccessStatusCode) return true;
                            }
                        }
                    }
                    catch { }
                }
            }
            return false;
        }

        private static async Task<ProcOutcome> GitCloneAsync(string repoUrl, string destDir, CancellationToken ct)
        {
            var outcome = new ProcOutcome();
            try
            {
                string parent = Path.GetDirectoryName(destDir);
                if (!Directory.Exists(parent)) Directory.CreateDirectory(parent);
                if (Directory.Exists(destDir))
                {
                    outcome.Error = "destination already exists";
                    return outcome;
                }
                var psi = new ProcessStartInfo
                {
                    FileName = "git",
                    Arguments = "clone --depth 1 \"" + repoUrl + "\" \"" + destDir + "\"",
                    WorkingDirectory = parent,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = false,
                    RedirectStandardError = true,
                };
                using (var proc = new Process { StartInfo = psi })
                {
                    try { proc.Start(); }
                    catch (Exception ex)
                    {
                        outcome.Error = "git not found (" + ex.Message + ")";
                        return outcome;
                    }
                    var sw = Stopwatch.StartNew();
                    const int timeoutMs = 10 * 60 * 1000;
                    while (!proc.HasExited)
                    {
                        if (ct.IsCancellationRequested)
                        {
                            try { proc.Kill(); } catch { }
                            ct.ThrowIfCancellationRequested();
                        }
                        if (sw.ElapsedMilliseconds > timeoutMs)
                        {
                            try { proc.Kill(); } catch { }
                            outcome.Error = "timed out after 10 min";
                            return outcome;
                        }
                        try { if (proc.WaitForExit(500)) break; }
                        catch { break; }
                    }
                    string stderr = string.Empty;
                    try { stderr = proc.StandardError.ReadToEnd(); } catch { }
                    int code = -1;
                    try { code = proc.HasExited ? proc.ExitCode : -1; } catch { }
                    if (code != 0 || !Directory.Exists(destDir))
                    {
                        outcome.Error = (stderr ?? string.Empty).Trim();
                        if (outcome.Error.Length > 500) outcome.Error = outcome.Error.Substring(0, 500);
                        if (outcome.Error.Length == 0) outcome.Error = "exit " + code;
                        return outcome;
                    }
                    outcome.Ok = true;
                    return outcome;
                }
            }
            catch (Exception ex)
            {
                outcome.Error = ex.Message;
                return outcome;
            }
        }

        private static string FindServerPython(string serverRoot)
        {
            string[] cands = new string[]
            {
                Path.Combine(serverRoot, "python_embeded", "python.exe"),
                Path.Combine(serverRoot, "python_embed", "python.exe"),
                Path.Combine(serverRoot, "venv", "Scripts", "python.exe"),
                Path.Combine(serverRoot, ".venv", "Scripts", "python.exe"),
            };
            foreach (string p in cands)
            {
                try { if (File.Exists(p)) return p; }
                catch { }
            }
            return "python"; // PATH fallback
        }

        private static async Task<ProcOutcome> PipInstallRequirementsAsync(
            string serverRoot, string requirementsPath, CancellationToken ct)
        {
            var outcome = new ProcOutcome();
            try
            {
                string py = FindServerPython(serverRoot);
                string packDir = Path.GetDirectoryName(requirementsPath);
                var psi = new ProcessStartInfo
                {
                    FileName = py,
                    Arguments = "-m pip install -r \"" + requirementsPath + "\"",
                    WorkingDirectory = packDir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = false,
                    RedirectStandardError = true,
                };
                using (var proc = new Process { StartInfo = psi })
                {
                    try { proc.Start(); }
                    catch (Exception ex)
                    {
                        outcome.Error = "could not launch python (" + ex.Message + ")";
                        return outcome;
                    }
                    var sw = Stopwatch.StartNew();
                    const int timeoutMs = 15 * 60 * 1000;
                    while (!proc.HasExited)
                    {
                        if (ct.IsCancellationRequested)
                        {
                            try { proc.Kill(); } catch { }
                            ct.ThrowIfCancellationRequested();
                        }
                        if (sw.ElapsedMilliseconds > timeoutMs)
                        {
                            try { proc.Kill(); } catch { }
                            outcome.Error = "timed out after 15 min";
                            return outcome;
                        }
                        try { if (proc.WaitForExit(1000)) break; }
                        catch { break; }
                    }
                    string stderr = string.Empty;
                    try { stderr = proc.StandardError.ReadToEnd(); } catch { }
                    int code = -1;
                    try { code = proc.HasExited ? proc.ExitCode : -1; } catch { }
                    if (code != 0)
                    {
                        outcome.Error = (stderr ?? string.Empty).Trim();
                        if (outcome.Error.Length > 500) outcome.Error = outcome.Error.Substring(0, 500);
                        if (outcome.Error.Length == 0) outcome.Error = "exit " + code;
                        return outcome;
                    }
                    outcome.Ok = true;
                    return outcome;
                }
            }
            catch (Exception ex)
            {
                outcome.Error = ex.Message;
                return outcome;
            }
        }

        private static async Task DownloadFileAsync(
            string url, string dest, long expectedBytes, IProgress<double> fraction, CancellationToken ct)
        {
            string dir = Path.GetDirectoryName(dest);
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            string tmp = dest + ".part";
            using (var http = new HttpClient())
            {
                http.Timeout = TimeSpan.FromHours(2);
                using (var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                {
                    resp.EnsureSuccessStatusCode();
                    long total = resp.Content.Headers.ContentLength ?? expectedBytes;
                    using (var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true))
                    {
                        byte[] buf = new byte[1 << 16];
                        long done = 0;
                        int n;
                        while ((n = await src.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false)) > 0)
                        {
                            await dst.WriteAsync(buf, 0, n, ct).ConfigureAwait(false);
                            done += n;
                            if (fraction != null && total > 0)
                            {
                                double f = (double)done / (double)total;
                                if (f > 1.0) f = 1.0;
                                try { fraction.Report(f); } catch { }
                            }
                        }
                    }
                }
            }
            if (File.Exists(dest)) File.Delete(dest);
            File.Move(tmp, dest);
        }

        #endregion
    }
}
