using System;
using CraftingSystem;
using UnityEngine;
using UnityEngine.UIElements;

namespace LastTruck
{
    /// <summary>
    /// 트럭 원형 메뉴: 트럭 근처에서 Tab을 누르면 화면 가운데에 6개 항목(보관함/제작/가공/도감/강화/도전과제)이 원 둘레에 펼쳐진다.
    ///
    /// 조작 (마우스 플릭)
    ///  - 열리면 커서는 숨겨지고, 마우스를 움직인 만큼 "가상 커서"(중심에서의 벡터 v)가 움직인다.
    ///  - |v|가 데드존보다 크면 v의 방향(Atan2)으로 항목을 고르고, 그 항목이 커지며 이름이 가운데에 뜬다.
    ///  - Tab을 누른 채 방향을 잡고 놓으면(0.3초 이상 눌렀을 때) 확정. Tab을 톡 눌러 열었다면 마우스 왼쪽 클릭으로 확정.
    ///  - Esc / 오른쪽 클릭 / (톡 눌러 연 뒤) Tab 한 번 더 = 취소.
    ///
    /// 배치: 항목 i의 각도 = 90° - 360°/개수 × i (위쪽에서 시계 방향). 위치 = 중심 + 반지름 × (cos, -sin) (UI는 y가 아래).
    /// 선택: SelectIndex(v)는 v를 위쪽 기준 시계 방향 각도로 바꾼 뒤 부채꼴 한 칸(360/개수) 폭으로 나눈다.
    /// 확정 이벤트: TruckRadialMenu.Selected(int) — 기본 동작은 GameUIController.OpenTruckAt(트럭, 플레이어, 번호)로 해당 창을 연다.
    /// </summary>
    [DefaultExecutionOrder(2000)]
    public class TruckRadialMenu : MonoBehaviour
    {
        public const int Count = 6;
        private const string SettingsPath = "UI/LastTruckRadialPanelSettings";
        private const string UssPath = "UI/LastTruckHud";

        // 조절 값 (UI 기준 픽셀)
        private const float WheelSize = 700f;
        private const float RingRadius = 215f;
        private const float NodeSize = 132f;
        private const float Deadzone = 52f;
        private const float MaxCursor = 150f;
        // 마우스 이동량 배율 (설정창 마우스 감도도 곱한다). 예전 14는 버튼까지 밀기에 굼떴다.
        private const float MouseSensitivity = 22f;
        private const float HoldSeconds = 0.3f;

        private static readonly string[] Names = { "보관함", "제작", "가공", "도감", "강화", "도전과제" };

        /// <summary>항목이 확정됐을 때 (0 보관함, 1 제작, 2 가공, 3 도감, 4 강화).</summary>
        public static event Action<int> Selected;

        private static TruckRadialMenu _instance;
        public static bool IsOpen => _instance != null && _instance._open;

        /// <summary>
        /// 튜토리얼이 "이 칸을 골라 보세요" 하는 동안 그 칸 번호 (-1이면 제한 없음). 다른 칸을 확정하려 하면 열린 채로 두고 막는다.
        /// </summary>
        public static int OnlyIndex = -1;

        /// <summary>항목 i가 화면에서 차지하는 곳 (화면 비율 0~1, 왼쪽 위 기준). 메뉴가 닫혀 있으면 null.</summary>
        public static Rect? NodeRect(int i)
        {
            if (_instance == null || !_instance._open || i < 0 || i >= Count) return null;
            return ScreenRect(_instance._nodes[i]);
        }

        /// <summary>바퀴 전체(바깥 원판)가 화면에서 차지하는 곳. 튜토리얼 카드를 그 옆에 둘 때 쓴다.</summary>
        public static Rect? WheelRect()
        {
            if (_instance == null || !_instance._open) return null;
            return ScreenRect(_instance._disc);
        }

        private static Rect? ScreenRect(VisualElement e)
        {
            if (e == null || e.panel == null) return null;
            Vector2 size = e.panel.visualTree.layout.size;
            Rect b = e.worldBound;
            if (size.x < 1f || float.IsNaN(b.width) || b.width < 1f) return null;
            return new Rect(b.x / size.x, b.y / size.y, b.width / size.x, b.height / size.y);
        }

        // ---------------------------------------------------------------- 계산 (정적)

