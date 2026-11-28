using System;
using System.Globalization;
using System.Text;

namespace MeesaMultisMaker.ThreeD
{
    /// <summary>
    /// Tolerant, dependency-free patch that appends the JarJarSplatToMesh GLB
    /// export stage to an already-built API-format workflow.
    ///
    /// Used for workflow JSON that did not come from
    /// <see cref="BuiltIn3DWorkflow.CreateWorkflow"/> with exportGlb enabled
    /// (saved/frozen builders). The string is scanned rather than parsed and
    /// re-serialized so field order, numeric formatting and any unknown fields
    /// of the original graph are preserved byte-for-byte.
    ///
    /// Emitted nodes (ids match BuiltIn3DWorkflow):
    ///   mm_glb         JarJarSplatToMesh      (splat -&gt; .glb on disk)
    ///   mm_glbpreview  JarJarMeshRenderImage  (optional preview render)
    ///   mm_glbimg      PreviewImage           (optional preview sink)
    ///
    /// String/escape aware: braces, quotes and "class_type" text inside JSON
    /// string values (prompts, filenames) are skipped, so only structural
    /// top-level nodes are considered.
    /// </summary>
    public static class GlbExportPatch
    {
        /// <summary>File JarJarSplatToMesh writes for a bare base name.</summary>
        public static string ExpectedFileName(string glbFileName)
        {
            return string.IsNullOrWhiteSpace(glbFileName)
                ? string.Empty
                : glbFileName + ".glb";
        }

        /// <summary>
        /// Insert mm_glb (+ optional preview nodes) into <paramref name="apiJson"/>
        /// just before the final closing brace, wired to the first
        /// SplatToFile3D node. Returns the input unchanged when no splat node is
        /// found, the JSON is malformed, or the patch was already applied.
        /// </summary>
        public static string Append(string apiJson, string glbFileName)
        {
            return Append(apiJson, glbFileName, true, false);
        }

        /// <summary>
        /// Backward-compatible shape: mesh knobs come from
        /// <see cref="GlbExportSettings"/> defaults, only preview presence and
        /// the poisson-widget gate are caller controlled.
        /// </summary>
        public static string Append(string apiJson, string glbFileName,
            bool includePreview = true, bool includePoissonMaxFaces = false)
        {
            var defaults = new GlbExportSettings { IncludePreview = includePreview };
            return Append(apiJson, glbFileName, defaults, includePoissonMaxFaces);
        }

        /// <summary>
        /// Settings-driven form: every JarJarSplatToMesh widget is emitted
        /// from <paramref name="settings"/> in the node's canonical widget
        /// order. <paramref name="includePoissonMaxFaces"/> keeps the older-
        /// install escape hatch: false omits poisson_max_faces plus the three
        /// Poisson tuning widgets, reconstruction and min_component.
        /// </summary>
        public static string Append(string apiJson, string glbFileName,
            GlbExportSettings settings, bool includePoissonMaxFaces = false)
        {
            if (string.IsNullOrEmpty(apiJson) || string.IsNullOrWhiteSpace(glbFileName))
                return apiJson;

            GlbExportSettings effective = (settings ?? new GlbExportSettings()).Clone();
            effective.Validate();

            string splatId;
            bool alreadyPatched;
            if (!TryFindSplatNode(apiJson, out splatId, out alreadyPatched) ||
                alreadyPatched || splatId == null)
                return apiJson;

            int close = apiJson.Length - 1;
            while (close >= 0 && char.IsWhiteSpace(apiJson[close]))
                close--;
            if (close < 0 || apiJson[close] != '}')
                return apiJson;

            int prev = close - 1;
            while (prev >= 0 && char.IsWhiteSpace(apiJson[prev]))
                prev--;
            string comma = prev >= 0 && apiJson[prev] != '{' && apiJson[prev] != ','
                ? ","
                : string.Empty;

            var members = new StringBuilder();
            AddMember(members, GlbNode(splatId, glbFileName, effective, includePoissonMaxFaces));
            if (effective.IncludePreview)
            {
                AddMember(members, PreviewNode());
                AddMember(members, ImageNode());
            }

            return apiJson.Substring(0, close) + comma + "\n" + members + "\n" +
                apiJson.Substring(close);
        }

