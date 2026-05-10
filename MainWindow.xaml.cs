using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using Gigasoft.ProEssentials;
using Gigasoft.ProEssentials.Enums;

namespace WirelineUbi
{
    /// <summary>
    /// ProEssentials WPF Wireline UBI — Ultrasonic Borehole Imager dual contour
    ///
    ///   - Fast parallel data loader.
    ///     for AWCN and TTCN: 
    ///       - One file load via File.ReadAllBytes + Encoding.Unicode
    ///       - Single forward pass with span-based parsing
    ///       - Skip parsing X (azimuths synthesized from convention)
    ///       - Parse Y only on first row of each depth block (1/180 lines)
    ///       - Parse Z only — the value column — on every line
    ///       - Pre-allocate Z[N, 180] using line-count / 180 (no Pass 1)
    ///       - Two file loads run in parallel via Task.Run
    ///     Combined effect: load time drops by roughly 8×.
    ///   - Loader signature changed to tuple return for Task.Run compat.
    ///
    ///   - Minimal toggle path. Toggle flips NullDataValueZ between -999
    ///     (no match → cells render normally) and 0 (matches Z=0 cells →
    ///     mesh holes). No data re-push, no DuplicateData re-entry.
    ///   - FastCopyFrom for initial bulk data transfer.
    ///
    /// DUPLICATE DATA RE-ENTRY CONSTRAINT:
    ///
    ///   PeData.DuplicateDataX/Y enable a 1D backing store for the X or
    ///   Y array when one axis is degenerate. The engine caches a divisor
    ///   on first ReinitializeResetImage that translates 2D index writes
    ///   into 1D backing slots. This divisor PERSISTS across renders. If
    ///   you call the full configure-and-push sequence a second time
    ///   (e.g., to swap data sets) the second call's writes go through
    ///   the cached divisor and land in unexpected slots, producing
    ///   stride-corrupted axis data.
    ///
    ///   The fix is PeFunction.Reset() before re-pushing data with
    ///   DuplicateData active. v5+ sidesteps this entirely by pushing
    ///   data exactly once at startup — toggle changes only how PE
    ///   interprets the existing grid, not the grid contents.
    ///
    ///   See pe-data-handling knowledge file for the full pattern.
    ///
    /// Dualcontour charts Dual Heatmaps within one Pesgo chart control.
    /// 
    /// Demonstrates a creative single-chart pattern for dual-channel
    /// borehole images. ProEssentials normally renders one contour per
    /// chart. By concatenating two co-registered azimuthal channels
    /// along the X axis with a small null-data gap in the middle, both
    /// images share one chart, one colormap, one zoom, one rendering pass.
    ///
    /// Two channels co-registered to the same depth axis:
    ///
    ///   AWCN — Image of 1st-Echo Amplitude, normalized
    ///          High amplitude = strong reflector = competent borehole wall
    ///          Low amplitude (dark) = absorbed/scattered echo = breakout
    ///   TTCN — Transit-Time Image, normalized
    ///          High transit time = longer tool-to-wall travel = larger
    ///          radius. Sinusoidal pattern encodes borehole eccentricity
    ///          / ovality in azimuth.
    ///
    /// Both share the field-print's 0–15 explicit normalization scale
    /// and the same hot color ramp.
    ///
    /// Layout — concatenated X axis with 5% null-data gutter:
    ///
    ///   X = 1, 3, ..., 359        (180 AWCN azimuth sectors, 2° each, deg)
    ///   X = 361, 363, ..., 377    (  9 null-data columns, ~5% gutter)
    ///   X = 379, 381, ..., 737    (180 TTCN azimuth sectors, 2° each)
    ///
    /// Compass markers (N/E/S/W/N) render as X-axis line annotations.
    /// Auto-placed gridline labels in the gutter are suppressed via
    /// PeCustomGridNumber.
    ///
    /// Same chart skeleton as the Track 1 WirelineVdl sample:
    /// PesgoWpf + ContourColors + DuplicateDataX/Y + ComputeShader +
    /// Direct3D Composite2D3D — adapted for borehole image conventions.
    ///
    /// Null-rendering modes (toggle button, top-right of chart):
    ///
    ///   Black — NullDataValueZ = -999 (no cell matches). Z=0 cells
    ///             from the original null substitution render as the
    ///             first palette stop (black). Clean rendering, matches
    ///             Schlumberger field-print convention. Default.
    ///
    ///   Gaps — NullDataValueZ = 0. PE treats Z=0 cells as null and
    ///             skips them in mesh construction; their absence creates
    ///             holes in the contour surface. Boundary interpolation
    ///             produces a white-speckle texture characteristic of
    ///             contour-with-null rendering. matplotlib pixel-paint
    ///             mode does NOT show this because it paints each cell
    ///             independently rather than triangulating.
    ///
    /// Data: FORGE 16A(78)-32 R3B UBI HF, channels AWCN + TTCN, Frame 4B
    ///   Source resolution: 0.4 in (0.0333 ft) depth, 2° azimuth
    ///   Demo file stride: 12 → 0.4 ft depth step
    ///   Demo file: 5056 depths × 180 azimuths per channel
    ///   Concatenated in chart: 5056 × 369 = 1.87M cells
    ///   Depth interval: 5077.13–7099.13 ft
    ///   Casing shoe at 5132 ft — above is cased overlap (~55 ft),
    ///   below is open hole (8.75" bit, 1967 ft to TD)
    ///   Source: Utah FORGE Geothermal Data Repository (CC-BY 4.0)
    ///   DOI 10.15121/1814488 — McLennan 2021
    ///   Reference: UBI Field Print, 02-Dec-2020 (Run 3B HF pass)
    ///
    /// Controls:
    ///   Top-right button — toggle null-rendering mode (Black / Gaps)
    ///   Left-click drag  — zoom box
    ///   Mouse wheel      — horizontal + vertical zoom
    ///   Right-click      — context menu (export, print, customize)
    /// </summary>
    public partial class MainWindow : Window
    {
        // ===== Data files =====
        private const string AWCN_FILE = "TestData_FORGE_AWCN_clipped.txt";
        private const string TTCN_FILE = "TestData_FORGE_TTCN_clipped.txt";

