using UnityEngine;
using UnityEngine.Rendering;

namespace SP2Avionics
{
    /// <summary>
    /// Renders the real world below the player into a texture with a north-up orthographic camera.
    /// The camera is only enabled for one frame per refresh, so the cost is a single small render
    /// every TerrainRefreshSeconds rather than every frame.
    /// </summary>
    internal class MapTerrain
    {
        private GameObject _go;
        private Camera _cam;
        private RenderTexture _rt;
        private float _timer;
        private bool _renderingThisFrame;
        private bool _hooked;

        // Enviro (the game's sky) publishes the main view's cloud image as a global shader texture, and the
        // water / transparent shaders blend it in. Seen from the map camera that paints the player's clouds
        // over the map, so it is swapped for a blank texture (and fog switched off) while the map renders.
        private static readonly int CloudsTexId = Shader.PropertyToID("_EnviroClouds");
        private Texture _savedClouds;
        private bool _savedFog, _restore;

        /// <summary>Absolute (floating-origin corrected) position the current image is centred on.</summary>
        public Vector3 CaptureCenterAbs { get; private set; }

        /// <summary>Half-width in metres covered by the current image.</summary>
        public float CaptureHalfSize { get; private set; }

        public bool HasImage { get; private set; }

        private Vector3 _pendingCenter;
        private float _pendingHalf;

        /// <summary>Re-render on the next Update (e.g. after the view was panned).</summary>
        public void RefreshSoon() => _timer = 0f;

        public Texture Texture => _rt;

        public void Update(Vector3 playerWorld, Vector3 playerAbs, float seaLevelWorldY, float halfSize, float refresh, int resolution)
        {
            if (_renderingThisFrame)
            {
                // The capture happened last frame; switch the camera off again.
                _cam.enabled = false;
                _renderingThisFrame = false;
                HasImage = true;
                CaptureCenterAbs = _pendingCenter;     // the image now shows the requested area
                CaptureHalfSize = _pendingHalf;
            }

            EnsureCreated(resolution);

            _timer -= Time.unscaledDeltaTime;
            bool rangeChanged = !Mathf.Approximately(halfSize, HasImage ? CaptureHalfSize : _pendingHalf);
            if (_timer > 0f && !rangeChanged) return;
            _timer = refresh;

            // Sit high above the terrain looking straight down; texture "up" = +Z = north.
            // Clip planes keep everything between ~9 km ASL and 1 km below sea level (mountains included).
            const float cameraHeightAsl = 12000f;
            _go.transform.position = new Vector3(playerWorld.x, seaLevelWorldY + cameraHeightAsl, playerWorld.z);
            _go.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
            _cam.orthographicSize = halfSize;
            _cam.nearClipPlane = 3000f;
            _cam.farClipPlane = cameraHeightAsl + 1000f;
            _cam.enabled = true;
            _renderingThisFrame = true;
            _pendingCenter = playerAbs;
            _pendingHalf = halfSize;
            if (!HasImage) { CaptureCenterAbs = playerAbs; CaptureHalfSize = halfSize; }
        }

        private void EnsureCreated(int resolution)
        {
            resolution = Mathf.Clamp(resolution, 128, 2048);
            if (_rt == null || _rt.width != resolution)
            {
                if (_rt != null) { _rt.Release(); Object.Destroy(_rt); }
                _rt = new RenderTexture(resolution, resolution, 24, RenderTextureFormat.ARGB32) { name = "SP2Avionics_Map" };
                _rt.Create();
                if (_cam != null) _cam.targetTexture = _rt;
                HasImage = false;
            }
            if (!_hooked)
            {
                RenderPipelineManager.beginCameraRendering += OnBeginCamera;
                RenderPipelineManager.endCameraRendering += OnEndCamera;
                _hooked = true;
            }
            if (_go == null)
            {
                _go = new GameObject("SP2Avionics_MapCamera");
                Object.DontDestroyOnLoad(_go);
                _cam = _go.AddComponent<Camera>();
                _cam.orthographic = true;
                _cam.clearFlags = CameraClearFlags.SolidColor;
                _cam.backgroundColor = new Color(0.05f, 0.12f, 0.2f, 1f);
                _cam.targetTexture = _rt;
                _cam.depth = -100f;
                _cam.allowHDR = false;
                _cam.allowMSAA = false;
                _cam.useOcclusionCulling = false;
                _cam.enabled = false;
                MakeCheap(_cam);
            }
        }

        /// <summary>The map only needs the ground's colours: switch off URP shadows, post-processing and the
        /// extra depth/colour copies for this camera (set through reflection, so no URP reference is needed).</summary>
        private static void MakeCheap(Camera cam)
        {
            try
            {
                System.Type t = System.Type.GetType("UnityEngine.Rendering.Universal.UniversalAdditionalCameraData, Unity.RenderPipelines.Universal.Runtime");
                if (t == null) return;
                Component data = cam.GetComponent(t) ?? cam.gameObject.AddComponent(t);
                void Set(string prop, object value)
                {
                    try
                    {
                        System.Reflection.PropertyInfo p = t.GetProperty(prop);
                        if (p != null && p.CanWrite) p.SetValue(data, value);
                    }
                    catch { }
                }
                Set("renderShadows", false);
                Set("renderPostProcessing", false);
                Set("requiresDepthTexture", false);
                Set("requiresColorTexture", false);
                Set("stopNaN", false);
                Set("dithering", false);
            }
            catch (System.Exception ex) { AvionicsPlugin.LogOnceStatic("map camera", ex); }
        }

        private void OnBeginCamera(ScriptableRenderContext ctx, Camera cam)
        {
            if (cam == null || cam != _cam) return;
            _savedClouds = Shader.GetGlobalTexture(CloudsTexId);
            _savedFog = RenderSettings.fog;
            Shader.SetGlobalTexture(CloudsTexId, Texture2D.blackTexture);
            RenderSettings.fog = false;
            _restore = true;
        }

        private void OnEndCamera(ScriptableRenderContext ctx, Camera cam)
        {
            if (!_restore || cam == null || cam != _cam) return;
            _restore = false;
            if (_savedClouds != null) Shader.SetGlobalTexture(CloudsTexId, _savedClouds);
            RenderSettings.fog = _savedFog;
        }

        public void Destroy()
        {
            if (_hooked)
            {
                RenderPipelineManager.beginCameraRendering -= OnBeginCamera;
                RenderPipelineManager.endCameraRendering -= OnEndCamera;
                _hooked = false;
            }
            if (_go != null) Object.Destroy(_go);
            if (_rt != null) { _rt.Release(); Object.Destroy(_rt); }
            _go = null; _cam = null; _rt = null; HasImage = false;
        }
    }
}
