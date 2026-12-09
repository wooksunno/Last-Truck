using UnityEngine;
using UnityEngine.TextCore.LowLevel;
using UnityEngine.TextCore.Text;
using UnityEngine.UIElements;

namespace LastTruck
{
    /// <summary>
    /// UI Toolkit으로 그린 게임 HUD (글자 대신 그림을 쓴다).
    ///  - 내 체력: 캐릭터 머리 위 (하트 그림 + 막대)
    ///  - 스태미나: 오른쪽 위 판, 미니맵 아래 (번개 그림 + 막대)
    ///  - 낮/밤 시계: 미니맵 왼쪽 반원 눈금판 (DayNightDial)
    ///  - 트럭 내구도: 위쪽 가운데 강철 판 (트럭 그림 + 막대)
    ///  - 안내 토스트: 아래쪽 가운데
    ///
    /// - 씬에 따로 둘 것이 없다: 게임이 시작되면 자동으로 만들어진다 (LastTruckUiSkin / PanelSettings / USS는 Resources/UI).
    /// - 판의 모양은 Kenney UI Pack(Adventure) 9-slice 스프라이트, 막대는 USS의 둥근 사각형이다.
    /// - 예전 uGUI 체력 막대(PlayerHPUI)는 이 HUD가 대신하므로 숨긴다. 에셋이 하나라도 없으면 아무것도 바꾸지 않고 예전 UI가 그대로 보인다.
    /// - HUD는 마우스를 가로채지 않는다 (pickingMode = Ignore).
    /// </summary>
    public class LastTruckHud : MonoBehaviour
    {
        private const string HudSettingsPath = "UI/LastTruckHudPanelSettings";
        private const string OverlaySettingsPath = "UI/LastTruckOverlayPanelSettings";
        private const string UssPath = "UI/LastTruckHud";

        private const float OverheadHeight = 2.95f;   // 캐릭터 발 기준 머리 위 높이(m)

        private static LastTruckHud _instance;
        public static bool IsReady => _instance != null && _instance._built;

        /// <summary>HUD가 쓰는 글꼴 정의 (다른 UI Toolkit 화면도 같은 글꼴을 쓴다). 준비 전이면 null.</summary>
        public static StyleFontDefinition? SharedFont => IsReady ? _instance._fontDef : (StyleFontDefinition?)null;

        /// <summary>화면 위 낮/밤 시계 판 (튜토리얼이 강조할 때 쓴다).</summary>
        public static VisualElement Badge => IsReady ? _instance._badge : null;

        /// <summary>무전 자막이 떠 있는가 (튜토리얼이 무전과 겹치지 않게 기다린다).</summary>
        public static bool RadioBusy => IsReady && _instance._mission != null && _instance._mission.RadioBusy;

        /// <summary>관제소 무전/일지 대사를 띄운다 ("[무전] 내용"). HUD가 없으면 아무것도 안 한다.</summary>
        public static void ShowRadio(string beat)
        {
            if (IsReady && _instance._mission != null) _instance._mission.ShowBeat(beat);
        }

        /// <summary>오른쪽 키 안내에서 이 키(키캡 글자: "WASD", "E", "Tab" …)의 줄. 튜토리얼이 강조할 곳을 찾을 때 쓴다.</summary>
        public static VisualElement KeyHintRow(string key)
        {
            if (!IsReady || _instance._keyRows == null) return null;
            return _instance._keyRows.TryGetValue(key, out VisualElement row) ? row : null;
        }

        /// <summary>오른쪽 키 안내에서 이 키들의 키캡을 금빛으로 반짝이게 한다 (튜토리얼). 빈 배열/null이면 끈다.</summary>
        public static void HighlightKeys(params string[] keys)
        {
            if (!IsReady) return;
            _instance._litKeys.Clear();
            if (keys != null) foreach (string k in keys) _instance._litKeys.Add(k);
            _instance.PaintKeyCaps(0f);
        }

        private bool _built;
        private LastTruckUiSkin _skin;
        private FontAsset _sdfFont;
        private StyleFontDefinition _fontDef;

        // 내 상태
        private PlayerStats _stats;
        private Renderer[] _bodyRenderers;
        private TruckInformation _truck;
        private float _nextResolve;
        private bool _legacyHidden;

        // 요소
        private VisualElement _hudRoot;
        private VisualElement _statusPlate;
        private VisualElement _hpOverhead;
        private VisualElement _hpFill, _spFill, _truckFill;
        private Label _spValue, _truckValue;
        private VisualElement _truckPlate, _spRow;
        private DayNightDial _dial;
        private DayNightBadge _badge;
        private MissionHud _mission;
        private WeatherKitHud _weatherKit;
        private AchievementHud _achievements;
        private NurseDownedHud _nurseDowned;   // 간호사: 기절한 동료 알림 카드
        private DirectionHud _direction;
        private GameManager.GamePhase _lastPhase = (GameManager.GamePhase)(-1);
        private int _lastCycle = -1;
        private GameManager _lastGm;
        private VisualElement _keyHints;
        private readonly System.Collections.Generic.Dictionary<string, VisualElement> _keyRows = new System.Collections.Generic.Dictionary<string, VisualElement>();
        private readonly System.Collections.Generic.Dictionary<string, VisualElement> _keyCaps = new System.Collections.Generic.Dictionary<string, VisualElement>();
        private readonly System.Collections.Generic.HashSet<string> _litKeys = new System.Collections.Generic.HashSet<string>();
        private static readonly Color KeyCapCream = new Color(0.97f, 0.92f, 0.8f, 1f);
        private static readonly Color KeyCapGold = new Color(1f, 0.8f, 0.36f, 1f);
        private VisualElement _truckOverhead;
        private VisualElement _truckOverFill;
        private SeatedPose _seatedPose;
        private float _truckTop = float.NaN;
        private float _nextTruckBounds;
        private VisualElement _toast;
        private Label _toastText;
        private float _toastUntil;
        private float _spAlpha = 1f;