        // ===== Layout constants =====
        private const int N_AZ_PER_CHANNEL = 180;
        private const int N_GAP_COLS = 9;                 // 5% gutter

        // X-axis layout (degrees, contiguous):
        //   AWCN sector centers:  1, 3, ..., 359        (X = 0..360)
        //   Gap columns (null):  361, 363, ..., 377     (X = 360..378)
        //   TTCN sector centers: 379, 381, ..., 737     (X = 378..738)
        private const float TTCN_X_OFFSET = 378.0f;
        private const float X_AXIS_MIN = 0.0f;
        private const float X_AXIS_MAX = 738.0f;

        // ===== Null-value substitution =====
        // The Z grid is loaded ONCE with 0.0 substituted for null cells.
        // The toggle button only changes how PE interprets cells holding
        // this value (legitimate Z=0 vs null sentinel).
        private const float NULL_VALUE_IN_Z_GRID = 0.0f;

        // ===== Null-rendering mode (runtime-mutable for toggle button) =====
        private enum NullRenderMode { Black, Gaps }
        private NullRenderMode _nullRendering = NullRenderMode.Black;

        public MainWindow()
        {
            InitializeComponent();

            var work = SystemParameters.WorkArea;
            Height = work.Height;
            Top    = work.Top;
            Left   = work.Left + (work.Width - Width) / 2;
        }

        // -----------------------------------------------------------------------
        // Pesgo1_Loaded — single full chart build at startup
        //
        // Loads AWCN and TTCN in parallel via Task.Run. Both files are
        // independent and the loader is thread-safe (no shared state),
        // so this halves wall-clock load time on multi-core machines.
        // -----------------------------------------------------------------------
        void Pesgo1_Loaded(object sender, RoutedEventArgs e)
        {
            float[] depthsAwcn, depthsTtcn;
            float[] azAwcn, azTtcn;
            float[,] zAwcn, zTtcn;

            try
            {
                var awcnTask = Task.Run(() => LoadAzimuthalTestDataFast(AWCN_FILE));
                var ttcnTask = Task.Run(() => LoadAzimuthalTestDataFast(TTCN_FILE));
                Task.WaitAll(awcnTask, ttcnTask);

                (depthsAwcn, azAwcn, zAwcn) = awcnTask.Result;
                (depthsTtcn, azTtcn, zTtcn) = ttcnTask.Result;
            }
            catch (AggregateException agg)
            {
                // Unwrap to show the actual loader error rather than
                // "One or more errors occurred"
                var inner = agg.InnerException ?? agg;
                MessageBox.Show(
                    $"Failed to load UBI data\n\n{inner.Message}\n\n" +
                    $"Make sure {AWCN_FILE} and {TTCN_FILE} are in the same " +
                    "folder as the executable.",
                    "UBI data load error", MessageBoxButton.OK);
                Application.Current.Shutdown();
                return;
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Failed to load UBI data\n\n{ex.Message}",
                    "UBI data load error", MessageBoxButton.OK);
                Application.Current.Shutdown();
                return;
            }

