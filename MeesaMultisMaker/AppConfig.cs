using System;
using System.Collections.Generic;
using System.IO;
using System.Xml.Serialization;
using MeesaMultisMaker.ThreeD;

namespace MeesaMultisMaker
{
    /// <summary>
    /// Centralized application configuration management.
    /// Stores all user-configurable settings in an XML file.
    /// </summary>
    public class AppConfig
    {
        private static AppConfig _instance;
        private static readonly object _lock = new object();
        private static string _configFilePath;

        /// <summary>
        /// Creates a config with defaults. Explicit construction (not just
        /// property initializers) guarantees <see cref="GlbExport"/> is
        /// non-null when an older config.xml has no &lt;GlbExport&gt; element.
        /// </summary>
        public AppConfig()
        {
            GlbExport = new GlbExportSettings();
        }

        /// <summary>
        /// Gets the singleton instance of AppConfig
        /// </summary>
        public static AppConfig Instance
        {
            get
            {
                if (_instance == null)
                {
                    lock (_lock)
                    {
                        if (_instance == null)
                        {
                            _configFilePath = Path.Combine(
                                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                                "MeesaMultisMaker",
                                "config.xml");
                            _instance = Load();
                        }
                    }
                }
                return _instance;
            }
        }

        // ===== PATH SETTINGS =====

        /// <summary>
        /// Path to the Ultima Online MUL files folder (contains art.mul, map0.mul, etc.)
        /// </summary>
        public string MulFolderPath { get; set; } = "";

        /// <summary>
        /// Path to the PNG art files folder (UOFItems or similar)
        /// </summary>
        public string ArtFolderPath { get; set; } = "";

        /// <summary>
        /// List of common UO installation paths to search
        /// </summary>
        public List<string> UOSearchPaths { get; set; } = new List<string>
        {
            @"C:\Program Files (x86)\Electronic Arts\Ultima Online Classic",
            @"C:\Program Files (x86)\UOForever\UO",
            @"C:\Program Files (x86)\Electronic Arts\Ultima Online",
            @"C:\Program Files\Electronic Arts\Ultima Online Classic",
            @"C:\UO",
            @"C:\Ultima Online"
        };

        // ===== COMFYUI SETTINGS =====

        /// <summary>
        /// Selected AI backend
        /// </summary>
        public AIBackend SelectedAIBackend { get; set; } = AIBackend.ComfyUI;

        /// <summary>
        /// ComfyUI server URL (active profile).
        /// Per-caller overrides win: callers that need a different server
        /// pass their own URL explicitly; this is the default.
        /// </summary>
        public string ComfyUIUrl { get; set; } = "http://localhost:8188";

        /// <summary>
        /// Saved ComfyUI server URL profiles shown in Settings.
        /// The active <see cref="ComfyUIUrl"/> is always kept in this list on Save.
        /// </summary>
        public List<string> ComfyUIUrlProfiles { get; set; } = new List<string>
        {
            "http://localhost:8188",
            "http://127.0.0.1:8188"
        };

        /// <summary>
        /// Returns the caller override when non-empty, else the configured default.
        /// </summary>
        public string ResolveComfyUIUrl(string callerOverride)
        {
            if (!string.IsNullOrWhiteSpace(callerOverride))
                return callerOverride.Trim().TrimEnd('/');
            if (!string.IsNullOrWhiteSpace(ComfyUIUrl))
                return ComfyUIUrl.Trim().TrimEnd('/');
            return "http://localhost:8188";
        }

        /// <summary>
        /// Static helper for call sites without an instance handy.
        /// Falls back to localhost when config is unavailable.
        /// </summary>
        public static string ResolveComfyUrl(string callerOverride)
        {
            try { return Instance.ResolveComfyUIUrl(callerOverride); }
            catch { return string.IsNullOrWhiteSpace(callerOverride) ? "http://localhost:8188" : callerOverride.Trim().TrimEnd('/'); }
        }

