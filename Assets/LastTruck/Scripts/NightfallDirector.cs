using UnityEngine;
using UnityEngine.UIElements;

namespace LastTruck
{
    /// <summary>
    /// 낮 → 밤 긴장감 연출 (보이고 들리기만 한다, 게임 규칙은 건드리지 않는다).
    ///
    ///  [남은 60초] 관제소 무전 "해가 넘어간다…" + 낮게 울리는 종. 낮 음악이 서서히 줄고, 낮은 웅웅거림(코드로 만든 소리)이 커진다.
    ///              화면 위에 "해가 지고 있어요 0:45" 경고가 뜨고, 화면 가장자리가 점점 어두워진다.
    ///              멀리서 좀비 울음소리가 들리기 시작해 갈수록 잦아진다.
    ///  [남은 20초] 무전 한 번 더. 심장 소리가 들리기 시작한다.
    ///  [남은 10초] 화면 가운데 큰 숫자 카운트다운 10 … 1 (초마다 심장 소리 + 똑딱), 가장자리가 붉어진다.
    ///  [밤 시작]   사이렌 + 화면 흔들림 + 붉은 번쩍임. 웅웅거림은 사라지고 밤 음악으로 넘어간다.
    ///
    /// 모든 값은 GameManager.DayTimeRemaining(호스트가 동기화)에서 계산하므로 멀티플레이에서도 모두 같은 때 나온다.
    /// </summary>
    public class NightfallDirector : MonoBehaviour
    {
        private const string SettingsPath = "UI/LastTruckHudPanelSettings";
        private const float WarnAt = 60f;
        private const float SecondWarnAt = 20f;
        private const float CountdownFrom = 10f;

        private static readonly Color Gold = new Color(1f, 0.83f, 0.45f);
        private static readonly Color Danger = new Color(1f, 0.36f, 0.28f);

        private VisualElement _root, _vignette, _warn, _countBox;
        private Label _warnLabel, _countLabel;
        private bool _built;

        private AudioSource _drone, _oneShot;
        private AudioClip _droneClip, _heartClip, _sirenClip;

        private int _cycle = -1;
        private bool _warned, _warned2, _wasDay;
        private int _lastCount = -1;
        private float _countPop;
        private float _nextGrowl, _nextHeart;
        private float _flash;          // 밤 시작 붉은 번쩍
        private float _vigShown;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            var go = new GameObject("NightfallDirector");
            DontDestroyOnLoad(go);
            go.AddComponent<NightfallDirector>();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() { Audio.BgmDirector.Duck = 1f; }

        // ---------------------------------------------------------------- 매 프레임