            // Sanity: both channels must share the same depth count.
            if (depthsAwcn.Length != depthsTtcn.Length)
            {
                MessageBox.Show(
                    $"AWCN and TTCN have different depth counts " +
                    $"({depthsAwcn.Length} vs {depthsTtcn.Length}). " +
                    "These channels must be co-registered.",
                    "UBI data mismatch", MessageBoxButton.OK);
                Application.Current.Shutdown();
                return;
            }

            // Concatenate AWCN | gap | TTCN along the X axis.
            ConcatenateChannels(
                depthsAwcn, azAwcn, zAwcn, azTtcn, zTtcn,
                out float[] depths, out float[] xAxis, out float[,] zCombined);

            ConfigureAndPushChart(depths, xAxis, zCombined);
            UpdateToggleButtonLabel();
        }

        // -----------------------------------------------------------------------
        // NullModeToggle_Click — minimal toggle, no data re-push
        // -----------------------------------------------------------------------
        private void NullModeToggle_Click(object sender, RoutedEventArgs e)
        {
            _nullRendering = (_nullRendering == NullRenderMode.Black)
                ? NullRenderMode.Gaps
                : NullRenderMode.Black;

            Pesgo1.PeData.NullDataValueZ =
                _nullRendering == NullRenderMode.Black ? -999.0f : 0.0f;

            Pesgo1.PeFunction.Force3dxVerticeRebuild = true;
            Pesgo1.PeFunction.ReinitializeResetImage();
            Pesgo1.Invalidate();

            UpdateToggleButtonLabel();
        }

        private void UpdateToggleButtonLabel()
        {
            NullModeToggle.Content = _nullRendering == NullRenderMode.Black
                ? "Show Nulls as Gaps"
                : "Show Nulls as Black";
        }

