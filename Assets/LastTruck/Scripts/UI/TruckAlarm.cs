using UnityEngine;
using UnityEngine.UIElements;

namespace LastTruck
{
    /// <summary>
    /// 트럭 경보: 트럭이 공격받거나 내구도가 위험해지면 플레이어에게 알린다 (모르는 사이에 트럭이 부서져 게임 오버되는 일을 막는다).
    ///
    ///  - 공격 시작 (10초 넘게 조용하다가 맞기 시작): 경보음 + 화면 위 붉은 알림 띠 "트럭이 공격받고 있어요!" (트럭까지 거리 / 내구도).
    ///    트럭이 바로 곁에서 보이고 있으면 띠와 소리는 생략한다 (이미 보고 있으니까).
    ///  - 내구도 50% / 25% / 10%를 처음 넘어설 때: 더 급한 경보음 + 알림 띠 + 화면 가장자리가 붉게 번쩍인다. 수리해서 다시 올라가면 다시 알린다.
    ///  - 공격받는 동안: 트럭이 화면 밖이면 화면 가장자리에 트럭 쪽을 가리키는 붉은 화살표(트럭 아이콘 + 거리),
    ///    화면 안이면 트럭 위에 깜빡이는 "!" 표시.
    ///  - 25% 아래에서 계속 맞으면 5초마다 짧은 경보음을 다시 울린다.
    /// 트럭 내구도 변화(TruckInformation.OnDurabilityChanged)만 보고 판단하므로, 멀티플레이에서는 모든 사람에게 똑같이 울린다.
    /// 경보음은 파일 없이 코드로 만든 두 음 경보(삐-뽀)다.
    /// </summary>
    public class TruckAlarm : MonoBehaviour
    {
        #region 상수

        private const string OverlaySettingsPath = "UI/LastTruckOverlayPanelSettings";
        private const float AttackQuietSeconds = 10f;   // 이만큼 조용하다가 맞으면 "공격 시작"
        private const float UnderAttackSeconds = 6f;    // 마지막으로 맞은 뒤 이만큼은 "공격받는 중"
        private const float NearDistance = 15f;

        private static readonly float[] Thresholds = { 0.5f, 0.25f, 0.1f };

        private static readonly Color Red = new Color(0.93f, 0.26f, 0.22f, 1f);
        private static readonly Color DeepRed = new Color(0.32f, 0.04f, 0.04f, 0.88f);
        private static readonly Color Cream = new Color(0.98f, 0.94f, 0.86f, 1f);
        private static readonly Color Sub = new Color(1f, 0.82f, 0.76f, 1f);

        #endregion

        #region 생성

