using UnityEngine;
using UnityEngine.UIElements;

namespace LastTruck
{
    /// <summary>
    /// 트럭 내구도를 보스 체력처럼 화면 위 가운데에 크게 보여 준다 ("트럭을 지킨다"는 수비 느낌).
    ///  - 밤에는 항상, 낮에는 트럭이 맞은 뒤 몇 초 동안(또는 많이 부서졌을 때) 보인다.
    ///  - 맞으면: 막대가 흔들리고, 줄어든 만큼 붉은 자국이 잠깐 남았다가 따라 줄어들고, "트럭이 공격받고 있어요!"가 깜빡인다.
    ///    트럭 몸체도 빨갛게 번쩍인다 (어디서 맞는지 월드에서도 보이게).
    ///  - 내구도는 모든 화면이 같은 값(호스트가 동기화)을 쓰므로 각자 화면에서 그리기만 한다.
    /// </summary>
    public class TruckBossBar : MonoBehaviour
    {
        private const string SettingsPath = "UI/LastTruckHudPanelSettings";
        private const float Width = 640f;
        private const float BarHeight = 22f;
        private const float Top = 134f;           // 위쪽 가운데: 시계와 내 체력 막대 바로 아래
        private const float DayShowSeconds = 6f;  // 낮에 맞은 뒤 보여 주는 시간
        private const float AttackLabelSeconds = 2.5f;

        private static readonly Color Gold = new Color(0.98f, 0.82f, 0.46f);
        private static readonly Color Track = new Color(0.06f, 0.08f, 0.14f, 0.88f);
        private static readonly Color Trail = new Color(1f, 0.42f, 0.36f, 1f);
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

        private TruckInformation _truck;
        private Renderer[] _truckBody = new Renderer[0];
        private Color[] _truckBaseColors = new Color[0];
        private MaterialPropertyBlock _mpb;

        private VisualElement _root, _box, _border, _fill, _trail, _shine;
        private Label _title, _value, _attack;
        private bool _built;

        private float _shownRatio = -1f;    // 막대가 지금 보여 주는 값
        private float _trailRatio = -1f;    // 붉은 자국
        private float _trailHoldUntil;
        private float _lastDamageAt = -999f;
        private float _shake;
        private float _flash;               // 막대 흰 번쩍 (0~1)
        private float _bodyFlash;           // 트럭 몸체 빨간 번쩍 (0~1)
        private float _alpha;
        private float _lastValue = -1f;

        private static TruckBossBar s_Instance;

        /// <summary>트럭 체력 막대가 화면에 보이면 그 아래쪽 끝(패널 좌표 y), 안 보이면 0. 다른 위쪽 UI가 겹치지 않게 쓴다.</summary>
        public static float VisibleBottom =>
            s_Instance != null && s_Instance._built && s_Instance._alpha > 0.02f
                ? Top + Mathf.Max(56f, float.IsNaN(s_Instance._box.layout.height) ? 0f : s_Instance._box.layout.height)
                : 0f;

        private void Awake() { s_Instance = this; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            var go = new GameObject("TruckBossBar");
            DontDestroyOnLoad(go);
            go.AddComponent<TruckBossBar>();
        }

        // ---------------------------------------------------------------- 만들기