        // -----------------------------------------------------------------------
        // ConfigureAndPushChart — full chart configuration at startup
        //
        // CALL ORDER MATTERS. PE silently discards manual scale settings
        // (ManualMinZ/MaxZ etc) when set before the Z data and dimensions
        // exist. Maintain this exact order:
        //
        //   1. Set Subsets/Points/DuplicateData
        //   2. Pre-allocate X/Y/Z arrays via max-index assignment
        //   3. Push X, Y, Z values via FastCopyFrom (bulk transfer)
        //   4. Set ManualScaleControlZ / MinZ / MaxZ (Z range pin)
        //   5. Set NullDataValueZ
        //   6. All other chart configuration (palette, axes, annotations)
        //   7. Force3dx flags
        //   8. ReinitializeResetImage + Invalidate
        // -----------------------------------------------------------------------
        private void ConfigureAndPushChart(
            float[] depths, float[] xAxis, float[,] zCombined)
        {
            int nDepths = depths.Length;
            int nCols = xAxis.Length;

            // ===== Step 1 — data dimensions =====
            Pesgo1.PeData.Subsets = nDepths;
            Pesgo1.PeData.Points = nCols;

            Pesgo1.PeData.DuplicateDataX = DuplicateData.PointIncrement;
            Pesgo1.PeData.DuplicateDataY = DuplicateData.SubsetIncrement;

            // ===== Step 2 — pre-allocate arrays =====
            // Max-index assignments grow the underlying arrays. Same pattern
            // as Pesgo Example 139 (Heatmap-Spectrogram).
            Pesgo1.PeData.X[0, nCols - 1] = 0;
            Pesgo1.PeData.Y[0, nDepths - 1] = 0;
            Pesgo1.PeData.Z[nDepths - 1, nCols - 1] = 0;

            // ===== Step 3 — bulk data push via FastCopyFrom =====
            //
            // FastCopyFrom is DuplicateData-aware:
            //   X with DuplicateDataX=PointIncrement uses 1D backing of
            //     length=Points, so we pass nCols elements.
            //   Y with DuplicateDataY=SubsetIncrement uses 1D backing of
            //     length=Subsets, so we pass nDepths elements.
            //   Z is the full 2D Subsets×Points grid.
            Pesgo1.PeData.X.FastCopyFrom(xAxis, nCols);

            // Y axis: depth values negated (with InvertedYAxis = true,
            // PE flips axis labels back to positive).
            float[] yNegated = new float[nDepths];
            for (int s = 0; s < nDepths; s++)
                yNegated[s] = -depths[s];
            Pesgo1.PeData.Y.FastCopyFrom(yNegated, nDepths);

            // Z grid: 2D overload accepts the float[,] directly.
            Pesgo1.PeData.Z.FastCopyFrom(zCombined);

            // ===== Step 4 — Z-range pin (matplotlib vmin/vmax equivalent) =====
            //
            // CRITICAL: must be set AFTER Z data exists.
            Pesgo1.PeGrid.Configure.ManualScaleControlZ = ManualScaleControl.MinMax;
            Pesgo1.PeGrid.Configure.ManualMinZ = 0.0F;
            Pesgo1.PeGrid.Configure.ManualMaxZ = 15.0F;

            Pesgo1.PeLegend.ContourLegendII.ManualContourScaleControl = ManualScaleControl.MinMax;
            Pesgo1.PeLegend.ContourLegendII.ManualContourMin = 0.0;
            Pesgo1.PeLegend.ContourLegendII.ManualContourMax = 15.0;

            // ===== Step 5 — null sentinel (initial mode is Black) =====
            Pesgo1.PeData.NullDataValueZ =
                _nullRendering == NullRenderMode.Black ? -999.0f : 0.0f;

            Pesgo1.PeData.Filter2D = Filter2D.Disable;

            Pesgo1.PeGrid.Option.InvertedYAxis = true;

            // ===== Step 6 — axis labels and titles =====
            Pesgo1.PeString.XAxisLabel = "Azimuth — North orientation, AWCN (left) | TTCN (right)";
            Pesgo1.PeString.YAxisLabel = "Depth ( ft )";

            Pesgo1.PeConfigure.ImageAdjustLeft = 50;
            Pesgo1.PeConfigure.ImageAdjustBottom = 50;

            // X axis range — force exact 0..738 with no padding
            Pesgo1.PeGrid.Configure.ManualScaleControlX = ManualScaleControl.MinMax;
            Pesgo1.PeGrid.Configure.ManualMinX = X_AXIS_MIN;
            Pesgo1.PeGrid.Configure.ManualMaxX = X_AXIS_MAX;

            // Manual gridline spacing: 90 units. AWCN gridlines align with
            // N/E/S/W/N at 0/90/180/270/360. TTCN gridlines fall at
            // 450/540/630/720 (= TTCN-local 72°/162°/252°/342°). Compass
            // markers themselves come from X-axis line annotations.
            Pesgo1.PeGrid.Configure.ManualXAxisTicknLine = true;
            Pesgo1.PeGrid.Configure.ManualXAxisLine = 90;
            Pesgo1.PeGrid.Configure.ManualXAxisTick = 30;
            Pesgo1.PeGrid.Option.CustomGridNumbersX = true;

            Pesgo1.PeColor.GridBold = true;

            // ===== Step 7 — visual styling — light theme matches field-print =====
            Pesgo1.PeColor.BitmapGradientMode = true;
            Pesgo1.PeColor.QuickStyle = QuickStyle.LightNoBorder;
            Pesgo1.PeColor.GraphGradientStyle = GradientStyle.Horizontal;
            Pesgo1.PeColor.GraphGradientStart = System.Windows.Media.Color.FromArgb(255, 250, 246, 235);
            Pesgo1.PeColor.GraphGradientEnd   = System.Windows.Media.Color.FromArgb(255, 250, 246, 235);

            // Custom afmhot-style 8-stop hot color ramp matching Schlumberger
            // field-print's UBI palette: black → dark red → red → orange →
            // amber → pale yellow → white. AWCN and TTCN share this single
            // palette since they use the same 0–15 normalized scale.
            Pesgo1.PePlot.Allow.ContourColors = true;
            Pesgo1.PePlot.Allow.ContourColorsShadows = true;

            Pesgo1.PeColor.ContourColorBlends = 10;

            Pesgo1.PeColor.ContourColors.Clear();
            Pesgo1.PeColor.ContourColors[0] = System.Windows.Media.Color.FromRgb(  0,   0,   0); // black
            Pesgo1.PeColor.ContourColors[1] = System.Windows.Media.Color.FromRgb( 70,   0,   0); // very dark red
            Pesgo1.PeColor.ContourColors[2] = System.Windows.Media.Color.FromRgb(160,  30,   0); // dark red
            Pesgo1.PeColor.ContourColors[3] = System.Windows.Media.Color.FromRgb(220,  70,  10); // red-orange
            Pesgo1.PeColor.ContourColors[4] = System.Windows.Media.Color.FromRgb(255, 130,  30); // orange
            Pesgo1.PeColor.ContourColors[5] = System.Windows.Media.Color.FromRgb(255, 190,  70); // amber
            Pesgo1.PeColor.ContourColors[6] = System.Windows.Media.Color.FromRgb(255, 230, 140); // pale yellow
            Pesgo1.PeColor.ContourColors[7] = System.Windows.Media.Color.FromRgb(255, 255, 255); // white

            Pesgo1.PeColor.ContourColorSet = ContourColorSet.ContourColors;

            // Legend labels at quartile positions matching 0–15 range
            Pesgo1.PeLegend.ContourLegendPrecision = ContourLegendPrecision.ZeroDecimals;
            Pesgo1.PeLegend.ContourStyle = true;
            Pesgo1.PeLegend.Location = LegendLocation.Top;
            Pesgo1.PeString.ContourLabels[0]  = "0";
            Pesgo1.PeString.ContourLabels[35] = "7.5";
            Pesgo1.PeString.ContourLabels[70] = "15";

            Pesgo1.PePlot.Method = SGraphPlottingMethod.ContourColors;

            Pesgo1.PeUserInterface.Menu.DataShadow = MenuControl.Hide;

            // ===== Step 8 — zoom and interaction (no initial zoom) =====
            Pesgo1.PeUserInterface.Scrollbar.MouseWheelZoomFactor = 1.4F;
            Pesgo1.PeUserInterface.Scrollbar.MouseWheelZoomSmoothness = 2;
            Pesgo1.PeGrid.GridBands = false;

            Pesgo1.PeUserInterface.Allow.ZoomStyle = ZoomStyle.Ro2Not;
            Pesgo1.PeUserInterface.Allow.Zooming = AllowZooming.HorzAndVert;
            Pesgo1.PeUserInterface.Scrollbar.MouseWheelFunction = MouseWheelFunction.HorizontalVerticalZoom;

            Pesgo1.PeUserInterface.Scrollbar.ScrollingVertZoom = true;
            Pesgo1.PeUserInterface.Scrollbar.ScrollingHorzZoom = true;

            // ===== Step 9 — compass markers via X-axis line annotations =====
            Pesgo1.PeAnnotation.Show = true;
            Pesgo1.PeAnnotation.ShowAnnotationText = true;
            Pesgo1.PeAnnotation.InFront = true;

            //   AWCN half (X = 0..360):  N at 0, E at 90, S at 180, W at 270, N at 360
            //   TTCN half (X = 378..738): N at 378, E at 468, S at 558, W at 648, N at 738
            double[] compassX     = { 0, 90, 180, 270, 360, 378, 468, 558, 648, 738 };
            string[] compassLabel = { "N", "E", "S", "W", "N", "N", "E", "S", "W", "N" };

            for (int i = 0; i < compassX.Length; i++)
            {
                Pesgo1.PeAnnotation.Line.XAxis[i] = compassX[i];
                Pesgo1.PeAnnotation.Line.XAxisType[i] = LineAnnotationType.Dot;
                Pesgo1.PeAnnotation.Line.XAxisColor[i] =
                    System.Windows.Media.Color.FromArgb(180, 60, 60, 60);
                Pesgo1.PeAnnotation.Line.XAxisText[i] = compassLabel[i];
                Pesgo1.PeAnnotation.Line.XAxisInFront[i] = AnnotationInFront.InFront;
            }

            // ===== Step 10 — legend, grid, plot-method allow =====
            Pesgo1.PeGrid.InFront = true;
            Pesgo1.PeGrid.LineControl = GridLineControl.YAxis;
            Pesgo1.PeGrid.Style = GridStyle.Dot;

            Pesgo1.PePlot.Allow.Line = false;
            Pesgo1.PePlot.Allow.Point = false;
            Pesgo1.PePlot.Allow.Bar = false;
            Pesgo1.PePlot.Allow.Area = false;
            Pesgo1.PePlot.Allow.Spline = false;
            Pesgo1.PePlot.Allow.SplineArea = false;
            Pesgo1.PePlot.Allow.PointsPlusLine = false;
            Pesgo1.PePlot.Allow.PointsPlusSpline = false;
            Pesgo1.PePlot.Allow.BestFitCurve = false;
            Pesgo1.PePlot.Allow.BestFitLine = false;
            Pesgo1.PePlot.Allow.Stick = false;

            // ===== Step 11 — titles and fonts =====
            Pesgo1.PeString.MainTitle =
                "Wireline UBI — FORGE 16A(78)-32 R3B HF — AWCN + TTCN Dual Contour";
            Pesgo1.PeString.SubTitle =
                $"AWCN amplitude (left) | TTCN transit time (right) — 0–15 normalized — " +
                $"{nDepths} depths × {nCols} cols (180 + {N_GAP_COLS} gap + 180)";

            Pesgo1.PeGrid.Configure.AutoMinMaxPadding = 0;

            Pesgo1.PeFont.FontSize = Gigasoft.ProEssentials.Enums.FontSize.Medium;
            Pesgo1.PeFont.Fixed = true;

            Pesgo1.PeUserInterface.Dialog.Axis = false;
            Pesgo1.PeUserInterface.Dialog.Style = false;
            Pesgo1.PeUserInterface.Dialog.Subsets = false;

            Pesgo1.PeConfigure.TextShadows = TextShadows.BoldText;
            Pesgo1.PeFont.MainTitle.Bold = true;
            Pesgo1.PeFont.SubTitle.Bold = true;
            Pesgo1.PeFont.Label.Bold = true;

            // ===== Step 12 — export defaults =====
            Pesgo1.PeSpecial.DpiX = 600;
            Pesgo1.PeSpecial.DpiY = 600;
            Pesgo1.PeUserInterface.Dialog.AllowEmfExport = false;
            Pesgo1.PeUserInterface.Dialog.AllowWmfExport = false;
            Pesgo1.PeUserInterface.Dialog.ExportSizeDef = ExportSizeDef.NoSizeOrPixel;
            Pesgo1.PeUserInterface.Dialog.ExportTypeDef = ExportTypeDef.Png;
            Pesgo1.PeUserInterface.Dialog.ExportDestDef = ExportDestDef.Clipboard;
            Pesgo1.PeUserInterface.Dialog.ExportUnitXDef = "1280";
            Pesgo1.PeUserInterface.Dialog.ExportUnitYDef = "768";
            Pesgo1.PeUserInterface.Dialog.ExportImageDpi = 300;

            // ===== Step 13 — GPU rendering pipeline =====
            Pesgo1.PeConfigure.Composite2D3D = Composite2D3D.Foreground;
            Pesgo1.PeConfigure.RenderEngine = RenderEngine.Direct3D;
            Pesgo1.PeData.ComputeShader = true;

            // ===== Step 14 — XYZ cursor prompt =====
            Pesgo1.PeUserInterface.Cursor.PromptLocation = CursorPromptLocation.ToolTip;
            Pesgo1.PeUserInterface.Cursor.PromptTracking = true;
            Pesgo1.PeUserInterface.Cursor.PromptStyle = CursorPromptStyle.XYValues;
            Pesgo1.PeUserInterface.Cursor.HourGlassThreshold = 9999999;

            Pesgo1.PeCustomGridNumber += Pesgo1_PeCustomGridNumber;

            Pesgo1.PeFunction.Force3dxNewColors = true;
            Pesgo1.PeFunction.Force3dxVerticeRebuild = true;

            // ===== Step 15 — render =====
            Pesgo1.PeFunction.ReinitializeResetImage();
            Pesgo1.Invalidate();
        }