        private static TruckAlarm _instance;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Boot()
        {
            if (_instance != null) return;
            var go = new GameObject("TruckAlarm");
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<TruckAlarm>();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => _instance = null;

        /// <summary>"트럭이 공격받는 중" 배너가 보이면 그 아래쪽 끝(패널 좌표 y), 안 보이면 0.</summary>
        public static float VisibleBottom =>
            _instance != null && _instance._banner != null && _instance._bannerShown > 0.02f
                ? 204f + Mathf.Max(50f, float.IsNaN(_instance._banner.layout.height) ? 0f : _instance._banner.layout.height)
                : 0f;

        #endregion

        #region 상태

        private TruckInformation _truck;
        private float _lastValue = -1f;
        private float _lastHitTime = -999f;
        private readonly bool[] _announced = new bool[3];
        private float _nextRepeatBeep;

        private bool _built;
        private VisualElement _root;
        private VisualElement _banner;
        private Label _bannerTitle;
        private Label _bannerSub;
        private float _bannerUntil;
        private float _bannerShown;   // 0~1 (나타남 정도)
        private int _bannerLevel;
        private EdgeGlow _edge;
        private float _edgeFlash;
        private VisualElement _arrow;
        private VisualElement _arrowPointer;
        private Label _arrowDistance;
        private Label _marker;
        private StyleFontDefinition _font;

        private AudioSource _audio;
        private AudioClip _beep;
        private AudioClip _beepUrgent;

        #endregion

        #region 매 프레임

        private void Update()
        {
            if (GameManager.Instance == null) { Unhook(); HideAll(); return; }
            if (_truck == null) Hook(FindFirstObjectByType<TruckInformation>());
            if (_truck == null) { HideAll(); return; }
            if (!_built) Build();
            if (!_built) return;

            float now = Time.unscaledTime;
            bool over = _truck.IsBroken || LastTruck.Networking.NetworkGameState.IsGameOver;
            bool underAttack = !over && now - _lastHitTime < UnderAttackSeconds;
            float frac = _truck.MaxDurability > 0f ? _truck.CurrentDurability / _truck.MaxDurability : 1f;

            // 위험할 때 계속 맞으면 짧게 다시 울린다
            if (underAttack && frac < 0.25f && now >= _nextRepeatBeep)
            {
                _nextRepeatBeep = now + 5f;
                PlayBeep(_beep, 0.55f);
            }

            TickBanner(now, over, frac);
            TickEdge(underAttack, frac);
            TickIndicator(underAttack, now);
        }

        private void Hook(TruckInformation truck)
        {
            if (truck == null) return;
            _truck = truck;
            _lastValue = truck.CurrentDurability;
            _lastHitTime = -999f;
            for (int i = 0; i < _announced.Length; i++) _announced[i] = false;
            truck.OnDurabilityChanged += OnDurabilityChanged;
        }

        private void Unhook()
        {
            if (_truck != null) _truck.OnDurabilityChanged -= OnDurabilityChanged;
            _truck = null;
            _lastValue = -1f;
        }

        private void OnDestroy() => Unhook();

        #endregion

        #region 피해 감지

        private void OnDurabilityChanged(float current, float max)
        {
            if (_lastValue < 0f) { _lastValue = current; return; }
            float drop = _lastValue - current;
            _lastValue = current;
            float frac = max > 0f ? current / max : 1f;

            if (drop <= 0.001f)
            {
                // 수리했다: 다시 그 선 아래로 떨어지면 또 알리도록 (조금 여유를 두고) 되돌린다
                for (int i = 0; i < Thresholds.Length; i++)
                    if (frac > Thresholds[i] + 0.05f) _announced[i] = false;
                return;
            }
            if (current <= 0f || _truck == null || _truck.IsBroken) return;
            if (!_built) Build();
            if (!_built) return;

            float now = Time.unscaledTime;
            bool newAttack = now - _lastHitTime > AttackQuietSeconds;
            _lastHitTime = now;

            int level = 0;
            for (int i = 0; i < Thresholds.Length; i++)
            {
                if (!_announced[i] && frac <= Thresholds[i]) { _announced[i] = true; level = i + 1; }
            }

            if (level > 0)
            {
                Alert(level);
            }
            else if (newAttack)
            {
                // 이미 위험한 상태에서 다시 맞기 시작하면 "공격받고 있어요" 대신 위험 문구로
                int danger = frac <= Thresholds[2] ? 3 : frac <= Thresholds[1] ? 2 : 0;
                if (danger > 0) Alert(danger);
                else if (TruckClearlyVisible()) _edgeFlash = Mathf.Max(_edgeFlash, 0.35f);   // 곁에서 보고 있으면 살짝만
                else Alert(0);
            }
        }

        /// <summary>트럭이 가까이 있고 화면 안에 보이는가.</summary>
        private bool TruckClearlyVisible()
        {
            GameObject player = CraftingSystem.GatherRules.Player;
            if (player == null || _truck == null) return false;
            if (Flat(player.transform.position - _truck.transform.position).magnitude > NearDistance) return false;
            Camera cam = Camera.main;
            if (cam == null) return false;
            Vector3 v = cam.WorldToViewportPoint(_truck.transform.position + Vector3.up);
            return v.z > 0f && v.x > 0.1f && v.x < 0.9f && v.y > 0.1f && v.y < 0.9f;
        }

        private void Alert(int level)
        {
            _bannerLevel = level;
            _bannerUntil = Time.unscaledTime + (level >= 2 ? 6f : 4.5f);
            switch (level)
            {
                case 0: _bannerTitle.text = "트럭이 공격받고 있어요!"; break;
                case 1: _bannerTitle.text = "트럭 내구도 50%"; break;
                case 2: _bannerTitle.text = "트럭이 위험해요! 내구도 25%"; break;
                default: _bannerTitle.text = "트럭이 곧 부서져요!"; break;
            }
            _banner.style.backgroundColor = level >= 2 ? new Color(0.45f, 0.05f, 0.04f, 0.92f) : DeepRed;
            _edgeFlash = Mathf.Max(_edgeFlash, 0.55f + 0.15f * level);
            _nextRepeatBeep = Time.unscaledTime + 5f;
            PlayBeep(level >= 2 ? _beepUrgent : _beep, level >= 2 ? 0.9f : 0.7f);
        }

        #endregion

        #region 알림 띠

        private void TickBanner(float now, bool over, float frac)
        {
            bool show = !over && now < _bannerUntil;
            _bannerShown = Mathf.MoveTowards(_bannerShown, show ? 1f : 0f, Time.unscaledDeltaTime * (show ? 6f : 3f));
            if (_bannerShown <= 0f) { _banner.style.display = DisplayStyle.None; return; }
            _banner.style.display = DisplayStyle.Flex;

            float ease = 1f - (1f - _bannerShown) * (1f - _bannerShown);
            // 위험할수록 빠르게 숨 쉬듯 밝아졌다 어두워진다
            float speed = _bannerLevel >= 2 ? 9f : 5f;
            float pulse = 0.5f + 0.5f * Mathf.Sin(now * speed);
            _banner.style.opacity = ease;
            _banner.style.translate = new Translate(new Length(-50f, LengthUnit.Percent), (1f - ease) * -18f);
            Color edge = Color.Lerp(new Color(Red.r, Red.g, Red.b, 0.55f), new Color(1f, 0.6f, 0.5f, 1f), pulse);
            _banner.style.borderLeftColor = _banner.style.borderRightColor = _banner.style.borderTopColor = _banner.style.borderBottomColor = edge;

            GameObject player = CraftingSystem.GatherRules.Player;
            int pct = Mathf.CeilToInt(frac * 100f);
            string where = "";
            if (player != null && _truck != null)
            {
                float d = Flat(player.transform.position - _truck.transform.position).magnitude;
                where = d > NearDistance ? "트럭까지 " + Mathf.RoundToInt(d) + "m · " : "";
            }
            _bannerSub.text = where + "내구도 " + pct + "% · 트럭으로 돌아가 지키세요";
        }

        #endregion

        #region 화면 가장자리 붉은 빛

        private void TickEdge(bool underAttack, float frac)
        {
            _edgeFlash = Mathf.MoveTowards(_edgeFlash, 0f, Time.unscaledDeltaTime * 0.9f);
            // 25% 아래에서 공격받는 동안은 약하게 계속 맥박 친다
            float sustain = underAttack && frac < 0.25f ? 0.32f + 0.18f * Mathf.Sin(Time.unscaledTime * 6f) : 0f;
            _edge.Set(Mathf.Min(1f, Mathf.Max(_edgeFlash, sustain)));   // 항상 켜 두고 세기만 바꾼다 (켜고 끌 때 한 프레임 비는 것 방지)
        }

        private class EdgeGlow : VisualElement
        {
            private float _alpha;
            public EdgeGlow() { generateVisualContent += Draw; }
            public void Set(float a)
            {
                if (Mathf.Abs(a - _alpha) < 0.002f) return;
                _alpha = a;
                MarkDirtyRepaint();
            }

            private void Draw(MeshGenerationContext mgc)
            {
                Rect r = contentRect;
                if (r.width < 1f || _alpha <= 0.01f) return;
                Painter2D p = mgc.painter2D;
                // 바깥쪽이 진하고 안쪽으로 옅어지는 테두리 여러 겹
                const int Steps = 10;
                const float Width = 90f;
                for (int i = 0; i < Steps; i++)
                {
                    float t = i / (float)Steps;
                    float inset = t * Width + Width / Steps * 0.5f;
                    p.strokeColor = new Color(0.85f, 0.08f, 0.05f, _alpha * 0.42f * (1f - t) * (1f - t));
                    p.lineWidth = Width / Steps + 1f;
                    p.BeginPath();
                    p.MoveTo(new Vector2(inset, inset));
                    p.LineTo(new Vector2(r.width - inset, inset));
                    p.LineTo(new Vector2(r.width - inset, r.height - inset));
                    p.LineTo(new Vector2(inset, r.height - inset));
                    p.ClosePath();
                    p.Stroke();
                }
            }
        }

        #endregion

        #region 트럭 방향 표시

        private void TickIndicator(bool underAttack, float now)
        {
            Camera cam = Camera.main;
            Vector2 size = _root.layout.size;
            if (!underAttack || cam == null || _truck == null || float.IsNaN(size.x) || size.x < 10f || TruckSeatedLocally())
            {
                _arrow.style.display = DisplayStyle.None;
                _marker.style.display = DisplayStyle.None;
                return;
            }

            float blink = 0.6f + 0.4f * Mathf.Sin(now * 8f);
            Vector3 top = _truck.transform.position + Vector3.up * 4.2f;
            Vector3 v = cam.WorldToViewportPoint(top);
            bool onScreen = v.z > 0f && v.x > 0.04f && v.x < 0.96f && v.y > 0.06f && v.y < 0.94f;

            if (onScreen)
            {
                _arrow.style.display = DisplayStyle.None;
                _marker.style.display = DisplayStyle.Flex;
                _marker.style.left = v.x * size.x - 22f;
                _marker.style.top = (1f - v.y) * size.y - 56f - 6f * Mathf.Abs(Mathf.Sin(now * 5f));
                _marker.style.opacity = blink;
                return;
            }

            _marker.style.display = DisplayStyle.None;
            _arrow.style.display = DisplayStyle.Flex;

            // 카메라 뒤에 있으면 뒤집어서 "뒤쪽"을 가리킨다
            Vector2 d = new Vector2(v.x - 0.5f, v.y - 0.5f);
            if (v.z < 0f) d = -d;
            if (d.sqrMagnitude < 0.0001f) d = new Vector2(0f, -1f);
            // 화면 가장자리 안쪽 사각형에 붙인다. 위(시계/알림 띠)와 아래(무전 자막/가방 칸)는 피해서 그 사이에만 둔다.
            Vector2 dd = new Vector2(d.x, -d.y);   // y 아래 방향
            float tx = Mathf.Abs(dd.x) > 0.0001f ? ((dd.x > 0f ? 0.88f : 0.07f) - 0.5f) / dd.x : float.MaxValue;
            float ty = Mathf.Abs(dd.y) > 0.0001f ? ((dd.y > 0f ? 0.76f : 0.22f) - 0.5f) / dd.y : float.MaxValue;
            Vector2 p = new Vector2(0.5f, 0.5f) + dd * Mathf.Min(tx, ty);
            float px = p.x * size.x, py = p.y * size.y;
            _arrow.style.left = px - 36f;
            _arrow.style.top = py - 36f;
            _arrow.style.opacity = 0.75f + 0.25f * blink;

            float angle = Mathf.Atan2(-d.y, d.x) * Mathf.Rad2Deg;   // UI는 y가 아래
            _arrowPointer.style.rotate = new Rotate(angle);

            GameObject player = CraftingSystem.GatherRules.Player;
            if (player != null) _arrowDistance.text = Mathf.RoundToInt(Flat(player.transform.position - _truck.transform.position).magnitude) + "m";
        }

        /// <summary>내가 트럭에 타고 있으면 방향 표시는 필요 없다.</summary>
        private static bool TruckSeatedLocally()
        {
            LastTruck.Networking.NetworkPlayer local = LastTruck.Networking.NetworkPlayer.Local;
            return local != null && local.Object != null && local.Object.IsValid && LastTruck.Networking.NetworkTruck.IsSeated(local.Object.InputAuthority);
        }

        private static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }

