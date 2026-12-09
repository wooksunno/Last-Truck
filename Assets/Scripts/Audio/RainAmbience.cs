using DistantLands.Cozy.Data;
using UnityEngine;

namespace LastTruck.Audio
{
    /// <summary>
    /// 빗소리. 씬에 아무것도 놓지 않아도 게임 시작 시 저절로 생기고, WeatherDirector의 비 세기를 따라 서서히 커지고 작아진다.
    ///  - 비: 빗소리 / 폭풍우: 빗소리 + 천둥이 섞인 폭풍 소리
    ///  - 동굴 안에서는 작고 먹먹하게 (밖에서 비 오는 소리)
    ///  - 소리는 프로젝트에 이미 있는 COZY 날씨 팩의 녹음(Mixkit)을 그대로 쓴다. 파일을 따로 복사하지 않는다.
    ///  - 이음매가 안 들리게 소스 두 개를 겹쳐 가며 반복한다. 음량은 효과음 설정(Sfx.Volume)을 따른다.
    /// COZY 날씨를 쓰는 씬(WeatherDirector.VisualsSuppressed)에서는 COZY가 직접 빗소리를 내므로 쉰다.
    /// </summary>
    public class RainAmbience : MonoBehaviour
    {
        private const string Folder = "Profiles/FX/Audio FX/";
        private const float RainVolume = 0.75f;
        private const float StormVolume = 0.42f;
        private const float RainGain = 3.5f;          // 빗소리 녹음이 아주 작아서(-31dB) 불러올 때 키운다
        private const float CaveVolume = 0.35f;
        private const float OpenCutoff = 22000f, CaveCutoff = 850f;

        private static RainAmbience _instance;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() { _instance = null; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (_instance != null) return;
            var go = new GameObject("RainAmbience");
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<RainAmbience>();
        }

        /// <summary>끝과 처음을 겹쳐 가며 끊김 없이 도는 소리 하나.</summary>
        private class Layer
        {
            private const float Overlap = 2.5f;
            private readonly AudioSource _a, _b;
            private readonly string _profile;
            private readonly float _gain;
            private AudioSource _main, _tail;
            private AudioClip _clip;
            private bool _tried;
            private float _level;

            public Layer(GameObject host, string profile, float gain)
            {
                _profile = profile;
                _gain = gain;
                _a = Make(host);
                _b = Make(host);
                _main = _a;
                _tail = _b;
            }

            private static AudioSource Make(GameObject host)
            {
                AudioSource s = host.AddComponent<AudioSource>();
                s.playOnAwake = false;
                s.loop = false;
                s.spatialBlend = 0f;
                s.priority = 32;
                s.volume = 0f;
                return s;
            }

            public void Update(float target, float master, float dt)
            {
                _level = Mathf.MoveTowards(_level, target, dt / 4f);
                if (_level <= 0.001f)
                {
                    if (_main.isPlaying) _main.Stop();
                    if (_tail.isPlaying) _tail.Stop();
                    return;
                }
                if (!Load()) return;

                float over = Mathf.Min(Overlap, _clip.length * 0.25f);
                if (!_main.isPlaying) Begin(_main);
                else if (_main.time >= _clip.length - over)
                {
                    AudioSource old = _main;
                    _main = _tail;
                    _tail = old;
                    Begin(_main);
                }

                // 겹치는 동안: 새 소리는 들어오고 앞 소리는 나간다 (전체 크기는 일정)
                bool crossing = _tail.isPlaying;
                float k = crossing ? Mathf.Clamp01(_main.time / over) : 1f;
                float volume = _level * master;
                _main.volume = volume * Mathf.Sqrt(k);
                if (crossing) _tail.volume = volume * Mathf.Sqrt(1f - k);
            }

            private void Begin(AudioSource s)
            {
                s.clip = _clip;
                s.time = 0f;
                s.volume = 0f;
                s.Play();
            }

            private bool Load()
            {
                if (_clip != null) return true;
                if (_tried) return false;
                _tried = true;
                var fx = Resources.Load<AudioFX>(Folder + _profile);
                _clip = fx != null ? Boost(fx.clip, _gain) : null;
                if (_clip == null) Debug.LogWarning("[RainAmbience] 빗소리를 찾을 수 없어요: " + _profile);
                return _clip != null;
            }

            /// <summary>소리 자체를 키운 복사본 (AudioSource 음량은 1을 넘을 수 없다). 읽을 수 없으면 원본 그대로.</summary>
            private static AudioClip Boost(AudioClip clip, float gain)
            {
                if (clip == null || gain <= 1f || clip.loadType != AudioClipLoadType.DecompressOnLoad) return clip;
                var data = new float[clip.samples * clip.channels];
                if (!clip.GetData(data, 0)) return clip;
                for (int i = 0; i < data.Length; i++) data[i] = Mathf.Clamp(data[i] * gain, -1f, 1f);
                AudioClip copy = AudioClip.Create(clip.name + " (boost)", clip.samples, clip.channels, clip.frequency, false);
                copy.SetData(data, 0);
                return copy;
            }
        }

        private Layer _rain, _storm;
        private AudioLowPassFilter _muffle;

        private void Awake()
        {
            _rain = new Layer(gameObject, "Light Rain SFX 1", RainGain);
            _storm = new Layer(gameObject, "Rain and Thunder SFX", 1f);
            _muffle = gameObject.AddComponent<AudioLowPassFilter>();   // 같은 오브젝트의 소리 모두에 걸린다
            _muffle.cutoffFrequency = OpenCutoff;
        }

        private void Update()
        {
            bool inGame = GameManager.Instance != null && !WeatherDirector.VisualsSuppressed
                          && !Networking.NetworkGameState.IsGameOver;
            float rain = inGame ? WeatherDirector.RainAmount : 0f;
            bool storm = inGame && WeatherDirector.Kind == WeatherKind.Storm;

            float cave = WeatherDirector.Shelter;
            float wantCutoff = Mathf.Lerp(OpenCutoff, CaveCutoff, Mathf.Sqrt(cave));
            if (!Mathf.Approximately(_muffle.cutoffFrequency, wantCutoff)) _muffle.cutoffFrequency = wantCutoff;

            float master = Sfx.Volume * Mathf.Lerp(1f, CaveVolume, cave);
            float dt = Time.unscaledDeltaTime;
            _rain.Update(rain * RainVolume, master, dt);
            _storm.Update(storm ? rain * StormVolume : 0f, master, dt);
        }
    }
}
