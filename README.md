# WPF Chart — Wireline UBI Dual-Contour Borehole Image · ProEssentials

ProEssentials v10 WPF .NET 8 — dual-channel ultrasonic borehole image rendered as a single concatenated contour chart. Two co-registered Schlumberger UBI channels (AWCN amplitude + TTCN transit time) share one chart, one colormap, one colorbar, one zoom event — separated by a 5% null-data gutter. Depth-inverted Y axis, custom 8-stop afmhot palette, compass-direction X labels, runtime null-rendering toggle. Real geothermal well data from the Utah FORGE site. C# · PesgoWpf · Direct3D · ComputeShader.

![ProEssentials Wireline UBI Dual Contour](docs/gigasoft-demo-wireline-awcn-ttcn.png)

---

## What this demonstrates

ProEssentials' `ContourColors` plotting method renders one Z grid per chart by design. This sample shows a creative single-chart pattern for **two co-registered azimuthal channels**: concatenate them along the X axis with a small null-data gutter between halves. PE sees one contour pass; the viewer sees two side-by-side borehole images that share depth axis, color scale, and zoom state perfectly.

The technique is broadly useful any time you have multiple measurements on the same domain (depth here; could be time, distance, frequency) that you want to compare visually without sacrificing the perfect alignment that a single chart provides.

Specific techniques in this repo:

* **Dual contour via X-axis concatenation** with NullDataValueZ-driven gutter
* **DuplicateDataX/Y bulk data layout** with `FastCopyFrom` for million-cell GPU push in milliseconds
* **Custom 8-stop afmhot color palette** matching the Schlumberger field-print convention
* **Inverted depth axis** (negate-and-invert pattern) so depth increases downward per geological convention
* **`PeCustomGridNumber` event** for compass-direction (N/E/S/W) X-axis labels
* **`PeAnnotation.Line.XAxis` line annotations** as compass markers in the TTCN half (where 90-step gridlines don't align)
* **Runtime null-rendering mode toggle** — flip `NullDataValueZ` to switch between "nulls render as black" and "nulls become contour holes" without re-pushing data
* **Span-based parallel data loader** — two 35MB UTF-16 files load in milliseconds via `Task.Run` + `ReadOnlySpan<char>` parsing

---

## Quick start

```bash
git clone https://github.com/GigasoftInc/wpf-chart-ultrasonic-borehole-image-dual-contour-proessentials.git
cd wpf-chart-ultrasonic-borehole-image-dual-contour-proessentials
```

Open `WirelineUbi.sln` in Visual Studio 2022 (or `dotnet build \\\&\\\& dotnet run` from the command line). NuGet restores `ProEssentials.Chart.Net80.x64.Wpf` automatically. The two `TestData\\\_FORGE\\\_\\\*.txt` files in the repo root are copied to the output folder on build.

Requirements: .NET 8 SDK, x64 platform, Windows.

---

## The data

Utah FORGE 16A(78)-32 — a deep, hot, dry crystalline-rock geothermal research well operated by the U.S. Department of Energy and the University of Utah. The Schlumberger UBI tool was run in this well in December 2020 to image the borehole wall ultrasonically.

|Channel|Description|Field-print scale|
|-|-|-|
|**AWCN**|Image of 1st-Echo Amplitude, normalized|0–15 dB|
|**TTCN**|Transit-Time Image, normalized|0–15 µs|

**Reading the chart.** AWCN bright (yellow/white) = strong reflector = competent borehole wall. AWCN dark = absorbed/scattered echo, often from breakouts where in-situ stress has spalled the wall. TTCN bright = longer tool-to-wall travel time = larger borehole radius; the visible **sinusoidal banding** in TTCN encodes borehole eccentricity and ovality, with maxima at the directions where the well is widest.

|Property|Value|
|-|-|
|**Depth interval**|5077.13 – 7099.13 ft|
|**Casing shoe**|5132 ft (above this is cased, below is open hole at 8.75″)|
|**Bottom of well**|\~7099 ft TD on this run|
|**Source resolution**|0.4 in (0.0333 ft) depth, 2° azimuth|
|**Demo file resolution**|0.4 ft depth (stride 12), 2° azimuth|
|**Demo grid per channel**|5056 depths × 180 azimuths|
|**Concatenated chart grid**|5056 × 369 (180 + 9 gap + 180) = 1.87M cells|

**Data source.** Utah FORGE Geothermal Data Repository — McLennan, J. (2021). *Utah FORGE: Well 16A(78)-32 Logging Data — Run 3B*. DOI [10.15121/1814488](https://doi.org/10.15121/1814488). Licensed CC-BY 4.0.

The TestData files committed to this repo are derived from the original source DLIS via the scripts in [`tools/`](tools/). See [`tools/README.md`](tools/README.md) for instructions on regenerating from the original source — or producing similar files from a different UBI dataset.

---

## The chart

**Layout.** Concatenated X axis with degree-based coordinates:

```
X = 1, 3, ..., 359        (180 AWCN azimuth sectors, 2° each)
X = 361, 363, ..., 377    (  9 null-data gutter columns ≈ 5%)
X = 379, 381, ..., 737    (180 TTCN azimuth sectors, 2° each)
```

Each azimuth sector is the average of all UBI samples whose tool azimuth fell within that 2° bin during the depth row's tool rotation. The 9 gutter columns carry `Z = 0.0` and are styled to act as a visible separator between the two halves; PE's contour interpolation cannot bridge across them.

**Compass markers.** N/E/S/W/N at the four cardinal points of each half, rendered as `PeAnnotation.Line.XAxis` line annotations. The auto-placed gridlines (every 90 X-units) align cleanly with AWCN's compass points but not TTCN's (TTCN gridlines fall at local 72°/162°/252°/342°). The `PeCustomGridNumber` event handler labels AWCN gridlines as compass letters and TTCN gridlines as raw degrees, with the gutter zone blanked.

**Colormap.** Custom 8-stop afmhot-style ramp matching Schlumberger field-print convention: black → very dark red → red → red-orange → orange → amber → pale yellow → white. Applied via `PeColor.ContourColors\\\[]` and `PeColor.ContourColorSet = ContourColors`. Z range pinned to 0–15 via `ManualScaleControlZ` (equivalent to matplotlib's `imshow(vmin=0, vmax=15)`) — values exceeding 15 saturate to white per the Schlumberger field-print convention.

**Depth axis.** Inverted Y axis with negated data (the canonical PE pattern for depth charts). Depth increases downward; labels read positive ("5077", "5400", "7000") because `InvertedYAxis = true` flips them.

---

## Null-rendering modes

The toggle button in the chart's top-right corner switches between two PE behaviors for null cells. The Z grid is loaded once with `0.0` substituted for null cells; the toggle just changes how PE interprets those cells:

|Mode|`NullDataValueZ`|Behavior|Visual character|
|-|-|-|-|
|**Black** (default)|`-999` (no match)|Z=0 cells render normally, mapped to first palette stop (black)|Clean. Matches Schlumberger field-print convention. Breakout streaks read as crisp dark vertical features.|
|**Gaps**|`0`|Z=0 cells skipped from mesh construction; their absence creates contour holes|Honest "no data here" representation. Boundary interpolation produces a white-speckle texture characteristic of contour-with-null rendering.|

The toggle is implemented as a single `NullDataValueZ` property change + `Force3dxVerticeRebuild` + redraw — no data re-push, no `PeFunction.Reset`. See `NullModeToggle\\\_Click` in `MainWindow.xaml.cs`.

This trick works because both modes describe the same Z grid. matplotlib's pixel-paint `imshow` doesn't have an analog for the **Gaps** mode — pixel-paint never has the contour-mesh-with-holes problem. It's specifically a contour-rendering choice.

---

## Code walkthrough

|File|Purpose|
|-|-|
|`MainWindow.xaml`|PesgoWpf chart fills the window, with a `Button` overlaid top-right for the null-mode toggle|
|`MainWindow.xaml.cs`|Data loading, channel concatenation, full chart configuration, toggle handler|
|`WirelineUbi.csproj`|`<PackageReference>` to `ProEssentials.Chart.Net80.x64.Wpf` + `<Content Include>` for the two TestData files|
|`tools/extract\\\_azimuthal.py`|Source DLIS → TestData files (stride control, channel selection)|
|`tools/clip\\\_null\\\_filter.py`|Post-processes TestData files to clip values to display range and standardize null markers|
|`tools/README.md`|Pipeline documentation for regenerating TestData from source DLIS|

Key methods in `MainWindow.xaml.cs`:

* **`Pesgo1\\\_Loaded`** — orchestrates the load. `Task.Run` for parallel AWCN + TTCN loading, then `ConcatenateChannels` to build the dual grid, then `ConfigureAndPushChart` to apply the chart configuration in the canonical PE order.
* **`LoadAzimuthalTestDataFast`** — single-pass span-based loader. Avoids `string.Split` allocations, skips parsing the X column (synthesized from convention), parses depth only on the first row of each block (1/180 of lines), parses values via `float.Parse(ReadOnlySpan<char>, ...)`. Net effect: \~8× faster than the obvious `ReadAllLines` + per-cell `Parse` approach.
* **`ConcatenateChannels`** — pure function. AWCN cols at native X (1°..359°), 9 gap cols at 361°..377° carrying `NULL\\\_VALUE\\\_IN\\\_Z\\\_GRID`, TTCN cols at TTCN\_X\_OFFSET-shifted positions (379°..737°).
* **`ConfigureAndPushChart`** — the chart itself. The order of property assignments matters; see the `// CALL ORDER MATTERS` comment block. The Z-range pin (`ManualMinZ`/`MaxZ`) must be set after the Z data exists.
* **`NullModeToggle\\\_Click`** — the four-line toggle handler. Just changes `NullDataValueZ`, forces vertex rebuild, redraws. No data re-push.
* **`Pesgo1\\\_PeCustomGridNumber`** — event handler called per gridline; relabels AWCN gridlines as N/E/S/W and TTCN gridlines as raw degrees with "°" suffix.

---

## Discovered constraint — DuplicateData re-entry

While building this sample we discovered an undocumented constraint in PE's `DuplicateDataX/Y` mode that's worth knowing about for any developer doing similar work. The constraint affects **re-pushing data on a previously-rendered chart** (not initial render, not steady-state in-place updates).

`PeData.DuplicateDataX/Y` enable a 1D backing store for the X or Y array when one axis is degenerate (one X per point shared across subsets, or one Y per subset shared across points). On the first `ReinitializeResetImage`, PE caches an internal divisor that translates 2D `\\\[s, p]` index writes into 1D backing-store slots. This divisor persists across renders. If you call the full configure-and-push sequence a second time without an intervening `PeFunction.Reset()`, the second call's `\\\[s, p]` writes go through the cached divisor and land in unexpected slots — producing stride-corrupted axis data on the affected dimension.

**Consequence:** if you want to re-render with new data and `DuplicateData` is active, call `PeFunction.Reset()` first. This sample sidesteps the issue entirely by pushing data exactly once at startup; the toggle changes only how PE interprets the existing grid, not the grid contents.

---

## Controls

|Action|Result|
|-|-|
|Top-right button|Toggle null-rendering mode (Black ↔ Gaps)|
|Left-click drag|Zoom box|
|Mouse wheel|Horizontal + vertical zoom|
|Right-click|Context menu (export, print, customize)|

---

## License

Example code is MIT licensed.

ProEssentials chart library is referenced via NuGet (commercial license required for production use; full evaluation included with the package).

The FORGE 16A(78)-32 logging data is licensed CC-BY 4.0 by McLennan/Utah FORGE/U.S. Department of Energy. See [`tools/README.md`](tools/README.md) for citation details.

---

## See also

* [Track 1 — Wireline VDL Cement Bond Log](https://github.com/GigasoftInc/wpf-chart-vdl-wireline-acoustic-cement-bond-log-heatmap-contour) — same dataset's R3A acoustic-cement-bond log run, demonstrating the contour-injection technique on the depth axis. Same chart skeleton (PesgoWpf + ContourColors + DuplicateDataX/Y + ComputeShader + Direct3D), different data character.
* [ProEssentials WPF Chart documentation](https://gigasoft.com/wpf-chart)