        #endregion

        #region 만들기

        private void Build()
        {
            PanelSettings settings = Resources.Load<PanelSettings>(OverlaySettingsPath);
            if (settings == null) return;
            StyleFontDefinition? shared = LastTruckHud.SharedFont;
            if (!shared.HasValue) return;   // HUD 글꼴이 준비된 뒤에 만든다
            _font = shared.Value;

            var docGo = new GameObject("UIDocument_TruckAlarm");
            docGo.transform.SetParent(transform, false);
            var doc = docGo.AddComponent<UIDocument>();
            doc.panelSettings = settings;
            doc.sortingOrder = 30;   // 같은 오버레이 패널: 설정 메뉴(50)/튜토리얼(80)보다 뒤

            _root = doc.rootVisualElement;
            _root.pickingMode = PickingMode.Ignore;

            _edge = new EdgeGlow { pickingMode = PickingMode.Ignore };
            Fill(_edge);
            _root.Add(_edge);

            BuildBanner();
            BuildArrow();

            _marker = MakeLabel("!", 40, Cream);
            _marker.style.position = Position.Absolute;
            _marker.style.width = 44; _marker.style.height = 44;
            _marker.style.unityTextAlign = TextAnchor.MiddleCenter;
            _marker.style.unityFontStyleAndWeight = FontStyle.Bold;
            _marker.style.backgroundColor = Red;
            Round(_marker, 22f, new Color(1f, 0.85f, 0.8f, 1f), 2f);
            _marker.style.display = DisplayStyle.None;
            _root.Add(_marker);

            _audio = gameObject.AddComponent<AudioSource>();
            _audio.playOnAwake = false;
            _audio.spatialBlend = 0f;
            _audio.ignoreListenerPause = false;
            _beep = MakeAlarmClip("truck_alarm", 2, 1f);
            _beepUrgent = MakeAlarmClip("truck_alarm_urgent", 3, 1.12f);

            _built = true;
        }