        /// <summary>
        /// Absolute path to the ComfyUI server's output folder (the one /view
        /// serves). The 3D Editor writes GLBs under &lt;this&gt;/3d so they can be
        /// fetched back; empty means auto-detect (known install roots, then
        /// the server's /internal/folder_paths endpoint). Settings UI is free
        /// to edit it; the GLB dialog only displays it read-only.
        /// </summary>
        public string ComfyUIOutputDir { get; set; } = "";

        /// <summary>
        /// Hostname bound by localhost-only sidecars (LlamaEngine,
        /// VisionEngine, AudioGates). "127.0.0.1" default; configurable
        /// for machines where loopback must be named differently.
        /// </summary>
        public string SidecarHost { get; set; } = "127.0.0.1";

        public static string LoopbackHost
        {
            get
            {
                try
                {
                    string h = Instance.SidecarHost;
                    return string.IsNullOrWhiteSpace(h) ? "127.0.0.1" : h.Trim();
                }
                catch { return "127.0.0.1"; }
            }
        }

        /// <summary>
        /// Default positive prompt for AI generation
        /// </summary>
        public string DefaultPrompt { get; set; } = "cave surrounded by deep pools of blue glacial water and cliffs of ice, top down aerial view";

        /// <summary>
        /// Default negative prompt for AI generation
        /// </summary>
        public string DefaultNegativePrompt { get; set; } = "blurry, low quality, distorted, text, watermark";

        /// <summary>
        /// Default number of steps for AI generation
        /// </summary>
        public int DefaultSteps { get; set; } = 23;

        /// <summary>
        /// Default CFG scale for AI generation
        /// </summary>
        public double DefaultCFG { get; set; } = 6.0;

        /// <summary>
        /// Default denoise strength for AI generation
        /// </summary>
        public double DefaultDenoise { get; set; } = 0.70;

        /// <summary>
        /// Default sampler for AI generation
        /// </summary>
        public string DefaultSampler { get; set; } = "lcm";

        /// <summary>
        /// Default scheduler for AI generation
        /// </summary>
        public string DefaultScheduler { get; set; } = "ddim_uniform";

        /// <summary>
        /// Default resolution for AI generation
        /// </summary>
        public int DefaultResolution { get; set; } = 1536;

        // ===== CONTROLNET SETTINGS =====

        /// <summary>
        /// Whether to use the ControlNet depth workflow instead of standard img2img
        /// </summary>
        public bool UseControlNet { get; set; } = true;

        /// <summary>
        /// ControlNet model file name
        /// </summary>
        public string ControlNetModel { get; set; } = @"1.5\control_v11f1p_sd15_depth_fp16.safetensors";

        /// <summary>
        /// ControlNet conditioning strength
        /// </summary>
        public double ControlNetStrength { get; set; } = 0.5;

        /// <summary>
        /// ControlNet start percent
        /// </summary>
        public double ControlNetStartPercent { get; set; } = 0.0;

        /// <summary>
        /// ControlNet end percent
        /// </summary>
        public double ControlNetEndPercent { get; set; } = 1.0;

        /// <summary>
        /// Image blur radius for ControlNet preprocessing
        /// </summary>
        public int ControlNetBlurRadius { get; set; } = 7;

        /// <summary>
        /// Image blur sigma for ControlNet preprocessing
        /// </summary>
        public double ControlNetBlurSigma { get; set; } = 5.0;

        /// <summary>
        /// Background removal threshold for MeesaJarJar node
        /// </summary>
        public double ControlNetBGThreshold { get; set; } = 0.03;

        /// <summary>
        /// Background removal feather for MeesaJarJar node
        /// </summary>
        public double ControlNetBGFeather { get; set; } = 0.0;

        /// <summary>
        /// Channel mode for MeesaJarJar node
        /// </summary>
        public string ControlNetChannelMode { get; set; } = "rgb_max";