        private void Update()
        {
            GameManager gm = GameManager.Instance;
            bool running = gm != null && !gm.IsWaitingForNetworkStart && !Networking.NetworkGameState.IsGameOver;
            if (!running)
            {
                Calm(Time.unscaledDeltaTime, true);
                _wasDay = false;
                return;
            }
            if (!EnsureBuilt()) return;

            float dt = Time.unscaledDeltaTime;
            bool day = gm.CurrentPhase == GameManager.GamePhase.Day;

            // 새 낮이면 경고 기록을 지운다
            if (gm.CurrentCycle != _cycle) { _cycle = gm.CurrentCycle; _warned = _warned2 = false; _lastCount = -1; }

            // 밤이 막 시작됐다
            if (_wasDay && !day) OnNightfall();
            _wasDay = day;

            if (!day)
            {
                Calm(dt, false);
                return;
            }

            float t = gm.DayTimeRemaining;
            if (t > WarnAt)
            {
                Calm(dt, false);
                return;
            }

            // ---- 해질녘 (남은 60초 ~ 0)
            float k = Mathf.Clamp01(1f - t / WarnAt);   // 0 → 1 로 조여 온다

            if (!_warned)
            {
                _warned = true;
                LastTruckHud.ShowRadio("[무전] …치직… 해가 넘어간다. 1분 뒤면 놈들이 몰려온다. 트럭 곁으로 돌아와 무기를 챙겨라.");
                Audio.Sfx.Play("bell", 0.9f, 0.55f, 0.5f);
            }
            if (!_warned2 && t <= SecondWarnAt)
            {
                _warned2 = true;
                LastTruckHud.ShowRadio("[무전] 20초! …놈들 소리가 가까워진다. 트럭을 등지고 버텨라!");
            }

            // 소리: 낮 음악은 줄이고 웅웅거림은 키운다
            Audio.BgmDirector.Duck = Mathf.Lerp(0.85f, 0.3f, k);
            PlayDrone(Mathf.Lerp(0.05f, 0.5f, k * k), 0.9f + 0.25f * k);

            // 멀리서 좀비 울음 (처음엔 띄엄띄엄, 끝으로 갈수록 잦게)
            if (Time.unscaledTime >= _nextGrowl)
            {
                _nextGrowl = Time.unscaledTime + Mathf.Lerp(9f, 2.5f, k) * Random.Range(0.75f, 1.25f);
                DistantGrowl(k);
            }

            // 심장 소리 (20초부터, 점점 빠르게)
            if (t <= SecondWarnAt && Time.unscaledTime >= _nextHeart)
            {
                _nextHeart = Time.unscaledTime + Mathf.Lerp(1.1f, 0.55f, Mathf.InverseLerp(SecondWarnAt, 0f, t));
                PlayOne(_heartClip, 0.55f + 0.35f * k, 1f);
            }

            // 화면: 위 경고 / 가장자리 어둡게(마지막 10초는 붉게) / 마지막 10초 카운트다운
            _warn.style.display = DisplayStyle.Flex;
            int sec = Mathf.CeilToInt(t);
            _warnLabel.text = "해가 지고 있어요  " + (sec / 60) + ":" + (sec % 60).ToString("00");
            float pulse = 0.65f + 0.35f * Mathf.Abs(Mathf.Sin(Time.unscaledTime * Mathf.Lerp(2f, 6f, k)));
            _warn.style.opacity = pulse;
            _warnLabel.style.color = Color.Lerp(Gold, Danger, k);

            bool final = t <= CountdownFrom;
            SetVignette(Mathf.Lerp(0.15f, 0.7f, k), final ? Mathf.InverseLerp(CountdownFrom, 0f, t) : 0f, dt);

            if (final)
            {
                int n = Mathf.Max(1, Mathf.CeilToInt(t));
                if (n != _lastCount)
                {
                    _lastCount = n;
                    _countPop = 1f;
                    _countLabel.text = n.ToString();
                    Audio.Sfx.Play("ui_click", 0.9f, 0.55f + (10 - n) * 0.03f, 0.05f);
                    if (n <= 3) Combat.CameraShake.Shake(0.12f);
                }
                _countBox.style.display = DisplayStyle.Flex;
                _countPop = Mathf.MoveTowards(_countPop, 0f, dt * 2.2f);
                float s = 1f + 0.45f * _countPop * _countPop;
                _countLabel.style.scale = new Scale(new Vector2(s, s));
                _countLabel.style.color = Color.Lerp(Gold, Danger, Mathf.InverseLerp(CountdownFrom, 1f, n));
                _countBox.style.opacity = 0.35f + 0.65f * Mathf.Clamp01(_countPop * 1.6f + 0.4f);
            }
            else _countBox.style.display = DisplayStyle.None;
        }

