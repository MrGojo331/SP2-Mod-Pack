using System;
using System.Collections.Generic;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts;
using Assets.Scripts.Craft.Parts.Modifiers;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Cameras;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.WorldObjects.Combat;
using Assets.Scripts.Flight.WorldObjects.Vehicles.Land;
using Assets.Scripts.Flight.WorldObjects.Vehicles.Sea;
using Assets.Scripts.Multiplayer;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace SP2Avionics
{
    /// <summary>
    /// The pod's infrared picture. The game has no temperatures, so this makes them up from what things are: the world is
    /// shown grey, dark and with a cold sky (and brightened at night), and only while the pod's camera draws, vehicles,
    /// ships, aircraft and people get plain glowing materials whose brightness is their heat.
    /// </summary>
    internal sealed class Flir
    {
        public enum Picture { Color, WhiteHot, BlackHot }

        private sealed class Hot
        {
            public Renderer R;
            public int Level;
            public readonly List<Material> Was = new List<Material>();
            public bool Swapped;
        }

        private const int Levels = 14;
        private const float Coldest = 0.4f, Hottest = 1.05f;      // brightness on the screen
        private readonly Material[] _heat = new Material[Levels];
        private readonly Dictionary<Component, List<Hot>> _things = new Dictionary<Component, List<Hot>>();
        private readonly Dictionary<Component, float> _roots = new Dictionary<Component, float>();
        private readonly Queue<Component> _toScan = new Queue<Component>();
        private readonly List<Component> _gone = new List<Component>();
        private readonly List<Hot> _swapped = new List<Hot>();
        private readonly List<Material> _set = new List<Material>();
        private readonly Plane[] _planes = new Plane[6];
        private readonly List<KeyValuePair<Camera, LayerMask>> _mainCams = new List<KeyValuePair<Camera, LayerMask>>();

        private Camera _video, _cleared;
        private CameraClearFlags _oldClear;
        private Color _oldBack;
        private Volume _volume;
        private VolumeProfile _profile;
        private ColorAdjustments _adjust;
        private ColorCurves _curves;
        private Picture _picture = Picture.Color, _applied = Picture.Color;
        private int _layer = -1;
        private float _exposure, _nextFind;
        private bool _hooked, _mainOn, _broken, _logged;
        public bool Broken => _broken;

        /// <summary>Every frame. video: the camera filming for the window and the cockpit page (or null).</summary>
        public void Tick(AircraftScript player, Picture picture, Camera video, bool podView)
        {
            if (_broken) picture = Picture.Color;
            _picture = picture;
            bool on = picture != Picture.Color && player != null && (video != null || podView);
            if (on && !Prepare()) { _broken = true; on = false; _picture = Picture.Color; }

            if (video != _video || _applied != _picture)
            {
                _video = video;
                if (video != null) StyleVideo(video, on);
            }
            if (on && _applied != _picture) SetCurve(_picture == Picture.BlackHot);
            _applied = _picture;
            SetMain(on && podView, podView);

            if (on != _hooked)
            {
                _hooked = on;
                if (on)
                {
                    RenderPipelineManager.beginCameraRendering += Begin;
                    RenderPipelineManager.endCameraRendering += End;
                    _nextFind = 0f;
                }
                else Unhook();
            }
            if (!on) return;
            Gain();
            Find(player);
            for (int i = 0; i < 2 && _toScan.Count > 0; i++) Scan(_toScan.Dequeue());
        }

        private void Unhook()
        {
            RenderPipelineManager.beginCameraRendering -= Begin;
            RenderPipelineManager.endCameraRendering -= End;
            Restore();
            _things.Clear(); _roots.Clear(); _toScan.Clear();
        }

        // ------------------------------------------------------------------ the look of the whole picture
        private bool Prepare()
        {
            if (_volume != null) return true;
            Shader sh = Shader.Find("Universal Render Pipeline/Unlit");
            if (sh == null) { AvionicsPlugin.Log?.LogWarning("FLIR: no plain shader in the game, the pod stays in color."); return false; }
            // a layer no camera takes its picture settings from, so this can't leak into the normal view
            int used = 0;
            foreach (Camera c in Camera.allCameras)
                if (c.TryGetComponent(out UniversalAdditionalCameraData d)) used |= d.volumeLayerMask.value;
            for (int i = 31; i > 7 && _layer < 0; i--) if ((used & (1 << i)) == 0) _layer = i;
            if (_layer < 0) { AvionicsPlugin.Log?.LogWarning("FLIR: no free layer, the pod stays in color."); return false; }

            for (int i = 0; i < Levels; i++)
                if (_heat[i] == null)
                {
                    _heat[i] = new Material(sh) { name = "SP2 heat " + i, hideFlags = HideFlags.HideAndDontSave };
                    _heat[i].SetFloat("_Cull", 0f);
                }
            var go = new GameObject("SP2 pod FLIR") { layer = _layer, hideFlags = HideFlags.HideAndDontSave };
            UnityEngine.Object.DontDestroyOnLoad(go);
            _profile = ScriptableObject.CreateInstance<VolumeProfile>();
            _adjust = _profile.Add<ColorAdjustments>();
            _curves = _profile.Add<ColorCurves>();
            _adjust.saturation.Override(-100f);
            _adjust.contrast.Override(15f);
            _volume = go.AddComponent<Volume>();
            _volume.isGlobal = true;
            _volume.priority = 1000f;
            _volume.sharedProfile = _profile;
            SetCurve(_picture == Picture.BlackHot);
            return true;
        }

        private void SetCurve(bool flip)
        {
            Keyframe[] line = flip ? new[] { new Keyframe(0f, 1f, -1f, -1f), new Keyframe(1f, 0f, -1f, -1f) }
                                   : new[] { new Keyframe(0f, 0f, 1f, 1f), new Keyframe(1f, 1f, 1f, 1f) };
            _curves.master.Override(new TextureCurve(line, 0f, false, new Vector2(0f, 1f)));
        }

        private void StyleVideo(Camera cam, bool on)
        {
            UniversalAdditionalCameraData data = cam.GetUniversalAdditionalCameraData();
            data.renderPostProcessing = on;
            if (!on) return;
            data.volumeLayerMask = 1 << _layer;
            cam.allowHDR = true;
            cam.SetVolumeFrameworkUpdateMode(VolumeFrameworkUpdateMode.EveryFrame);
        }

        /// <summary>The full-screen pod view is the game's main camera: let it see our settings for as long as that lasts.</summary>
        private void SetMain(bool on, bool podView)
        {
            if (on == _mainOn) return;
            _mainOn = on;
            CameraManagerScript cams = CameraManagerScript.Instance;
            if (on)
            {
                foreach (Camera c in Camera.allCameras)
                {
                    if (c.targetTexture != null || !c.TryGetComponent(out UniversalAdditionalCameraData d) || !(d.renderPostProcessing || c == cams?.MainCamera)) continue;
                    _mainCams.Add(new KeyValuePair<Camera, LayerMask>(c, d.volumeLayerMask));
                    d.volumeLayerMask = d.volumeLayerMask.value | (1 << _layer);
                }
                cams?.EnableTargetingPodEffect(false);               // the game's green tint
            }
            else
            {
                foreach (KeyValuePair<Camera, LayerMask> kv in _mainCams)
                    if (kv.Key != null) kv.Key.GetUniversalAdditionalCameraData().volumeLayerMask = kv.Value;
                _mainCams.Clear();
                if (podView) cams?.EnableTargetingPodEffect(true);
            }
        }

        /// <summary>Brighter at night: infrared doesn't need the sun.</summary>
        private void Gain()
        {
            Light sun = RenderSettings.sun;
            float amb = RenderSettings.ambientLight.grayscale;
            float day = sun != null && sun.isActiveAndEnabled ? sun.intensity * Mathf.Clamp01(-sun.transform.forward.y * 2f + 0.2f) : 0f;
            _exposure = Mathf.Lerp(3.2f, -0.7f, Mathf.Clamp01(amb * 1.2f + day * 0.7f));
            _adjust.postExposure.Override(_exposure);
            float undo = Mathf.Pow(2f, -_exposure);
            for (int i = 0; i < Levels; i++)
            {
                float v = Mathf.Pow(Mathf.Lerp(Coldest, Hottest, i / (Levels - 1f)), 2.2f) * undo;
                _heat[i].SetColor("_BaseColor", new Color(v, v, v, 1f));
            }
            if (_logged) return;
            _logged = true;
            AvionicsPlugin.Log?.LogInfo($"FLIR on: layer {_layer}, ambient {amb:0.00}, sun {day:0.00}, exposure {_exposure:0.0}.");
        }

        // ------------------------------------------------------------------ what is warm
        private void Find(AircraftScript player)
        {
            if (Time.unscaledTime < _nextFind) return;
            _nextFind = Time.unscaledTime + 3f;
            _gone.Clear();
            foreach (Component c in _things.Keys) if (c == null) _gone.Add(c);
            foreach (Component c in _gone) { _things.Remove(c); _roots.Remove(c); }
            if (_toScan.Count > 0) return;

            void Add(Component c, float heat) { if (c != null) { _roots[c] = heat; _toScan.Enqueue(c); } }
            void All<T>(float heat) where T : Component { foreach (T t in UnityEngine.Object.FindObjectsByType<T>(FindObjectsSortMode.None)) Add(t, heat); }
            Add(player, 0.62f);
            IReadOnlyList<Target> targets = FlightSceneScript.Instance?.TargetRegistry?.Targets;
            if (targets != null)
                foreach (Target t in targets)
                {
                    AircraftScript ac = Shared.AircraftOf(t);
                    if (ac != null && ac != player) Add(ac, 0.62f);
                }
            All<AntiAircraftTankScript>(0.8f);
            All<SimpleGroundVehicleScript>(0.8f);
            All<RotatingMissileLauncherScript>(0.7f);
            All<SinkableShipScript>(0.62f);
            All<NetworkCharacterScript>(0.88f);
        }

        private static readonly string[] HotNames = { "engine", "exhaust", "wheel", "track", "tire", "barrel", "funnel", "chimney" };
        private static readonly string[] CoolNames = { "glass", "window", "canopy" };

        private void Scan(Component root)
        {
            if (root == null) return;
            Restore();
            if (!_roots.TryGetValue(root, out float heat)) return;
            if (!_things.TryGetValue(root, out List<Hot> list)) _things[root] = list = new List<Hot>();
            list.Clear();
            var engines = new HashSet<Renderer>();
            if (root is AircraftScript)
                foreach (PartScript part in root.GetComponentsInChildren<PartScript>())
                {
                    foreach (PartModifierScript m in part.Modifiers)
                    {
                        if (!(m is ICraftEngine e) || e.IRSignature <= 0f) continue;
                        foreach (Renderer r in part.GetComponentsInChildren<Renderer>()) engines.Add(r);
                        break;
                    }
                }
            foreach (Renderer r in root.GetComponentsInChildren<Renderer>())
            {
                if (!(r is MeshRenderer || r is SkinnedMeshRenderer) || !r.enabled) continue;
                float h = heat;
                if (engines.Contains(r)) h = 1f;
                else
                {
                    string n = r.name;
                    foreach (string s in HotNames) if (n.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0) { h += 0.15f; break; }
                    foreach (string s in CoolNames) if (n.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0) { h -= 0.2f; break; }
                    h += ((n.GetHashCode() & 7) - 3.5f) * 0.017f;    // neighbouring pieces differ a little, so shapes stay readable
                }
                list.Add(new Hot { R = r, Level = Mathf.Clamp(Mathf.RoundToInt(Mathf.InverseLerp(Coldest, Hottest, h) * (Levels - 1)), 0, Levels - 1) });
            }
        }

        // ------------------------------------------------------------------ only while the pod's camera draws
        private bool Mine(Camera cam)
        {
            if (cam == _video) return true;
            if (_mainOn) foreach (KeyValuePair<Camera, LayerMask> kv in _mainCams) if (kv.Key == cam) return true;
            return false;
        }

        private void Begin(ScriptableRenderContext context, Camera cam)
        {
            if (_broken || cam == null || !Mine(cam)) return;
            try
            {
                Restore();
                if (cam.clearFlags == CameraClearFlags.Skybox)       // the sky is cold
                {
                    _cleared = cam; _oldClear = cam.clearFlags; _oldBack = cam.backgroundColor;
                    cam.clearFlags = CameraClearFlags.SolidColor;
                    cam.backgroundColor = Color.black;
                }
                GeometryUtility.CalculateFrustumPlanes(cam, _planes);
                foreach (List<Hot> list in _things.Values)
                    foreach (Hot h in list)
                    {
                        if (h.R == null || !GeometryUtility.TestPlanesAABB(_planes, h.R.bounds)) continue;
                        h.R.GetSharedMaterials(h.Was);
                        _set.Clear();
                        bool any = false;
                        foreach (Material m in h.Was)
                        {
                            bool solid = m != null && m.renderQueue <= 2600;   // leave glass, lettering and lights alone
                            _set.Add(solid ? _heat[h.Level] : m);
                            any |= solid;
                        }
                        if (!any) continue;
                        h.Swapped = true;
                        _swapped.Add(h);
                        h.R.SetSharedMaterials(_set);
                    }
            }
            catch (Exception ex) { Restore(); _broken = true; AvionicsPlugin.LogOnceStatic("flir", ex); }
        }

        private void End(ScriptableRenderContext context, Camera cam) { if (_swapped.Count > 0 || _cleared != null) Restore(); }

        /// <summary>Everything back to how the rest of the game sees it.</summary>
        private void Restore()
        {
            foreach (Hot h in _swapped)
            {
                if (h.Swapped && h.R != null) h.R.SetSharedMaterials(h.Was);
                h.Swapped = false;
            }
            _swapped.Clear();
            if (_cleared != null) { _cleared.clearFlags = _oldClear; _cleared.backgroundColor = _oldBack; }
            _cleared = null;
        }

        public void Dispose()
        {
            if (_hooked) Unhook();
            _hooked = false;
            SetMain(false, false);
            if (_volume != null) UnityEngine.Object.Destroy(_volume.gameObject);
            if (_profile != null) UnityEngine.Object.Destroy(_profile);
            foreach (Material m in _heat) if (m != null) UnityEngine.Object.Destroy(m);
        }
    }
}