        private bool EnsureBuilt()
        {
            if (_built) return true;
            PanelSettings settings = Resources.Load<PanelSettings>(SettingsPath);
            if (settings == null) return false;

            var doc = gameObject.AddComponent<UIDocument>();
            doc.panelSettings = settings;
            doc.sortingOrder = 5;
            _root = doc.rootVisualElement;
            _root.pickingMode = PickingMode.Ignore;
            _root.style.position = Position.Absolute;
            _root.style.left = 0; _root.style.right = 0; _root.style.top = 0; _root.style.bottom = 0;

            StyleFontDefinition? font = LastTruckHud.SharedFont;

            _box = new VisualElement { pickingMode = PickingMode.Ignore };
            _box.style.position = Position.Absolute;
            _box.style.top = Top;
            _box.style.left = new Length(50f, LengthUnit.Percent);
            _box.style.marginLeft = -Width * 0.5f;
            _box.style.width = Width;
            _box.style.opacity = 0f;
            _root.Add(_box);

            // 제목 줄: [트럭 아이콘] 트럭           공격받고 있어요!    75 / 100
            var head = new VisualElement { pickingMode = PickingMode.Ignore };
            head.style.flexDirection = FlexDirection.Row;
            head.style.alignItems = Align.FlexEnd;
            head.style.marginBottom = 4;
            _box.Add(head);

            Sprite truckIcon = UiIcons.Get("truck");
            if (truckIcon != null)
            {
                var icon = new VisualElement { pickingMode = PickingMode.Ignore };
                icon.style.width = 30; icon.style.height = 30; icon.style.marginRight = 8;
                icon.style.backgroundImage = new StyleBackground(truckIcon);
                icon.style.unityBackgroundImageTintColor = Gold;
                head.Add(icon);
            }
            _title = MakeLabel("트럭", 24, Gold, font);
            head.Add(_title);
            var grow = new VisualElement { pickingMode = PickingMode.Ignore };
            grow.style.flexGrow = 1;
            head.Add(grow);
            // 맞는 동안 깜빡이는 경고 (제목 줄 오른쪽, 막대 아래는 TruckAlarm 알림 띠 자리라 비워 둔다)
            _attack = MakeLabel("공격받는 중!", 19, new Color(1f, 0.45f, 0.38f), font);
            _attack.style.marginRight = 16;
            _attack.style.opacity = 0f;
            head.Add(_attack);
            _value = MakeLabel("", 20, new Color(1f, 0.96f, 0.88f), font);
            head.Add(_value);

            // 막대: 금빛 테두리 + 어두운 바탕 + (붉은 자국 / 채움 / 윗면 광택) + 25% 눈금
            _border = new VisualElement { pickingMode = PickingMode.Ignore };
            _border.style.height = BarHeight + 6;
            _border.style.paddingLeft = 3; _border.style.paddingRight = 3; _border.style.paddingTop = 3; _border.style.paddingBottom = 3;
            SetRadius(_border, 7);
            _border.style.backgroundColor = Gold;
            _box.Add(_border);

            var track = new VisualElement { pickingMode = PickingMode.Ignore };
            track.style.flexGrow = 1;
            track.style.backgroundColor = Track;
            track.style.overflow = Overflow.Hidden;
            SetRadius(track, 4);
            _border.Add(track);

            _trail = Abs(track); _trail.style.backgroundColor = Trail;
            _fill = Abs(track);
            _shine = Abs(track); _shine.style.height = new Length(45f, LengthUnit.Percent); _shine.style.width = new Length(100f, LengthUnit.Percent);
            _shine.style.backgroundColor = new Color(1f, 1f, 1f, 0.16f);
            for (int i = 1; i <= 3; i++)
            {
                var tick = Abs(track);
                tick.style.left = new Length(25f * i, LengthUnit.Percent);
                tick.style.width = 2; tick.style.marginLeft = -1;
                tick.style.backgroundColor = new Color(0f, 0f, 0f, 0.35f);
            }

            _built = true;
            return true;
        }

        private static VisualElement Abs(VisualElement parent)
        {
            var e = new VisualElement { pickingMode = PickingMode.Ignore };
            e.style.position = Position.Absolute;
            e.style.left = 0; e.style.top = 0; e.style.bottom = 0;
            parent.Add(e);
            return e;
        }

        private static Label MakeLabel(string text, int size, Color color, StyleFontDefinition? font)
        {
            var l = new Label(text) { pickingMode = PickingMode.Ignore };
            l.style.fontSize = size;
            l.style.color = color;
            l.style.unityFontStyleAndWeight = FontStyle.Bold;
            l.style.unityTextOutlineWidth = 1.2f;
            l.style.unityTextOutlineColor = new Color(0.03f, 0.04f, 0.08f, 0.95f);
            l.style.marginBottom = 0; l.style.paddingBottom = 0;
            if (font.HasValue) l.style.unityFontDefinition = font.Value;
            return l;
        }

        private static void SetRadius(VisualElement e, float r)
        {
            e.style.borderTopLeftRadius = r; e.style.borderTopRightRadius = r;
            e.style.borderBottomLeftRadius = r; e.style.borderBottomRightRadius = r;
        }

        // ---------------------------------------------------------------- 매 프레임