        // ------------------------------------------------------------------ 시작

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (_instance != null) return;
            var go = new GameObject("LastTruckHud");
            DontDestroyOnLoad(go);
            go.AddComponent<LastTruckHud>();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _instance = null;
        }

        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(gameObject);
                return;
            }
            _instance = this;
            Build();
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
            ReleaseRuntimeFont(_sdfFont);
            _sdfFont = null;
        }

        // ------------------------------------------------------------------ 실행 중 만든 SDF 글꼴
        // 플레이를 끌 때 유니티가 "안 쓰는 에셋"을 정리하면서 이 글꼴(아틀라스/머티리얼)을 먼저 지워 버리면,
        // 아직 남은 UI 글자가 마지막으로 그려질 때 MeshGenerator.DrawText에서 NullReferenceException이 난다.
        // → 자동 정리에서 빼 두고(DontUnloadUnusedAsset), UI가 다 사라진 뒤에 직접 지운다.

        /// <summary>UI Toolkit용 SDF 글꼴을 만든다 (자동 정리에서 제외).</summary>
        public static FontAsset CreateRuntimeFont(Font font)
        {
            if (font == null) return null;
            FontAsset f = FontAsset.CreateFontAsset(font, 90, 9, GlyphRenderMode.SDFAA, 1024, 1024, AtlasPopulationMode.Dynamic, true);
            KeepFontAlive(f);
            return f;
        }

        private static void KeepFontAlive(FontAsset f)
        {
            if (f == null) return;
            f.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            if (f.material != null) f.material.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            if (f.atlasTextures != null)
                foreach (Texture2D t in f.atlasTextures)
                    if (t != null) t.hideFlags |= HideFlags.DontUnloadUnusedAsset;
        }

        /// <summary>글꼴을 바로 지우지 않고, 화면의 글자가 다 정리된 다음에 지운다.</summary>
        public static void ReleaseRuntimeFont(FontAsset f)
        {
            if (f == null) return;
            KeepFontAlive(f);   // 쓰는 동안 늘어난 아틀라스도 같이 보호
#if UNITY_EDITOR
            UnityEditor.EditorApplication.delayCall += () => UnityEditor.EditorApplication.delayCall += () => DestroyFontNow(f);
#else
            DestroyFontNow(f);
#endif
        }

        private static void DestroyFontNow(FontAsset f)
        {
            if (f == null) return;
            Material mat = f.material;
            var textures = f.atlasTextures;
            if (textures != null)
                foreach (Texture2D t in textures)
                    if (t != null) DestroyRuntimeObject(t);
            if (mat != null) DestroyRuntimeObject(mat);
            DestroyRuntimeObject(f);
        }

        private static void DestroyRuntimeObject(Object o)
        {
            if (Application.isPlaying) Object.Destroy(o);
            else Object.DestroyImmediate(o);
        }

        private void Build()
        {
            _skin = LastTruckUiSkin.Get();
            PanelSettings hudSettings = Resources.Load<PanelSettings>(HudSettingsPath);
            PanelSettings overlaySettings = Resources.Load<PanelSettings>(OverlaySettingsPath);
            StyleSheet uss = Resources.Load<StyleSheet>(UssPath);
            if (_skin == null || hudSettings == null || overlaySettings == null || uss == null || _skin.panelBrownDark == null || _skin.panelGreyBolts == null)
            {
                Debug.LogWarning("[LastTruckHud] UI 스킨 에셋이 없어 예전 HUD를 그대로 씁니다. 메뉴 'LastTruck > UI > UI 스킨 만들기'를 실행하세요.");
                return;
            }

            // SDF 글꼴: 굵게/외곽선 같은 글자 효과가 SDF에서만 제대로 나온다 (한글은 처음 쓸 때 하나씩 채워진다)
            if (_skin.font != null)
                _sdfFont = CreateRuntimeFont(_skin.font);
            _fontDef = _sdfFont != null
                ? new StyleFontDefinition(FontDefinition.FromSDFFont(_sdfFont))
                : (_skin.font != null ? new StyleFontDefinition(_skin.font) : new StyleFontDefinition(StyleKeyword.Null));

            // HUD 문서 (팝업 뒤)
            _hudRoot = CreateDocument("Hud", hudSettings, uss);
            BuildStatusPlate(_hudRoot);
            BuildTruckPlate(_hudRoot);
            BuildHpOverhead(_hudRoot);
            BuildTruckOverhead(_hudRoot);
            BuildDial(_hudRoot);
            BuildBadge(_hudRoot);
            _mission = new MissionHud(_fontDef, _skin.panelBrownDark, _skin.panelGreyBolts);
            _mission.Build(_hudRoot);
            _weatherKit = new LastTruck.WeatherKitHud();
            _achievements = new AchievementHud(_fontDef, _skin.panelBrownDark);   // 도전과제 (성장 임무): 달성 알림만 (목록은 트럭 창의 도전과제 탭)
            _achievements.Build(_hudRoot);
            _nurseDowned = new NurseDownedHud(_fontDef);       // 간호사 전용: 동료 기절 알림 (타이머 아래)
            _nurseDowned.Build(_hudRoot);
            BuildKeyHints(_hudRoot);
            _direction = new DirectionHud(_fontDef);   // 트럭/동료 방향 표시
            _direction.Build(_hudRoot);

            // 토스트 문서 (팝업 앞)
            VisualElement toastRoot = CreateDocument("Toast", overlaySettings, uss);
            BuildToast(toastRoot);

            _built = true;
        }

        private VisualElement CreateDocument(string name, PanelSettings settings, StyleSheet uss)
        {
            var go = new GameObject("UIDocument_" + name);
            go.transform.SetParent(transform, false);
            var doc = go.AddComponent<UIDocument>();
            doc.panelSettings = settings;

            VisualElement root = doc.rootVisualElement;
            root.AddToClassList("lt-root");
            root.pickingMode = PickingMode.Ignore;
            root.styleSheets.Add(uss);
            return root;
        }

        // ------------------------------------------------------------------ 부품

        /// <summary>스프라이트를 9-slice 배경으로 입힌다. 모서리 두께는 scale배로 줄여서 보여 준다.</summary>
        internal static void Skin(VisualElement e, Sprite sprite, float scale = 0.5f, Color? tint = null)
        {
            if (sprite == null) return;
            e.style.backgroundImage = new StyleBackground(sprite);
            if (tint.HasValue) { LastTruckUiSkin sk = LastTruckUiSkin.Get(); e.style.unityBackgroundImageTintColor = sk != null ? sk.ThemeTint(sprite, tint.Value) : tint.Value; }
            e.style.unitySliceLeft = Mathf.RoundToInt(sprite.border.x);
            e.style.unitySliceBottom = Mathf.RoundToInt(sprite.border.y);
            e.style.unitySliceRight = Mathf.RoundToInt(sprite.border.z);
            e.style.unitySliceTop = Mathf.RoundToInt(sprite.border.w);
            e.style.unitySliceScale = scale;
        }

        private Label MakeLabel(string text, string cls)
        {
            var l = new Label(text) { pickingMode = PickingMode.Ignore };
            l.AddToClassList("lt-text");
            if (!string.IsNullOrEmpty(cls)) l.AddToClassList(cls);
            l.style.unityFontDefinition = _fontDef;
            return l;
        }

        /// <summary>그림 요소 (그림이 없으면 null).</summary>
        private static VisualElement MakeIcon(string name, float size)
        {
            Sprite s = UiIcons.Get(name);
            if (s == null) return null;
            var e = new VisualElement { pickingMode = PickingMode.Ignore };
            e.style.width = size;
            e.style.height = size;
            e.style.backgroundImage = new StyleBackground(s);
            e.style.flexShrink = 0;
            return e;
        }

        /// <summary>한 줄: [그림 이름표] [막대(+값)]. 그림이 없으면 fallbackTag 글자. fillClass는 막대 색 USS 클래스.</summary>
        private VisualElement MakeBarRow(string iconName, string fallbackTag, string fillClass, bool showValue, out VisualElement fill, out Label value)
        {
            var row = new VisualElement { pickingMode = PickingMode.Ignore };
            row.AddToClassList("lt-row");

            VisualElement icon = MakeIcon(iconName, 32f);
            if (icon != null)
            {
                icon.style.marginRight = 10;
                row.Add(icon);
            }
            else
            {
                row.Add(MakeLabel(fallbackTag, "lt-tag"));
            }

            var track = new VisualElement { pickingMode = PickingMode.Ignore };
            track.AddToClassList("lt-track");
            fill = new VisualElement { pickingMode = PickingMode.Ignore };
            fill.AddToClassList("lt-fill");
            if (!string.IsNullOrEmpty(fillClass)) fill.AddToClassList(fillClass);
            track.Add(fill);

            var shine = new VisualElement { pickingMode = PickingMode.Ignore };
            shine.AddToClassList("lt-shine");
            track.Add(shine);

            value = MakeLabel("", "lt-value");
            if (showValue) track.Add(value);

            row.Add(track);
            return row;
        }

        private void BuildStatusPlate(VisualElement root)
        {
            // 기력(스태미나): 예전에는 오른쪽 미니맵 아래 판이라 달리는 중에 보기 어려웠다.
            // 이제 캐릭터 머리 위 체력 막대 바로 밑에 얇은 막대로 따라다닌다 (가득 차 있고 안 달리면 사라진다).
            _statusPlate = new VisualElement { pickingMode = PickingMode.Ignore };
            _statusPlate.style.position = Position.Absolute;
            _statusPlate.style.flexDirection = FlexDirection.Row;
            _statusPlate.style.alignItems = Align.Center;
            _statusPlate.style.width = 168;
            _statusPlate.style.height = 18;

            VisualElement bolt = MakeIcon("bolt", 20f);
            if (bolt != null)
            {
                bolt.style.marginLeft = 7;
                bolt.style.marginRight = 11;
                _statusPlate.Add(bolt);
            }
            else _statusPlate.Add(MakeLabel("SP", "lt-tag"));

            var track = new VisualElement { pickingMode = PickingMode.Ignore };
            track.AddToClassList("lt-track");
            track.style.height = 11;
            track.style.flexGrow = 1;
            track.style.borderTopLeftRadius = track.style.borderTopRightRadius = track.style.borderBottomLeftRadius = track.style.borderBottomRightRadius = 6;
            _spFill = new VisualElement { pickingMode = PickingMode.Ignore };
            _spFill.AddToClassList("lt-fill");
            _spFill.AddToClassList("lt-fill-sp");
            _spFill.style.borderTopLeftRadius = _spFill.style.borderTopRightRadius = _spFill.style.borderBottomLeftRadius = _spFill.style.borderBottomRightRadius = 5;
            track.Add(_spFill);
            _statusPlate.Add(track);
            _spRow = track;
            _spValue = MakeLabel("", "lt-value");

            _statusPlate.style.display = DisplayStyle.None;
            root.Add(_statusPlate);
        }

        private void BuildTruckPlate(VisualElement root)
        {
            _truckPlate = new VisualElement { pickingMode = PickingMode.Ignore };
            _truckPlate.AddToClassList("lt-truck-plate");
            if (_skin.polyTheme && _skin.hudFade != null) Skin(_truckPlate, _skin.hudFade, 1f, Color.white);   // 투명 HUD
            else Skin(_truckPlate, _skin.panelGreyBolts);
            // 위쪽 가운데는 캐릭터 머리 위 체력과 겹치므로 왼쪽 위로 옮긴다
            _truckPlate.style.left = 30;
            _truckPlate.style.translate = new Translate(0, 0);
            _truckPlate.style.width = 420;

            _truckPlate.Add(MakeBarRow("truck", "트럭", "lt-fill-truck", true, out _truckFill, out _truckValue));
            _truckPlate.style.display = DisplayStyle.None;
            root.Add(_truckPlate);
        }

        /// <summary>캐릭터 머리 위에 따라다니는 체력: 하트 그림 + 막대 (글자 없음).</summary>
        private void BuildHpOverhead(VisualElement root)
        {
            _hpOverhead = new VisualElement { pickingMode = PickingMode.Ignore };
            _hpOverhead.style.position = Position.Absolute;
            _hpOverhead.style.flexDirection = FlexDirection.Row;
            _hpOverhead.style.alignItems = Align.Center;
            _hpOverhead.style.width = 168;
            _hpOverhead.style.height = 34;
            _hpOverhead.style.display = DisplayStyle.None;

            VisualElement heart = MakeIcon("heart", 34f);
            if (heart != null)
            {
                heart.style.marginRight = 4;
                _hpOverhead.Add(heart);
            }

            var track = new VisualElement { pickingMode = PickingMode.Ignore };
            track.AddToClassList("lt-track");
            track.style.height = 20;
            track.style.borderTopLeftRadius = track.style.borderTopRightRadius = track.style.borderBottomLeftRadius = track.style.borderBottomRightRadius = 10;
            _hpFill = new VisualElement { pickingMode = PickingMode.Ignore };
            _hpFill.AddToClassList("lt-fill");
            _hpFill.AddToClassList("lt-fill-hp");
            track.Add(_hpFill);
            var shine = new VisualElement { pickingMode = PickingMode.Ignore };
            shine.AddToClassList("lt-shine");
            track.Add(shine);
            _hpOverhead.Add(track);

            // 갑옷: 방패 그림 + 감소율 (갑옷이 없으면 숨김). 갑옷은 가방/배낭에 있기만 하면 자동으로 입는다.
            _armorBadge = new VisualElement { pickingMode = PickingMode.Ignore };
            _armorBadge.style.position = Position.Absolute;
            _armorBadge.style.left = 172; _armorBadge.style.top = 2;
            _armorBadge.style.flexDirection = FlexDirection.Row;
            _armorBadge.style.alignItems = Align.Center;
            VisualElement shield = MakeIcon("shield", 26f);
            if (shield != null) { shield.style.unityBackgroundImageTintColor = new Color(0.7f, 0.85f, 1f); _armorBadge.Add(shield); }
            _armorText = MakeLabel("", "lt-text");
            _armorText.style.fontSize = 17;
            _armorText.style.color = new Color(0.75f, 0.88f, 1f);
            _armorText.style.marginLeft = 2;
            _armorBadge.Add(_armorText);
            _armorBadge.style.display = DisplayStyle.None;
            _hpOverhead.Add(_armorBadge);

            root.Add(_hpOverhead);
        }

        private VisualElement _armorBadge;
        private Label _armorText;
        private int _shownArmorTier = -1;

        /// <summary>체력 막대 옆 갑옷 표시 + 처음 입는 순간(더 좋은 갑옷으로 바뀐 순간) 알림.</summary>
        private void UpdateArmorBadge()
        {
            if (_armorBadge == null) return;
            int tier = _stats != null ? CraftingSystem.PlayerArmor.LocalTier : 0;
            if (tier != _shownArmorTier)
            {
                if (_shownArmorTier >= 0 && tier > _shownArmorTier)
                    HudToast.Show("갑옷 착용! " + CraftingSystem.PlayerArmor.LocalSummary + "  (가방이나 배낭에 있으면 자동으로 입어요)");
                _shownArmorTier = tier;
                _armorBadge.style.display = tier > 0 ? DisplayStyle.Flex : DisplayStyle.None;
                if (tier > 0) _armorText.text = "-" + Mathf.RoundToInt(CraftingSystem.PlayerArmor.ReductionOfTier(tier) * 100f) + "%";
            }
        }

        /// <summary>기존 낮/밤 시계(반원 눈금판): 미니맵 왼쪽. 위쪽 가운데 모래시계 판과 함께 보인다.</summary>
        private void BuildDial(VisualElement root)
        {
            _dial = new DayNightDial(_fontDef);
            _dial.style.position = Position.Absolute;
            _dial.style.right = 36 + 220 + 18;   // 미니맵(오른쪽 36, 폭 220) 왼쪽
            _dial.style.top = 36;
            _dial.style.display = DisplayStyle.None;
            root.Add(_dial);
        }

        /// <summary>트럭 머리 위에 따라다니는 내구도: 트럭 그림 + 막대 (내 체력 막대와 같은 모양, 물체에 가려지지 않는다).</summary>
        private void BuildTruckOverhead(VisualElement root)
        {
            _truckOverhead = new VisualElement { pickingMode = PickingMode.Ignore };
            _truckOverhead.style.position = Position.Absolute;
            _truckOverhead.style.flexDirection = FlexDirection.Row;
            _truckOverhead.style.alignItems = Align.Center;
            _truckOverhead.style.width = 150;
            _truckOverhead.style.height = 30;
            _truckOverhead.style.display = DisplayStyle.None;

            VisualElement icon = MakeIcon("truck", 30f);
            if (icon != null)
            {
                icon.style.marginRight = 4;
                _truckOverhead.Add(icon);
            }

            var track = new VisualElement { pickingMode = PickingMode.Ignore };
            track.AddToClassList("lt-track");
            track.style.height = 18;
            track.style.borderTopLeftRadius = track.style.borderTopRightRadius = track.style.borderBottomLeftRadius = track.style.borderBottomRightRadius = 9;
            _truckOverFill = new VisualElement { pickingMode = PickingMode.Ignore };
            _truckOverFill.AddToClassList("lt-fill");
            _truckOverFill.AddToClassList("lt-fill-truck");
            track.Add(_truckOverFill);
            var shine = new VisualElement { pickingMode = PickingMode.Ignore };
            shine.AddToClassList("lt-shine");
            track.Add(shine);
            _truckOverhead.Add(track);

            root.Add(_truckOverhead);
        }

        /// <summary>화면 위쪽 가운데: 낮/밤 모래시계 판 + 그 아래 목표 문구 (J로 다시 본다).</summary>
        private void BuildBadge(VisualElement root)
        {
            _badge = new DayNightBadge(_fontDef);
            _badge.style.position = Position.Absolute;
            _badge.style.top = 14;
            _badge.style.left = new Length(50f, LengthUnit.Percent);
            _badge.style.translate = new Translate(new Length(-50f, LengthUnit.Percent), 0);
            _badge.style.display = DisplayStyle.None;
            root.Add(_badge);

        }

        /// <summary>
        /// 오른쪽 가운데: 키 안내. 튜토리얼 "기본 조작"이 알려 주는 키와 같은 순서·이름이다 (튜토리얼이 이 줄들을 강조하며 설명한다).
        /// 부활 F는 멀티플레이만.
        /// </summary>
        private void BuildKeyHints(VisualElement root)
        {
            _keyHints = new VisualElement { pickingMode = PickingMode.Ignore };
            _keyHints.style.position = Position.Absolute;
            _keyHints.style.right = 22;
            _keyHints.style.top = new Length(35f, LengthUnit.Percent);   // 줄이 늘어서 위로 (아래 가방 칸과 겹치지 않게)
            _keyHints.style.alignItems = Align.FlexEnd;

            // 키 이름은 설정 창 [조작키]에서 바꾼 값을 따른다 (KeyBindings)
            _keyHints.Add(MakeKeyHint("이동", KeyBindings.DisplayName(KeyBindings.Get(GameAction.MoveForward)) + KeyBindings.DisplayName(KeyBindings.Get(GameAction.MoveLeft)) + KeyBindings.DisplayName(KeyBindings.Get(GameAction.MoveBack)) + KeyBindings.DisplayName(KeyBindings.Get(GameAction.MoveRight))));
            _keyHints.Add(MakeKeyHint("달리기", KeyBindings.DisplayName(KeyBindings.Get(GameAction.Sprint))));
            _keyHints.Add(MakeKeyHint("점프", KeyBindings.DisplayName(KeyBindings.Get(GameAction.Jump))));
            _keyHints.Add(MakeKeyHint("채집 (꾹)", KeyBindings.DisplayName(KeyBindings.Get(GameAction.Interact))));
            _keyHints.Add(MakeKeyHint("공격 / 사용", "클릭"));
            _keyHints.Add(MakeKeyHint("트럭 메뉴", KeyBindings.DisplayName(KeyBindings.Get(GameAction.Inventory))));
            _keyHints.Add(MakeKeyHint("배낭", KeyBindings.DisplayName(KeyBindings.Get(GameAction.Backpack))));
            _keyHints.Add(MakeKeyHint("지도", "M"));
            _keyHints.Add(MakeKeyHint("임무 확인", "J"));
            _keyHints.Add(MakeKeyHint("생존 임무", "K"));
            // (탐색/부활 키는 설정 창 [조작키]의 상호작용 키를 따른다)
            // HUD는 메뉴에서 한 번 만들어지므로(그때는 아직 오프라인) 부활 안내는 항상 만들어 두고, 멀티플레이일 때만 보인다 (UpdateKeyHints)
            _reviveHint = MakeKeyHint("부활", KeyBindings.DisplayName(KeyBindings.Get(GameAction.Interact)));   // 부활은 상호작용 키 (PlayerReviver)
            _keyHints.Add(_reviveHint);
            root.Add(_keyHints);
            UpdateKeyHints();
        }

        private VisualElement _reviveHint;

        /// <summary>키 안내는 내 캐릭터가 있을 때(게임 중)만 보이고, 부활(F)은 멀티플레이에서만 보인다. 메뉴/로비에서는 숨긴다.</summary>
        private void UpdateKeyHints()
        {
            if (_keyHints == null) return;
            bool inGame = _stats != null;
            _keyHints.style.display = inGame ? DisplayStyle.Flex : DisplayStyle.None;
            if (_reviveHint != null)
                _reviveHint.style.display = LastTruck.Networking.GameLauncher.IsOnlineSession ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private VisualElement MakeKeyHint(string label, string key)
        {
            var row = new VisualElement { pickingMode = PickingMode.Ignore };
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.marginBottom = 4;

            Label text = MakeLabel(label, null);
            text.style.fontSize = 17;
            text.style.marginRight = 8;
            row.Add(text);

            var cap = new VisualElement { pickingMode = PickingMode.Ignore };
            cap.style.minWidth = 32;
            cap.style.height = 32;
            cap.style.paddingLeft = cap.style.paddingRight = 7;
            cap.style.alignItems = Align.Center;
            cap.style.justifyContent = Justify.Center;
            cap.style.backgroundColor = new Color(0.97f, 0.92f, 0.8f, 1f);
            cap.style.borderTopLeftRadius = cap.style.borderTopRightRadius = cap.style.borderBottomLeftRadius = cap.style.borderBottomRightRadius = 8;
            cap.style.borderTopWidth = cap.style.borderLeftWidth = cap.style.borderRightWidth = 2;
            cap.style.borderBottomWidth = 5;   // 키캡의 두께
            cap.style.borderTopColor = cap.style.borderLeftColor = cap.style.borderRightColor = new Color(0.55f, 0.4f, 0.24f, 1f);
            cap.style.borderBottomColor = new Color(0.55f, 0.4f, 0.24f, 1f);
            Label k = MakeLabel(key, null);
            k.style.fontSize = key.Length > 1 ? 14 : 19;
            k.style.color = new Color(0.25f, 0.16f, 0.08f, 1f);
            k.style.unityTextOutlineWidth = 0f;
            cap.Add(k);
            row.Add(cap);
            _keyRows[key] = row;
            _keyCaps[key] = cap;
            return row;
        }

        /// <summary>튜토리얼이 고른 키캡만 금빛으로 숨 쉬게 (나머지는 크림색).</summary>
        private void PaintKeyCaps(float pulse)
        {
            foreach (var kv in _keyCaps)
            {
                bool lit = _litKeys.Contains(kv.Key);
                kv.Value.style.backgroundColor = lit ? Color.Lerp(KeyCapCream, KeyCapGold, 0.45f + 0.55f * pulse) : KeyCapCream;
                kv.Value.style.scale = new Scale(lit ? new Vector3(1f + 0.08f * pulse, 1f + 0.08f * pulse, 1f) : Vector3.one);
            }
        }

        private void BuildToast(VisualElement root)
        {
            _toast = new VisualElement { pickingMode = PickingMode.Ignore };
            _toast.AddToClassList("lt-toast");
            // 원신풍: 판 대신 양 끝이 사라지는 그늘 띠 위에 글자만
            if (_skin.polyTheme && _skin.hudBand != null) Skin(_toast, _skin.hudBand, 1f, Color.white);
            else Skin(_toast, _skin.panelBrownDark, 0.5f, new Color(0.7f, 0.58f, 0.5f, 1f));
            _toastText = MakeLabel("", "lt-toast-text");
            _toast.Add(_toastText);
            _toast.style.opacity = 0f;
            root.Add(_toast);
        }

        // ------------------------------------------------------------------ 외부에서 부르는 함수

        /// <summary>아래쪽 가운데에 잠깐 문구를 띄운다. HUD가 준비되지 않았으면 false (호출한 쪽이 예전 방식으로 보여 준다).</summary>
        public static bool TryShowToast(string message, float seconds)
        {
            if (!IsReady || string.IsNullOrEmpty(message)) return false;
            _instance._toastText.text = message;
            _instance._toast.style.opacity = 1f;
            _instance._toastUntil = Time.unscaledTime + seconds;
            return true;
        }

        // ------------------------------------------------------------------ 갱신

        private void Update()
        {
            if (!_built) return;
            if (_litKeys.Count > 0) PaintKeyCaps(0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 5f));

            if (Time.unscaledTime >= _nextResolve)
            {
                _nextResolve = Time.unscaledTime + 0.5f;
                Resolve();
                UpdateKeyHints();
            }

            UpdateStatus();
            UpdateHpOverhead();
            UpdateArmorBadge();
            UpdateDial();
            if (_weatherKit != null) _weatherKit.Tick();
            if (_achievements != null) _achievements.Tick();
            if (_nurseDowned != null) _nurseDowned.Tick();
            UpdateTruck();
            UpdateDirection();
            UpdateToast();
            UpdateEnding();
        }

        private void Resolve()
        {
            if (_stats == null)
            {
                var local = LastTruck.Networking.NetworkPlayer.Local;
                if (local != null)
                    _stats = local.GetComponentInChildren<PlayerStats>(true);
                if (_stats == null && !LastTruck.Networking.GameLauncher.IsOnlineSession)
                    _stats = FindFirstObjectByType<PlayerStats>();

                if (_stats != null)
                {
                    _legacyHidden = false;   // 새 게임(새 캐릭터): 그 게임 씬의 예전 체력 막대를 다시 숨긴다 (HUD는 게임이 바뀌어도 남는다)
                    var list = new System.Collections.Generic.List<Renderer>();
                    foreach (Renderer r in _stats.GetComponentsInChildren<Renderer>(true))
                        if (r is SkinnedMeshRenderer || r is MeshRenderer) list.Add(r);
                    _bodyRenderers = list.ToArray();
                }
            }

            if (_truck == null)
                _truck = FindFirstObjectByType<TruckInformation>();

            // 예전 uGUI 체력 막대(PlayerHPUI)와 그것을 복사해 만든 예전 스태미나 막대(PlayerStamina)는
            // 이 HUD(머리 위 체력 + 미니맵 아래 SP 판)가 대신하므로 숨긴다.
            // 한 번만 찾으면 나중에 생긴 복사본이나 다시 켜진 막대를 놓치므로 Resolve 때마다(0.5초) 확인한다.
            if (_stats != null) HideLegacyBars();
        }

        private void HideLegacyBars()
        {
            foreach (PlayerHPUI legacy in FindObjectsByType<PlayerHPUI>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (legacy == null) continue;
                Transform root = legacy.transform.parent != null ? legacy.transform.parent : legacy.transform;
                if (root.gameObject.activeSelf) root.gameObject.SetActive(false);

                // 같은 부모 밑에 복사된 예전 스태미나 막대
                Transform stamina = root.parent != null ? root.parent.Find("PlayerStamina") : null;
                if (stamina != null && stamina.gameObject.activeSelf) stamina.gameObject.SetActive(false);
            }
            _legacyHidden = true;
        }

        private static void SetFill(VisualElement fill, float ratio)
        {
            fill.style.width = new Length(Mathf.Clamp01(ratio) * 100f, LengthUnit.Percent);
        }

        private void UpdateStatus()
        {
            // 위치는 UpdateHpOverhead가 체력 막대 밑으로 맞춘다 (체력 막대가 안 보이면 같이 숨긴다)
            PlayerStamina st = PlayerStamina.Instance;
            if (_stats == null || st == null) { _spAlpha = 0f; _statusPlate.style.opacity = 0f; return; }

            float sr = st.Max > 0f ? st.Current / st.Max : 0f;
            SetFill(_spFill, sr);
            _spFill.EnableInClassList("lt-fill-tired", st.Exhausted);

            // 가득 차 있고 안 달릴 때는 사라진다 (원신처럼 쓸 때만 보인다). 지쳤으면 깜빡인다.
            float target = (sr >= 0.999f && !PlayerStamina.Sprinting) ? 0f : 1f;
            _spAlpha = Mathf.MoveTowards(_spAlpha, target, Time.unscaledDeltaTime * (target > _spAlpha ? 6f : 2f));
            float blink = st.Exhausted ? 0.55f + 0.45f * Mathf.Abs(Mathf.Sin(Time.unscaledTime * 6f)) : 1f;
            _statusPlate.style.opacity = _spAlpha * blink;
        }

        private void UpdateHpOverhead()
        {
            Camera cam = Camera.main;
            if (_stats == null || cam == null || _hudRoot == null || _hudRoot.panel == null)
            {
                _hpOverhead.style.display = DisplayStyle.None;
                _statusPlate.style.display = DisplayStyle.None;
                return;
            }

            // 머리 위: 캐릭터 몸(렌더러)의 맨 위 + 조금. 렌더러를 못 찾으면 발 위치 기준 고정 높이.
            Vector3 world = _stats.transform.position + Vector3.up * OverheadHeight;
            if (_bodyRenderers != null && _bodyRenderers.Length > 0)
            {
                float top = float.MinValue;
                foreach (Renderer r in _bodyRenderers)
                    if (r != null && r.enabled && r.gameObject.activeInHierarchy) top = Mathf.Max(top, r.bounds.max.y);
                if (top > float.MinValue)
                    world = new Vector3(_stats.transform.position.x, top + 0.15f, _stats.transform.position.z);
            }
            Vector3 viewport = cam.WorldToViewportPoint(world);
            if (viewport.z <= 0f)
            {
                _hpOverhead.style.display = DisplayStyle.None;
                _statusPlate.style.display = DisplayStyle.None;
                return;
            }

            Vector2 p = RuntimePanelUtils.CameraTransformWorldToPanel(_hudRoot.panel, world, cam);
            _hpOverhead.style.display = DisplayStyle.Flex;
            _hpOverhead.style.left = p.x - 84f;
            // 카메라가 가까워 머리가 화면 위로 나가도 막대는 보이게 (화면 맨 위에 붙인다).
            // 단, 위쪽 가운데의 낮/밤 시계판과 겹치면 시계판 바로 아래로 내린다.
            float minTop = 6f;
            if (_badge != null && _badge.resolvedStyle.display != DisplayStyle.None)
            {
                Rect b = _badge.worldBound;
                if (b.width > 1f && p.x + 84f > b.xMin && p.x - 84f < b.xMax)
                    minTop = b.yMax + 6f;
            }
            float hpTop = Mathf.Max(minTop, p.y - 34f);
            _hpOverhead.style.top = hpTop;

            // 기력 막대: 체력 막대 바로 밑
            _statusPlate.style.display = DisplayStyle.Flex;
            _statusPlate.style.left = p.x - 84f;
            _statusPlate.style.top = hpTop + 33f;

            float max = Mathf.Max(1f, _stats.MaxHealth);
            float ratio = Mathf.Clamp01(_stats.currentHealth / max);
            SetFill(_hpFill, ratio);
            // 체력이 25% 아래면 막대가 깜빡인다
            _hpFill.style.opacity = ratio < 0.25f ? 0.65f + 0.35f * Mathf.Abs(Mathf.Sin(Time.unscaledTime * 5f)) : 1f;
        }

        private void UpdateDial()
        {
            GameManager gm = GameManager.Instance;
            if (gm == null || gm.IsWaitingForNetworkStart)
            {
                _badge.style.display = DisplayStyle.None;
                _dial.style.display = DisplayStyle.None;
                _mission.SetVisible(false);
                return;
            }
            // 트럭 창/배낭 창이 열려 있으면 왼쪽 위 임무 추적기를 숨긴다 (투명 HUD라 창 뒤로 글자가 비쳐 보였다)
            bool windowOpen = CraftingSystem.GameUIController.Instance != null && CraftingSystem.GameUIController.Instance.IsPopupOpen;
            _mission.SetVisible(!windowOpen);
            _badge.style.display = DisplayStyle.Flex;
            // 반원 시계는 위쪽 가운데 모래시계 판과 내용이 겹쳐서 뺐다 (시간/일차/밤 진행은 모래시계 판 하나로 본다)
            _dial.style.display = DisplayStyle.None;

            if (gm.CurrentPhase == GameManager.GamePhase.Day)
            {
                float total = gm.DayDurationSeconds;
                float progress = total > 0f ? 1f - Mathf.Clamp01(gm.DayTimeRemaining / total) : 0f;
                int secs = Mathf.CeilToInt(Mathf.Max(0f, gm.DayTimeRemaining));
                string time = (secs / 60).ToString("00") + ":" + (secs % 60).ToString("00");
                bool warn = gm.DayTimeRemaining <= 30f;   // 해가 지기 30초 전: 빨갛게 깜빡여서 밤이 오는 것을 알린다
                _badge.SetState(false, gm.CurrentCycle, progress, time, warn);
                _dial.SetState(progress, false, time, gm.CurrentCycle);
            }
            else
            {
                // 밤: 생존 조건의 진행 (처치 수 / 버틴 시간 / 보스·웨이브 수)
                LastTruck.SurvivalDirector.View view = LastTruck.SurvivalDirector.GetView(gm);
                _badge.SetState(true, gm.CurrentCycle, view.progress, view.progressText, false);
                _dial.SetState(view.progress, true, view.shortText, gm.CurrentCycle);
            }

            // 새 게임이 시작됐으면(게임 매니저가 바뀜) 지난 게임의 낮/밤 기억을 지운다.
            // HUD는 게임이 끝나도 남아서, 안 지우면 두 번째 게임의 1일차 임무 카드/무전이 나오지 않는다.
            if (gm != _lastGm) { _lastGm = gm; _lastCycle = -1; }

            // 임무 UI: 낮/밤이 바뀌면 목표 글이 갈아 끼워지고 무전 대사가 나온다. J를 누르면 대사를 다시 들려준다.
            bool changed = gm.CurrentPhase != _lastPhase || gm.CurrentCycle != _lastCycle;
            if (changed)
            {
                _lastPhase = gm.CurrentPhase;
                _lastCycle = gm.CurrentCycle;
                _mission.SetObjective(ObjectiveText(gm), true);
                _mission.ShowBeat(LastTruck.StoryDirector.BeatFor(gm));
                _mission.PeekCard(8f);   // 낮/밤이 바뀌면 임무 카드를 잠깐 열어 보여 준다
            }
            else
            {
                // 밤 쿼터처럼 숫자가 바뀌는 목표는 조용히 갱신한다
                _mission.SetObjective(ObjectiveText(gm), false);
                if (Input.GetKeyDown(KeyCode.J)) _mission.ShowBeat(LastTruck.StoryDirector.BeatFor(gm));
            }
            if (Input.GetKeyDown(KeyCode.K)) _mission.ToggleCard();   // 생존 임무 카드 열기/닫기

            _mission.Tick(gm);
        }

        private static string ObjectiveText(GameManager gm)
        {
            // 임무 카드의 조건 제목: 오늘 밤(낮에는 예고) 생존 조건
            return LastTruck.SurvivalDirector.Title(LastTruck.SurvivalDirector.KindFor(gm.CurrentCycle));
        }

        // ------------------------------------------------------------------ 엔딩 (탈출 성공)

        private VisualElement _ending;
        private bool _endingPausedTime;
        private float _endingPrevTimeScale = 1f;

        /// <summary>전체 화면 엔딩. Enter/Space를 누르면 닫고 게임을 이어서 한다 (싱글플레이).</summary>
        public static void ShowEnding(string title, string body, string hint)
        {
            if (_instance == null || !_instance._built) return;
            _instance.BuildEnding(title, body, hint);
        }

        private void BuildEnding(string title, string body, string hint)
        {
            if (_ending != null) _ending.RemoveFromHierarchy();

            _ending = new VisualElement { pickingMode = PickingMode.Position };
            _ending.style.position = Position.Absolute;
            _ending.style.left = _ending.style.top = _ending.style.right = _ending.style.bottom = 0;
            _ending.style.backgroundColor = new Color(0.02f, 0.04f, 0.07f, 0.86f);
            _ending.style.alignItems = Align.Center;
            _ending.style.justifyContent = Justify.Center;

            Label t = MakeLabel(title, null);
            t.style.fontSize = 72;
            t.style.color = new Color(0.55f, 1f, 0.72f, 1f);
            t.style.marginBottom = 26;
            _ending.Add(t);

            Label b = MakeLabel(body, null);
            b.style.fontSize = 24;
            b.style.color = new Color(0.9f, 0.94f, 1f, 1f);
            b.style.whiteSpace = WhiteSpace.Normal;
            b.style.unityTextAlign = TextAnchor.MiddleCenter;
            b.style.maxWidth = 860;
            b.style.marginBottom = 34;
            _ending.Add(b);

            Label h = MakeLabel(hint, null);
            h.style.fontSize = 20;
            h.style.color = new Color(0.7f, 0.76f, 0.86f, 1f);
            _ending.Add(h);

            _hudRoot.Add(_ending);

            _endingPrevTimeScale = Time.timeScale;
            Time.timeScale = 0f;
            _endingPausedTime = true;
        }

        private void UpdateEnding()
        {
            if (_ending == null) return;
            if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter) || Input.GetKeyDown(KeyCode.Space))
            {
                _ending.RemoveFromHierarchy();
                _ending = null;
                if (_endingPausedTime) Time.timeScale = _endingPrevTimeScale <= 0f ? 1f : _endingPrevTimeScale;
                _endingPausedTime = false;
            }
        }

        private void UpdateTruck()
        {
            // 예전 구석 판은 쓰지 않는다: 트럭 내구도는 트럭 머리 위를 따라다니는 작은 막대로 보여 준다 (UI라서 물체에 가려지지 않는다)
            _truckPlate.style.display = DisplayStyle.None;

            Camera cam = Camera.main;
            if (_truck == null || cam == null || _hudRoot == null || _hudRoot.panel == null)
            {
                _truckOverhead.style.display = DisplayStyle.None;
                return;
            }

            // 트럭 맨 위(적재함 아치/포탑 포함)를 가끔 다시 잰다
            if (float.IsNaN(_truckTop) || Time.unscaledTime >= _nextTruckBounds)
            {
                _nextTruckBounds = Time.unscaledTime + 1f;
                float top = float.MinValue;
                foreach (Renderer r in _truck.GetComponentsInChildren<Renderer>())
                {
                    if (r is ParticleSystemRenderer || r is LineRenderer || r is TrailRenderer || !r.enabled) continue;
                    top = Mathf.Max(top, r.bounds.max.y);
                }
                _truckTop = top > float.MinValue ? top : _truck.transform.position.y + 3.5f;
            }

            Vector3 world = new Vector3(_truck.transform.position.x, _truckTop + 0.45f, _truck.transform.position.z);
            Vector3 viewport = cam.WorldToViewportPoint(world);
            if (viewport.z <= 0f)
            {
                _truckOverhead.style.display = DisplayStyle.None;
                return;
            }

            // 내가 트럭에 타고 있으면 내 체력 막대와 겹치므로 더 위에 둔다
            if (_seatedPose == null && _stats != null) _seatedPose = _stats.GetComponent<SeatedPose>();
            float lift = _seatedPose != null && _seatedPose.IsSeated ? 72f : 36f;
            // "[Tab] 트럭 거점" 안내가 같은 자리에 떠 있으면 그 위로 비킨다
            var ui = CraftingSystem.GameUIController.Instance;
            if (ui != null && ui.TruckHintVisible) lift += 64f;

            Vector2 p = RuntimePanelUtils.CameraTransformWorldToPanel(_hudRoot.panel, world, cam);
            float panelW = _hudRoot.layout.width > 1f ? _hudRoot.layout.width : Screen.width;
            float panelH = _hudRoot.layout.height > 1f ? _hudRoot.layout.height : Screen.height;
            // 트럭이 화면 밖으로 나가면 막대 대신 방향 표시(DirectionHud)가 어느 쪽인지 알려 준다 (타고 있을 때는 막대를 남긴다)
            bool riding = _seatedPose != null && _seatedPose.IsSeated;
            if (!riding && (viewport.x < 0f || viewport.x > 1f || viewport.y < 0f || viewport.y > 1f)
                && _stats != null && (_stats.transform.position - _truck.transform.position).sqrMagnitude > 14f * 14f)
            {
                _truckOverhead.style.display = DisplayStyle.None;
                return;
            }
            _truckOverhead.style.display = DisplayStyle.Flex;
            _truckOverhead.style.left = Mathf.Clamp(p.x - 75f, 8f, panelW - 158f);
            _truckOverhead.style.top = Mathf.Clamp(p.y - lift, 8f, panelH - 40f);

            float max = Mathf.Max(1f, _truck.MaxDurability);
            float cur = _truck.CurrentDurability;
            float ratio = Mathf.Clamp01(cur / max);
            SetFill(_truckOverFill, ratio);

            // 많이 부서질수록 초록 → 노랑 → 빨강, 25% 아래에서는 깜빡임
            Color c = ratio > 0.5f
                ? Color.Lerp(new Color(0.95f, 0.78f, 0.22f), new Color(0.36f, 0.80f, 0.34f), (ratio - 0.5f) * 2f)
                : Color.Lerp(new Color(0.92f, 0.26f, 0.22f), new Color(0.95f, 0.78f, 0.22f), ratio * 2f);
            _truckOverFill.style.backgroundColor = c;
            _truckOverFill.style.opacity = ratio < 0.25f ? 0.65f + 0.35f * Mathf.Abs(Mathf.Sin(Time.unscaledTime * 4f)) : 1f;
        }

        /// <summary>트럭/동료가 있는 방향 (화면 밖이면 둘레에 화살촉 + 거리).</summary>
        private void UpdateDirection()
        {
            if (_direction == null) return;
            var local = LastTruck.Networking.NetworkPlayer.Local;
            bool seated = (_seatedPose != null && _seatedPose.IsSeated) || (local != null && local.IsSeated);
            _direction.Tick(_stats != null ? _stats.transform : null, _truck != null ? _truck.transform : null, _truckTop, seated);
        }

        private void UpdateToast()
        {
            float left = _toastUntil - Time.unscaledTime;
            if (left <= 0f)
            {
                if (_toast.resolvedStyle.opacity > 0f) _toast.style.opacity = 0f;
                return;
            }
            _toast.style.opacity = Mathf.Clamp01(left / 0.4f);
            CenterToastOnScreen();
        }

        /// <summary>안내 문구를 화면 가로 정중앙에 맞춘다 (문구 길이가 바뀌어도, 부모 영역이 화면보다 좁아도).</summary>
        private void CenterToastOnScreen()
        {
            if (_toast == null || _toast.panel == null || _toast.parent == null) return;
            float screenWidth = _toast.panel.visualTree.layout.width;
            float width = _toast.layout.width;
            if (float.IsNaN(screenWidth) || float.IsNaN(width) || width <= 0f) return;
            _toast.style.translate = new Translate(0, 0);
            _toast.style.left = (screenWidth - width) * 0.5f - _toast.parent.worldBound.x;
        }
    }
}