        private static void AddMember(StringBuilder sb, string member)
        {
            if (sb.Length > 0) sb.Append(",\n");
            sb.Append(member);
        }

        private static string GlbNode(string splatId, string glbFileName,
            GlbExportSettings settings, bool includePoissonMaxFaces)
        {
            return "  \"mm_glb\": {\n" +
                "    \"inputs\": {\n" +
                GlbInputsJson(splatId, glbFileName, settings, includePoissonMaxFaces) +
                "    },\n" +
                "    \"class_type\": \"JarJarSplatToMesh\"\n" +
                "  }";
        }

        /// <summary>
        /// Shared JarJarSplatToMesh "inputs" body in the node's canonical
        /// widget order (6-space indent, trailing newline). Both
        /// <see cref="BuiltIn3DWorkflow"/> and this patch call it so the two
        /// emission paths can never drift.
        ///
        /// <c>output_folder</c> is the absolute server path from
        /// <see cref="GlbExportSettings.OutputFolder"/> when set; otherwise
        /// the legacy "./output" (resolves against the ComfyUI process CWD).
        ///
        /// When <paramref name="includePoissonMaxFaces"/> is false the
        /// poisson_max_faces widget plus the three Poisson tuning widgets,
        /// reconstruction and min_component are omitted (older node installs
        /// that do not know those inputs).
        /// </summary>
        internal static string GlbInputsJson(string splatId, string glbFileName,
            GlbExportSettings settings, bool includePoissonMaxFaces)
        {
            GlbExportSettings s = (settings ?? new GlbExportSettings()).Clone();
            s.Validate();
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder(1024);
            sb.Append("      \"file_path\": \"\",\n");
            sb.Append("      \"model_3d\": [\"").Append(EscapeJson(splatId ?? "92")).Append("\", 0],\n");
            sb.Append("      \"format\": \"glb\",\n");
            sb.Append("      \"output_folder\": \"").Append(EscapeJson(OutputFolderOrDefault(s.OutputFolder))).Append("\",\n");
            sb.Append("      \"filename\": \"").Append(EscapeJson(glbFileName)).Append("\",\n");
            sb.Append("      \"opacity_cutoff\": ").Append(Num(s.OpacityCutoff, inv)).Append(",\n");
            sb.Append("      \"poisson_depth\": ").Append(s.PoissonDepth.ToString(inv)).Append(",\n");
            sb.Append("      \"max_points\": ").Append(s.MaxPoints.ToString(inv)).Append(",\n");
            sb.Append("      \"rotate_x\": ").Append(s.RotateX.ToString(inv)).Append(",\n");
            sb.Append("      \"rotate_y\": ").Append(s.RotateY.ToString(inv)).Append(",\n");
            sb.Append("      \"rotate_z\": ").Append(s.RotateZ.ToString(inv)).Append(",\n");
            sb.Append("      \"decimate_enable\": ").Append(Bool(s.DecimateEnable)).Append(",\n");
            sb.Append("      \"target_faces\": ").Append(s.TargetFaces.ToString(inv)).Append(",\n");
            sb.Append("      \"preserve_topology\": ").Append(Bool(s.PreserveTopology)).Append(",\n");
            sb.Append("      \"quality_threshold\": ").Append(Num(s.QualityThreshold, inv)).Append(",\n");
            sb.Append("      \"bake_texture\": ").Append(Bool(s.BakeTexture)).Append(",\n");
            sb.Append("      \"texture_size\": ").Append(s.TextureSize.ToString(inv)).Append(",\n");
            sb.Append("      \"flip_faces\": ").Append(Bool(s.FlipFaces));
            if (includePoissonMaxFaces)
            {
                sb.Append(",\n");
                sb.Append("      \"poisson_max_faces\": ").Append(s.PoissonMaxFaces.ToString(inv)).Append(",\n");
                sb.Append("      \"reconstruction\": \"").Append(EscapeJson(s.Reconstruction)).Append("\",\n");
                sb.Append("      \"poisson_preclean\": ").Append(Bool(s.PoissonPreclean)).Append(",\n");
                sb.Append("      \"poisson_samples_per_node\": ").Append(Num(s.PoissonSamplesPerNode, inv)).Append(",\n");
                sb.Append("      \"poisson_point_weight\": ").Append(Num(s.PoissonPointWeight, inv)).Append(",\n");
                sb.Append("      \"min_component\": ").Append(s.MinComponent.ToString(inv)).Append("\n");
            }
            else
            {
                sb.Append("\n");
            }
            return sb.ToString();
        }