        /// <summary>
        /// Despill value for MeesaJarJar node
        /// </summary>
        public double ControlNetDespill { get; set; } = 0.0;

        /// <summary>
        /// Invert mask option for MeesaJarJar node
        /// </summary>
        public string ControlNetInvertMask { get; set; } = "no";

        // ===== UI SETTINGS =====

        /// <summary>
        /// Remember window positions between sessions
        /// </summary>
        public bool RememberWindowPositions { get; set; } = true;

        /// <summary>
        /// Auto-load art files on startup
        /// </summary>
        public bool AutoLoadArtOnStartup { get; set; } = true;

        // ===== MEESAJARJAR.COM SETTINGS =====

        /// <summary>
        /// MeesaJarJar server base URL
        /// </summary>
        public string JarJarApiUrl { get; set; } = "https://meesajarjar.com";

        /// <summary>
        /// Authentication token for the MeesaJarJar server (optional — only needed if server enforces auth)
        /// </summary>
        public string JarJarAuthToken { get; set; } = "";

        /// <summary>
        /// Master kill-switch for "Push to MeesaJarJar". True (default):
        /// push buttons render enabled and auto-push paths run.
        /// Disable here to gray out the feature without code changes.
        /// </summary>
        public bool JarJarPushEnabled { get; set; } = true;

        /// <summary>
        /// Automatically push to MeesaJarJar after AI generation completes
        /// </summary>
        public bool JarJarAutoPush { get; set; } = false;

        // ===== GENERATION LIMITS (config-ized consts; consts stay as fallbacks) =====

        /// <summary>Max tiles per single ComfyUI batch submission (VRAM-bound).</summary>
        public int MaxBatchSize { get; set; } = 8;

        /// <summary>Hard ceiling honoring the AI panels (per side, px).</summary>
        public int MaxDimension { get; set; } = 4096;

        /// <summary>ImageScaleToTotalPixels input_config max, in megapixels.</summary>
        public double MaxMegapixels { get; set; } = 16.0;

        /// <summary>Gump editor undo depth.</summary>
        public int MaxUndo { get; set; } = 20;

        /// <summary>Stable Audio reprompt LLM max length.</summary>
        public int RepromptMaxLength { get; set; } = 256;

        /// <summary>Qwen3 TTS voice-clone max new tokens.</summary>
        public int MaxNewTokens { get; set; } = 2048;

        /// <summary>Qwen3 voice-clone reference-audio cap, seconds.</summary>
        public int RefAudioMaxSeconds { get; set; } = 30;

        // ===== OLLAMA DEFAULTS (bind BuiltInAudioVariants/BuiltInImageVariants) =====

        /// <summary>Default Ollama server URL for Ollama-backed workflows.</summary>
        public string OllamaUrl { get; set; } = "http://127.0.0.1:11434";

        /// <summary>Default Ollama model for Ollama-backed workflows.</summary>
        public string OllamaModel { get; set; } = "qwen3.5:0.8b";

