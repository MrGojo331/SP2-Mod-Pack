using Assets.Scripts.Craft;
using Assets.Scripts.Environment;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Cameras;
using Assets.Scripts.Rendering;
using HorizonBasedAmbientOcclusion.Universal;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using FX = Beautify.Universal.Beautify;

namespace SP2Avionics.Gfx
{
    /// <summary>
    /// The picture settings, as a second post-processing volume on top of the game's. The game's own profile is only
    /// read, never written, so hiding this volume gives back its exact look, and the player's brightness / contrast /
    /// bloom settings keep working underneath.
    /// </summary>
    internal sealed class Look
    {
        internal struct Values
        {
            public float Sharpness, Contrast, Color, Warmth, Glow, Corners, Flare, Streaks, Vignette, FocusBlur;
            public GraphicsPlugin.Tone Tone;
            public bool Focus;
        }

        private GameObject _go;
        private Volume _volume;
        private VolumeProfile _profile;
        private FX _fx;
        private HBAO _ao;
        private ColorAdjustments _adjust;
        private WhiteBalance _balance;
        private PostProcessingSettingsScript _game;
        private float _nextFind;

        /// <summary>The player has ambient occlusion switched off in the game's settings.</summary>
        public bool CornersOff { get; private set; }

        public void Apply(bool on, in Values v)
        {
            CameraManagerScript cams = on ? CameraManagerScript.Instance : null;
            // the pod draws its own green or infrared picture: leave that alone
            if (cams == null || cams.Controller is TargetingPodCameraController) { Hide(); return; }
            if (!FindGame()) { Hide(); return; }
            Build();
            _go.layer = _game.gameObject.layer;       // cameras choose volumes by layer
            _volume.enabled = true;

            FX g = _game.Beautify;
            // sharpening: full strength in flight too (by default it fades while the camera moves)
            _fx.sharpenIntensity.Override(v.Sharpness * 6f);
            _fx.sharpenMotionSensibility.Override(0f);
            // hardly any where near meets far: it drew a bright line around the canopy frame against the sea
            _fx.sharpenDepthThreshold.Override(0.0005f);

            // contrast and warmth use Unity's grading: Beautify's contrast turns dark cockpits plain black
            _adjust.contrast.Override(v.Contrast * 40f);
            _adjust.postExposure.Override(-Mathf.Max(v.Contrast, 0f) * 0.5f);      // keeps bright sky from washing out
            _balance.temperature.Override(v.Warmth * 40f);
            _fx.saturate.Override(Mathf.Clamp(Of(g.saturate, 0f) + v.Color, -2f, 3f));

            float bloom = Of(g.bloomIntensity, 0f) * v.Glow;
            _fx.bloomIntensity.Override(bloom);
            _fx.anamorphicFlaresIntensity.Override(v.Streaks);
            _fx.anamorphicFlaresThreshold.Override(1.6f);
            _fx.anamorphicFlaresMaxBrightness.Override(6f);
            _fx.sunFlaresIntensity.Override(v.Flare * SunVisible(cams));
            _fx.sunFlaresDepthOcclusionMode.Override(FX.SunFlaresDepthOcclusionMode.Simple);   // hidden behind the cockpit, jets and hills

            _fx.vignettingInnerRing.Override(v.Vignette > 0f ? 0.85f : 0f);
            _fx.vignettingColor.Override(new Color(0f, 0f, 0f, v.Vignette));

            _fx.tonemap.overrideState = v.Tone != GraphicsPlugin.Tone.Game;
            _fx.tonemap.value = v.Tone == GraphicsPlugin.Tone.AgX ? FX.TonemapOperator.AGX : FX.TonemapOperator.ACESFitted;

            HBAO ga = _game.AmbientOcclusion;
            CornersOff = ga == null || !ga.active || ga.intensity.value <= 0f;
            _ao.active = !CornersOff;
            if (!CornersOff)
            {
                _ao.intensity.Override(Mathf.Clamp(ga.intensity.value * v.Corners, 0f, 4f));
                bool better = v.Corners > 1.001f;     // at or below the game's amount: same cost as the game's
                _ao.quality.overrideState = _ao.maxRadiusPixels.overrideState = _ao.radius.overrideState = better;
                _ao.quality.value = HBAO.Quality.High;
                _ao.radius.value = 1.8f;
                _ao.maxRadiusPixels.value = 56f;      // the game's 25 px makes it vanish close up
            }

            Focus(v, cams);
        }