        /// <summary>
        /// Server-side GLB folder: the absolute path when configured, else the
        /// legacy relative "./output" (keeps old configs/installs unchanged).
        /// </summary>
        internal static string OutputFolderOrDefault(string outputFolder)
        {
            return string.IsNullOrWhiteSpace(outputFolder)
                ? "./output"
                : outputFolder.Trim();
        }

        /// <summary>
        /// Float style: at least one decimal (4.0, 0.2), up to three for
        /// hand-edited config values. Invariant culture so JSON never gets a
        /// decimal comma.
        /// </summary>
        private static string Num(double value, IFormatProvider inv)
        {
            return value.ToString("0.0###", inv);
        }

        private static string Bool(bool value)
        {
            return value ? "true" : "false";
        }

        private static string PreviewNode()
        {
            return "  \"mm_glbpreview\": {\n" +
                "    \"inputs\": {\n" +
                "      \"mesh\": [\"mm_glb\", 0],\n" +
                "      \"width\": 768,\n" +
                "      \"height\": 768,\n" +
                "      \"yaw_deg\": 35.0,\n" +
                "      \"pitch_deg\": 15.0,\n" +
                "      \"zoom\": 1.0,\n" +
                "      \"background\": \"dark\",\n" +
                "      \"shading\": true,\n" +
                "      \"ambient\": 0.35,\n" +
                "      \"flip_texture_v\": true\n" +
                "    },\n" +
                "    \"class_type\": \"JarJarMeshRenderImage\"\n" +
                "  }";
        }

        private static string ImageNode()
        {
            return "  \"mm_glbimg\": {\n" +
                "    \"inputs\": {\n" +
                "      \"images\": [\"mm_glbpreview\", 0]\n" +
                "    },\n" +
                "    \"class_type\": \"PreviewImage\"\n" +
                "  }";
        }

        /// <summary>
        /// Walk the top-level object and return the first member whose immediate
        /// class_type is SplatToFile3D. Also reports whether mm_glb already
        /// exists (idempotency guard: duplicate member names would be invalid).
        /// </summary>
        private static bool TryFindSplatNode(string json, out string splatId,
            out bool alreadyPatched)
        {
            splatId = null;
            alreadyPatched = false;
            int i = SkipWhitespace(json, 0);
            if (i >= json.Length || json[i] != '{') return false;
            i = SkipWhitespace(json, i + 1);
            while (i < json.Length && json[i] != '}')
            {
                if (json[i] != '"') return false;
                int keyEnd = SkipString(json, i);
                if (keyEnd < 0) return false;
                string key = UnescapeJson(json.Substring(i + 1, keyEnd - i - 2));
                if (key == "mm_glb") alreadyPatched = true;
                i = SkipWhitespace(json, keyEnd);
                if (i >= json.Length || json[i] != ':') return false;
                int valueStart = SkipWhitespace(json, i + 1);
                int valueEnd = SkipValue(json, valueStart);
                if (valueEnd < 0 || valueStart >= json.Length) return false;
                if (splatId == null && json[valueStart] == '{' &&
                    IsSplatNode(json, valueStart, valueEnd))
                    splatId = key;
                i = SkipWhitespace(json, valueEnd);
                if (i < json.Length && json[i] == ',')
                {
                    i = SkipWhitespace(json, i + 1);
                    continue;
                }
                break;
            }
            bool closed = i < json.Length && json[i] == '}';
            return closed && splatId != null;
        }