        /// <summary>항목 index의 각도(도). 위쪽이 90°, 시계 방향으로 갈수록 줄어든다.</summary>
        public static float NodeAngleDeg(int index, int count) => 90f - 360f / count * index;

        /// <summary>항목 index의 위치 (중심 기준, UI 좌표: x 오른쪽, y 아래).</summary>
        public static Vector2 NodeOffset(int index, int count, float radius)
        {
            float a = NodeAngleDeg(index, count) * Mathf.Deg2Rad;
            return new Vector2(radius * Mathf.Cos(a), -radius * Mathf.Sin(a));
        }

        /// <summary>마우스 벡터 v(오른쪽 +x, 위 +y)가 가리키는 항목 번호. 데드존 안이면 -1.</summary>
        public static int SelectIndex(Vector2 v, float deadzone, int count)
        {
            if (v.magnitude < deadzone) return -1;
            float angle = Mathf.Atan2(v.y, v.x) * Mathf.Rad2Deg;          // 오른쪽 0°, 위 90°
            float step = 360f / count;
            // 위쪽(90°)에서 시계 방향으로 잰 각도 + 반 칸 → 칸 번호
            float clockwiseFromTop = Mathf.Repeat(90f - angle + step * 0.5f, 360f);
            return Mathf.FloorToInt(clockwiseFromTop / step) % count;
        }

        // ---------------------------------------------------------------- 상태

        private bool _built;
        private bool _open;
        private TruckStation _truck;
        private PlayerInventory _player;
        private PlayerMove _move;
        private float _openedAt;
        private bool _sticky;
        private Vector2 _v;
        private int _index = -1;
        private bool _processLocked;