        public static string EffectiveOllamaUrl(string callerOverride)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(callerOverride)) return callerOverride.Trim();
                string u = Instance.OllamaUrl;
                return string.IsNullOrWhiteSpace(u) ? "http://127.0.0.1:11434" : u.Trim();
            }
            catch { return string.IsNullOrWhiteSpace(callerOverride) ? "http://127.0.0.1:11434" : callerOverride.Trim(); }
        }

        public static string EffectiveOllamaModel(string callerOverride)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(callerOverride)) return callerOverride.Trim();
                string m = Instance.OllamaModel;
                return string.IsNullOrWhiteSpace(m) ? "qwen3.5:0.8b" : m.Trim();
            }
            catch { return string.IsNullOrWhiteSpace(callerOverride) ? "qwen3.5:0.8b" : callerOverride.Trim(); }
        }

        public static int EffectiveMaxBatchSize(int fallback = 8)
        {
            try { int v = Instance.MaxBatchSize; return v >= 1 && v <= 64 ? v : fallback; }
            catch { return fallback; }
        }

        public static int EffectiveMaxDimension(int fallback = 4096)
        {
            try { int v = Instance.MaxDimension; return v >= 64 && v <= 16384 ? v : fallback; }
            catch { return fallback; }
        }

        public static double EffectiveMaxMegapixels(double fallback = 16.0)
        {
            try { double v = Instance.MaxMegapixels; return v >= 0.1 && v <= 64.0 ? v : fallback; }
            catch { return fallback; }
        }

        public static int EffectiveMaxUndo(int fallback = 20)
        {
            try { int v = Instance.MaxUndo; return v >= 1 && v <= 500 ? v : fallback; }
            catch { return fallback; }
        }

        public static int EffectiveRepromptMax(int fallback = 256)
        {
            try { int v = Instance.RepromptMaxLength; return v >= 1 && v <= 4096 ? v : fallback; }
            catch { return fallback; }
        }

        public static int EffectiveMaxNewTokens(int fallback = 2048)
        {
            try { int v = Instance.MaxNewTokens; return v >= 1 ? v : fallback; }
            catch { return fallback; }
        }

        public static int EffectiveRefAudioMaxSeconds(int fallback = 30)
        {
            try { int v = Instance.RefAudioMaxSeconds; return v >= 1 ? v : fallback; }
            catch { return fallback; }
        }

        // ===== UPDATE SETTINGS =====

        /// <summary>
        /// Check for updates on startup
        /// </summary>
        public bool CheckForUpdatesOnStartup { get; set; } = true;

        /// <summary>
        /// Last time we checked for updates
        /// </summary>
        public DateTime LastUpdateCheck { get; set; } = DateTime.MinValue;

        /// <summary>
        /// Version tag that user chose to skip (e.g., "v1.2.3")
        /// </summary>
        public string SkippedVersion { get; set; } = "";

        // ===== 3D EDITOR LLM PROMPTS (editable in the 3D Editor) =====

        /// <summary>
        /// System instruction for the local idea-generator LLM.
        /// </summary>
        public string LlmAgentPrompt { get; set; } =
            "You are an idea generator. You respond with a description of an object or group of objects.";

        /// <summary>
        /// User message sent to the local idea-generator LLM per idea.
        /// </summary>
        public string LlmIdeaPrompt { get; set; } =
            "Respond with a description of an object that one might find in the 1400s. Only the description, nothing else.";

        // ===== 3D EDITOR GLB EXPORT (Options... dialog) =====

        /// <summary>
        /// JarJarSplatToMesh knobs for the 3D Editor's "Export GLB" option.
        /// Edited whole by GlbExportOptionsDialog; builders receive a Clone()
        /// so an in-flight run keeps the snapshot it queued with.
        /// Persisted by XmlSerializer as the &lt;GlbExport&gt; element.
        /// </summary>
        public GlbExportSettings GlbExport { get; set; }

        // ===== AUDIO WATCHER (editable in the Audio Editor) =====

        /// <summary>
        /// Ambient-sound prompt instruction for the watcher vision model.
        /// </summary>
        public string WatcherFoleyPrompt { get; set; } =
            "Generate a prompt for ambient sounds that fit this scene. Reply with ONLY the sound prompt, one or two dense sentences.";

        /// <summary>
        /// Background-music prompt instruction for the watcher vision model.
        /// </summary>
        public string WatcherMusicPrompt { get; set; } =
            "Generate a prompt for ambient background music that fits this scene. Reply with ONLY the music prompt, one or two dense sentences.";

        /// <summary>
        /// Frame-change threshold in PERCENT (0.5-20): a sense frame whose
        /// 16x16 gray-hash distance from the previous frame is BELOW this
        /// counts as static -- vision is skipped and on-air clips loop.
        /// </summary>
        public double WatcherSceneDeltaPct { get; set; } = 4.0;

        /// <summary>
        /// Watcher music with instrumental intent is transcribed; vocals
        /// bounce it to one hardened retry (air best).
        /// </summary>
        public bool WatcherBounceVocals { get; set; } = true;

        /// <summary>
        /// Watcher clips scoring under the CLAP match floor get one retry
        /// (air best).
        /// </summary>
        public bool WatcherClapGate { get; set; } = true;

        /// <summary>
        /// Attempts to find UO installation automatically
        /// </summary>
        public string FindMulFolder()
        {
            // First check if we have a saved path that still exists.
            // Trust user-configured paths without strict validation —
            // custom servers may only have map files without art files.
            if (!string.IsNullOrEmpty(MulFolderPath) && Directory.Exists(MulFolderPath))
            {
                return MulFolderPath;
            }

            // Search common paths (require validation for auto-detected ones)
            foreach (var path in UOSearchPaths)
            {
                if (Directory.Exists(path) && ValidateMulFolder(path))
                {
                    MulFolderPath = path;
                    Save();
                    return path;
                }
            }

            return null;
        }

        /// <summary>
        /// Validates that a folder contains UO data files (art MUL/UOP or map files)
        /// </summary>
        public bool ValidateMulFolder(string path)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
                return false;

            // Check for OSI-style MUL files (preferred)
            bool hasMulFiles = File.Exists(Path.Combine(path, "art.mul")) &&
                               File.Exists(Path.Combine(path, "artidx.mul"));

            // Check for UOP-only files (UOForever style / UO Classic)
            bool hasUopFiles = File.Exists(Path.Combine(path, "artLegacyMUL.uop"));

            // Check for UOP map files (UO Classic style)
            bool hasUopMaps = File.Exists(Path.Combine(path, "map0LegacyMUL.uop"));

            // Check for any map*.mul files (custom servers may only have maps)
            bool hasMapFiles = File.Exists(Path.Combine(path, "map0.mul"));

            return hasMulFiles || hasUopFiles || hasUopMaps || hasMapFiles;
        }

        /// <summary>
        /// Gets the art file format available in the folder
        /// </summary>
        public ArtFileFormat GetArtFileFormat(string path)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
                return ArtFileFormat.None;

            // Check for Tecmo Expanded Art format (art.mul + artidx.mul with 0x40000 entries)
            string artIdxPath = Path.Combine(path, "artidx.mul");
            string artMulPath = Path.Combine(path, "art.mul");
            if (File.Exists(artIdxPath) && File.Exists(artMulPath))
            {
                try
                {
                    using (var idxStream = File.OpenRead(artIdxPath))
                    {
                        long count = idxStream.Length / 12; // 12 bytes per entry
                        // Tecmo format has 0x40000 (262144) entries
                        if (count >= 0x40000)
                            return ArtFileFormat.TecmoExpanded;
                    }
                }
                catch { }
                
                // Standard OSI-style MUL files
                return ArtFileFormat.MulFiles;
            }

            // Check for UOP-only files (UOForever style)
            if (File.Exists(Path.Combine(path, "artLegacyMUL.uop")))
                return ArtFileFormat.UopOnly;

            return ArtFileFormat.None;
        }

        /// <summary>
        /// Gets a description of what art files are in the folder
        /// </summary>
        public string GetArtFileDescription(string path)
        {
            var format = GetArtFileFormat(path);
            switch (format)
            {
                case ArtFileFormat.MulFiles:
                    return "OSI-style (art.mul + artidx.mul)";
                case ArtFileFormat.UopOnly:
                    return "UOForever-style (artLegacyMUL.uop only)";
                case ArtFileFormat.TecmoExpanded:
                    return "Tecmo Expanded Art (art.mul + artidx.mul, 262K entries)";
                default:
                    return "No art files found";
            }
        }

        /// <summary>
        /// Attempts to find the art PNG folder automatically
        /// </summary>
        public string FindArtFolder()
        {
            // First check if we have a saved path that still exists
            if (!string.IsNullOrEmpty(ArtFolderPath) && Directory.Exists(ArtFolderPath))
            {
                return ArtFolderPath;
            }

            // Check app directory
            string appDir = Path.GetDirectoryName(System.Windows.Forms.Application.ExecutablePath);
            string uofItemsPath = Path.Combine(appDir, "UOFItems");
            if (Directory.Exists(uofItemsPath))
            {
                ArtFolderPath = uofItemsPath;
                Save();
                return uofItemsPath;
            }

            // Check common development paths
            string[] devPaths = new string[]
            {
                @"C:\Users\SERVER\source\repos\MeesaMultisMaker\MeesaMultisMaker\UOFItems",
                Path.Combine(appDir, "..", "UOFItems"),
                Path.Combine(appDir, "..", "..", "UOFItems")
            };

            foreach (var path in devPaths)
            {
                if (Directory.Exists(path))
                {
                    ArtFolderPath = Path.GetFullPath(path);
                    Save();
                    return ArtFolderPath;
                }
            }

            return null;
        }

        /// <summary>
        /// Saves the configuration to disk
        /// </summary>
        public void Save()
        {
            try
            {
                // Keep the active URL in the profiles list.
                try
                {
                    if (!string.IsNullOrWhiteSpace(ComfyUIUrl))
                    {
                        string norm = ComfyUIUrl.Trim().TrimEnd('/');
                        if (ComfyUIUrlProfiles == null) ComfyUIUrlProfiles = new List<string>();
                        bool found = false;
                        foreach (var p in ComfyUIUrlProfiles)
                        {
                            if (string.Equals((p ?? "").Trim().TrimEnd('/'), norm, StringComparison.OrdinalIgnoreCase)) { found = true; break; }
                        }
                        if (!found) ComfyUIUrlProfiles.Add(norm);
                    }
                    if (ComfyUIUrlProfiles == null) ComfyUIUrlProfiles = new List<string>();
                }
                catch { }
                string directory = Path.GetDirectoryName(_configFilePath);
                if (!Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                if (GlbExport == null) GlbExport = new GlbExportSettings();
                GlbExport.Validate();
                var serializer = new XmlSerializer(typeof(AppConfig));
                using (var writer = new StreamWriter(_configFilePath))
                {
                    serializer.Serialize(writer, this);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error saving config: {ex.Message}");
            }
        }

        /// <summary>
        /// Loads the configuration from disk
        /// </summary>
        private static AppConfig Load()
        {
            try
            {
                if (File.Exists(_configFilePath))
                {
                    var serializer = new XmlSerializer(typeof(AppConfig));
                    using (var reader = new StreamReader(_configFilePath))
                    {
                        var config = (AppConfig)serializer.Deserialize(reader);
                        if (config.GlbExport == null) config.GlbExport = new GlbExportSettings();
                        else config.GlbExport.Validate();
                        return config;
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error loading config: {ex.Message}");
            }

            // Return default config if loading fails
            return new AppConfig();
        }

        /// <summary>
        /// Reloads configuration from disk
        /// </summary>
        public static void Reload()
        {
            lock (_lock)
            {
                _instance = Load();
            }
        }

        /// <summary>
        /// Gets the config file path for display purposes
        /// </summary>
        public static string ConfigFilePath => _configFilePath;
    }

    /// <summary>
    /// Enum for the type of art files available
    /// </summary>
    public enum ArtFileFormat
    {
        None,
        MulFiles,    // OSI-style: art.mul + artidx.mul
        UopOnly,     // UOForever-style: artLegacyMUL.uop only (no art.mul)
        TecmoExpanded // Tecmo Expanded Art: art.mul + artidx.mul with 0x40000 entries
    }

    /// <summary>
    /// Enumeration for AI backends
    /// </summary>
    public enum AIBackend
    {
        ComfyUI
    }
}
