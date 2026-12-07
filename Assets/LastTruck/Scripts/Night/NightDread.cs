using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace LastTruck
{
    /// <summary>
    /// 밤 공포 연출: "트럭 불빛 안만 안전하다".
    ///
    ///  1) 더 어두운 밤: AtmosphereController / PastelLook이 매 프레임 정한 밤 값(달빛·주변광·간접광·안개) 위에
    ///     밤 정도(_GameNightFactor)만큼 배율을 곱한다. 두 스크립트보다 늦게(LateUpdate, 실행 순서 10000) 매번 새로 곱하므로 값이 쌓이지 않는다.
    ///     + 밤 전용 Volume(노출 조금 낮춤, 진한 비네트, 필름 그레인 지직임).
    ///  2) 트럭 불빛: 밤이 되면 트럭 지붕 투광등(그림자 있음) + 좌우 작업등 + 붉은 후미등이 켜지고, 전조등도 자동으로 켠다.
    ///     트럭 내구도가 낮을수록 불이 자주 깜빡이고, 트럭이 맞을 때마다 짧게 흔들린다.
    ///  3) 바깥 가로등/전등: 밤에는 세기를 줄이고, 등마다 성격(가끔 깜빡 / 자주 깜빡 / 꺼졌다 살아남)을 정해 깜빡이며
    ///     전기 웅웅거림 + "지직" 소리를 낸다 (가까이 있을 때만 소리를 켠다).
    ///
    /// 모두 각자 화면에서만 그리는 연출이라 게임 규칙/네트워크는 건드리지 않는다.
    /// 동굴·광산 안 조명과 신비의 숲 빛은 건드리지 않는다.
    /// </summary>
    [DefaultExecutionOrder(10000)]
    public class NightDread : MonoBehaviour
    {
        // ---- 1) 어두운 밤 (밤일 때 곱하는 배율, 1이면 그대로)
        private const float MoonScale = 0.38f;
        private const float AmbientScale = 0.36f;
        private const float GIScale = 0.3f;
        private const float FogColorScale = 0.4f;
        private const float FogDensityScale = 1.8f;
        private const float BackgroundScale = 0.45f;
        private const float PostExposure = -0.3f;
        private const float VignetteIntensity = 0.48f;
        private const float GrainIntensity = 0.32f;

        // ---- 2) 트럭 불빛
        private const float FloodIntensity = 70f, FloodRange = 28f;
        private const float SideIntensity = 120f, SideRange = 30f, SideAngle = 120f;
        private const float TailIntensity = 6f, TailRange = 7f;
        private static readonly Color FloodColor = new Color(1f, 0.86f, 0.62f);
        private static readonly Color SideColor = new Color(1f, 0.93f, 0.78f);
        private static readonly Color TailColor = new Color(1f, 0.12f, 0.08f);

        // ---- 3) 바깥 등
        private const float LampNightScale = 0.4f;   // 불·수정 빛, 그리고 원래 밝던 전등은 밤에 이 비율로
        private const float LampGroundLux = 1.5f;    // 전등 바로 아래 바닥 밝기 목표 (트럭 지붕등 바로 아래가 약 4). 너무 약하면 깜빡임이 안 보인다
        private const float LampMaxBoost = 25f;      // 원래 값의 최대 몇 배까지 올릴지
        private const float LampMaxIntensity = 70f;  // 아주 높이 달린 탐조등이 트럭보다 넓게 밝히지 않도록
        private const float LampSoundRange = 30f;

        private static readonly int NightId = Shader.PropertyToID("_GameNightFactor");
        private static readonly int GISkyId = Shader.PropertyToID("_LT_GISky");
        private static readonly int GIGroundId = Shader.PropertyToID("_LT_GIGround");
        private static readonly int GIBounceId = Shader.PropertyToID("_LT_GIBounce");

        private static NightDread _instance;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (_instance != null) return;
            var go = new GameObject("NightDread");
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<NightDread>();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() { _instance = null; }

        private AtmosphereController _atmosphere;
        private PastelLook _pastel;
        private Volume _volume;
        private ColorAdjustments _exposure;
        private Vignette _vignette;
        private FilmGrain _grain;
        private float _rescanAt;
        private bool _scanned;

        private void OnEnable() { SceneManager.sceneLoaded += OnSceneLoaded; }
        private void OnDisable() { SceneManager.sceneLoaded -= OnSceneLoaded; }

        private void OnSceneLoaded(Scene s, LoadSceneMode m)
        {
            _scanned = false;
            _rescanAt = Time.unscaledTime + 0.5f;   // 씬 물체가 다 깨어난 뒤에 찾는다
            _atmosphere = null;
            _truck = null;
            _lamps.Clear();
        }

        private void LateUpdate()
        {
            if (!_scanned && Time.unscaledTime >= _rescanAt) Scan();

            float night = Mathf.Clamp01(Shader.GetGlobalFloat(NightId));
            bool inGame = GameManager.Instance != null;
            if (!inGame) night = 0f;

            DarkenNight(night);
            UpdateTruck(night);
            UpdateLamps(night);
        }

        private void Scan()
        {
            _scanned = true;
            _atmosphere = FindFirstObjectByType<AtmosphereController>();
            _pastel = FindFirstObjectByType<PastelLook>();
            FindTruck();
            FindLamps();
        }

        // ================================================================ 1) 어두운 밤

        private void DarkenNight(float night)
        {
            EnsureVolume();
            if (_volume != null)
            {
                _volume.weight = night;
                _volume.enabled = night > 0.001f;
            }
            // 아래 값들은 AtmosphereController(Update)와 PastelLook(LateUpdate)이 매 프레임 새로 쓰는 값이라 곱해도 쌓이지 않는다.
            // 그 스크립트가 없는 씬에서는 곱하지 않는다 (매 프레임 곱하면 점점 까매진다).
            if (night <= 0.001f || _atmosphere == null || !_atmosphere.isActiveAndEnabled) return;

            float k(float scale) => Mathf.Lerp(1f, scale, night);

            Light moon = _atmosphere.MoonLight;
            if (moon != null) moon.intensity *= k(MoonScale);

            if (RenderSettings.ambientMode == AmbientMode.Flat)
            {
                Color amb = RenderSettings.ambientLight * k(AmbientScale); amb.a = 1f;
                RenderSettings.ambientLight = amb;   // Flat 모드에서는 ambientSkyColor와 같은 값
            }

            if (_pastel != null && _pastel.isActiveAndEnabled)
            {
                Shader.SetGlobalColor(GISkyId, Shader.GetGlobalColor(GISkyId) * k(GIScale));
                Shader.SetGlobalColor(GIGroundId, Shader.GetGlobalColor(GIGroundId) * k(GIScale));
                Shader.SetGlobalColor(GIBounceId, Shader.GetGlobalColor(GIBounceId) * k(GIScale));
            }

            Color fog = RenderSettings.fogColor * k(FogColorScale); fog.a = 1f;
            RenderSettings.fogColor = fog;
            RenderSettings.fogDensity *= k(FogDensityScale);

            Camera cam = Camera.main;
            if (cam != null) { Color bg = cam.backgroundColor * k(BackgroundScale); bg.a = 1f; cam.backgroundColor = bg; }
        }

        private void EnsureVolume()
        {
            if (_volume != null) return;
            var go = new GameObject("NightDreadVolume");
            go.transform.SetParent(transform, false);
            _volume = go.AddComponent<Volume>();
            _volume.isGlobal = true;
            _volume.priority = 60f;   // 밤 Volume 위에 덮는다
            VolumeProfile profile = ScriptableObject.CreateInstance<VolumeProfile>();
            profile.name = "NightDreadProfile";
            _exposure = profile.Add<ColorAdjustments>();
            _exposure.postExposure.Override(PostExposure);
            _exposure.saturation.Override(-12f);
            _vignette = profile.Add<Vignette>();
            _vignette.intensity.Override(VignetteIntensity);
            _vignette.smoothness.Override(0.5f);
            _vignette.color.Override(Color.black);
            _grain = profile.Add<FilmGrain>();
            _grain.type.Override(FilmGrainLookup.Medium3);
            _grain.intensity.Override(GrainIntensity);
            _grain.response.Override(0.75f);
            _volume.sharedProfile = profile;
            _volume.weight = 0f;
        }

        // ================================================================ 2) 트럭 불빛

        private Transform _truck;
        private TruckInformation _truckInfo;
        private TruckLight _truckLight;
        private Light _flood, _sideL, _sideR, _tail;
        private readonly List<Light> _headlights = new List<Light>();
        private readonly List<float> _headBase = new List<float>();
        private float _lastDurability = -1f;
        private bool _autoOnDone;
        private float _flickerUntil, _nextFlicker, _hitFlicker;

        private void FindTruck()
        {
            _truckLight = FindFirstObjectByType<TruckLight>();
            if (_truckLight == null) return;
            _truck = _truckLight.transform;
            _truckInfo = _truck.GetComponent<TruckInformation>();
            _headlights.Clear(); _headBase.Clear();
            foreach (Light l in _truck.GetComponentsInChildren<Light>(true))
                if (l.type == LightType.Spot && l.name.StartsWith("Front")) { _headlights.Add(l); _headBase.Add(l.intensity); }
            BuildTruckRig();
        }

        private void BuildTruckRig()
        {
            // 트럭 크기 (트럭 기준 좌표): 지붕 높이와 앞뒤 길이
            var b = new Bounds();
            bool first = true;
            foreach (Renderer r in _truck.GetComponentsInChildren<Renderer>())
            {
                if (r is ParticleSystemRenderer) continue;
                Bounds wb = r.bounds;
                foreach (Vector3 c in Corners(wb))
                {
                    Vector3 lp = _truck.InverseTransformPoint(c);
                    if (first) { b = new Bounds(lp, Vector3.zero); first = false; } else b.Encapsulate(lp);
                }
            }
            if (first) b = new Bounds(new Vector3(0f, 1.5f, 0f), new Vector3(3f, 3f, 8f));

            var root = new GameObject("NightRig").transform;
            root.SetParent(_truck, false);

            _flood = MakeLight(root, "RoofFlood", LightType.Point, new Vector3(b.center.x, b.max.y + 0.6f, b.center.z), Quaternion.identity, FloodColor, FloodRange);
            _flood.shadows = LightShadows.Soft;
            _flood.shadowStrength = 0.85f;
            _flood.shadowNearPlane = 0.6f;

            // 좌우 작업등: 지붕 모서리에서 바깥 아래쪽으로 (트럭 옆을 지킬 때 좀비가 보이게)
            _sideL = MakeLight(root, "SideL", LightType.Spot, new Vector3(b.min.x - 0.1f, b.max.y - 0.2f, b.center.z),
                               Quaternion.LookRotation(new Vector3(-1f, -0.42f, 0.1f)), SideColor, SideRange);
            _sideR = MakeLight(root, "SideR", LightType.Spot, new Vector3(b.max.x + 0.1f, b.max.y - 0.2f, b.center.z),
                               Quaternion.LookRotation(new Vector3(1f, -0.42f, 0.1f)), SideColor, SideRange);
            _sideL.spotAngle = _sideR.spotAngle = SideAngle;
            _sideL.innerSpotAngle = _sideR.innerSpotAngle = SideAngle * 0.55f;

            _tail = MakeLight(root, "TailGlow", LightType.Point, new Vector3(b.center.x, b.min.y + b.size.y * 0.35f, b.min.z - 0.4f), Quaternion.identity, TailColor, TailRange);
        }

        private static IEnumerable<Vector3> Corners(Bounds wb)
        {
            Vector3 mn = wb.min, mx = wb.max;
            for (int i = 0; i < 8; i++)
                yield return new Vector3((i & 1) == 0 ? mn.x : mx.x, (i & 2) == 0 ? mn.y : mx.y, (i & 4) == 0 ? mn.z : mx.z);
        }

        private static Light MakeLight(Transform parent, string name, LightType type, Vector3 localPos, Quaternion localRot, Color color, float range)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = localRot;
            var l = go.AddComponent<Light>();
            l.type = type;
            l.color = color;
            l.range = range;
            l.intensity = 0f;
            l.shadows = LightShadows.None;
            l.renderMode = LightRenderMode.ForcePixel;
            l.enabled = false;
            return l;
        }

        private void UpdateTruck(float night)
        {
            if (_truck == null || _flood == null) return;

            // 밤이 되면 전조등을 한 번 켜 준다 (끄고 싶으면 운전석에서 다시 끌 수 있다)
            if (night > 0.5f && !_autoOnDone) { _autoOnDone = true; if (_truckLight != null) _truckLight.SetLightState(true); }
            if (night < 0.1f) _autoOnDone = false;

            // 내구도와 맞음: 낮을수록 자주 깜빡이고, 맞을 때마다 짧게 흔들린다
            float hp01 = 1f;
            if (_truckInfo != null && _truckInfo.MaxDurability > 0f)
            {
                float cur = _truckInfo.CurrentDurability;
                hp01 = Mathf.Clamp01(cur / _truckInfo.MaxDurability);
                if (_lastDurability >= 0f && cur < _lastDurability - 0.01f) _hitFlicker = 0.22f;
                _lastDurability = cur;
            }
            float flick = TruckFlicker(hp01);

            float on = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.15f, 0.8f, night));
            bool lit = on > 0.001f;
            SetLight(_flood, lit, FloodIntensity * on * flick);
            SetLight(_sideL, lit, SideIntensity * on * flick);
            SetLight(_sideR, lit, SideIntensity * on * flick);
            SetLight(_tail, lit, TailIntensity * on * (0.85f + 0.15f * Mathf.Sin(Time.time * 2.2f)));
            for (int i = 0; i < _headlights.Count; i++)
                if (_headlights[i] != null) _headlights[i].intensity = _headBase[i] * (night > 0.05f ? flick : 1f);
        }

        private static void SetLight(Light l, bool on, float intensity)
        {
            if (l == null) return;
            if (l.enabled != on) l.enabled = on;
            l.intensity = intensity;
        }

        /// <summary>트럭 불빛 밝기 배율 (1 = 정상). 내구도 45% 아래부터 가끔, 낮을수록 자주 툭툭 끊긴다.</summary>
        private float TruckFlicker(float hp01)
        {
            float t = Time.time;
            if (_hitFlicker > 0f)
            {
                _hitFlicker -= Time.deltaTime;
                return Mathf.PerlinNoise(t * 40f, 3.1f) > 0.45f ? 1f : 0.25f;
            }
            if (hp01 >= 0.45f) return 1f;
            if (t >= _flickerUntil && t >= _nextFlicker)
            {
                float danger = 1f - hp01 / 0.45f;   // 0 (45%) ~ 1 (0%)
                _flickerUntil = t + Random.Range(0.15f, 0.35f + 0.5f * danger);
                _nextFlicker = _flickerUntil + Random.Range(Mathf.Lerp(7f, 1.2f, danger), Mathf.Lerp(12f, 3f, danger));
            }
            if (t < _flickerUntil) return Mathf.PerlinNoise(t * 32f, 7.7f) > 0.5f ? 1f : 0.08f;
            return 1f;
        }

        // ================================================================ 3) 바깥 가로등 / 전등

        private class Lamp
        {
            public Light light;
            public float baseIntensity, nightIntensity;
            public int kind;              // 0 가끔 깜빡, 1 자주 깜빡, 2 꺼졌다 살아남
            public float next, until, deadUntil, seed;
            public bool electric;         // 불·수정 빛은 어두워지기만 하고 전기 깜빡임/지직 소리는 없다
            public AudioSource hum;
        }

        private static readonly string[] NonElectric = { "torch", "bonfire", "fire", "flame", "glow", "warm", "oculus", "crystal", "ember", "candle" };

        private static bool IsElectric(Transform t)
        {
            for (int depth = 0; t != null && depth < 3; t = t.parent, depth++)
            {
                string n = t.name.ToLowerInvariant();
                foreach (string k in NonElectric) if (n.Contains(k)) return false;
            }
            return true;
        }

        private readonly List<Lamp> _lamps = new List<Lamp>();
        private AudioClip _humClip, _zapClip;
        private float _nextSoundCheck;

        private void FindLamps()
        {
            _lamps.Clear();
            GameObject map = GameObject.Find("Map");
            if (map == null) return;
            foreach (Light l in map.GetComponentsInChildren<Light>(true))
            {
                if (l.type != LightType.Point && l.type != LightType.Spot) continue;
                if (IsUnder(l.transform, "MysticGrove") || l.GetComponentInParent<RescueZone>() != null) continue;
                // 하늘이 뚫린 곳(바깥)의 등만. 동굴·광산 안 횃불/수정 빛은 그대로 둔다. 승강기 등은 지붕 아래라도 바깥이다.
                bool outdoor = !Physics.Raycast(l.transform.position + Vector3.up * 1.2f, Vector3.up, 80f, ~0, QueryTriggerInteraction.Ignore)
                               || IsUnder(l.transform, "Lifts");
                if (!outdoor) continue;

                var lamp = new Lamp { light = l, baseIntensity = l.intensity, seed = Random.value * 100f, electric = IsElectric(l.transform) };
                // 밤: 전등은 "어둠 속에 겨우 보이는 작은 웅덩이" 밝기로 맞춘다. 원래 값은 바닥까지 거의 닿지 않아 깜빡여도 보이지 않았다.
                lamp.nightIntensity = l.intensity * LampNightScale;
                if (lamp.electric && Physics.Raycast(l.transform.position, Vector3.down, out RaycastHit floor, 40f, ~0, QueryTriggerInteraction.Ignore))
                {
                    float h = Mathf.Max(1.5f, floor.distance);
                    lamp.nightIntensity = Mathf.Max(lamp.nightIntensity, Mathf.Min(LampGroundLux * h * h, l.intensity * LampMaxBoost, LampMaxIntensity));
                }
                float r = Random.value;
                lamp.kind = r < 0.5f ? 0 : r < 0.85f ? 1 : 2;
                lamp.next = Time.time + Random.Range(1f, 10f);
                _lamps.Add(lamp);
            }
        }

        private static bool IsUnder(Transform t, string name)
        {
            for (; t != null; t = t.parent) if (t.name == name) return true;
            return false;
        }

        private void UpdateLamps(float night)
        {
            if (_lamps.Count == 0) return;
            float t = Time.time;
            bool soundCheck = t >= _nextSoundCheck;
            if (soundCheck) _nextSoundCheck = t + 0.5f;
            Vector3 ear = Camera.main != null ? Camera.main.transform.position : Vector3.zero;
            float vol = Audio.Sfx.Volume;

            foreach (Lamp lamp in _lamps)
            {
                if (lamp.light == null) continue;
                float level = Mathf.Lerp(lamp.baseIntensity, lamp.nightIntensity, night);
                float flick = 1f;
                bool zap = false;
                if (night > 0.2f && lamp.electric)
                {
                    if (t >= lamp.next && t >= lamp.until && t >= lamp.deadUntil)
                    {
                        zap = true;
                        if (lamp.kind == 2 && Random.value < 0.45f)
                        {
                            lamp.deadUntil = t + Random.Range(2f, 6f);   // 툭 꺼졌다가
                            lamp.until = lamp.deadUntil + Random.Range(0.4f, 1.2f);   // 지직거리며 살아난다
                        }
                        else lamp.until = t + Random.Range(0.12f, lamp.kind == 1 ? 0.9f : 0.45f);
                        float gap = lamp.kind == 0 ? Random.Range(8f, 20f) : lamp.kind == 1 ? Random.Range(1.5f, 6f) : Random.Range(4f, 10f);
                        lamp.next = lamp.until + gap;
                    }
                    if (t < lamp.deadUntil) flick = 0f;
                    else if (t < lamp.until) flick = Mathf.PerlinNoise(t * 35f, lamp.seed) > 0.48f ? 1f : 0.05f;
                    else flick = 0.92f + 0.08f * Mathf.PerlinNoise(t * 6f, lamp.seed);   // 평소에도 살짝 떨린다
                }
                lamp.light.intensity = level * flick;

                // 소리: 밤에, 가까이 있을 때만 (먼 등까지 소리를 켜 두면 목소리 수만 잡아먹는다)
                if (soundCheck)
                {
                    bool near = night > 0.2f && lamp.electric && lamp.light.isActiveAndEnabled && (lamp.light.transform.position - ear).sqrMagnitude < LampSoundRange * LampSoundRange;
                    if (near && lamp.hum == null) lamp.hum = MakeHum(lamp.light.transform);
                    if (lamp.hum != null)
                    {
                        if (near && !lamp.hum.isPlaying) { lamp.hum.time = Random.value * 1.5f; lamp.hum.Play(); }
                        else if (!near && lamp.hum.isPlaying) lamp.hum.Stop();
                    }
                }
                if (lamp.hum != null && lamp.hum.isPlaying)
                {
                    lamp.hum.volume = (t < lamp.until && t >= lamp.deadUntil ? 0.35f : t < lamp.deadUntil ? 0f : 0.09f) * vol * night;
                    if (zap) lamp.hum.PlayOneShot(_zapClip, 0.6f * vol);
                }
            }
        }

        private AudioSource MakeHum(Transform at)
        {
            if (_humClip == null) _humClip = MakeHumClip();
            if (_zapClip == null) _zapClip = MakeZapClip();
            var a = at.gameObject.AddComponent<AudioSource>();
            a.clip = _humClip;
            a.loop = true;
            a.playOnAwake = false;
            a.spatialBlend = 1f;
            a.rolloffMode = AudioRolloffMode.Linear;
            a.minDistance = 1.5f;
            a.maxDistance = 16f;
            a.dopplerLevel = 0f;
            a.pitch = Random.Range(0.92f, 1.08f);
            a.volume = 0f;
            return a;
        }

        // ---------------------------------------------------------------- 소리 (파일 없이 코드로 만든다)

        /// <summary>전등 웅웅거림 2초 (100Hz 배음 + 약한 지글거림, 끊김 없이 반복된다).</summary>
        private static AudioClip MakeHumClip()
        {
            const int rate = 44100;
            int n = rate * 2;
            var data = new float[n];
            var rng = new System.Random(11);
            float crackle = 0f;
            for (int i = 0; i < n; i++)
            {
                float t = (float)i / rate;
                float hum = 0.34f * Mathf.Sin(2f * Mathf.PI * 100f * t) + 0.2f * Mathf.Sin(2f * Mathf.PI * 200f * t)
                          + 0.1f * Mathf.Sin(2f * Mathf.PI * 300f * t) + 0.06f * Mathf.Sin(2f * Mathf.PI * 500f * t);
                hum *= 0.8f + 0.2f * Mathf.Sin(2f * Mathf.PI * 1.5f * t);
                if (rng.NextDouble() < 0.0006) crackle = 1f;   // 가끔 톡톡
                crackle *= 0.995f;
                float noise = (float)(rng.NextDouble() * 2.0 - 1.0);
                data[i] = hum * 0.6f + noise * (0.03f + 0.35f * crackle);
            }
            var clip = AudioClip.Create("LampHum", n, 1, rate, false);
            clip.SetData(data, 0);
            return clip;
        }

        /// <summary>전기 튀는 "지지직" 0.4초.</summary>
        private static AudioClip MakeZapClip()
        {
            const int rate = 44100;
            int n = (int)(rate * 0.4f);
            var data = new float[n];
            var rng = new System.Random(23);
            float prev = 0f;
            bool gate = true;
            for (int i = 0; i < n; i++)
            {
                float t = (float)i / rate;
                if (i % 441 == 0) gate = rng.NextDouble() < 0.6;   // 10ms마다 끊었다 붙였다
                float noise = (float)(rng.NextDouble() * 2.0 - 1.0);
                float hp = noise - prev; prev = noise;              // 고음 위주 지글거림
                float buzz = Mathf.Sign(Mathf.Sin(2f * Mathf.PI * 120f * t)) * 0.25f;
                float env = Mathf.Clamp01(t / 0.01f) * (1f - t / 0.4f);
                data[i] = (gate ? (hp * 0.55f + buzz) : buzz * 0.2f) * env;
            }
            var clip = AudioClip.Create("LampZap", n, 1, rate, false);
            clip.SetData(data, 0);
            return clip;
        }
    }
}