        private static float Of(VolumeParameter<float> p, float normal) => p.overrideState ? p.value : normal;

        private void Focus(in Values v, CameraManagerScript cams)
        {
            AircraftScript ac = v.Focus ? Shared.Player : null;
            CameraController c = cams.Controller;
            Camera cam = cams.MainCamera;
            bool outside = c != null && !(c is FirstPersonCameraController || c is FirstPersonCharacterCameraController || c is CockpitCameraController);
            bool use = ac != null && cam != null && outside && v.FocusBlur > 0f;
            _fx.depthOfField.Override(use);
            if (!use) return;
            const float focal = 0.05f;
            float dist = Mathf.Max(Vector3.Distance(cam.transform.position, ac.Position), 3f);
            // opened up so that the far background always gets the same blur, however far the camera is from the jet
            float px = v.FocusBlur * 12f;
            _fx.depthOfFieldFocusMode.Override(FX.DoFFocusMode.FixedDistance);
            _fx.depthOfFieldDistance.Override(dist);
            _fx.depthOfFieldFocalLength.Override(focal);
            _fx.depthOfFieldAperture.Override(px * (dist - focal) / (focal * 41.67f));
            _fx.depthOfFieldMaxBlurRadius.Override(px * 1.3f);
            _fx.depthOfFieldForegroundBlur.Override(false);
            _fx.depthOfFieldFocusSpeed.Override(5f);
        }

        /// <summary>0..1: the flare only knows about solid things, so clouds, fog and night are worked out here.</summary>
        private static float SunVisible(CameraManagerScript cams)
        {
            IEnvironment env = FlightSceneScript.Instance?.Environment;
            Light sun = env?.Light;
            if (sun == null) sun = RenderSettings.sun;
            if (env == null || sun == null || !sun.isActiveAndEnabled || env.IsDarkOutside) return 0f;
            float f = Mathf.Clamp01(-sun.transform.forward.y * 10f) * Mathf.Clamp01(sun.intensity * 2f);

            float w = env.WeatherValue;                // -1 fog, 0 clear, 1 broken clouds, 2 overcast, 3 storm
            if (w < 0f) return f * Mathf.Clamp01(1f + w * 1.5f);
            Camera cam = cams.MainCamera;
            AircraftScript ac = Shared.Player;         // the game moves the world around the player: heights go by the jet's altitude
            float alt = cam != null && ac != null ? cam.transform.position.y - ac.Position.y + ac.Altitude : 0f;
            float clear = Mathf.Clamp01(1f - w * 0.6f);
            clear *= clear;
            // above the clouds nothing is in the way
            float above = Mathf.InverseLerp(env.CloudBottomHeight, Mathf.Max(env.CloudTopHeight, env.CloudBottomHeight + 1f), alt);
            return f * Mathf.Lerp(clear, 1f, above * above);
        }

        private bool FindGame()
        {
            if (_game != null && _game.isActiveAndEnabled && _game.Beautify != null) return true;
            if (Time.unscaledTime < _nextFind) return false;
            _nextFind = Time.unscaledTime + 1f;
            _game = Object.FindFirstObjectByType<PostProcessingSettingsScript>();
            return _game != null && _game.Beautify != null;
        }

        private void Build()
        {
            if (_go != null) return;
            _go = new GameObject("SP2 Graphics") { hideFlags = HideFlags.HideAndDontSave };
            Object.DontDestroyOnLoad(_go);
            _profile = ScriptableObject.CreateInstance<VolumeProfile>();
            _profile.hideFlags = HideFlags.HideAndDontSave;
            _fx = _profile.Add<FX>();
            _ao = _profile.Add<HBAO>();
            _adjust = _profile.Add<ColorAdjustments>();
            _balance = _profile.Add<WhiteBalance>();
            // Beautify marks its main switches as "always override"; only what is set in Apply may override here
            foreach (VolumeParameter p in _fx.parameters) p.overrideState = false;
            foreach (VolumeParameter p in _ao.parameters) p.overrideState = false;
            _volume = _go.AddComponent<Volume>();
            _volume.isGlobal = true;
            _volume.priority = 100f;                  // above the game's volume, below the pod's infrared one
            _volume.sharedProfile = _profile;
        }

        public void Hide() { if (_volume != null) _volume.enabled = false; }

        public void Destroy()
        {
            if (_go != null) Object.Destroy(_go);
            if (_profile != null) Object.Destroy(_profile);
            _go = null; _profile = null;
        }
    }
}
