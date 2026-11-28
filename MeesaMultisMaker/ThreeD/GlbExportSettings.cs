using System;

namespace MeesaMultisMaker.ThreeD
{
    /// <summary>
    /// User-editable knobs for the JarJarSplatToMesh GLB export stage
    /// (the "Export GLB" option in the 3D Editor).
    ///
    /// Plain serializable data: AppConfig persists one instance as
    /// &lt;GlbExport&gt; via XmlSerializer, and the workflow builders consume a
    /// Clone() so a running graph never sees mid-run edits.
    ///
    /// Defaults are the improved values (denser Poisson sampling, higher
    /// point/face caps, pre-clean on, 500-vertex component floor) and mirror
    /// the live node's widget ranges. Every property is clamped by
    /// <see cref="Validate"/> to the node schema, so a hand-edited config.xml
    /// can never emit out-of-range widgets. Ball pivoting additionally gets
    /// its point cap forced down to 120000: the 500k setting froze the server
    /// for 20+ minutes because the reconstruction loop holds the GIL.
    /// </summary>
    [Serializable]
    public class GlbExportSettings
    {
        // Reconstruction combo values (match the JarJarSplatToMesh widget).
        public const string ReconstructionPoisson = "poisson";
        public const string ReconstructionBallPivoting = "ball_pivoting";
        public const string ReconstructionVcgOpen = "vcg_open";

        /// <summary>Surface reconstruction: poisson (closed), ball_pivoting
        /// or vcg_open (open surfaces such as a cabinet with open doors).</summary>
        public string Reconstruction { get; set; } = ReconstructionPoisson;

        /// <summary>Splat opacity cutoff used before reconstruction (0..1).</summary>
        public double OpacityCutoff { get; set; } = 0.2;

        /// <summary>Poisson octree depth (6..12). Higher = more detail/VRAM.</summary>
        public int PoissonDepth { get; set; } = 10;

        /// <summary>Max splat points fed to the mesher (2000..500000; ball
        /// pivoting is further capped at 120000 by <see cref="Validate"/>).</summary>
        public int MaxPoints { get; set; } = 500000;

        /// <summary>Decimation target face count (1000..1000000).</summary>
        public int TargetFaces { get; set; } = 200000;

        /// <summary>Poisson preserve-topology flag (node default: true).</summary>
        public bool PreserveTopology { get; set; } = true;

        /// <summary>Texture-bake quality threshold (0..1).</summary>
        public double QualityThreshold { get; set; } = 0.5;

        /// <summary>Baked texture resolution (256..4096, node wants powers of two).</summary>
        public int TextureSize { get; set; } = 2048;

        /// <summary>Poisson pre-decimation face cap; 0 = unlimited (0..4000000).</summary>
        public int PoissonMaxFaces { get; set; } = 0;

        /// <summary>Emit the mm_glbpreview/mm_glbimg preview pair.</summary>
        public bool IncludePreview { get; set; } = true;

        /// <summary>Poisson pre-clean (drop low-density outlier points).</summary>
        public bool PoissonPreclean { get; set; } = true;

        /// <summary>Samples per octree node (0.1..10).</summary>
        public double PoissonSamplesPerNode { get; set; } = 1.5;

        /// <summary>Point interpolation weight (0.1..20).</summary>
        public double PoissonPointWeight { get; set; } = 4.0;

        /// <summary>
        /// Drop connected mesh components smaller than this many vertices
        /// (0..100000, node default 500; 0 = keep every island). Emitted as
        /// min_component right after poisson_point_weight.
        /// </summary>
        public int MinComponent { get; set; } = 500;

        /// <summary>Baked X rotation in degrees (-180..180).</summary>
        public int RotateX { get; set; } = 0;

        /// <summary>Baked Y rotation in degrees (-180..180).</summary>
        public int RotateY { get; set; } = 0;

        /// <summary>Baked Z rotation in degrees (-180..180).</summary>
        public int RotateZ { get; set; } = 0;

        /// <summary>Run the decimation pass (node default: true).</summary>
        public bool DecimateEnable { get; set; } = true;