        /// <summary>해질녘이 아닐 때: 경고/카운트다운을 끄고 소리를 정리한다.</summary>
        private void Calm(float dt, bool hard)
        {
            Audio.BgmDirector.Duck = 1f;
            if (_drone != null)
            {
                _drone.volume = hard ? 0f : Mathf.MoveTowards(_drone.volume, 0f, dt * 0.25f);   // 밤이 되면 4초 정도에 걸쳐 사라진다
                if (_drone.volume <= 0.001f && _drone.isPlaying) _drone.Stop();
            }
            if (!_built) return;
            _warn.style.display = DisplayStyle.None;
            _countBox.style.display = DisplayStyle.None;
            _flash = Mathf.MoveTowards(_flash, 0f, dt * 1.2f);
            SetVignette(0f, _flash, dt);
        }

        /// <summary>밤 시작: 사이렌 + 흔들림 + 붉은 번쩍임.</summary>
        private void OnNightfall()
        {
            PlayOne(_sirenClip, 0.55f, 1f);
            Combat.CameraShake.Shake(0.55f);
            _flash = 1f;
            _countBox.style.display = DisplayStyle.None;
        }

        // ---------------------------------------------------------------- 소리

        private void PlayDrone(float volume, float pitch)
        {
            if (_drone == null) return;
            if (!_drone.isPlaying) { _drone.volume = 0f; _drone.Play(); }
            _drone.volume = Mathf.MoveTowards(_drone.volume, volume * Audio.Sfx.Volume, Time.unscaledDeltaTime * 0.3f);
            _drone.pitch = pitch;
        }

        private void PlayOne(AudioClip clip, float volume, float pitch)
        {
            if (clip == null || _oneShot == null) return;
            _oneShot.pitch = pitch;
            _oneShot.PlayOneShot(clip, volume * Audio.Sfx.Volume);
        }

        /// <summary>내 캐릭터 주변 14~22m 아무 쪽에서 좀비가 운다 (아직 안 보이는 놈들이 다가오는 느낌).</summary>
        private static void DistantGrowl(float k)
        {
            Networking.NetworkPlayer me = Networking.NetworkPlayer.Local;
            if (me == null) return;
            Vector2 d = Random.insideUnitCircle.normalized * Random.Range(14f, 22f);
            Vector3 pos = me.transform.position + new Vector3(d.x, 1f, d.y);
            Audio.Sfx.PlayAt("zombie", pos, Mathf.Lerp(0.45f, 0.85f, k), Random.Range(0.75f, 0.95f), 0.5f);
        }

        // ---------------------------------------------------------------- 만들기

