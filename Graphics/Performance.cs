using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace SP2Avionics.Gfx
{
    /// <summary>
    /// FSR upscaling, texture sharpness at shallow angles and detail distance. These are engine-wide settings, so the
    /// game's values are remembered on the first change and put back when a feature is off or the flight ends.
    /// </summary>
    internal sealed class Performance
    {
        private UpscalingFilterSelection? _filter;
        private bool _sharpnessOverride;
        private float _sharpness;
        private AnisotropicFiltering? _aniso;
        private float? _lod;

        public float ScaleNow { get { UniversalRenderPipelineAsset a = UniversalRenderPipeline.asset; return a != null ? a.renderScale : 1f; } }

        public void Apply(bool flying, GraphicsPlugin.Fsr fsr, bool textures, float detail)
        {
            Upscale(flying ? fsr : GraphicsPlugin.Fsr.Off);

            if (flying && textures)
            {
                if (!_aniso.HasValue) _aniso = QualitySettings.anisotropicFiltering;
                if (QualitySettings.anisotropicFiltering != AnisotropicFiltering.ForceEnable) QualitySettings.anisotropicFiltering = AnisotropicFiltering.ForceEnable;
            }
            else if (_aniso.HasValue) { QualitySettings.anisotropicFiltering = _aniso.Value; _aniso = null; }

            if (flying && Mathf.Abs(detail - 1f) > 0.01f)
            {
                if (!_lod.HasValue) _lod = QualitySettings.lodBias;
                float want = _lod.Value * detail;
                if (Mathf.Abs(QualitySettings.lodBias - want) > 0.001f) QualitySettings.lodBias = want;
            }
            else if (_lod.HasValue) { QualitySettings.lodBias = _lod.Value; _lod = null; }
        }

        private void Upscale(GraphicsPlugin.Fsr mode)
        {
            UniversalRenderPipelineAsset a = UniversalRenderPipeline.asset;
            if (a == null) return;
            if (mode == GraphicsPlugin.Fsr.Off)
            {
                if (!_filter.HasValue) return;
                a.upscalingFilter = _filter.Value;
                a.fsrOverrideSharpness = _sharpnessOverride;
                a.fsrSharpness = _sharpness;
                a.renderScale = GameScale();
                _filter = null;
                return;
            }
            if (!_filter.HasValue)
            {
                _filter = a.upscalingFilter;
                _sharpnessOverride = a.fsrOverrideSharpness;
                _sharpness = a.fsrSharpness;
            }
            float want = mode == GraphicsPlugin.Fsr.Quality ? 0.77f : mode == GraphicsPlugin.Fsr.Balanced ? 0.67f : 0.59f;
            // the game writes its own scale back when its display settings are opened, so check every frame
            if (Mathf.Abs(a.renderScale - want) > 0.001f) a.renderScale = want;
            if (a.upscalingFilter != UpscalingFilterSelection.FSR) a.upscalingFilter = UpscalingFilterSelection.FSR;
        }

        private static float GameScale()
        {
            try { return Assets.Scripts.Game.Instance.Settings.Quality.Display.ResolutionScale.Value; } catch { return 1f; }
        }

        public void Restore() => Apply(false, GraphicsPlugin.Fsr.Off, false, 1f);
    }
}