        private void BuildBanner()
        {
            _banner = new VisualElement { pickingMode = PickingMode.Ignore };
            _banner.style.position = Position.Absolute;
            _banner.style.top = 204;   // 위쪽 가운데 트럭 체력 막대(TruckBossBar, 134~196) 아래
            _banner.style.left = new Length(50f, LengthUnit.Percent);
            _banner.style.translate = new Translate(new Length(-50f, LengthUnit.Percent), 0);
            _banner.style.flexDirection = FlexDirection.Row;
            _banner.style.alignItems = Align.Center;
            _banner.style.paddingLeft = 18; _banner.style.paddingRight = 30;
            _banner.style.paddingTop = 10; _banner.style.paddingBottom = 10;
            _banner.style.backgroundColor = DeepRed;
            Round(_banner, 30f, Red, 2f);
            _banner.style.display = DisplayStyle.None;

            var iconBox = new VisualElement { pickingMode = PickingMode.Ignore };
            iconBox.style.width = 46; iconBox.style.height = 46;
            iconBox.style.alignItems = Align.Center; iconBox.style.justifyContent = Justify.Center;
            iconBox.style.backgroundColor = Red;
            Round(iconBox, 23f, new Color(1f, 0.8f, 0.75f, 0.9f), 1.5f);
            iconBox.style.marginRight = 14;
            Sprite warning = UiIcons.Get("warning");
            var icon = new VisualElement { pickingMode = PickingMode.Ignore };
            icon.style.width = 28; icon.style.height = 28;
            if (warning != null) { icon.style.backgroundImage = new StyleBackground(warning); icon.style.unityBackgroundImageTintColor = Cream; }
            iconBox.Add(icon);
            _banner.Add(iconBox);

            var texts = new VisualElement { pickingMode = PickingMode.Ignore };
            _bannerTitle = MakeLabel("", 27, Cream);
            _bannerTitle.style.unityFontStyleAndWeight = FontStyle.Bold;
            _bannerSub = MakeLabel("", 18, Sub);
            _bannerSub.style.marginTop = 2;
            texts.Add(_bannerTitle);
            texts.Add(_bannerSub);
            _banner.Add(texts);

            _root.Add(_banner);
        }

