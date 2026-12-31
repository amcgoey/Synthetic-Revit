# Research Report: Perceptual Color Gradient Interpolation, Categorical Palettes, and Multi-Channel Revit V/G Ergonomics

**Date:** 2026-12-31  
**Issue:** [Research perceptual color gradient interpolation, categorical palettes, and multi-channel Revit V/G ergonomics (#490)](https://github.com/amcgoey/Synthetic-Revit/issues/490) (Parent map: [#488](https://github.com/amcgoey/Synthetic-Revit/issues/488))  
**Scope:** Zero-dependency C# color science (`net48;net8.0-windows8.0;net10.0-windows8.0`, C# 9.0), categorical palettes & `<New Values>` assignment, Autodesk Revit 2023–2027 `Color` / `OverrideGraphicSettings` / `FillPatternElement` constraints, and reusable `Platform/UI/` module & WPF control seams.  
**Primary Sources Verified:**
- Björn Ottosson, *A perceptual color space for image processing* (`OKLab`): `https://bottosson.github.io/posts/oklab/`
- Björn Ottosson, *sRGB gamut clipping*: `https://bottosson.github.io/posts/gamutclipping/`
- W3C *CSS Color Module Level 4* (interpolation, hue arcs, powerless components, gamut mapping): `https://www.w3.org/TR/css-color-4/`
- W3C *WCAG 2.1* (Relative Luminance, SC 1.4.3, SC 1.4.11): `https://www.w3.org/TR/WCAG21/`
- IEC 61966-2-1 sRGB transfer function (extended form per CSS Color 4)
- Masataka Okabe & Kei Ito, *Color Universal Design (CUD)* (2008): `https://jfly.uni-koeln.de/color/`
- Paul Tol, *Colour Schemes*, SRON/EPS/TN/09-002: `https://sronpersonalpages.nl/~pault/`
- Mark Harrower & Cynthia A. Brewer, *ColorBrewer.org*, *The Cartographic Journal* 40(1):27–37 (2003): `https://colorbrewer2.org/`
- Stéfan van der Walt & Nathaniel Smith, Matplotlib `viridis` (`lib/matplotlib/_cm_listed.py`, SciPy 2015): `https://github.com/matplotlib/matplotlib/blob/main/lib/matplotlib/_cm_listed.py`
- Kenneth L. Kelly, *Twenty-two colors of maximum contrast*, *Color Engineering* (1965)
- Chris Glasbey, Gerie van der Heijden, Vivian Toh, & Alison Gray, *Colour displays for categorical images*, *Color Research & Application* 32(4):304–309 (2007)
- Installed NuGet `Revit_All_Main_Versions_API_x64` `RevitAPI.xml` (`2023.0.0`, `2024.2.0`, `2025.0.0`, `2026.0.0`, `2027.2.0`)
- Repo files: [ColorModel.cs](../../src/RevitDOM/Core/Models/ColorModel.cs), [ColorTranslator.cs](../../src/RevitDOM/Addin/Translation/ColorTranslator.cs), [ViewFilterOverrideModel.cs](../../src/RevitDOM/Core/Models/ViewFilterOverrideModel.cs), [ViewFilterOverrideExtensions.cs](../../src/RevitDOM/Addin/Translation/ViewFilterOverrideExtensions.cs), [CategoryGraphicOverrideTranslator.cs](../../src/RevitDOM/Addin/Translation/CategoryGraphicOverrideTranslator.cs), [GraphicOverrideUtility.cs](../../src/RevitDOM/Addin/Operations/GraphicOverrideUtility.cs), [Synthetic.Core.csproj](../../src/Synthetic.Core/Synthetic.Core.csproj), [SyntheticTheme.xaml](../../src/Platform/UI/Addin/SyntheticTheme.xaml), [SyntheticThemeDictionary.cs](../../src/Platform/UI/Addin/SyntheticThemeDictionary.cs), [Synthetic_UI_Theme_Specification.md](../Synthetic_UI_Theme_Specification.md), [ArchitectureFitnessRules.cs](../../tests/Architecture/Logic/ArchitectureFitnessRules.cs)

---

## Executive Summary

1. **Zero-dependency `OKLab`/`OKLCH` + CSS Color 4 math fits cleanly in `Synthetic.Core`:** The full `sRGB ↔ linear RGB ↔ OKLab ↔ OKLCH` pipeline, hue-arc interpolation (`shorter`/`longer`/`increasing`/`decreasing`) with achromatic powerless-hue handling (`C ≤ 0.000004`), and binary-search `OKLCH` gamut mapping (`JND = 0.02`, `ε = 0.0001`) require only `System.Math` (~150–250 lines of C# 9.0, zero NuGet packages). Round-trip error verified across sample swatches and all 256 gray levels is **`≤ 1.93 × 10⁻⁴`** in `[0..255]`, while proving grayscale inputs generate **`C ≈ 3.73 × 10⁻⁸, h ≈ 89.9°`** if the achromatic epsilon guard is omitted.
2. **Curated colorblind-safe palettes + existing-color-aware `OKLCH` fallback:** Ship curated architectural sets (Paul Tol `Light` for background fills, `Muted` / ColorBrewer `Set2` for categorical diagrams, Okabe-Ito chromatic subset for linework) with **existing-color-aware** `<New Values>` assignment that skips used colors within a minimum `ΔE_OK` distance before spilling into golden-angle (`137.507764°`) `OKLCH` with alternating lightness tiers. Never rely on `string.GetHashCode()` (randomized per process on .NET 8/10).
3. **Revit 2023–2027 V/G API invariants and existing repo pitfalls:**
   - All four `OverrideGraphicSettings.Set{Surface,Cut}{Background,Foreground}PatternId` methods require **`FillPatternTarget.Drafting`**. Solid-fill lookup must filter `FillPatternElement` by `fp.Target == FillPatternTarget.Drafting && fp.IsSolidFill` — never by English name `"Solid fill"`.
   - Revit exposes **no cut transparency override** (`SetCutTransparency` is absent across 2023–2027); `SetSurfaceTransparency` covers projection surfaces only (`0–100` inclusive).
   - **Repo pitfall:** `ViewFilterOverrideModel` initializes the 4 `Is*PatternVisible` flags to `false` (Revit's unset default is `true`) and both line weights to `0` (invalid in Revit; unset sentinel is `OverrideGraphicSettings.InvalidPenNumber = -1`, valid pens `1–16`). `GraphicOverrideUtility.cs` also has no `IsSolidFill` lookup helper today.
   - Coordinate multi-channel colors in `OKLCH` from a single base color `B`, checking WCAG 2.1 contrast against **both** sheet white (`#FFFFFF`) and Revit's active canvas background (`ColorOptions.GetColorOptions().BackgroundColor`, available since Revit 2020.1).
4. **Clean `Platform/` seam respects `ArchitectureFitnessRules`:** `RevitDOM` is explicitly **forbidden** from referencing `Synthetic.Platform.UI` or `System.Windows` ([ArchitectureFitnessRules.cs](../../tests/Architecture/Logic/ArchitectureFitnessRules.cs#L798-L808)). Keep pure CLR color math (zero `System.Windows` dependencies) + generic ViewModels in `src/Platform/UI/Core/Color/`, and flat themed WPF controls (`ColorSwatchPicker`, `GradientStopBar`, `ColorEditorControl`) in `src/Platform/UI/Addin/Controls/`. Keep **View Filter Scheme** domain concepts (`ViewFilterOverrideModel` channels, `Surface`/`Cut` pairing presets, `FillPatternElement` lookup, `ColorModel` mapping) strictly above `Platform/`. Adding themed XAML controls requires updating `ExpectedThemedXamlViewCount` (currently `40`) and adding flat dark `Slider` / `Popup` / `ContextMenu` styles missing from `SyntheticTheme.xaml`.

---

## 1. Zero-Dependency Perceptual Gradient Math (`Core/`)

### 1.1 `sRGB ↔ linear RGB` (IEC 61966-2-1, Extended Form)

For normalized gamma-encoded sRGB channel $c_s \in \mathbb{R}$ (with 8-bit input $c_s = c_8 / 255.0$) and linear-light channel $c$:

**Decode (`sRGB → linear RGB`, sign-preserving extension per CSS Color 4):**
$$\operatorname{srgbToLinear}(c_s) = \operatorname{sign}(c_s) \cdot \begin{cases} |c_s| / 12.92 & \text{if } |c_s| \le 0.04045 \\ \left(\frac{|c_s| + 0.055}{1.055}\right)^{2.4} & \text{if } |c_s| > 0.04045 \end{cases}$$

**Encode (`linear RGB → sRGB`):**
$$\operatorname{linearToSrgb}(c) = \operatorname{sign}(c) \cdot \begin{cases} 12.92 \cdot |c| & \text{if } |c| \le 0.0031308 \\ 1.055 \cdot |c|^{1/2.4} - 0.055 & \text{if } |c| > 0.0031308 \end{cases}$$

> **Note on WCAG `0.03928` vs. `0.04045`:** Original WCAG 2.0/2.1 text printed `0.03928`; W3C subsequently acknowledged IEC 61966-2-1's true crossover is `0.04045` (`12.92 × 0.0031308 ≈ 0.04045`), which produces zero difference across integer 8-bit sRGB channels. Use `0.04045` consistently across both color conversion and luminance helpers.

### 1.2 `linear RGB ↔ OKLab` (Björn Ottosson)

Exact matrices published at `https://bottosson.github.io/posts/oklab/`:

**Forward (`linear sRGB → OKLab`):**
```csharp
double l = 0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b;
double m = 0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b;
double s = 0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b;

double l_ = Cbrt(l);
double m_ = Cbrt(m);
double s_ = Cbrt(s);

double L = 0.2104542553 * l_ + 0.7936177850 * m_ - 0.0040720468 * s_;
double a = 1.9779984951 * l_ - 2.4285922050 * m_ + 0.4505937099 * s_;
double b_ = 0.0259040371 * l_ + 0.7827717662 * m_ - 0.8086757660 * s_;
```

**Inverse (`OKLab → linear sRGB`):**
```csharp
double l_ = L + 0.3963377774 * a + 0.2158037573 * b;
double m_ = L - 0.1055613458 * a - 0.0638541728 * b;
double s_ = L - 0.0894841775 * a - 1.2914855480 * b;

double l = l_ * l_ * l_;
double m = m_ * m_ * m_;
double s = s_ * s_ * s_;

double r =  4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s;
double g = -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s;
double b_ = -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s;
```

**Empirical round-trip verification (executed on C# `double`):**
- Max error across tested primary/accent/palette swatches (`#000000`, `#FFFFFF`, `#E65100`, `#1C1B1A`, `#440154`, `#FDE725`, `#808080`, `#4477AA`, `#CC6677`, Okabe-Ito): **`1.934 × 10⁻⁴`** (in `[0..255]`, over 2,500× smaller than 0.5 quantization step — lossless 8-bit round-trip).
- Exhaustive grayscale sweep (`0..255`): max round-trip error **`2.929 × 10⁻⁵`**, max residual chroma **`C = 3.727 × 10⁻⁸`**.

### 1.3 `OKLab ↔ OKLCH` & Achromatic Powerless-Hue Handling

```csharp
const double OklchAchromaticEpsilon = 0.000004; // CSS Color 4 oklch() epsilon

// OKLab -> OKLCH
double C = Math.Sqrt(a * a + b * b);
double h; // NaN represents a missing/powerless hue
if (C <= OklchAchromaticEpsilon)
{
    C = 0.0;
    h = double.NaN;
}
else
{
    h = ((Math.Atan2(b, a) * (180.0 / Math.PI)) % 360.0 + 360.0) % 360.0;
}

// OKLCH -> OKLab
double rad = (double.IsNaN(h) ? 0.0 : h) * (Math.PI / 180.0);
double a = C * Math.Cos(rad);
double b = C * Math.Sin(rad);
```

**Why `C <= 0.000004` is mandatory:** Converting `#FFFFFF` and `#808080` through Ottosson's decimal matrices yields `C ≈ 3.7 × 10⁻⁸` and `atan2(b, a) ≈ 89.9°` (yellow-green!). Without clamping `C` to `0` and marking `h` as missing (`NaN`), interpolating from gray/white to blue spins through yellow-green. Per CSS Color 4, before interpolating any pair `(h1, h2)`:
- If `h1` is `NaN` and `h2` is valid → set `h1 = h2` (constant hue, pure chroma ramp).
- If `h2` is `NaN` and `h1` is valid → set `h2 = h1`.
- If both are `NaN` → set `h1 = h2 = 0.0` (pure lightness ramp).

### 1.4 Hue-Interpolation Modes (CSS Color 4)

Normalize valid hues to $[0^\circ, 360^\circ)$, then compute $d = \theta_2 - \theta_1$:

| Mode | Adjustment Rule | Typical Use |
|---|---|---|
| `Shorter` *(default)* | If $d > 180$, $\theta_2 -= 360$; else if $d < -180$, $\theta_2 += 360$. | Most sequential ramps & stop edits (avoids surprise detours). |
| `Longer` | If $0 \le d < 180$, $\theta_2 -= 360$; else if $-180 \le d < 0$, $\theta_2 += 360$; else if $d = 0$, $\theta_2 += 360$. | Full-wheel sweeps / hue legends. |
| `Increasing` | If $d < 0$, $\theta_2 += 360$. | Deterministic clockwise sweep. |
| `Decreasing` | If $d > 0$, $\theta_2 -= 360$. | Deterministic counter-clockwise sweep. |

Interpolate $\theta(t) = ((\theta_1 + t(\theta_2 - \theta_1)) \bmod 360 + 360) \bmod 360$.

**`OKLab` vs. `OKLCH` interpolation guidance:**
- Use **`OKLab` (Cartesian)** as the default for **diverging ramps** through a neutral/white midpoint (e.g., `RdBu`) and ramps that cross dark/desaturated stops — it produces straight, natural desaturation through gray without chroma bulges or arbitrary hue arcs.
- Use **`OKLCH` (Polar)** when users explicitly want vivid constant-chroma sweeps across hues (e.g., orange → magenta or blue → teal) and expose `HueInterpolationMode` as an advanced option.

### 1.5 Gamut Mapping Back to 8-Bit sRGB (`Color(R, G, B)`)

| Method | Mechanism | Trade-off |
|---|---|---|
| Naive RGB clamp | Clamp linear/encoded `r,g,b` to `[0, 1]` | Fast, but causes visible **hue shifts** and flat luminance plateaus. Reject as default. |
| **CSS Color 4 `OKLCH` Binary Search** *(Recommended primary)* | Hold `L` and `h` fixed; bisect `C ∈ [0, C_orig]` until `inGamut(clipped)` or `max - min ≤ ε` (`ε = 0.0001`), stopping early if `ΔE_OK(clipped, current) < JND` (`JND = 0.02`, where $\Delta E_{OK} = \sqrt{(L_1 - L_2)^2 + (a_1 - a_2)^2 + (b_1 - b_2)^2}$). Edge cases: `L ≥ 1 → white`, `L ≤ 0 → black`. | Zero fitted magic polynomials, exact spec compliance, negligible cost (~12–16 iterations per color; microseconds per 256-pixel ramp). |
| Ottosson Analytical Cusp Clipping *(Optional fast path)* | Uses `compute_max_saturation`, `find_cusp` (polynomial + Halley refinement), and closed-form `find_gamut_intersection` (`bottosson.github.io/posts/gamutclipping/`). Supports adaptive lightness preservation (`gamut_clip_adaptive_L0_0_5`, `α = 0.05`). | Branchy polynomial constants; only warranted if profiling shows large live raster redraws bottleneck on binary search. |

**Final 8-bit quantization:**
```csharp
byte ToByte(double srgb01) =>
    (byte)Clamp((int)Math.Round(srgb01 * 255.0, MidpointRounding.AwayFromZero), 0, 255);
```
Because `Autodesk.Revit.DB.Color(byte r, byte g, byte b)` stores 8-bit opaque RGB only (no alpha), clamp and round only at the final `Rgb8` output boundary — never between intermediate interpolation steps.

### 1.6 Multi-Stop (`2..N`) Piecewise Interpolation & Stepped Quantization

- **Multi-stop normalization:** Sort stops by `Position` ascending (stable sort so coincident stops preserve authored order — e.g., two stops at `0.50` create an intentional hard step transition). Validate `Position ∈ [0.0, 1.0]`, finite values, and `stops.Count >= 2` (if `stops.Count == 1`, return that constant color).
- **Segment lookup for `t ∈ [0, 1]`:** Clamp `t` to `[0, 1]`. If `t <= stops[0].Position`, return `stops[0].Color`; if `t >= stops[^1].Position`, return `stops[^1].Color`. Otherwise find adjacent `(s0, s1)` with `s0.Position <= t <= s1.Position`. If `s1.Position - s0.Position <= 1e-12`, return `s1.Color` (or `s0.Color` if approaching from left; avoid division by zero). Otherwise compute local $u = (t - s_0.\text{Position}) / (s_1.\text{Position} - s_0.\text{Position})$ (optional midpoint shift / easing curve maps $u$ before interpolating).
- **Stepped quantization across `K` sorted items ($i = 0 \dots K-1$):**
  - **Endpoint-inclusive** *(recommended default for View Filter Schemes)*: $t_i = 0.5$ if $K = 1$, else $t_i = \frac{i}{K - 1}$. Ensures the first and last categories display the exact authored endpoint swatches.
  - **Bin-centered** *(optional for equal-interval continuous ranges/histograms)*: $t_i = \frac{i + 0.5}{K}$. Avoids extremes (e.g., blindingly pale white-ish `t = 0` or pure black `t = 1`).
  - Guard `K <= 0` (return empty list).

### 1.7 Multi-TFM & C# 9.0 Compatibility (`Synthetic.Core.csproj`)

[Synthetic.Core.csproj](../../src/Synthetic.Core/Synthetic.Core.csproj) targets `net48;net8.0-windows8.0;net10.0-windows8.0` with `<LangVersion>9.0</LangVersion>` and `<Nullable>enable</Nullable>`:
- **Do not use** `Math.Cbrt`, `Math.Clamp`, or `Math.CopySign` (absent in `.NET Framework 4.8`). Provide private `Cbrt(double x) => x < 0 ? -Math.Pow(-x, 1.0 / 3.0) : Math.Pow(x, 1.0 / 3.0)` and `Clamp(double v, double min, double max)`.
- **Avoid** `record` / `init` accessors unless an `IsExternalInit` polyfill already exists; use immutable `readonly struct` with explicit constructors and `IEquatable<T>` for `Rgb8`, `LinearRgb`, `Oklab`, `Oklch`, `Hsl`, and `GradientStop`.
- **Zero WPF/Revit/JSON dependency** in pure color math types (optional JSON serialization stays in higher-layer DTOs/settings or uses existing `Newtonsoft.Json 13.0.3` only where needed).

### 1.8 Standard Sequential & Diverging Ramp Presets

Curated presets aligned with cartographic and scientific standards:

| Type | Preset Name | Source / Standard | Verified Anchor Hexes (low → high) | Architectural Print Note |
|---|---|---|---|---|
| Sequential | **Viridis** | van der Walt & Smith (2015), Matplotlib `_cm_listed.py` (256-entry LUT) | `#440154` → `#3B528B` → `#21918C` → `#5EC962` → `#FDE725` *(5-anchor summary; embed or subsample official 256-sample LUT for true fidelity)* | Perceptually uniform & CVD-safe; high end `#FDE725` has only **`1.26:1`** contrast vs. white — **always pair with dark linework** on sheets. |
| Sequential | **YlGnBu** | ColorBrewer 2.0 (Harrower & Brewer 2003) | 5-class: `#FFFFCC`, `#A1DAB4`, `#41B6C4`, `#2C7FB8`, `#253494` (7-class: `#FFFFCC`, `#C7E9B4`, `#7FCDBB`, `#41B6C4`, `#1D91C0`, `#225EA8`, `#0C2C84`) | Classic print-friendly architectural heat/elevation ramp. |
| Sequential | **Blues** | ColorBrewer 2.0 | 5-class: `#EFF3FF`, `#BDD7E7`, `#6BAED6`, `#3182BD`, `#08519C` | Safe monochrome ramp for area/depth/status diagrams. |
| Diverging | **RdBu** | ColorBrewer 2.0 | 5-class: `#CA0020`, `#F4A582`, `#F7F7F7`, `#92C5DE`, `#0571B0` | Interpolate in **`OKLab`** (not `OKLCH`) to preserve clean neutral `#F7F7F7` midpoint. |
| Diverging | **Warm–Cool (Arch)** | Derived in `OKLab` | Low-chroma architectural terracotta ↔ neutral `#EFECE6` ↔ slate blue | Lower ink density and calmer on presentation sheets than saturated reds/blues. |

---

## 2. Categorical Auto-Palettes & `<New Values>` Assignment

### 2.1 Curated Colorblind-Safe Categorical Palettes

All values verified against primary sources:

| Palette | Primary Source | Count | Exact Hex Values | Best Revit V/G Role |
|---|---|---|---|---|
| **Tol Light** | Paul Tol, SRON/EPS/TN/09-002 | 8 *(+ `#DDDDDD` bad data; 9 total)* | `#77AADD`, `#EE8866`, `#EEDD88`, `#FFAABB`, `#99DDFF`, `#44BB99`, `#BBCC33`, `#AAAA00` *(+ `#DDDDDD`)* | **Solid background fills** — explicitly designed by Tol to keep dark text/linework legible. |
| **Tol Muted** | Paul Tol, SRON/EPS/TN/09-002 | 9 *(+ `#DDDDDD` missing)* | `#CC6677`, `#332288`, `#DDCC77`, `#117733`, `#88CCEE`, `#882255`, `#44AA99`, `#999933`, `#AA4499` *(+ `#DDDDDD`)* | **Balanced fills & diagrams** — calm saturation for busy floor plans. |
| **Tol Bright** | Paul Tol, SRON/EPS/TN/09-002 | 7 | `#4477AA`, `#EE6677`, `#228833`, `#CCBB44`, `#66CCEE`, `#AA3377`, `#BBBBBB` | **Lines & thin hatches** (higher visibility than Light/Muted). |
| **Tol Vibrant** | Paul Tol, SRON/EPS/TN/09-002 | 7 | `#EE7733`, `#0077BB`, `#33BBEE`, `#EE3377`, `#CC3311`, `#009988`, `#BBBBBB` | **Presentation lines / 3D callouts**. |
| **Okabe-Ito** | Okabe & Ito (2008), CUD | 8 *(7 chromatic)* | `#E69F00`, `#56B4E9`, `#009E73`, `#F0E442`, `#0072B2`, `#D55E00`, `#CC79A7` *(omit `#000000` for solid fills)* | **Universal CVD-safe default** for lines/accents; omit `#000000` when dark canvas or black contours are used. |
| **ColorBrewer Set2** | Harrower & Brewer (2003) | 8 | `#66C2A5`, `#FC8D62`, `#8DA0CB`, `#E78AC3`, `#A6D854`, `#FFD92F`, `#E5C494`, `#B3B3B3` | **Muted pastel fills** familiar to planners/architects. |
| **ColorBrewer Paired** | Harrower & Brewer (2003) | 8 *(of 12)* | `#A6CEE3`, `#1F78B4`, `#B2DF8A`, `#33A02C`, `#FB9A99`, `#E31A1C`, `#FDBF6F`, `#FF7F00` | Grouped sub-categories (e.g., light fill + dark line pair per group!). |
| **Kelly's 22** | Kelly (1965), *Color Engineering* | up to 22 | Ordered maximum-contrast sequence starting `#F3C300`, `#875692`, `#F38400`, ... *(high-contrast fallback; verify remaining 19 entries from published NBS table before embedding)* | High-count schemes (10–22 discrete values) where CVD safety degrades regardless of palette. |

### 2.2 Beyond Curated Counts: `OKLCH` Golden-Angle & Farthest-Point Fallback

For unbounded categories (`N > palette.Length`):
- **Golden angle:** $\Delta h = 360^\circ (1 - 1/\varphi) = 360^\circ / \varphi^2 \approx 137.50776405^\circ$ (where $\varphi = (1 + \sqrt{5}) / 2$). Every newly generated index maximizes angular separation across the circle without clustering on harmonics.
- **Avoid single-ring saturation:** Pure hue rotation at constant $(L, C)$ loses visual discriminability beyond ~10–12 classes. Alternate `L` across 3 controlled tiers (e.g., Fill envelope: `L ∈ {0.78, 0.68, 0.86}`, Line envelope: `L ∈ {0.52, 0.40, 0.62}`) and modest chroma (`C = 0.11–0.14`, gamut-mapped via CSS Color 4 binary search so hues like yellow vs. blue maintain uniform perceived weight).
- **Glasbey-inspired farthest-point option (zero dependencies):** Glasbey et al. (2007) selects each next color to maximize minimum perceptual distance to all already-assigned colors (and background colors). On a precomputed compact `OKLCH` candidate grid (e.g., 24 hues × 4 lightnesses × 2 chromas = ~192 in-gamut candidates), greedy max-min `ΔE_OK` runs in `< 1 ms` in C# and automatically dodges user-edited colors!

### 2.3 Deterministic `<New Values>` Assignment Strategy

| Strategy | Stability | Collision Avoidance | Recommendation |
|---|---|---|---|
| A. Index cursor (`nextSlot++`) | Stable once persisted | Poor if user hand-picked a palette color | Good baseline for fresh generation only |
| B. Hash of value string | Consistent across separate models | Can collide; **must use FNV-1a/SHA-256**, never `string.GetHashCode()` (randomized per process in .NET 8/10) | Optional cross-model deterministic mode |
| **C. Existing-color-aware sequential + Glasbey/golden-angle spill** *(Recommended)* | Stable once persisted (never recolors existing rows) | High — skips any candidate with $\min \Delta E_{OK} < 0.08$ against existing colors | **Best default for `<New Values>`** |

- Reserve a neutral muted gray (e.g., Paul Tol's `#DDDDDD` for fills / `#888888` for lines) for `<Unassigned>`, `<Null>`, or `<Other>` buckets so missing data never impersonates an active category.
- When running **auto-assign** for newly discovered parameter values, persist the assigned `Rgb8` on the row so subsequent syncs never churn already-published sheet colors.

---

## 3. Multi-Channel Revit V/G Ergonomics

### 3.1 Verified Revit 2023–2027 API Invariants (`RevitAPI.xml`)

Diffing `RevitAPI.xml` across `2023.0.0`, `2024.2.0`, `2025.0.0`, `2026.0.0`, and `2027.2.0` shows complete API stability across all 5 releases:

| API Member / Behavior | Status (2023–2027) | Exact Constraint from `RevitAPI.xml` |
|---|---|---|
| `Autodesk.Revit.DB.Color(byte, byte, byte)` | Stable | 8-bit sRGB channels `0–255` only; **no alpha channel**. Channels immutable since 2013. `InvalidColorValue` has `IsValid == false` (integer `-1`). No `Equals`/`==` override documented in `RevitAPI.xml`. |
| `SetSurfaceBackgroundPatternId` / `SetSurfaceForegroundPatternId` / `SetCutBackgroundPatternId` / `SetCutForegroundPatternId` | Stable | **All 4 require `FillPatternTarget.Drafting`:** *"The fill pattern must be a drafting pattern."* Passing a `Model` fill pattern fails. `ElementId.InvalidElementId` clears override. |
| `SetSurfaceBackgroundPatternColor` / `SetSurfaceForegroundPatternColor` / `SetCutBackgroundPatternColor` / `SetCutForegroundPatternColor` / `SetProjectionLineColor` / `SetCutLineColor` | Stable | Passing `Color.InvalidColorValue` clears the color override. |
| `SetProjectionLineWeight` / `SetCutLineWeight` | Stable | Valid values: **`1–16`** or `OverrideGraphicSettings.InvalidPenNumber` (`-1`). |
| `SetSurfaceTransparency(int)` | Stable | `0` = opaque, `100` = fully transparent (throws `ArgumentOutOfRangeException` outside `[0, 100]`; note minor `RevitAPI.xml` wording typo *"greater than 0 and less than 100"*). |
| `SetCutTransparency` | **Absent in all versions** | Revit has **no** cut transparency override in `OverrideGraphicSettings` (2023–2027). |
| `SetHalftone(bool)` | Stable | Fades lines & patterns toward the background tone (no numeric fade ratio exposed in API). |
| `SetDetailLevel(ViewDetailLevel)` | Stable | `ViewDetailLevel.Undefined` clears override. |
| `FillPattern.IsSolidFill` & `FillPattern.Target` | Stable | Language-independent solid-fill detection (`Target == FillPatternTarget.Drafting && IsSolidFill`). |
| `LinePatternElement.GetSolidPatternId()` | Stable | Built-in sentinel `ElementId` for solid lines (no document lookup needed). |
| `ColorOptions.GetColorOptions().BackgroundColor` | Stable (since 2020.1) | Reads active Revit canvas background color (white paper vs. dark canvas mode). |

### 3.2 `ViewFilterOverrideModel` Channel Inventory & Existing Repo Pitfalls

[ViewFilterOverrideModel.cs](../../src/RevitDOM/Core/Models/ViewFilterOverrideModel.cs) mirrors all 21 `OverrideGraphicSettings` properties (17 non-visibility-flag channels + 4 `Is*PatternVisible` flags; plus 3 filter-row metadata fields `FilterId`, `IsVisible`, `IsEnabled`):
- **Surface / Projection (9):** `IsSurfaceBackgroundPatternVisible`, `SurfaceBackgroundPatternColor`, `SurfaceBackgroundPatternId`, `IsSurfaceForegroundPatternVisible`, `SurfaceForegroundPatternColor`, `SurfaceForegroundPatternId`, `ProjectionLineColor`, `ProjectionLinePatternId`, `ProjectionLineWeight`.
- **Cut (9):** `IsCutBackgroundPatternVisible`, `CutBackgroundPatternColor`, `CutBackgroundPatternId`, `IsCutForegroundPatternVisible`, `CutForegroundPatternColor`, `CutForegroundPatternId`, `CutLineColor`, `CutLinePatternId`, `CutLineWeight`.
- **General (3):** `Transparency`, `Halftone`, `DetailLevel`.

**Two latent pitfalls verified in current repo code:**
1. **Default values on fresh `new ViewFilterOverrideModel()`:** The four `Is*PatternVisible` booleans default to `false` (whereas Revit's unset default is `true`, verified in [CategoryGraphicOverrideTranslator.cs](../../src/RevitDOM/Addin/Translation/CategoryGraphicOverrideTranslator.cs#L103-L130)), and `ProjectionLineWeight` / `CutLineWeight` default to `0` (invalid in Revit — `GraphicOverrideUtility.cs` lines 201 & 220 pass them straight into `SetProjectionLineWeight` / `SetCutLineWeight`, which require `1–16` or `-1`). Always initialize freshly constructed override models with the 4 visibility flags = `true` (unless explicitly hiding) and unset line weights = `-1` (`InvalidPenNumber`).
2. **No localized solid-fill lookup helper:** `IsSolidFill` currently has **zero** hits across `src/`. [GraphicOverrideUtility.cs](../../src/RevitDOM/Addin/Operations/GraphicOverrideUtility.cs#L249-L263) resolves fill patterns only via `IIdentityService.ResolveElement`, whereas `ResolveLinePatternId` special-cases `LinePatternElement.GetSolidPatternId()` (and `"Solid"`).

### 3.3 Localized Solid-Fill Lookup (Language-Independent)

Never call `FillPatternElement.GetFillPatternElementByName(doc, FillPatternTarget.Drafting, "Solid fill")` — localized Revit templates rename it (e.g., German `"Flächenfüllung"`, French `"Plein"`). Use a zero-`#if` collector (cache the `ElementId` per `Document`):

```csharp
ElementId? FindDraftingSolidFillId(Document doc)
{
    return new FilteredElementCollector(doc)
        .OfClass(typeof(FillPatternElement))
        .Cast<FillPatternElement>()
        .FirstOrDefault(fpe =>
        {
            FillPattern fp = fpe.GetFillPattern();
            return fp != null && fp.Target == FillPatternTarget.Drafting && fp.IsSolidFill;
        })
        ?.Id;
}
```
Pair with `LinePatternElement.GetSolidPatternId()` for solid projection/cut lines when overriding line patterns.

### 3.4 Coordinated Multi-Channel Derivation Rules (from Base Color `B` in `OKLCH`)

Rather than forcing users to pick 6 independent colors per row, derive coordinated channels from a single base color $B = (L_B, C_B, h_B)$ with explicit override opt-outs ("unlink channel"):

| Pairing Mode | Surface Bg (Solid) | Surface Fg (Hatch) | Projection Line | Cut Bg (Solid) | Cut Fg (Hatch) | Cut Line |
|---|---|---|---|---|---|---|
| **Fill Only** | $B$ | *(unset)* | *(unset)* | $B$ or slightly richer | *(unset)* | *(unset)* |
| **Line Only** | *(unset)* | *(unset)* | $B$ | *(unset)* | *(unset)* | Darker $B$ (`L-0.08`, pen ≥ proj) |
| **Coordinated Fill + Line** *(Recommended)* | Softened $B$ (`L = Clamp(L_B, 0.55, 0.88)`, `C = 0.85·C_B`) | *(optional)* | Darkened $B$ (`L = Clamp(L_surf - 0.32, 0.16, 0.46)`, `C = 0.80·C_B`) | Deeper $B$ (`L = Clamp(L_surf - 0.08, 0.42, 0.82)`, `C = C_B`) | *(optional)* | Darkest $B$ (`L = Clamp(L_cut - 0.35, 0.12, 0.42)`, `C = 0.75·C_B`) |
| **Background Tint + Pattern** | Softened tint (`L = Max(L_B, 0.82)`, `C = 0.45·C_B`) | High-contrast same-hue (`L = Clamp(L_surf - 0.35, 0.18, 0.50)` ensuring `≥ 3:1` vs. Surface Bg) | Match Fg (`ΔL ≈ -0.05`) | Deeper tint (`L = Clamp(L_surf - 0.08, 0.70, 0.84)`) | Stronger same-hue (`L = Clamp(L_cut - 0.40, 0.15, 0.46)`) | Match Cut Fg (`ΔL ≈ -0.05`) |

- **Adaptive flip for dark base colors:** If a user picks a very dark base fill ($L_B < 0.45$, e.g., deep navy `#003366`), derive foreground hatch/line **lighter** (`L_fg = Clamp(L_B + 0.38, 0.68, 0.92)`) instead of clamping both to near-black.
- **Line weights:** When overriding weights, enforce architectural hierarchy `CutLineWeight >= ProjectionLineWeight` (e.g., Projection `1–2`, Cut `3–4`).

### 3.5 Transparency, Halftone, Shading & Sheet-vs-Canvas Legibility

- **WCAG 2.1 Relative Luminance & Contrast:**
  $$Y = 0.2126 R_{\text{lin}} + 0.7152 G_{\text{lin}} + 0.0722 B_{\text{lin}}, \qquad \text{CR} = \frac{\max(Y_1, Y_2) + 0.05}{\min(Y_1, Y_2) + 0.05}$$
  - **Legend / schedule text:** target **≥ 4.5:1** (SC 1.4.3 AA).
  - **Graphical lines, borders, & foreground hatches vs. background fill:** target **≥ 3.0:1** (SC 1.4.11 AA non-text contrast).
- **Dual-background check (White sheet vs. Dark Revit canvas):**
  - Primary deliverable is usually **white paper / PDF (`#FFFFFF`, `Y = 1.0`)**. Flag fills with `CR < 1.25:1` vs. white (e.g., Viridis `#FDE725` = **`1.26:1`**) unless paired with a `≥ 3:1` contour line.
  - Query Revit's live canvas color via `ColorOptions.GetColorOptions().BackgroundColor` (e.g., dark gray `#1C1B1A`, `Y = 0.0111`). If a dark line-only override drops below `3:1` against the active canvas, display a non-blocking contrast warning in the editor UI rather than mutating the print-intended color silently.
- **Surface transparency compositing preview:** Approximate the effective fill seen behind foreground hatches by alpha-blending in **linear RGB** with $\alpha = 1 - T / 100$ against canvas background `BG`:
  $$c_{\text{eff,lin}} = \alpha \cdot c_{\text{fill,lin}} + (1 - \alpha) \cdot c_{\text{BG,lin}}$$
  Note that transparency does **not** attenuate cut faces, so high `T` (e.g., `> 60%`) makes cut-vs-surface separation much stronger while washing out pale projection fills.
- **Halftone interaction:** `Halftone = true` blends lines/patterns toward the background without an API-exposed ratio; warn when combining `Halftone = true` with already-pastel fills ($L > 0.82$) or low-contrast lines.
- **Shaded 3D views:** Directional shading darkens angled faces relative to Hidden Line views; prefer slightly higher base lightness and modest chroma when targeting 3D Shaded views.

---

## 4. `Platform/` Reusable Module & WPF Control Seam

### 4.1 Current State & `ArchitectureFitnessRules` Constraints

- **`src/Platform/UI/Core/`** (36 files): Assembly-neutral MVVM/UI helpers ([ViewModelBase.cs](../../src/Platform/UI/Core/ViewModelBase.cs), `RelayCommand.cs`, converters, dialog service interfaces, `CoalescedRevitDispatcherBase.cs`, `BitmapImageLoader.cs`, `WindowChromeBehavior.cs`). **Zero** color/gradient/palette code exists today.
- **`src/Platform/UI/Addin/`** (41 files): [SyntheticTheme.xaml](../../src/Platform/UI/Addin/SyntheticTheme.xaml), [SyntheticThemeDictionary.cs](../../src/Platform/UI/Addin/SyntheticThemeDictionary.cs), shared dialog windows/views/services.
- **Hard architectural gates in [ArchitectureFitnessRules.cs](../../tests/Architecture/Logic/ArchitectureFitnessRules.cs):**
  1. **`Core/` purity:** Zero `.xaml`, zero `Autodesk.Revit`, zero `REVIT20*` directives, zero `System.Windows.Forms` (`#if NETFRAMEWORK` allowed if ever needed).
  2. **`Platform/UI` band boundary** (lines 861–879): Cannot reference `Synthetic.Features`, `Synthetic.RevitDOM`, `Synthetic.Domain`, `Synthetic.Platform.Host`, `Synthetic.Platform.Settings`, `Synthetic.Platform.Revit`, or `Synthetic.Platform.Camera`.
  3. **`RevitDOM` band boundary** (lines 798–808): **Cannot reference `Synthetic.Platform.UI` or `System.Windows`.**
  4. **Themed XAML ratchet** (line 21): `ExpectedThemedXamlViewCount = 40` — every new themed `.xaml` `UserControl`/`Window` merging `<theme:SyntheticThemeDictionary />` requires incrementing this constant.
  5. **Auto-globbed compilation:** `src/Directory.Build.targets` includes `**\Core\**\*.cs` into `Synthetic.Core` (`net48;net8.0-windows8.0;net10.0-windows8.0`) and `**\Addin\**\*.cs` into `Synthetic2023–2027`.

### 4.2 Module Placement Decision: `Platform/UI/` vs. Dedicated `Platform/Color/`

| Option | Location | Pros | Cons |
|---|---|---|---|
| **Option 1: `Platform/UI/{Core,Addin}`** *(Recommended now)* | `src/Platform/UI/Core/Color/` (pure CLR + ViewModels) & `src/Platform/UI/Addin/Controls/` (WPF controls) | Zero new band rules in `ArchitectureFitnessRules.cs`; matches existing `Synthetic.Platform.UI` namespace & theme merge pattern; feature slices (`Features/<Slice>/{Core,Addin}`) can consume both directly. | `RevitDOM` cannot import `Synthetic.Platform.UI` (not needed unless `RevitDOM` itself performs gradient/palette math). |
| Option 2: `Platform/Color/Core/` + `Platform/UI/Addin/Controls/` | New `Platform/Color/` sibling alongside `Platform/Geolocation/`, `Platform/Camera/`, `Platform/GoogleMaps/` | Directly callable from `RevitDOM`, `Domain`, and `Platform/*` without UI coupling. | Requires updating `ArchitectureFitnessRules.cs` + ADR overhead before a second non-UI consumer exists. |

**Recommendation:** Adopt **Option 1** now, **keeping all pure color/gradient/palette types strictly free of `System.Windows` namespaces** (`System` only). That preserves instant headless testing in `Synthetic.LogicTests` and makes future promotion to `Platform/Color/Core/` a zero-logic folder/namespace move if `RevitDOM` ever needs color science directly.

### 4.3 Proposed Reusable `Platform/UI/` Building Blocks (Zero Domain Leakage)

Keep every symbol 100% generic (no `ViewFilterScheme`, no `SurfaceBackground`, no `CutLine`, no `FillPatternElement`, no `ColorModel`):

1. **Pure Color Math (`src/Platform/UI/Core/Color/`, zero `System.Windows`):**
   - Value types (`readonly struct`): `Rgb8`, `LinearRgb`, `Oklab`, `Oklch`, `Hsl`, `GradientStop` (`double Position`, `Rgb8 Color`).
   - Converters & metrics: `ColorSpaceConverter` (hex `#RGB`/`#RRGGBB` parsing/formatting, `sRGB ↔ linear ↔ OKLab ↔ OKLCH ↔ HSL`, CSS Color 4 gamut mapping), `ContrastMetrics` (WCAG 2.1 relative luminance, contrast ratio, `BlendOverBackground` in linear RGB), `ColorDerivation` (generic role-agnostic helpers: `AdjustLightnessChroma`, `EnsureMinContrast`, `DerivePairedForeground`).
   - Gradients & palettes: `HueInterpolationMode`, `GradientColorSpace` (`Oklab` | `Oklch`), `ColorGradient` (piecewise `2..N` stop evaluator + `Sample(int count, QuantizationMode)`), `GradientPresets` (`Viridis`, `YlGnBu`, `Blues`, `RdBu`, `WarmCool`), `CategoricalPalette` (`Name`, `IReadOnlyList<Rgb8>`), `CategoricalPalettePresets` (`TolLight`, `TolMuted`, `TolBright`, `TolVibrant`, `OkabeIto`, `ColorBrewerSet2`, `ColorBrewerPaired`), `PaletteAllocator` (existing-color-aware next-color picker + `OKLCH` golden-angle / Glasbey max-min `ΔE_OK` fallback).
2. **UI-Agnostic ViewModels (`src/Platform/UI/Core/Color/`, inheriting `ViewModelBase`):**
   - `ColorEditorViewModel` (synchronized Hex / RGB / HSL / OKLCH fields, out-of-gamut warning flag when user types wide-gamut `OKLCH`, live contrast ratios against caller-supplied reference backgrounds).
   - `GradientEditorViewModel` (observable stop list, add/remove/drag `Position`, space & hue-arc toggles, preset picker, `K`-step preview swatches).
   - `SwatchPickerViewModel` (selected `Rgb8`, curated palette tabs, recent colors).
3. **Themed WPF Controls (`src/Platform/UI/Addin/Controls/`, merging `<theme:SyntheticThemeDictionary />`):**
   - `ColorSwatchPicker.xaml` — compact 28px flat button (swatch chip + hex label + `#3A3938` 1px border, 4px radius) opening a flat non-shadowed `Popup` hosting palette grids + `ColorEditorControl`.
   - `GradientStopBar.xaml` — renders a smooth live `OKLab`/`OKLCH` ramp onto a `WriteableBitmap` (`PixelFormats.Bgra32`, zero external imaging libraries — matching Synthetic's `ShadowStudy` WPF imaging pattern), overlaid with draggable triangular/bar stop thumbs, keyboard nudging (`ArrowLeft`/`ArrowRight`), click-to-insert stop, and optional `K`-step tick markers.
   - `ColorEditorControl.xaml` — Hex input + compact mode switch (`RGB` | `HSL` | `OKLCH`) + live channel sliders with perceptual gradient tracks + optional dual contrast chips (caller passes sheet white & dark canvas hexes).

### 4.4 `SyntheticTheme.xaml` Alignment & Missing Control Styles

Audit of [SyntheticTheme.xaml](../../src/Platform/UI/Addin/SyntheticTheme.xaml) and [Synthetic_UI_Theme_Specification.md](../Synthetic_UI_Theme_Specification.md):
- **Reuse existing styles:** `TextBox`, `Button` (Primary/Secondary/Neutral), `ComboBox`, `TabControl`/`TabItem`, `Expander`, `ToolTip`, `RadioButton`, `ScrollBar`/`Thumb`, `DataGrid`, `TreeView`.
- **Missing styles to add to `SyntheticTheme.xaml` before building color controls:**
  - `Slider` (flat 4px `#2E2D2C` track with `#3A3938` border, flat circular/rounded `#E65100` thumb, no OS aero ticks or blue fill).
  - Shared `Popup` border chrome (`#252423` background, 1px `#3A3938` border, `HasDropShadow="False"`, 4px radius) so `ColorSwatchPicker` matches `ComboBox`/`DatePicker`.
  - `ContextMenu` / `MenuItem` (for stop right-click delete/duplicate, palette actions).
  - Optional compact numeric stepper (`TextBox` + flat up/down chevron buttons).
- **Theme contrast note:** Empirical check confirms `#E65100` (AccentActive) on `#1C1B1A` (BackgroundBase) achieves **`4.54:1`** (WCAG 2.1 AA pass); Section 3 of `Synthetic_UI_Theme_Specification.md` currently lacks its numerical verification table and can optionally reuse `ContrastMetrics`.
- **Domain boundary check:** The owning **View Filter Scheme** feature slice (`src/Features/<Slice>/{Core,Addin}/`) binds `ColorEditorControl`/`GradientStopBar`/`ColorSwatchPicker`, applies the `Surface`/`Cut`/line derivation presets, maps `Rgb8 ↔ RevitDOM.Models.ColorModel`, calls localized `FillPatternElement.IsSolidFill` lookup, and queries `ColorOptions.GetColorOptions().BackgroundColor`.