        private bool EnsureBuilt()
        {
            if (_built) return true;
            PanelSettings settings = Resources.Load<PanelSettings>(SettingsPath);
            if (settings == null) return false;

            // 소리 (코드로 만든 소리라 파일이 필요 없다)
            _droneClip = MakeDrone();
            _heartClip = MakeHeartbeat();
            _sirenClip = MakeSiren();
            _drone = gameObject.AddComponent<AudioSource>();
            _drone.clip = _droneClip; _drone.loop = true; _drone.playOnAwake = false; _drone.spatialBlend = 0f; _drone.volume = 0f;
            _oneShot = gameObject.AddComponent<AudioSource>();
            _oneShot.playOnAwake = false; _oneShot.spatialBlend = 0f;

            var doc = gameObject.AddComponent<UIDocument>();
            doc.panelSettings = settings;
            doc.sortingOrder = 3;
            _root = doc.rootVisualElement;
            _root.pickingMode = PickingMode.Ignore;
            _root.style.position = Position.Absolute;
            _root.style.left = 0; _root.style.right = 0; _root.style.top = 0; _root.style.bottom = 0;
            StyleFontDefinition? font = LastTruckHud.SharedFont;

            // 화면 가장자리 어둠 (가운데는 맑게)
            _vignette = new VisualElement { pickingMode = PickingMode.Ignore };
            _vignette.style.position = Position.Absolute;
            _vignette.style.left = 0; _vignette.style.right = 0; _vignette.style.top = 0; _vignette.style.bottom = 0;
            _vignette.style.backgroundImage = new StyleBackground(MakeVignette());
            _vignette.style.unityBackgroundScaleMode = ScaleMode.StretchToFill;
            _vignette.style.opacity = 0f;
            _root.Add(_vignette);

            // 위쪽 경고 (트럭 체력 막대/경보 띠 자리보다 아래)
            _warn = new VisualElement { pickingMode = PickingMode.Ignore };
            _warn.style.position = Position.Absolute;
            _warn.style.top = 262;
            _warn.style.left = 0; _warn.style.right = 0;
            _warn.style.alignItems = Align.Center;
            _warn.style.display = DisplayStyle.None;
            _warnLabel = MakeLabel("", 28, Gold, font);
            // 어두운 띠를 깔아서 밝은 땅/하늘 위에서도 읽히게
            _warnLabel.style.backgroundColor = new Color(0.04f, 0.04f, 0.08f, 0.78f);
            _warnLabel.style.paddingLeft = 22; _warnLabel.style.paddingRight = 22;
            _warnLabel.style.paddingTop = 6; _warnLabel.style.paddingBottom = 6;
            _warnLabel.style.borderTopLeftRadius = 20; _warnLabel.style.borderTopRightRadius = 20;
            _warnLabel.style.borderBottomLeftRadius = 20; _warnLabel.style.borderBottomRightRadius = 20;
            _warn.Add(_warnLabel);
            _root.Add(_warn);

            // 가운데 큰 카운트다운
            _countBox = new VisualElement { pickingMode = PickingMode.Ignore };
            _countBox.style.position = Position.Absolute;
            // 캐릭터(화면 가운데)를 가리지 않게 캐릭터 발밑 아래쪽에
            _countBox.style.left = 0; _countBox.style.right = 0; _countBox.style.top = new Length(56f, LengthUnit.Percent);
            _countBox.style.alignItems = Align.Center;
            _countBox.style.display = DisplayStyle.None;
            _countLabel = MakeLabel("", 150, Gold, font);
            _countLabel.style.unityTextOutlineWidth = 3f;
            _countBox.Add(_countLabel);
            var sub = MakeLabel("밤이 옵니다", 28, new Color(1f, 0.92f, 0.85f), font);
            sub.style.marginTop = -18;
            _countBox.Add(sub);
            _root.Add(_countBox);

            _built = true;
            return true;
        }

        private static Label MakeLabel(string text, int size, Color color, StyleFontDefinition? font)
        {
            var l = new Label(text) { pickingMode = PickingMode.Ignore };
            l.style.fontSize = size;
            l.style.color = color;
            l.style.unityFontStyleAndWeight = FontStyle.Bold;
            l.style.unityTextAlign = TextAnchor.MiddleCenter;
            l.style.unityTextOutlineWidth = 1.6f;
            l.style.unityTextOutlineColor = new Color(0.04f, 0.03f, 0.06f, 0.95f);
            if (font.HasValue) l.style.unityFontDefinition = font.Value;
            return l;
        }

        /// <summary>가장자리 어둠: dark(0~1) 만큼 어둡게, red(0~1) 만큼 붉게.</summary>
        private void SetVignette(float dark, float red, float dt)
        {
            if (!_built) return;
            float target = Mathf.Max(dark, red * 0.9f);
            _vigShown = Mathf.MoveTowards(_vigShown, target, dt * 0.8f);
            _vignette.style.opacity = _vigShown;
            _vignette.style.unityBackgroundImageTintColor = Color.Lerp(new Color(0.06f, 0.07f, 0.14f), new Color(0.55f, 0.04f, 0.04f), Mathf.Clamp01(red));
        }