        private void BuildArrow()
        {
            _arrow = new VisualElement { pickingMode = PickingMode.Ignore };
            _arrow.style.position = Position.Absolute;
            _arrow.style.width = 72; _arrow.style.height = 72;
            _arrow.style.display = DisplayStyle.None;

            // 원 둘레를 도는 꼬리(가리키는 방향): 원 중심을 기준으로 회전하는 투명 판 + 오른쪽 끝 삼각형
            _arrowPointer = new VisualElement { pickingMode = PickingMode.Ignore };
            Fill(_arrowPointer);
            var tip = new VisualElement { pickingMode = PickingMode.Ignore };
            tip.style.position = Position.Absolute;
            tip.style.width = 20; tip.style.height = 20;
            tip.style.left = 56; tip.style.top = 26;
            tip.style.backgroundColor = Red;
            tip.style.rotate = new Rotate(45f);
            Round(tip, 3f, new Color(1f, 0.85f, 0.8f, 1f), 2f);
            _arrowPointer.Add(tip);
            _arrow.Add(_arrowPointer);

            var circle = new VisualElement { pickingMode = PickingMode.Ignore };
            circle.style.position = Position.Absolute;
            circle.style.left = 8; circle.style.top = 8;
            circle.style.width = 56; circle.style.height = 56;
            circle.style.backgroundColor = Red;
            Round(circle, 28f, new Color(1f, 0.85f, 0.8f, 1f), 2f);
            circle.style.alignItems = Align.Center; circle.style.justifyContent = Justify.Center;
            Sprite truck = UiIcons.Get("truck");
            var icon = new VisualElement { pickingMode = PickingMode.Ignore };
            icon.style.width = 32; icon.style.height = 32;
            if (truck != null) { icon.style.backgroundImage = new StyleBackground(truck); icon.style.unityBackgroundImageTintColor = Cream; }
            circle.Add(icon);
            _arrow.Add(circle);

            _arrowDistance = MakeLabel("", 18, Cream);
            _arrowDistance.style.position = Position.Absolute;
            _arrowDistance.style.top = 70; _arrowDistance.style.left = 0; _arrowDistance.style.right = 0;
            _arrowDistance.style.unityTextAlign = TextAnchor.MiddleCenter;
            _arrowDistance.style.unityTextOutlineWidth = 0.25f;
            _arrowDistance.style.unityTextOutlineColor = new Color(0.2f, 0f, 0f, 1f);
            _arrow.Add(_arrowDistance);

            _root.Add(_arrow);
        }