        // =======================================================================
        // LoadAzimuthalTestDataFast — single-pass span-based loader
        //
        // Format (from extract_azimuthal.py):
        //   UTF-16 LE with optional BOM, tab-separated, CRLF
        //   Column 0: azimuth (degrees) — NOT parsed (synthesized from convention)
        //   Column 1: depth (ft) — parsed only for first row of each depth block
        //   Column 2: value — parsed every line; empty means null
        //   Order: outer loop = depth, inner loop = azimuth (180 cols per depth)
        //
        // Performance optimizations vs the original two-pass loader:
        //   - File.ReadAllBytes + Encoding.Unicode.GetString avoids the
        //     String[] allocation that File.ReadAllLines produces (would be
        //     910K small string allocations for our files).
        //   - Span-based parsing: ReadOnlySpan<char>.IndexOf for tab/newline
        //     scanning, float.Parse(span) overload that doesn't allocate.
        //   - Single forward pass; no separate dimension-discovery pass.
        //   - Total line count derived from \n count → N depths = lines / 180.
        //   - Azimuth column NOT parsed; synthesized as 1, 3, ..., 359 from
        //     the known extractor convention.
        //   - Depth column parsed only on first row of each block (every
        //     180 lines), reducing depth parses from 910K to 5056.
        //
        // Returns (depths, azimuths, values) tuple for Task.Run compatibility.
        // =======================================================================
        private static (float[] depths, float[] azimuths, float[,] values)
            LoadAzimuthalTestDataFast(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);