        /// <summary>Flip triangle winding/normals on export.</summary>
        public bool FlipFaces { get; set; } = false;

        /// <summary>Bake the splat colors into a texture atlas.</summary>
        public bool BakeTexture { get; set; } = true;

        /// <summary>
        /// Absolute output folder ON THE SERVER (e.g.
        /// D:/ComfyUIPortable/ComfyUI/output/3d). The 3D Editor resolves it
        /// per run so JarJarSplatToMesh writes where /view can serve the GLB.
        /// Empty keeps the legacy relative "./output", which resolves against
        /// the ComfyUI process CWD and is often not fetchable via /view.
        /// </summary>
        public string OutputFolder { get; set; } = "";

        /// <summary>
        /// Set by <see cref="Validate"/> when ball pivoting forced
        /// <see cref="MaxPoints"/> down to 120000 (500k froze the server for
        /// 20+ minutes). Transient UI hint only: XmlSerializer skips
        /// properties without a public setter, so it never reaches config.xml.
        /// </summary>
        [System.Xml.Serialization.XmlIgnore]
        public bool BallPointsClamped { get; private set; }

        /// <summary>Shallow copy (all members are value types / strings).</summary>
        public GlbExportSettings Clone()
        {
            return (GlbExportSettings)MemberwiseClone();
        }

        /// <summary>
        /// Clamp every numeric field to the JarJarSplatToMesh widget schema
        /// and normalize the reconstruction value. Returns this instance so
        /// callers can chain: <c>settings.Clone().Validate()</c>.
        /// </summary>
        public GlbExportSettings Validate()
        {
            BallPointsClamped = false;
            OpacityCutoff = Clamp(OpacityCutoff, 0.0, 1.0, 0.2);
            PoissonDepth = Clamp(PoissonDepth, 6, 12);
            MaxPoints = Clamp(MaxPoints, 2000, 500000);
            TargetFaces = Clamp(TargetFaces, 1000, 1000000);
            QualityThreshold = Clamp(QualityThreshold, 0.0, 1.0, 0.5);
            TextureSize = Clamp(TextureSize, 256, 4096);
            PoissonMaxFaces = Clamp(PoissonMaxFaces, 0, 4000000);
            PoissonSamplesPerNode = Clamp(PoissonSamplesPerNode, 0.1, 10.0, 1.5);
            PoissonPointWeight = Clamp(PoissonPointWeight, 0.1, 20.0, 4.0);
            MinComponent = Clamp(MinComponent, 0, 100000);
            RotateX = Clamp(RotateX, -180, 180);
            RotateY = Clamp(RotateY, -180, 180);
            RotateZ = Clamp(RotateZ, -180, 180);
            OutputFolder = (OutputFolder ?? string.Empty).Trim();
            Reconstruction = NormalizeReconstruction(Reconstruction);
            // Ball pivoting at 500k points froze ComfyUI for 20+ minutes
            // (GIL-bound native loop); ~100k took ~4 min, so cap it here.
            if (Reconstruction == ReconstructionBallPivoting && MaxPoints > 120000)
            {
                MaxPoints = 120000;
                BallPointsClamped = true;
            }
            return this;
        }

        /// <summary>Maps any reconstruction string to one of the three
        /// accepted widget values (unknown/null = poisson).</summary>
        public static string NormalizeReconstruction(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return ReconstructionPoisson;
            string v = value.Trim().ToLowerInvariant();
            switch (v)
            {
                case ReconstructionPoisson:
                case "poisson_reconstruction":
                    return ReconstructionPoisson;
                case ReconstructionBallPivoting:
                case "ball-pivoting":
                case "ballpivoting":
                    return ReconstructionBallPivoting;
                case ReconstructionVcgOpen:
                case "vcg":
                case "vcg_open_mesh":
                    return ReconstructionVcgOpen;
                default:
                    return ReconstructionPoisson;
            }
        }

        private static int Clamp(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private static double Clamp(double value, double min, double max, double fallback)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return fallback;
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }
}
