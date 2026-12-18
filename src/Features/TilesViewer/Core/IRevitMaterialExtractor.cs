using System;

namespace Synthetic.Features.TilesViewer
{
    /// <summary>
    /// Pure snapshot of a Revit <c>MaterialNode</c> passed across the <see cref="IRevitMaterialExtractor"/> seam.
    /// </summary>
    public readonly struct RevitMaterialSample
    {
        public RevitMaterialSample(
            long materialId,
            bool hasValidColor,
            byte red,
            byte green,
            byte blue,
            double transparency,
            int smoothness)
        {
            MaterialId = materialId;
            HasValidColor = hasValidColor;
            Red = red;
            Green = green;
            Blue = blue;
            Transparency = transparency;
            Smoothness = smoothness;
        }

        public long MaterialId { get; }
        public bool HasValidColor { get; }
        public byte Red { get; }
        public byte Green { get; }
        public byte Blue { get; }
        public double Transparency { get; }
        public int Smoothness { get; }
    }

    /// <summary>
    /// Seam translating Revit material samples into glTF 2.0 shaded PBR materials.
    /// </summary>
    public interface IRevitMaterialExtractor
    {
        /// <summary>
        /// Extracts a <see cref="GlbMaterial"/> from a Revit material sample.
        /// </summary>
        GlbMaterial Extract(RevitMaterialSample sample);
    }

    /// <summary>
    /// Default v1 shaded PBR material extractor with sRGB-to-linear conversion and gray fallback.
    /// </summary>
    public sealed class ShadedRevitMaterialExtractor : IRevitMaterialExtractor
    {
        /// <inheritdoc />
        public GlbMaterial Extract(RevitMaterialSample sample)
        {
            if (!sample.HasValidColor)
            {
                return GlbMaterial.DefaultFallback;
            }

            float r = SrgbToLinear(sample.Red / 255.0f);
            float g = SrgbToLinear(sample.Green / 255.0f);
            float b = SrgbToLinear(sample.Blue / 255.0f);

            float transparency = (float)Math.Max(0.0, Math.Min(1.0, sample.Transparency));
            float alpha = 1.0f - transparency;
            string alphaMode = alpha < 0.99f ? "BLEND" : "OPAQUE";
            float roughness = 1.0f - (float)Math.Max(0.0, Math.Min(1.0, sample.Smoothness / 100.0));

            return new GlbMaterial(r, g, b, alpha, metallicFactor: 0.0f, roughnessFactor: roughness, alphaMode: alphaMode);
        }

        private static float SrgbToLinear(float c) =>
            c <= 0.04045f ? c / 12.92f : (float)Math.Pow((c + 0.055) / 1.055, 2.4);
    }
}