            // Strip UTF-16 LE BOM if present (FF FE)
            int byteStart = 0;
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
                byteStart = 2;

            string content = Encoding.Unicode.GetString(
                bytes, byteStart, bytes.Length - byteStart);

            ReadOnlySpan<char> span = content.AsSpan();

            // Count newlines to derive nDepths.
            int newlineCount = 0;
            for (int i = 0; i < span.Length; i++)
                if (span[i] == '\n') newlineCount++;

            // Lines = newlines + 1 if file doesn't end with newline,
            // else newlines exactly. Either way, total cells = lines / 180.
            // Use floor — ignore any trailing partial line.
            int totalLines = newlineCount;
            if (span.Length > 0 && span[span.Length - 1] != '\n')
                totalLines++;
            int nDepths = totalLines / N_AZ_PER_CHANNEL;

            if (nDepths < 1)
                throw new InvalidDataException(
                    $"File {Path.GetFileName(path)} has fewer than {N_AZ_PER_CHANNEL} " +
                    "lines — not a valid azimuthal grid.");

            float[] depths = new float[nDepths];
            float[] azimuths = new float[N_AZ_PER_CHANNEL];
            float[,] values = new float[nDepths, N_AZ_PER_CHANNEL];

            // Synthesize azimuth array from extractor's known convention:
            // 180 sectors at 2° spacing, centered on odd degrees: 1, 3, ..., 359
            for (int i = 0; i < N_AZ_PER_CHANNEL; i++)
                azimuths[i] = 1f + i * 2f;