        private void Update()
        {
            GameManager gm = GameManager.Instance;
            if (_truck == null)
            {
                _truck = FindFirstObjectByType<TruckInformation>();
                if (_truck != null) CacheTruckBody();
                _lastValue = -1f;
            }

            bool inGame = gm != null && !gm.IsWaitingForNetworkStart && _truck != null;
            if (!inGame)
            {
                if (_built && _box != null) { _alpha = 0f; _box.style.opacity = 0f; }
                return;
            }
            if (!EnsureBuilt()) return;

            float dt = Time.unscaledDeltaTime;
            float now = Time.unscaledTime;
            float max = Mathf.Max(1f, _truck.MaxDurability);
            float cur = Mathf.Clamp(_truck.CurrentDurability, 0f, max);
            float ratio = cur / max;

            // 맞았는가 (내구도가 줄었다)
            if (_lastValue >= 0f && cur < _lastValue - 0.01f) OnDamaged((_lastValue - cur) / max);
            _lastValue = cur;

            if (_shownRatio < 0f) { _shownRatio = ratio; _trailRatio = ratio; }
            // 채움은 빠르게 따라가고, 붉은 자국은 잠깐 버틴 뒤 천천히 따라온다 (줄어든 양이 눈에 보이게)
            _shownRatio = Mathf.MoveTowards(_shownRatio, ratio, dt * 1.5f);
            if (ratio > _trailRatio || now >= _trailHoldUntil) _trailRatio = Mathf.MoveTowards(_trailRatio, Mathf.Max(ratio, _shownRatio), dt * 0.35f);
            if (_trailRatio < _shownRatio) _trailRatio = _shownRatio;

            // 보일지: 밤 / 낮에 막 맞았을 때 / 많이 부서졌을 때 / 부서짐
            bool show = GameManager.IsNight || now - _lastDamageAt < DayShowSeconds || ratio < 0.35f || _truck.IsBroken;
            _alpha = Mathf.MoveTowards(_alpha, show ? 1f : 0f, dt * 3f);
            _box.style.opacity = _alpha;

            // 막대
            _fill.style.width = new Length(_shownRatio * 100f, LengthUnit.Percent);
            _trail.style.width = new Length(_trailRatio * 100f, LengthUnit.Percent);
            Color c = ratio > 0.5f
                ? Color.Lerp(new Color(0.96f, 0.78f, 0.24f), new Color(0.40f, 0.84f, 0.38f), (ratio - 0.5f) * 2f)
                : Color.Lerp(new Color(0.93f, 0.25f, 0.22f), new Color(0.96f, 0.78f, 0.24f), ratio * 2f);
            _flash = Mathf.MoveTowards(_flash, 0f, dt * 6f);
            _fill.style.backgroundColor = Color.Lerp(c, Color.white, _flash * 0.85f);
            // 25% 아래: 막대가 숨쉬듯 깜빡인다
            _fill.style.opacity = ratio < 0.25f ? 0.7f + 0.3f * Mathf.Abs(Mathf.Sin(now * 5f)) : 1f;
            _border.style.backgroundColor = Color.Lerp(Gold, new Color(1f, 0.3f, 0.25f), Mathf.Clamp01(_flash * 1.4f));
            _value.text = Mathf.CeilToInt(cur) + " / " + Mathf.CeilToInt(max);

            // 흔들림
            _shake = Mathf.MoveTowards(_shake, 0f, dt * 3.5f);
            float sx = _shake > 0f ? (Mathf.PerlinNoise(now * 40f, 0.3f) - 0.5f) * 22f * _shake : 0f;
            float sy = _shake > 0f ? (Mathf.PerlinNoise(0.7f, now * 40f) - 0.5f) * 10f * _shake : 0f;
            _box.style.translate = new Translate(sx, sy);

            // "공격받고 있어요!" 깜빡임
            bool attacked = now - _lastDamageAt < AttackLabelSeconds && !_truck.IsBroken;
            _attack.style.opacity = attacked ? 0.55f + 0.45f * Mathf.Abs(Mathf.Sin(now * 7f)) : 0f;
            _title.text = _truck.IsBroken ? "트럭 (고장)" : "트럭";

            UpdateTruckBodyFlash(dt);
        }

        private void OnDamaged(float fraction)
        {
            float now = Time.unscaledTime;
            _lastDamageAt = now;
            _trailHoldUntil = now + 0.45f;
            float k = Mathf.Clamp01(0.45f + fraction * 12f);   // 크게 맞을수록 세게
            _shake = Mathf.Max(_shake, k);
            _flash = Mathf.Max(_flash, k);
            _bodyFlash = Mathf.Max(_bodyFlash, 0.6f + 0.4f * k);
        }

        // ---------------------------------------------------------------- 트럭 몸체 빨간 번쩍

        private void CacheTruckBody()
        {
            var list = new System.Collections.Generic.List<Renderer>();
            var colors = new System.Collections.Generic.List<Color>();
            foreach (Renderer r in _truck.GetComponentsInChildren<Renderer>(true))
            {
                if (r is ParticleSystemRenderer || r is LineRenderer || r is TrailRenderer) continue;
                Material m = r.sharedMaterial;
                if (m == null || !m.HasProperty(BaseColorId) || m.name.Contains("Glass") || m.name.Contains("Mirror")) continue;
                list.Add(r);
                colors.Add(m.GetColor(BaseColorId));
            }
            _truckBody = list.ToArray();
            _truckBaseColors = colors.ToArray();
            _mpb = new MaterialPropertyBlock();
        }

        private void UpdateTruckBodyFlash(float dt)
        {
            if (_bodyFlash <= 0f || _truckBody.Length == 0) return;
            _bodyFlash = Mathf.MoveTowards(_bodyFlash, 0f, dt * 4f);
            for (int i = 0; i < _truckBody.Length; i++)
            {
                Renderer r = _truckBody[i];
                if (r == null) continue;
                r.GetPropertyBlock(_mpb);
                if (_bodyFlash <= 0f) _mpb.SetColor(BaseColorId, _truckBaseColors[i]);
                else _mpb.SetColor(BaseColorId, Color.Lerp(_truckBaseColors[i], new Color(1f, 0.32f, 0.26f, 1f), _bodyFlash * 0.75f));
                r.SetPropertyBlock(_mpb);
            }
        }
    }
}