        private VisualElement _overlay;
        private VisualElement _disc;
        private readonly VisualElement[] _nodes = new VisualElement[Count];
        private readonly VisualElement[] _locks = new VisualElement[Count];
        private readonly float[] _scale = new float[Count];
        private VisualElement _cursor;
        private VisualElement _center;
        private VisualElement _centerIcon;
        private Label _centerLabel;
        private StyleFontDefinition _font;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (_instance != null) return;
            var go = new GameObject("TruckRadialMenu");
            DontDestroyOnLoad(go);
            go.AddComponent<TruckRadialMenu>();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _instance = null;
            Selected = null;
            OnlyIndex = -1;
        }

        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(gameObject);
                return;
            }
            _instance = this;
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
        }

        // ---------------------------------------------------------------- 열기 / 닫기

        /// <summary>
        /// 원형 메뉴를 연다. UI 에셋이 없어서 메뉴를 못 만들면 예전처럼 트럭 창을 바로 연다.
        /// </summary>
        /// <param name="sticky">true면 Tab을 이미 뗀 상태로 연다 (톡 눌러 연 것처럼 클릭으로 고른다). 튜토리얼이 Tab 입력을 받은 뒤 대신 열어 줄 때 쓴다.</param>
        public static void Open(TruckStation truck, PlayerInventory player, bool sticky = false)
        {
            if (truck == null || player == null) return;

            if (_instance == null || !_instance.EnsureBuilt())
            {
                truck.OnInteract(player);
                return;
            }
            _instance.Show(truck, player);
            _instance._sticky = sticky;
        }

        private bool EnsureBuilt()
        {
            if (_built) return true;

            var skin = LastTruckUiSkin.Get();
            PanelSettings settings = Resources.Load<PanelSettings>(SettingsPath);
            StyleSheet uss = Resources.Load<StyleSheet>(UssPath);
            if (skin == null || settings == null || uss == null || skin.roundBrown == null || skin.roundGreyDark == null)
                return false;
            if (UiIcons.Get(GameUIController.TabIconNames[0]) == null)
                return false;

            _font = LastTruckHud.SharedFont ?? new StyleFontDefinition(StyleKeyword.Null);

            var go = new GameObject("UIDocument_Radial");
            go.transform.SetParent(transform, false);
            var doc = go.AddComponent<UIDocument>();
            doc.panelSettings = settings;
            VisualElement root = doc.rootVisualElement;
            root.AddToClassList("lt-root");
            root.pickingMode = PickingMode.Ignore;
            root.styleSheets.Add(uss);

            // 화면 가장자리만 어둡게 (예전: 화면 전체를 38% 검게 덮어서 탁하고 답답했다)
            _overlay = new VisualElement { pickingMode = PickingMode.Ignore };
            _overlay.style.position = Position.Absolute;
            _overlay.style.left = 0; _overlay.style.top = 0; _overlay.style.right = 0; _overlay.style.bottom = 0;
            _overlay.style.backgroundImage = new StyleBackground(VignetteTexture());
            _overlay.style.unityBackgroundScaleMode = ScaleMode.StretchToFill;
            _overlay.style.display = DisplayStyle.None;
            root.Add(_overlay);

            // 바퀴 (화면 가운데)
            var wheel = new VisualElement { pickingMode = PickingMode.Ignore };
            wheel.style.position = Position.Absolute;
            wheel.style.left = new Length(50f, LengthUnit.Percent);
            wheel.style.top = new Length(50f, LengthUnit.Percent);
            wheel.style.width = WheelSize;
            wheel.style.height = WheelSize;
            wheel.style.marginLeft = -WheelSize * 0.5f;
            wheel.style.marginTop = -WheelSize * 0.5f;
            _overlay.Add(wheel);

            float c = WheelSize * 0.5f;

            // 바깥 원판: 남색 유리판 + 금빛 테두리 + 항목을 잇는 고리 (예전: 갈색 판 스프라이트를 크게 늘려 써서 뭉개지고 탁했다)
            var disc = new VisualElement { pickingMode = PickingMode.Ignore };
            _disc = disc;
            disc.style.position = Position.Absolute;
            float discSize = (RingRadius + NodeSize * 0.62f) * 2f;
            disc.style.left = c - discSize * 0.5f; disc.style.top = c - discSize * 0.5f;
            disc.style.width = discSize; disc.style.height = discSize;
            disc.style.backgroundImage = new StyleBackground(DiscTexture(RingRadius / (discSize * 0.5f)));
            wheel.Add(disc);

            // 고른 항목 쪽을 비추는 부채꼴 빛 (원판과 같은 크기, 돌려서 방향을 맞춘다)
            _glow = new VisualElement { pickingMode = PickingMode.Ignore };
            _glow.style.position = Position.Absolute;
            _glow.style.left = c - discSize * 0.5f; _glow.style.top = c - discSize * 0.5f;
            _glow.style.width = discSize; _glow.style.height = discSize;
            _glow.style.backgroundImage = new StyleBackground(WedgeTexture(85f / (discSize * 0.5f)));
            _glow.style.opacity = 0f;
            wheel.Add(_glow);

            // 가운데 원 + 이름
            _center = new VisualElement { pickingMode = PickingMode.Ignore };
            _center.style.position = Position.Absolute;
            const float centerSize = 170f;
            _center.style.left = c - centerSize * 0.5f; _center.style.top = c - centerSize * 0.5f;
            _center.style.width = centerSize; _center.style.height = centerSize;
            _center.style.backgroundImage = new StyleBackground(skin.roundGreyDark);
            _center.style.justifyContent = Justify.Center;
            _center.style.alignItems = Align.Center;
            wheel.Add(_center);

            _centerIcon = new VisualElement { pickingMode = PickingMode.Ignore };
            _centerIcon.style.width = 70; _centerIcon.style.height = 70;
            var truckIcon = UiIcons.Get("truck");
            if (truckIcon != null) _centerIcon.style.backgroundImage = new StyleBackground(truckIcon);
            _center.Add(_centerIcon);

            _centerLabel = new Label { pickingMode = PickingMode.Ignore };
            _centerLabel.AddToClassList("lt-text");
            _centerLabel.style.fontSize = 30;
            _centerLabel.style.unityTextAlign = TextAnchor.MiddleCenter;
            _centerLabel.style.unityFontDefinition = _font;
            _centerLabel.style.display = DisplayStyle.None;
            _center.Add(_centerLabel);

            // 원 둘레에 놓일 항목
            for (int i = 0; i < Count; i++)
            {
                Vector2 off = NodeOffset(i, Count, RingRadius);
                var node = new VisualElement { pickingMode = PickingMode.Ignore };
                node.style.position = Position.Absolute;
                node.style.left = c + off.x - NodeSize * 0.5f;
                node.style.top = c + off.y - NodeSize * 0.5f;
                node.style.width = NodeSize; node.style.height = NodeSize;
                node.style.backgroundImage = new StyleBackground(skin.roundBrown);
                node.style.justifyContent = Justify.Center;
                node.style.alignItems = Align.Center;

                var icon = new VisualElement { pickingMode = PickingMode.Ignore };
                icon.style.width = 76; icon.style.height = 76;
                string iconName = GameUIController.TabIconNames[i];
                var sp = UiIcons.Get(iconName);
                if (sp != null) icon.style.backgroundImage = new StyleBackground(sp);
                if (iconName == "medal") icon.style.unityBackgroundImageTintColor = (Color)new Color32(128, 84, 32, 255);
                node.Add(icon);

                // 잠김 표시 (가공: 설비가 없을 때)
                var lockIcon = new VisualElement { pickingMode = PickingMode.Ignore };
                lockIcon.style.position = Position.Absolute;
                lockIcon.style.right = 6; lockIcon.style.bottom = 6;
                lockIcon.style.width = 36; lockIcon.style.height = 36;
                var ls = UiIcons.Get("lock");
                if (ls != null) lockIcon.style.backgroundImage = new StyleBackground(ls);
                lockIcon.style.display = DisplayStyle.None;
                node.Add(lockIcon);

                wheel.Add(node);
                _nodes[i] = node;
                _locks[i] = lockIcon;
                _scale[i] = 1f;
            }

            // 가상 커서 점
            _cursor = new VisualElement { pickingMode = PickingMode.Ignore };
            _cursor.style.position = Position.Absolute;
            _cursor.style.width = 22; _cursor.style.height = 22;
            _cursor.style.backgroundImage = new StyleBackground(skin.roundBrownDark);
            _cursor.style.unityBackgroundImageTintColor = new Color(1f, 0.95f, 0.8f, 1f);
            wheel.Add(_cursor);

            _built = true;
            return true;
        }

        private void Show(TruckStation truck, PlayerInventory player)
        {
            _truck = truck;
            _player = player;
            _open = true;
            _openedAt = Time.unscaledTime;
            _sticky = false;
            _v = Vector2.zero;
            _index = -1;

            TruckInventory inv = truck.TruckInventory;
            _processLocked = inv != null && !TruckFacilities.AnyBuilt(inv);
            for (int i = 0; i < Count; i++)
                _locks[i].style.display = (i == 2 && _processLocked) ? DisplayStyle.Flex : DisplayStyle.None;

            _overlay.style.display = DisplayStyle.Flex;

            // 이동/카메라 입력을 막는다 (플레이어 이동 스크립트의 UI 열림 상태)
            _move = player.GetComponent<PlayerMove>();
            if (_move != null) _move.IsUIOpen = true;
            ApplyCursor();
            Refresh(true);
        }

        private void Close(bool restoreInput)
        {
            _open = false;
            if (_overlay != null) _overlay.style.display = DisplayStyle.None;
            if (restoreInput && _move != null) _move.IsUIOpen = false;
            _move = null;
        }

        // ---------------------------------------------------------------- 입력

        private void Update()
        {
            if (!_open) return;

            // 다른 창이 열렸거나 플레이어가 사라졌으면 닫는다
            GameUIController ui = GameUIController.Instance;
            if (_truck == null || _player == null || (ui != null && ui.IsPopupOpen))
            {
                Close(false);
                return;
            }

            // 가상 커서: 마우스 이동량을 쌓는다 (커서는 잠겨 있다)
            Vector2 delta = new Vector2(Input.GetAxisRaw("Mouse X"), Input.GetAxisRaw("Mouse Y")) * MouseSensitivity * SettingsMenu.MouseSensitivity;
            _v += delta;
            if (_v.magnitude > MaxCursor) _v = _v.normalized * MaxCursor;
            _index = SelectIndex(_v, Deadzone, Count);

            bool heldLong = Time.unscaledTime - _openedAt >= HoldSeconds;

            if (Input.GetKeyDown(KeyCode.Escape) || Input.GetMouseButtonDown(1) || (_sticky && KeyBindings.Down(GameAction.Inventory)))
            {
                Close(true);
                return;
            }

            if (KeyBindings.Up(GameAction.Inventory))
            {
                if (heldLong)
                {
                    // 누른 채 방향을 잡고 놓음 → 확정 (방향을 안 잡았으면 취소)
                    if (_index >= 0) Confirm(); else Close(true);
                    return;
                }
                _sticky = true;   // 톡 눌러서 열었다: 이제 클릭으로 확정
            }

            if (Input.GetMouseButtonDown(0) && _index >= 0)
            {
                Confirm();
                return;
            }

            Refresh(false);
        }

        private void LateUpdate()
        {
            if (_open) ApplyCursor();
        }

        private static void ApplyCursor()
        {
            UnityEngine.Cursor.lockState = CursorLockMode.Locked;
            UnityEngine.Cursor.visible = false;
        }

        private void Confirm()
        {
            int idx = _index;
            if (OnlyIndex >= 0 && idx != OnlyIndex)
            {
                // 튜토리얼이 가리키는 칸이 아니다: 닫지 않고 클릭으로 다시 고르게 한다
                _sticky = true;
                LastTruck.Audio.Sfx.Play("ui_click", 0.35f, 0.7f, 0.02f);
                return;
            }
            TruckStation truck = _truck;
            PlayerInventory player = _player;
            PlayerMove move = _move;
            Close(false);   // 창이 이어서 열리므로 입력 막힘 상태는 그대로 둔다

            Selected?.Invoke(idx);

            GameUIController ui = GameUIController.Instance;
            if (ui != null && truck != null && player != null)
                ui.OpenTruckAt(truck, player, idx);
            else if (move != null)
                move.IsUIOpen = false;
        }

        // ---------------------------------------------------------------- 그리기

        private void Refresh(bool instant)
        {
            float dt = Time.unscaledDeltaTime;
            for (int i = 0; i < Count; i++)
            {
                bool sel = i == _index;
                float target = sel ? 1.32f : 1f;
                _scale[i] = instant ? target : Mathf.MoveTowards(_scale[i], target, dt * 5f);
                _nodes[i].style.scale = new Scale(new Vector2(_scale[i], _scale[i]));

                bool locked = i == 2 && _processLocked;
                Color tint = sel ? new Color(1f, 0.86f, 0.45f, 1f)
                    : (locked ? new Color(0.5f, 0.5f, 0.55f, 1f) : new Color(0.88f, 0.8f, 0.72f, 1f));
                { LastTruckUiSkin sk = LastTruckUiSkin.Get(); _nodes[i].style.unityBackgroundImageTintColor = sk != null ? sk.ThemeTint(sk.roundBrown, tint) : tint; }
            }

            // 가운데: 고른 항목 이름 (없으면 트럭 그림)
            if (_index >= 0)
            {
                _centerLabel.text = Names[_index];
                _centerLabel.style.display = DisplayStyle.Flex;
                _centerIcon.style.display = DisplayStyle.None;
            }
            else
            {
                _centerLabel.style.display = DisplayStyle.None;
                _centerIcon.style.display = DisplayStyle.Flex;
            }

            // 가상 커서 점: 끝까지 밀면 항목 원 위에 닿게 (예전에는 0.7배라 항목의 절반 거리에서 멈춰 "마우스가 느리다"고 느꼈다)
            // (위가 +y 이므로 화면 y는 부호를 뒤집는다)
            float c = WheelSize * 0.5f;
            Vector2 dot = _v / MaxCursor * (RingRadius * 0.92f);
            _cursor.style.left = c + dot.x - 11f;
            _cursor.style.top = c - dot.y - 11f;

            // 고른 방향을 비추는 부채꼴 빛
            float glowTarget = _index >= 0 ? 1f : 0f;
            _glowAlpha = instant ? glowTarget : Mathf.MoveTowards(_glowAlpha, glowTarget, dt * 8f);
            _glow.style.opacity = _glowAlpha;
            if (_index >= 0)
            {
                float targetAngle = 360f / Count * _index;
                _glowAngle = (instant || _glowAlpha < 0.05f) ? targetAngle : Mathf.MoveTowardsAngle(_glowAngle, targetAngle, dt * 900f);
                _glow.style.rotate = new Rotate(new Angle(_glowAngle, AngleUnit.Degree));
            }
        }

        private float _glowAlpha, _glowAngle;
        private VisualElement _glow;

        // ---------------------------------------------------------------- 배경 그림 (코드로 만든다)

        private static Texture2D _vignetteTex, _discTex, _wedgeTex;
        private static readonly Color Navy = new Color(0.05f, 0.07f, 0.13f);
        private static readonly Color Gold = new Color(0.98f, 0.82f, 0.46f);

        /// <summary>화면 가장자리만 어둡게 (가운데는 게임이 비쳐 보인다). 예전의 화면 전체 검은 막 대신.</summary>
        private static Texture2D VignetteTexture()
        {
            if (_vignetteTex != null) return _vignetteTex;
            const int n = 128;
            var t = NewTex(n);
            var px = new Color[n * n];
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float dx = (x + 0.5f) / n * 2f - 1f, dy = (y + 0.5f) / n * 2f - 1f;
                float r = Mathf.Sqrt(dx * dx + dy * dy);
                float a = Mathf.Lerp(0.08f, 0.62f, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.25f, 1.15f, r)));
                px[y * n + x] = new Color(Navy.r * 0.5f, Navy.g * 0.5f, Navy.b * 0.6f, a);
            }
            t.SetPixels(px); t.Apply();
            return _vignetteTex = t;
        }

        /// <summary>바퀴 원판: 남색 유리판(가운데 조금 더 진하게) + 금빛 테두리 + 항목이 놓인 자리를 잇는 가는 금빛 고리.</summary>
        private static Texture2D DiscTexture(float trackRatio)
        {
            if (_discTex != null) return _discTex;
            const int n = 512;
            var t = NewTex(n);
            var px = new Color[n * n];
            float aa = 1.5f / n;   // 가장자리 부드럽게 (픽셀 1.5개 폭)
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float dx = (x + 0.5f) / n - 0.5f, dy = (y + 0.5f) / n - 0.5f;
                float r = Mathf.Sqrt(dx * dx + dy * dy) * 2f;   // 0 가운데 ~ 1 가장자리
                float inside = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(1f - aa * 2f, 1f, r));
                if (inside <= 0f) { px[y * n + x] = new Color(0, 0, 0, 0); continue; }

                // 남색 판: 가운데 0.94 → 가장자리 0.86, 바깥쪽이 살짝 밝다
                // (많이 비치면 붉은 흙바닥이 섞여 보랏빛으로 탁해졌다)
                Color c = Color.Lerp(Navy, new Color(0.13f, 0.17f, 0.29f), r * r);
                float a = Mathf.Lerp(0.94f, 0.86f, r);
                // 금빛 바깥 테두리 (두께 약 1.2%) + 안쪽에 아주 옅은 두 번째 줄
                float rim = Band(r, 0.982f, 0.012f, aa);
                float rim2 = Band(r, 0.945f, 0.004f, aa) * 0.35f;
                // 항목 자리를 잇는 고리
                float track = Band(r, trackRatio, 0.006f, aa) * 0.42f;
                float gold = Mathf.Clamp01(rim + rim2 + track);
                c = Color.Lerp(c, Gold, gold);
                a = Mathf.Lerp(a, 0.95f, gold);
                px[y * n + x] = new Color(c.r, c.g, c.b, a * inside);
            }
            t.SetPixels(px); t.Apply();
            return _discTex = t;
        }

        /// <summary>고른 항목 쪽 부채꼴 빛 (위쪽 60°, 바깥으로 갈수록 밝다). 요소를 돌려서 방향을 맞춘다.</summary>
        private static Texture2D WedgeTexture(float innerRatio)
        {
            if (_wedgeTex != null) return _wedgeTex;
            const int n = 256;
            var t = NewTex(n);
            var px = new Color[n * n];
            float half = 180f / Count;
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float dx = (x + 0.5f) / n - 0.5f, dy = (y + 0.5f) / n - 0.5f;   // 텍스처 y는 위가 +
                float r = Mathf.Sqrt(dx * dx + dy * dy) * 2f;
                float ang = Mathf.Abs(Mathf.Atan2(dx, dy) * Mathf.Rad2Deg);      // 위쪽 0°
                float angMask = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(half - 6f, half, ang));
                float radMask = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(innerRatio, innerRatio + 0.12f, r)) *
                                (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.93f, 0.99f, r)));
                float a = angMask * radMask * Mathf.Lerp(0.10f, 0.42f, Mathf.InverseLerp(innerRatio, 0.95f, r));
                px[y * n + x] = new Color(Gold.r, Gold.g, Gold.b, a);
            }
            t.SetPixels(px); t.Apply();
            return _wedgeTex = t;
        }

        private static float Band(float r, float center, float halfWidth, float aa)
        {
            float d = Mathf.Abs(r - center) - halfWidth;
            return 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0f, aa * 2f, d));
        }

        private static Texture2D NewTex(int n)
        {
            return new Texture2D(n, n, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontSave,
            };
        }
    }
}