            var inv = CultureInfo.InvariantCulture;
            const NumberStyles ns = NumberStyles.Float;

            int rowIdx = 0;
            int colIdx = 0;
            int idx = 0;
            int spanLen = span.Length;

            while (idx < spanLen && rowIdx < nDepths)
            {
                // Find end of current line
                int lineStart = idx;
                int searchLen = spanLen - idx;
                int nlOffset = span.Slice(idx).IndexOf('\n');
                int lineEnd = (nlOffset < 0) ? spanLen : idx + nlOffset;

                // Trim trailing \r (CRLF)
                int contentEnd = lineEnd;
                if (contentEnd > lineStart && span[contentEnd - 1] == '\r')
                    contentEnd--;

                int lineLen = contentEnd - lineStart;

                // Skip blank lines (defensive — shouldn't happen with our format)
                if (lineLen > 0)
                {
                    ReadOnlySpan<char> line = span.Slice(lineStart, lineLen);

                    // Find first tab — separates azimuth from rest
                    int firstTab = line.IndexOf('\t');
                    if (firstTab < 0)
                        throw new InvalidDataException(
                            $"Malformed line at depth row {rowIdx}, col {colIdx}: " +
                            $"missing first tab.");

                    // After first tab: depth\tvalue
                    ReadOnlySpan<char> afterFirst = line.Slice(firstTab + 1);
                    int secondTabRel = afterFirst.IndexOf('\t');
                    if (secondTabRel < 0)
                        throw new InvalidDataException(
                            $"Malformed line at depth row {rowIdx}, col {colIdx}: " +
                            $"missing second tab.");

                    ReadOnlySpan<char> depthSpan = afterFirst.Slice(0, secondTabRel);
                    ReadOnlySpan<char> valueSpan = afterFirst.Slice(secondTabRel + 1);

                    // Parse depth only on first row of each depth block
                    if (colIdx == 0)
                        depths[rowIdx] = float.Parse(depthSpan, ns, inv);

                    // Parse value; empty → null sentinel (NULL_VALUE_IN_Z_GRID = 0)
                    float v;
                    if (valueSpan.IsEmpty || valueSpan.IsWhiteSpace())
                        v = NULL_VALUE_IN_Z_GRID;
                    else
                        v = float.Parse(valueSpan, ns, inv);

                    values[rowIdx, colIdx] = v;

                    colIdx++;
                    if (colIdx >= N_AZ_PER_CHANNEL)
                    {
                        colIdx = 0;
                        rowIdx++;
                    }
                }

                if (nlOffset < 0)
                    break;
                idx = lineEnd + 1;
            }