        private static Texture2D MakeVignette()
        {
            const int n = 128;
            var t = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave };
            var px = new Color[n * n];
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float dx = (x + 0.5f) / n * 2f - 1f, dy = (y + 0.5f) / n * 2f - 1f;
                float r = Mathf.Sqrt(dx * dx + dy * dy);
                float a = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.55f, 1.35f, r));
                px[y * n + x] = new Color(1f, 1f, 1f, a);   // 색은 틴트로 (어둠 / 붉음)
            }
            t.SetPixels(px); t.Apply();
            return t;
        }

        // ---- 코드로 만든 소리

        private const int Rate = 44100;

        /// <summary>낮게 웅웅거리는 소리 (4초 반복): 55Hz + 82.5Hz(5도) + 아주 낮은 울렁임 + 거친 잡음.</summary>
        private static AudioClip MakeDrone()
        {
            int len = Rate * 4;
            var data = new float[len];
            float noise = 0f;
            var rng = new System.Random(7);
            for (int i = 0; i < len; i++)
            {
                float t = (float)i / Rate;
                float lfo = 0.6f + 0.4f * Mathf.Sin(2f * Mathf.PI * 0.5f * t);
                noise = noise * 0.995f + ((float)rng.NextDouble() * 2f - 1f) * 0.03f;   // 아주 낮은 잡음 (우르릉)
                float s = Mathf.Sin(2f * Mathf.PI * 55f * t) * 0.55f + Mathf.Sin(2f * Mathf.PI * 82.5f * t) * 0.3f
                        + Mathf.Sin(2f * Mathf.PI * 110f * t) * 0.08f;
                data[i] = (s * lfo + noise * 1.6f) * 0.5f;
            }
            // 반복 이음매를 부드럽게
            int fade = Rate / 20;
            for (int i = 0; i < fade; i++)
            {
                float w = (float)i / fade;
                data[i] *= w; data[len - 1 - i] *= w;
            }
            var clip = AudioClip.Create("NightfallDrone", len, 1, Rate, false);
            clip.SetData(data, 0);
            return clip;
        }

        /// <summary>심장 소리 (쿵-쿵): 낮은 음이 빠르게 사라지는 두 번.</summary>
        private static AudioClip MakeHeartbeat()
        {
            int len = (int)(Rate * 0.55f);
            var data = new float[len];
            void Thump(float start, float amp, float freq)
            {
                int s0 = (int)(start * Rate);
                for (int i = s0; i < len; i++)
                {
                    float t = (float)(i - s0) / Rate;
                    float env = Mathf.Exp(-t * 18f) * Mathf.Clamp01(t * 400f);
                    data[i] += Mathf.Sin(2f * Mathf.PI * freq * t * (1f - t * 0.8f)) * env * amp;
                }
            }
            Thump(0f, 0.9f, 58f);
            Thump(0.2f, 0.65f, 52f);
            var clip = AudioClip.Create("NightfallHeart", len, 1, Rate, false);
            clip.SetData(data, 0);
            return clip;
        }

        /// <summary>밤 시작 사이렌: 낮은 음에서 올라갔다 내려오기를 두 번 (약 3.4초).</summary>
        private static AudioClip MakeSiren()
        {
            int len = (int)(Rate * 3.4f);
            var data = new float[len];
            float phase = 0f;
            for (int i = 0; i < len; i++)
            {
                float t = (float)i / Rate;
                float sweep = 0.5f - 0.5f * Mathf.Cos(2f * Mathf.PI * t / 1.7f);   // 0→1→0, 1.7초 주기
                float freq = Mathf.Lerp(330f, 620f, sweep);
                phase += 2f * Mathf.PI * freq / Rate;
                // 사인 + 약한 배음 (부드러운 사이렌)
                float s = Mathf.Sin(phase) * 0.7f + Mathf.Sin(phase * 2f) * 0.18f + Mathf.Sin(phase * 3f) * 0.07f;
                float env = Mathf.Clamp01(t * 6f) * Mathf.Clamp01((3.4f - t) * 2.5f);
                data[i] = s * env * 0.6f;
            }
            var clip = AudioClip.Create("NightfallSiren", len, 1, Rate, false);
            clip.SetData(data, 0);
            return clip;
        }
    }
}