        private Label MakeLabel(string text, float size, Color color)
        {
            var l = new Label(text) { pickingMode = PickingMode.Ignore };
            l.style.unityFontDefinition = _font;
            l.style.fontSize = size;
            l.style.color = color;
            l.style.marginLeft = 0; l.style.marginRight = 0; l.style.marginTop = 0; l.style.marginBottom = 0;
            l.style.paddingLeft = 0; l.style.paddingRight = 0; l.style.paddingTop = 0; l.style.paddingBottom = 0;
            return l;
        }

        private static void Fill(VisualElement e)
        {
            e.style.position = Position.Absolute;
            e.style.left = 0; e.style.top = 0; e.style.right = 0; e.style.bottom = 0;
        }

        private static void Round(VisualElement e, float radius, Color border, float width)
        {
            e.style.borderTopLeftRadius = e.style.borderTopRightRadius = e.style.borderBottomLeftRadius = e.style.borderBottomRightRadius = radius;
            e.style.borderLeftWidth = e.style.borderRightWidth = e.style.borderTopWidth = e.style.borderBottomWidth = width;
            e.style.borderLeftColor = e.style.borderRightColor = e.style.borderTopColor = e.style.borderBottomColor = border;
        }

        private void HideAll()
        {
            if (!_built || _banner == null) return;   // (플레이 중 스크립트 재컴파일로 UI 참조가 비었을 때)
            _banner.style.display = DisplayStyle.None;
            _arrow.style.display = DisplayStyle.None;
            _marker.style.display = DisplayStyle.None;
            _edge.Set(0f);
            _bannerUntil = 0f;
            _bannerShown = 0f;
            _edgeFlash = 0f;
        }

        #endregion

        #region 경보음 (코드로 만든 소리)

        private void PlayBeep(AudioClip clip, float volume)
        {
            if (_audio == null || clip == null) return;
            _audio.PlayOneShot(clip, volume * LastTruck.Audio.Sfx.Volume);
        }

        /// <summary>
        /// 두 음 경보 "삐-뽀"를 repeats번. 부드러운 사각파(홀수 배음 몇 개)에 짧은 시작/끝 감쇠를 줘서 귀를 찌르지 않게 한다.
        /// </summary>
        private static AudioClip MakeAlarmClip(string name, int repeats, float pitch)
        {
            const int Rate = 44100;
            const float Note = 0.16f, Gap = 0.035f;
            float[] freqs = { 880f * pitch, 660f * pitch };
            float total = repeats * 2 * (Note + Gap);
            int count = Mathf.CeilToInt(total * Rate);
            var data = new float[count];
            for (int r = 0; r < repeats; r++)
            {
                for (int n = 0; n < 2; n++)
                {
                    float start = (r * 2 + n) * (Note + Gap);
                    int s0 = Mathf.FloorToInt(start * Rate);
                    int len = Mathf.FloorToInt(Note * Rate);
                    float f = freqs[n];
                    for (int i = 0; i < len && s0 + i < count; i++)
                    {
                        float t = i / (float)Rate;
                        float w = 2f * Mathf.PI * f * t;
                        float wave = Mathf.Sin(w) + Mathf.Sin(3f * w) / 3f * 0.6f + Mathf.Sin(5f * w) / 5f * 0.35f;
                        float env = Mathf.Clamp01(t / 0.008f) * Mathf.Clamp01((Note - t) / 0.03f);
                        data[s0 + i] = wave * env * 0.32f;
                    }
                }
            }
            AudioClip clip = AudioClip.Create(name, count, 1, Rate, false);
            clip.SetData(data, 0);
            return clip;
        }

        #endregion
    }
}