            return (depths, azimuths, values);
        }

        // =======================================================================
        // ConcatenateChannels — build the dual-contour grid
        //
        //   Output X axis: [AWCN_native_X] + [9 gap cols at 361..377] +
        //                  [TTCN_native_X + TTCN_X_OFFSET]
        //   Output Z grid: depths × (Aa + 9 + At)
        //
        // Gap columns carry NULL_VALUE_IN_Z_GRID (0.0).
        // =======================================================================
        private static void ConcatenateChannels(
            float[] depths,
            float[] xAwcn, float[,] zAwcn,
            float[] xTtcn, float[,] zTtcn,
            out float[] outDepths, out float[] outX, out float[,] outZ)
        {
            int N = depths.Length;
            int Aa = xAwcn.Length;
            int At = xTtcn.Length;
            int G = N_GAP_COLS;
            int totalCols = Aa + G + At;

            outDepths = depths;
            outX = new float[totalCols];
            outZ = new float[N, totalCols];

            // AWCN cols at native X (already in 0..360)
            for (int p = 0; p < Aa; p++)
                outX[p] = xAwcn[p];

            // Gap cols at fixed degree positions: 361, 363, ..., 377
            for (int p = 0; p < G; p++)
                outX[Aa + p] = 360.0f + 1.0f + p * 2.0f;

            // TTCN cols offset by TTCN_X_OFFSET so they start past the gap
            for (int p = 0; p < At; p++)
                outX[Aa + G + p] = xTtcn[p] + TTCN_X_OFFSET;

            // Z grid: copy AWCN, fill gap with NULL_VALUE_IN_Z_GRID, copy TTCN
            for (int s = 0; s < N; s++)
            {
                for (int p = 0; p < Aa; p++)
                    outZ[s, p] = zAwcn[s, p];

                for (int p = 0; p < G; p++)
                    outZ[s, Aa + p] = NULL_VALUE_IN_Z_GRID;

                for (int p = 0; p < At; p++)
                    outZ[s, Aa + G + p] = zTtcn[s, p];
            }
        }

        // =======================================================================
        // PeCustomGridNumber — relabel X-axis gridline numbers
        //
        // AWCN gridlines (0/90/180/270/360):  "N" / "E" / "S" / "W" / "N"
        // Gutter zone (361..377):             ""  (blank)
        // TTCN gridlines (450/540/630/720):   actual TTCN-local degrees
        //
        // AxisType codes:  0=Y, 1=RY, 2=X, 3=TX, 4=Z
        // =======================================================================
        private void Pesgo1_PeCustomGridNumber(
            object sender,
            Gigasoft.ProEssentials.EventArg.CustomGridNumberEventArgs e)
        {
            if (e.AxisType != 2) return;

            double v = e.NumberValue;

            if (v <= 360.5)
            {
                if (Math.Abs(v -   0) < 0.5) e.NumberString = "N";
                else if (Math.Abs(v -  90) < 0.5) e.NumberString = "E";
                else if (Math.Abs(v - 180) < 0.5) e.NumberString = "S";
                else if (Math.Abs(v - 270) < 0.5) e.NumberString = "W";
                else if (Math.Abs(v - 360) < 0.5) e.NumberString = "N";
                else e.NumberString = $"{v:0}\u00B0";
            }
            else if (v < TTCN_X_OFFSET - 0.5)
            {
                e.NumberString = "";
            }
            else
            {
                double localDeg = v - TTCN_X_OFFSET;
                e.NumberString = $"{localDeg:0}\u00B0";
            }
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
        }
    }
}