        private static bool IsSplatNode(string json, int start, int end)
        {
            int i = SkipWhitespace(json, start);
            if (i >= end || json[i] != '{') return false;
            i = SkipWhitespace(json, i + 1);
            while (i < end && json[i] != '}')
            {
                if (json[i] != '"') return false;
                int keyEnd = SkipString(json, i);
                if (keyEnd < 0 || keyEnd > end) return false;
                string key = UnescapeJson(json.Substring(i + 1, keyEnd - i - 2));
                i = SkipWhitespace(json, keyEnd);
                if (i >= end || json[i] != ':') return false;
                int valueStart = SkipWhitespace(json, i + 1);
                int valueEnd = SkipValue(json, valueStart);
                if (valueEnd < 0 || valueEnd > end || valueStart >= end) return false;
                if (key == "class_type" && json[valueStart] == '"')
                {
                    int valueStringEnd = SkipString(json, valueStart);
                    if (valueStringEnd < 0) return false;
                    string value = UnescapeJson(
                        json.Substring(valueStart + 1, valueStringEnd - valueStart - 2));
                    if (string.Equals(value, "SplatToFile3D", StringComparison.Ordinal))
                        return true;
                }
                i = SkipWhitespace(json, valueEnd);
                if (i < end && json[i] == ',')
                {
                    i = SkipWhitespace(json, i + 1);
                    continue;
                }
                break;
            }
            return false;
        }

        private static int SkipWhitespace(string json, int i)
        {
            while (i < json.Length && char.IsWhiteSpace(json[i])) i++;
            return i;
        }

        /// <summary>Index just past the closing quote; -1 when unterminated.</summary>
        private static int SkipString(string json, int i)
        {
            i++;
            while (i < json.Length)
            {
                char c = json[i];
                if (c == '\\')
                {
                    i += 2;
                    continue;
                }
                if (c == '"') return i + 1;
                i++;
            }
            return -1;
        }

        /// <summary>Index just past a JSON value (string/object/array/primitive).</summary>
        private static int SkipValue(string json, int i)
        {
            i = SkipWhitespace(json, i);
            if (i >= json.Length) return -1;
            if (json[i] == '"') return SkipString(json, i);
            if (json[i] == '{' || json[i] == '[')
            {
                int depth = 0;
                while (i < json.Length)
                {
                    char c = json[i];
                    if (c == '"')
                    {
                        int next = SkipString(json, i);
                        if (next < 0) return -1;
                        i = next;
                        continue;
                    }
                    if (c == '{' || c == '[')
                        depth++;
                    else if (c == '}' || c == ']')
                    {
                        depth--;
                        if (depth == 0) return i + 1;
                    }
                    i++;
                }
                return -1;
            }
            while (i < json.Length && json[i] != ',' && json[i] != '}' && json[i] != ']')
                i++;
            return i;
        }

        private static string EscapeJson(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            var sb = new StringBuilder(value.Length + 8);
            foreach (char c in value)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < ' ')
                            sb.Append("\\u").Append(((int)c).ToString("x4",
                                CultureInfo.InvariantCulture));
                        else
                            sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        private static string UnescapeJson(string raw)
        {
            if (raw.IndexOf('\\') < 0) return raw;
            var sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (c != '\\' || i + 1 >= raw.Length)
                {
                    sb.Append(c);
                    continue;
                }
                char e = raw[++i];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        int code;
                        if (i + 4 < raw.Length &&
                            int.TryParse(raw.Substring(i + 1, 4), NumberStyles.HexNumber,
                                CultureInfo.InvariantCulture, out code))
                        {
                            sb.Append((char)code);
                            i += 4;
                        }
                        else
                        {
                            sb.Append('u');
                        }
                        break;
                    default: sb.Append(e); break;
                }
            }
            return sb.ToString();
        }
    }
}
