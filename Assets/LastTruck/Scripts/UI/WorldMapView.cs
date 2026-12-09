using System.Collections.Generic;
using CraftingSystem;
using UnityEngine;
using UnityEngine.UIElements;

namespace LastTruck
{
    /// <summary>
    /// M 키로 여는 전체 지도 (UI Toolkit, 오버레이 패널).
    ///  - 처음부터 탐사할 수 있는 곳의 윤곽이 어둡게 보이고(못 가는 곳은 검은색), 가 본 곳은 밝아진다 (WorldMapData 탐색 기록).
    ///  - 오른쪽 패널: 지도에 표시할 것 고르기(미니맵과 같은 설정 MinimapFilter) + 범례.
    ///  - 동굴 천장·땅 아래에 묻힌 자원은 테두리 마름모 + ▼ 표시로 "지하"임을 알려 준다 (마우스를 올리면 깊이).
    ///  - 드래그로 이동, 휠로 확대/축소, M/Esc로 닫기. 여는 동안 캐릭터는 멈추고 커서가 풀린다 (설정 창과 같은 방식).
    /// </summary>
    public class WorldMapView : MonoBehaviour
    {
        private const string OverlaySettingsPath = "UI/LastTruckOverlayPanelSettings";

        private static WorldMapView _instance;
        private static int _closedFrame = -10;

        public static bool IsOpen => _instance != null && _instance._open;
        /// <summary>지도가 열려 있거나 방금 닫혔다 (같은 Esc로 게임 메뉴가 열리지 않게).</summary>
        public static bool IsBlockingInput => IsOpen || Time.frameCount <= _closedFrame + 1;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Boot()
        {
            if (_instance != null) return;
            var go = new GameObject("UIDocument_WorldMap");
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<WorldMapView>();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() { _instance = null; _closedFrame = -10; }

        // ---------------------------------------------------------------- 색

        private static readonly Color Gold = new Color(0.84f, 0.75f, 0.55f, 1f);
        private static readonly Color Cream = new Color(0.98f, 0.94f, 0.86f, 1f);
        private static readonly Color Muted = new Color(0.86f, 0.80f, 0.68f, 1f);
        private static readonly Color PlayerColor = new Color(0.3f, 0.85f, 1f);
        private static readonly Color MateColor = new Color(0.45f, 1f, 0.5f);
        private static readonly Color DownedColor = new Color(1f, 0.3f, 0.25f);
        private static readonly Color TruckColor = new Color(1f, 0.69f, 0.16f);

        // ---------------------------------------------------------------- 상태

        private UIDocument _doc;
        private bool _built, _open;
        private VisualElement _root, _viewport, _content, _mapImg, _fogImg, _labels, _player, _truck, _matesLayer;
        private MarkerLayer _markers;
        private Label _tooltip, _explored, _undergroundSummary;
        private readonly List<VisualElement> _chips = new List<VisualElement>();
        private readonly List<Label> _chipCounts = new List<Label>();
        private readonly List<Label> _placeLabels = new List<Label>();
        private readonly Dictionary<int, VisualElement> _mates = new Dictionary<int, VisualElement>();
        private StyleFontDefinition _font;

        private float _ppm = 2f;            // 화면 픽셀 / 월드 m
        private Vector2 _offset;            // 지도 왼쪽 위 모서리의 뷰포트 안 위치 (px)
        private bool _needCenter = true;
        private bool _dragging;
        private Vector2 _dragStart, _offsetStart;
        private float _nextRebuild;
        private int _builtVersion = -1;

        private struct Mark
        {
            public Vector2 world;     // (x, z)
            public Color color;
            public byte kind;         // 0 땅 위 자원, 1 지하 자원, 2 보물상자, 3 작은 채집물(나무/돌/풀)
            public float depth;
            public string label;
        }
        private readonly List<Mark> _marks = new List<Mark>();

        // ---------------------------------------------------------------- 열기/닫기

        private void Update()
        {
            bool typing = Networking.ChatHud.IsTyping;
            if (_open)
            {
                if (!typing && (Input.GetKeyDown(KeyCode.M) || Input.GetKeyDown(KeyCode.Escape))) { Close(); return; }
                if (CraftingSystem.GatherRules.Player == null) { Close(); return; }
                Tick();
                return;
            }

            if (typing || !Input.GetKeyDown(KeyCode.M)) return;
            if (!CanOpen()) return;
            Open();
        }

        private static bool CanOpen()
        {
            if (CraftingSystem.GatherRules.Player == null) return false;
            if (Object.FindFirstObjectByType<MinimapUI>() == null) return false;   // 게임 화면이 아님 (로비 등)
            GameUIController ui = GameUIController.Instance;
            if (ui != null && ui.IsPopupOpen) return false;                          // 트럭 창, 설정, 튜토리얼 카드
            if (TruckRadialMenu.IsOpen) return false;
            if (Networking.NetworkGameState.IsGameOver) return false;
            return true;
        }

        private void Open()
        {
            if (!_built) Build();
            if (!_built) return;
            _open = true;
            _root.style.display = DisplayStyle.Flex;
            _needCenter = true;
            _builtVersion = -1;
            _nextRebuild = 0f;
            SetPlayerUiOpen(true);
            LastTruck.Audio.Sfx.Play("ui_open", 0.6f, 1f, 0.1f);
            RefreshFilter();
            Tick();
        }

        private void Close()
        {
            if (!_open) return;
            _open = false;
            _closedFrame = Time.frameCount;
            _dragging = false;
            if (_root != null) _root.style.display = DisplayStyle.None;
            if (_tooltip != null) _tooltip.style.display = DisplayStyle.None;
            SetPlayerUiOpen(false);
        }

        private static void SetPlayerUiOpen(bool open)
        {
            GameObject player = CraftingSystem.GatherRules.Player;
            if (player == null) return;
            var move = player.GetComponent<PlayerMove>();
            if (move == null) return;
            if (!open && GameUIController.Instance != null && GameUIController.Instance.IsOwnPopupOpen) return;
            move.IsUIOpen = open;
            if (!open) move.LockCursorAfterMap();
        }

        private void OnDisable() { if (_open) Close(); }

        // ---------------------------------------------------------------- 만들기

        private void Build()
        {
            PanelSettings settings = Resources.Load<PanelSettings>(OverlaySettingsPath);
            if (settings == null) { Debug.LogWarning("[WorldMapView] 오버레이 패널 설정이 없어 지도를 만들 수 없습니다."); return; }
            LastTruckUiSkin skin = LastTruckUiSkin.Get();

            _doc = gameObject.AddComponent<UIDocument>();
            _doc.panelSettings = settings;
            _doc.sortingOrder = 40;   // 설정(50)·튜토리얼(80) 아래, 알림(0)·트럭 경보(30) 위

            StyleFontDefinition? shared = LastTruckHud.SharedFont;
            _font = shared.HasValue ? shared.Value
                : (skin != null && skin.font != null ? new StyleFontDefinition(skin.font) : new StyleFontDefinition(StyleKeyword.Null));

            VisualElement docRoot = _doc.rootVisualElement;
            _root = new VisualElement();
            _root.style.position = Position.Absolute;
            _root.style.left = 0; _root.style.top = 0; _root.style.right = 0; _root.style.bottom = 0;
            _root.style.backgroundColor = new Color(0.02f, 0.03f, 0.06f, 0.9f);
            _root.style.display = DisplayStyle.None;
            docRoot.Add(_root);

            var body = new VisualElement();
            body.style.position = Position.Absolute;
            body.style.left = Length.Percent(2.5f); body.style.right = Length.Percent(2.5f);
            body.style.top = Length.Percent(4f); body.style.bottom = Length.Percent(4f);
            body.style.flexDirection = FlexDirection.Row;
            _root.Add(body);

            BuildViewport(body);
            BuildSidebar(body, skin);

            MinimapFilter.Changed += OnFilterChanged;
            _built = true;
        }

        private void OnDestroy() { MinimapFilter.Changed -= OnFilterChanged; }

        private void OnFilterChanged()
        {
            RefreshFilter();
            _builtVersion = -1;
            _nextRebuild = 0f;
        }

        private void BuildViewport(VisualElement body)
        {
            _viewport = new VisualElement();
            _viewport.style.flexGrow = 1;
            _viewport.style.overflow = Overflow.Hidden;
            _viewport.style.backgroundColor = Color.black;   // 지도 밖도 못 가는 곳과 같은 검은색
            Round(_viewport, 18f);
            Border(_viewport, 3f, new Color(0.84f, 0.75f, 0.55f, 0.85f));
            body.Add(_viewport);

            _content = new VisualElement { pickingMode = PickingMode.Ignore };
            _content.style.position = Position.Absolute;
            _viewport.Add(_content);

            _mapImg = Fill(new VisualElement { pickingMode = PickingMode.Ignore });
            Texture2D map = WorldMapData.MapTexture;
            if (map != null) _mapImg.style.backgroundImage = new StyleBackground(map);
            else _mapImg.style.backgroundColor = new Color(0.25f, 0.3f, 0.22f);
            _mapImg.style.unityBackgroundScaleMode = ScaleMode.StretchToFill;
            _content.Add(_mapImg);

            _fogImg = Fill(new VisualElement { pickingMode = PickingMode.Ignore });
            _fogImg.style.backgroundImage = new StyleBackground(WorldMapData.FogTexture);
            _fogImg.style.unityBackgroundScaleMode = ScaleMode.StretchToFill;
            _content.Add(_fogImg);

            _labels = Fill(new VisualElement { pickingMode = PickingMode.Ignore });
            _content.Add(_labels);
            foreach (WorldMapData.Place p in WorldMapData.Places)
            {
                var l = MakeLabel(p.name, p.big ? 22 : 16, p.big ? Cream : Muted);
                l.style.position = Position.Absolute;
                l.style.unityTextOutlineWidth = 1.6f;
                l.style.letterSpacing = p.big ? 2f : 0f;
                l.userData = p;
                _labels.Add(l);
                _placeLabels.Add(l);
            }

            _markers = new MarkerLayer(this);
            Fill(_markers);
            _content.Add(_markers);

            _matesLayer = Fill(new VisualElement { pickingMode = PickingMode.Ignore });
            _content.Add(_matesLayer);

            _truck = new VisualElement { pickingMode = PickingMode.Ignore };
            _truck.style.position = Position.Absolute;
            _truck.style.width = 34; _truck.style.height = 34;
            Sprite truckIcon = UiIcons.Get("truck");
            if (truckIcon != null)
            {
                _truck.style.backgroundImage = new StyleBackground(truckIcon);
                _truck.style.unityBackgroundImageTintColor = TruckColor;
                _truck.style.unityBackgroundScaleMode = ScaleMode.ScaleToFit;
            }
            else { _truck.style.backgroundColor = TruckColor; Round(_truck, 17f); }
            _content.Add(_truck);

            _player = new Arrow(PlayerColor) { pickingMode = PickingMode.Ignore };
            _player.style.position = Position.Absolute;
            _player.style.width = 26; _player.style.height = 26;
            _content.Add(_player);

            // 위 왼쪽: 제목 + 탐색률
            var head = new VisualElement { pickingMode = PickingMode.Ignore };
            head.style.position = Position.Absolute;
            head.style.left = 22; head.style.top = 16;
            head.Add(MakeLabel("지도", 34, Cream));
            _explored = MakeLabel("", 17, Muted);
            head.Add(_explored);
            _viewport.Add(head);

            // 아래 왼쪽: 조작 안내
            var hint = MakeLabel("드래그: 이동   ·   휠: 확대/축소   ·   M / Esc: 닫기", 16, Muted);
            hint.style.position = Position.Absolute;
            hint.style.left = 22; hint.style.bottom = 14;
            _viewport.Add(hint);

            // 아래 오른쪽: 확대/축소, 내 위치, 트럭
            var tools = new VisualElement { pickingMode = PickingMode.Ignore };
            tools.style.position = Position.Absolute;
            tools.style.right = 16; tools.style.bottom = 14;
            tools.style.flexDirection = FlexDirection.Row;
            tools.Add(ToolButton("+", () => ZoomAt(ViewportCenter(), 1.35f)));
            tools.Add(ToolButton("−", () => ZoomAt(ViewportCenter(), 1f / 1.35f)));
            tools.Add(ToolButton("내 위치", () => CenterOnWorld(PlayerPos())));
            tools.Add(ToolButton("트럭", () => { Transform t = TruckTransform(); if (t != null) CenterOnWorld(t.position); }));
            _viewport.Add(tools);

            _tooltip = MakeLabel("", 17, Cream);
            _tooltip.style.position = Position.Absolute;
            _tooltip.style.paddingLeft = 10; _tooltip.style.paddingRight = 10;
            _tooltip.style.paddingTop = 5; _tooltip.style.paddingBottom = 5;
            _tooltip.style.backgroundColor = new Color(0.06f, 0.07f, 0.11f, 0.92f);
            Round(_tooltip, 8f);
            Border(_tooltip, 1.5f, new Color(0.84f, 0.75f, 0.55f, 0.7f));
            _tooltip.style.display = DisplayStyle.None;
            _viewport.Add(_tooltip);

            _viewport.RegisterCallback<WheelEvent>(OnWheel);
            _viewport.RegisterCallback<PointerDownEvent>(OnPointerDown);
            _viewport.RegisterCallback<PointerMoveEvent>(OnPointerMove);
            _viewport.RegisterCallback<PointerUpEvent>(OnPointerUp);
            _viewport.RegisterCallback<PointerLeaveEvent>(_ => { if (!_dragging) _tooltip.style.display = DisplayStyle.None; });
            _viewport.RegisterCallback<GeometryChangedEvent>(_ => { if (_needCenter) CenterInitial(); else ClampAndApply(); });
        }

        private void BuildSidebar(VisualElement body, LastTruckUiSkin skin)
        {
            var side = new VisualElement();
            side.style.width = 360;
            side.style.marginLeft = 16;
            side.style.paddingLeft = 18; side.style.paddingRight = 18;
            side.style.paddingTop = 18; side.style.paddingBottom = 18;
            if (skin != null && skin.panelBrownDark != null) UiToolkitSkin.Slice(side, skin.panelBrownDark, 0.45f, Color.white);
            else { side.style.backgroundColor = new Color(0.16f, 0.12f, 0.08f, 0.95f); Round(side, 14f); }
            body.Add(side);

            side.Add(SectionTitle("지도에 표시할 것"));
            var sub = MakeLabel("누르면 켜지고 꺼져요. 미니맵에도 같이 적용돼요.", 14, Muted);
            sub.style.marginBottom = 8;
            sub.style.whiteSpace = WhiteSpace.Normal;
            side.Add(sub);

            var grid = new VisualElement();
            grid.style.flexDirection = FlexDirection.Row;
            grid.style.flexWrap = Wrap.Wrap;
            side.Add(grid);

            ItemCatalog catalog = ItemCatalog.GetOrCreate();
            for (int i = 0; i < MinimapFilter.Categories.Length; i++)
            {
                int idx = i;
                MinimapFilter.Category cat = MinimapFilter.Categories[i];
                var chip = new VisualElement();
                chip.style.flexDirection = FlexDirection.Row;
                chip.style.alignItems = Align.Center;
                chip.style.width = 155; chip.style.height = 38;
                chip.style.marginRight = 6; chip.style.marginBottom = 6;
                chip.style.paddingLeft = 8; chip.style.paddingRight = 8;
                Round(chip, 7f);
                Border(chip, 1.5f, Gold);

                var sw = new VisualElement { pickingMode = PickingMode.Ignore };
                sw.style.width = 10; sw.style.height = 10; sw.style.marginRight = 6;
                sw.style.rotate = new Rotate(45f);
                sw.style.backgroundColor = cat.color;
                chip.Add(sw);

                Sprite icon = null;
                if (!string.IsNullOrEmpty(cat.iconItemId)) { ItemData it = catalog.GetItem(cat.iconItemId); if (it != null) icon = it.icon; }
                else icon = UiIcons.Get(idx == MinimapFilter.Chest ? "crate" : "grid");
                if (icon != null)
                {
                    var ic = new VisualElement { pickingMode = PickingMode.Ignore };
                    ic.style.width = 24; ic.style.height = 24; ic.style.marginRight = 6;
                    ic.style.backgroundImage = new StyleBackground(icon);
                    ic.style.unityBackgroundScaleMode = ScaleMode.ScaleToFit;
                    chip.Add(ic);
                }
                var name = MakeLabel(cat.name, 16, Color.white);
                name.style.flexGrow = 1;
                chip.Add(name);
                var count = MakeLabel("", 14, Muted);
                chip.Add(count);
                _chipCounts.Add(count);

                chip.RegisterCallback<ClickEvent>(_ => { MinimapFilter.Toggle(idx); LastTruck.Audio.Sfx.Play("ui_click", 0.5f, 1f, 0.05f); });
                grid.Add(chip);
                _chips.Add(chip);
            }

            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.justifyContent = Justify.FlexEnd;
            row.style.marginBottom = 10;
            row.Add(SmallAction("모두 켜기", () => MinimapFilter.SetAll(true)));
            row.Add(SmallAction("모두 끄기", () => MinimapFilter.SetAll(false)));
            side.Add(row);

            side.Add(Separator());
            side.Add(SectionTitle("범례"));
            side.Add(LegendRow(new Arrow(PlayerColor), "나 (바라보는 방향)"));
            side.Add(LegendRow(TruckSwatch(), "트럭"));
            side.Add(LegendRow(Dot(MateColor, 14f), "동료 (빨강: 쓰러짐)"));
            side.Add(LegendRow(new Glyph(MinimapFilter.Categories[2].color, false), "자원 (땅 위)"));
            side.Add(LegendRow(new Glyph(MinimapFilter.Categories[2].color, true), "지하 · 동굴 속 자원\n마우스를 올리면 깊이가 보여요"));
            side.Add(LegendRow(FogSwatch(), "아직 안 가 본 곳\n가 보면 밝아져요"));

            _undergroundSummary = MakeLabel("", 15, new Color(0.75f, 0.88f, 1f));
            _undergroundSummary.style.whiteSpace = WhiteSpace.Normal;
            _undergroundSummary.style.marginTop = 8;
            side.Add(_undergroundSummary);

            var spacer = new VisualElement();
            spacer.style.flexGrow = 1;
            side.Add(spacer);

            side.Add(Separator());
            var mini = MakeLabel("미니맵에는 내 발 높이와 비슷한 곳의 자원만 보여요.\n동굴 속·절벽 위 자원은 이 지도에서 확인하세요.", 14, Muted);
            mini.style.whiteSpace = WhiteSpace.Normal;
            side.Add(mini);
        }

        // ---------------------------------------------------------------- 매 프레임

        private void Tick()
        {
            if (_needCenter) CenterInitial();

            // 탐색률
            _explored.text = "탐색한 지역 " + Mathf.RoundToInt(WorldMapData.ExploredFraction * 100f) + "%";

            // 자원 목록은 0.5초마다 (또는 탐색 기록/설정이 바뀌면)
            if (Time.unscaledTime >= _nextRebuild || _builtVersion < 0)
            {
                _nextRebuild = Time.unscaledTime + 0.5f;
                if (_builtVersion != WorldMapData.Version) RebuildMarks();
            }

            // 나 / 트럭 / 동료
            Vector3 me = PlayerPos();
            PlaceAt(_player, me, 26f);
            GameObject pl = CraftingSystem.GatherRules.Player;
            if (pl != null) _player.style.rotate = new Rotate(new Angle(pl.transform.eulerAngles.y, AngleUnit.Degree));

            Transform truck = TruckTransform();
            _truck.style.display = truck != null ? DisplayStyle.Flex : DisplayStyle.None;
            if (truck != null) PlaceAt(_truck, truck.position, 34f);

            var live = new HashSet<int>();
            foreach (Networking.NetworkPlayer p in Networking.NetworkPlayer.All)
            {
                if (p == null || p.IsLocal) continue;
                int key = p.GetInstanceID();
                live.Add(key);
                if (!_mates.TryGetValue(key, out VisualElement d))
                {
                    d = Dot(MateColor, 14f);
                    d.style.position = Position.Absolute;
                    _matesLayer.Add(d);
                    _mates[key] = d;
                }
                d.style.display = p.IsSeated ? DisplayStyle.None : DisplayStyle.Flex;
                d.style.backgroundColor = p.IsDowned ? DownedColor : MateColor;
                PlaceAt(d, p.transform.position, 14f);
            }
            var gone = new List<int>();
            foreach (var kv in _mates) if (!live.Contains(kv.Key)) gone.Add(kv.Key);
            foreach (int k in gone) { _mates[k].RemoveFromHierarchy(); _mates.Remove(k); }
        }

        private void RebuildMarks()
        {
            _builtVersion = WorldMapData.Version;
            _marks.Clear();
            int cats = MinimapFilter.Categories.Length;
            var counts = new int[cats];
            int underground = 0, undergroundDeep = 0;

            MinimapUI mm = Object.FindFirstObjectByType<MinimapUI>();
            ItemCatalog catalog = ItemCatalog.GetOrCreate();
            if (mm != null)
            {
                IReadOnlyList<Component> nodes = mm.TrackedNodes;
                for (int i = 0; i < nodes.Count; i++)
                {
                    Component node = nodes[i];
                    if (node == null || !node.gameObject.activeInHierarchy) continue;
                    if (node is SpecialResourceNode sn && sn.IsDepleted) continue;
                    if (node is TreasureChest chest && !chest.CanGatherNow) continue;
                    Renderer r = node.GetComponent<Renderer>();
                    if (r == null) r = node.GetComponentInChildren<Renderer>();
                    if (r == null || !r.enabled) continue;
                    Vector3 p = node.transform.position;
                    if (!WorldMapData.IsExplored(p)) continue;   // 안 가 본 곳의 자원은 모른다

                    int cat = MinimapFilter.CategoryOf(node);
                    if (cat >= 0 && cat < cats) counts[cat]++;
                    float depth = WorldMapData.DepthBelowSurface(node);
                    if (depth > 0f) { underground++; if (depth >= 10f) undergroundDeep++; }
                    if (!MinimapFilter.IsOn(cat)) continue;

                    string name = NodeName(node, catalog);
                    _marks.Add(new Mark
                    {
                        world = new Vector2(p.x, p.z),
                        color = cat == MinimapFilter.Other ? new Color(0.85f, 0.85f, 0.85f) : MinimapFilter.Categories[cat].color,
                        kind = (byte)(node is TreasureChest ? 2 : depth > 0f ? 1 : 0),
                        depth = depth,
                        label = depth > 0f ? name + "  ·  지하 " + Mathf.RoundToInt(depth) + "m 아래" : name,
                    });
                }
            }

            // 나무/돌/풀 같은 작은 채집물 (수천 개라 켜진 분류만, 밝혀진 곳만)
            List<GatherableProp> props = GatherableProp.AllProps;
            for (int i = 0; i < props.Count; i++)
            {
                GatherableProp p = props[i];
                if (p == null || p.IsDone) continue;
                Vector3 pos = p.transform.position;
                if (!WorldMapData.IsExplored(pos)) continue;
                int cat = MinimapFilter.CategoryOf(p.ItemId);
                if (cat >= 0 && cat < cats) counts[cat]++;
                if (!MinimapFilter.IsOn(cat)) continue;
                ItemData item = catalog.GetItem(p.ItemId);
                _marks.Add(new Mark
                {
                    world = new Vector2(pos.x, pos.z),
                    color = MinimapFilter.Categories[cat].color,
                    kind = 3,
                    label = item != null ? item.itemName : MinimapFilter.Categories[cat].name,
                });
            }

            for (int i = 0; i < _chipCounts.Count && i < cats; i++)
                _chipCounts[i].text = counts[i] > 0 ? counts[i].ToString() : "";
            _undergroundSummary.text = underground > 0
                ? "▼ 지금까지 찾은 지하 자원 " + underground + "개" + (undergroundDeep > 0 && undergroundDeep < underground ? " (10m 넘게 깊은 곳 " + undergroundDeep + "개)" : "")
                : "";
            _markers.MarkDirtyRepaint();
        }

        private static string NodeName(Component node, ItemCatalog catalog)
        {
            if (node is TreasureChest) return "보물상자";
            if (node is SpecialResourceNode sn && sn.Item != null) return sn.Item.itemName;
            if (node is ResourceNode rn && rn.OutputItem != null) return rn.OutputItem.itemName;
            return "자원";
        }

        // ---------------------------------------------------------------- 좌표

        private Vector2 WorldToContent(Vector3 w) => new Vector2((w.x - WorldMapData.Min.x) * _ppm, (WorldMapData.Max.y - w.z) * _ppm);
        private Vector2 WorldToContent(Vector2 w) => new Vector2((w.x - WorldMapData.Min.x) * _ppm, (WorldMapData.Max.y - w.y) * _ppm);
        private Vector2 ViewportSize => new Vector2(_viewport.resolvedStyle.width, _viewport.resolvedStyle.height);
        private Vector2 ViewportCenter() => ViewportSize * 0.5f;

        private void PlaceAt(VisualElement e, Vector3 world, float size)
        {
            Vector2 c = WorldToContent(world);
            e.style.left = c.x - size * 0.5f;
            e.style.top = c.y - size * 0.5f;
        }

        private static Vector3 PlayerPos()
        {
            GameObject p = CraftingSystem.GatherRules.Player;
            return p != null ? p.transform.position : Vector3.zero;
        }

        private static Transform TruckTransform()
        {
            MinimapUI mm = Object.FindFirstObjectByType<MinimapUI>();
            if (mm != null && mm.TruckTransform != null) return mm.TruckTransform;
            TruckInformation info = Object.FindFirstObjectByType<TruckInformation>();
            return info != null ? info.transform : null;
        }

        private float FitPpm()
        {
            Vector2 v = ViewportSize;
            if (v.x < 10f || v.y < 10f) return 1f;
            return Mathf.Min(v.x / WorldMapData.Width, v.y / WorldMapData.Height);
        }

        private float MinPpm => FitPpm() * 0.9f;
        private const float MaxPpm = 7f;

        private void CenterInitial()
        {
            Vector2 v = ViewportSize;
            if (v.x < 10f || v.y < 10f || float.IsNaN(v.x)) return;
            _needCenter = false;
            _ppm = Mathf.Clamp(1.6f, MinPpm, MaxPpm);   // 바탕 그림(약 1.1m/픽셀)이 흐려 보이지 않는 정도
            CenterOnWorld(PlayerPos());
        }

        private void CenterOnWorld(Vector3 w)
        {
            Vector2 c = WorldToContent(w);
            _offset = ViewportCenter() - c;
            ClampAndApply();
        }

        private void ZoomAt(Vector2 viewportPoint, float factor)
        {
            float old = _ppm;
            _ppm = Mathf.Clamp(_ppm * factor, MinPpm, MaxPpm);
            if (Mathf.Approximately(old, _ppm)) return;
            Vector2 contentPoint = (viewportPoint - _offset) / old;   // 월드(m) 단위 지도 좌표
            _offset = viewportPoint - contentPoint * _ppm;
            ClampAndApply();
        }

        private void ClampAndApply()
        {
            if (_content == null) return;
            Vector2 v = ViewportSize;
            float w = WorldMapData.Width * _ppm, h = WorldMapData.Height * _ppm;
            // 지도가 화면보다 작으면 가운데, 크면 가장자리가 화면 안쪽으로 너무 들어오지 않게
            _offset.x = w <= v.x ? (v.x - w) * 0.5f : Mathf.Clamp(_offset.x, v.x - w - v.x * 0.3f, v.x * 0.3f);
            _offset.y = h <= v.y ? (v.y - h) * 0.5f : Mathf.Clamp(_offset.y, v.y - h - v.y * 0.3f, v.y * 0.3f);

            _content.style.left = _offset.x;
            _content.style.top = _offset.y;
            _content.style.width = w;
            _content.style.height = h;

            float labelScale = Mathf.Clamp(_ppm / 2f, 0.75f, 1.3f);
            foreach (Label l in _placeLabels)
            {
                var p = (WorldMapData.Place)l.userData;
                Vector2 c = WorldToContent(p.pos);
                bool seen = WorldMapData.IsExplored(new Vector3(p.pos.x, 0f, p.pos.y));
                // 큰 지역 이름은 처음부터 흐리게 보이고, 작은 곳은 가 봐야 보인다
                l.style.display = (p.big || (seen && _ppm >= 1.4f)) ? DisplayStyle.Flex : DisplayStyle.None;
                l.style.opacity = seen ? 1f : 0.5f;
                l.style.left = c.x;
                l.style.top = c.y;
                l.style.translate = new Translate(Length.Percent(-50), Length.Percent(-50));
                l.style.scale = new Scale(new Vector2(labelScale, labelScale));
            }
            _markers.MarkDirtyRepaint();
        }

        // ---------------------------------------------------------------- 입력

        private void OnWheel(WheelEvent e)
        {
            float factor = e.delta.y > 0f ? 1f / 1.18f : 1.18f;
            ZoomAt(e.localMousePosition, factor);
            e.StopPropagation();
        }

        private void OnPointerDown(PointerDownEvent e)
        {
            if (e.button != 0) return;
            _dragging = true;
            _dragStart = e.localPosition;
            _offsetStart = _offset;
            _viewport.CapturePointer(e.pointerId);
            _tooltip.style.display = DisplayStyle.None;
        }

        private void OnPointerMove(PointerMoveEvent e)
        {
            Vector2 lp = e.localPosition;
            if (_dragging)
            {
                _offset = _offsetStart + (lp - _dragStart);
                ClampAndApply();
                return;
            }
            UpdateTooltip(lp);
        }

        private void OnPointerUp(PointerUpEvent e)
        {
            if (!_dragging) return;
            _dragging = false;
            if (_viewport.HasPointerCapture(e.pointerId)) _viewport.ReleasePointer(e.pointerId);
        }

        private void UpdateTooltip(Vector2 viewportPos)
        {
            Vector2 cp = viewportPos - _offset;
            float best = 12f * 12f;
            int pick = -1;
            for (int i = 0; i < _marks.Count; i++)
            {
                float d = (WorldToContent(_marks[i].world) - cp).sqrMagnitude;
                if (d < best) { best = d; pick = i; }
            }
            if (pick < 0) { _tooltip.style.display = DisplayStyle.None; return; }
            _tooltip.text = _marks[pick].label;
            _tooltip.style.display = DisplayStyle.Flex;
            _tooltip.style.left = viewportPos.x + 16f;
            _tooltip.style.top = viewportPos.y + 12f;
        }

        // ---------------------------------------------------------------- 표시 설정 칩

        private void RefreshFilter()
        {
            for (int i = 0; i < _chips.Count; i++)
            {
                bool on = MinimapFilter.IsOn(i);
                VisualElement c = _chips[i];
                c.style.opacity = on ? 1f : 0.45f;
                c.style.backgroundColor = on ? new Color(0.84f, 0.75f, 0.55f, 0.2f) : new Color(0f, 0f, 0f, 0.28f);
                Color b = on ? new Color(0.84f, 0.75f, 0.55f, 0.95f) : new Color(1f, 1f, 1f, 0.15f);
                c.style.borderLeftColor = c.style.borderRightColor = c.style.borderTopColor = c.style.borderBottomColor = b;
            }
        }

        // ---------------------------------------------------------------- 자원 표시 (한 장에 모두 그린다)

        private class MarkerLayer : VisualElement
        {
            private readonly WorldMapView _owner;

            public MarkerLayer(WorldMapView owner)
            {
                _owner = owner;
                pickingMode = PickingMode.Ignore;
                generateVisualContent += Draw;
            }

            private void Draw(MeshGenerationContext ctx)
            {
                WorldMapView v = _owner;
                if (v == null || v._marks.Count == 0) return;
                Painter2D p = ctx.painter2D;
                Vector2 vs = v.ViewportSize;
                Rect visible = new Rect(-v._offset.x - 20f, -v._offset.y - 20f, vs.x + 40f, vs.y + 40f);
                float s = Mathf.Clamp(3.5f + v._ppm * 1.2f, 5f, 10f);
                var dark = new Color(0.05f, 0.05f, 0.07f, 0.9f);

                // 작은 채집물 먼저 (아래 깔리게), 그다음 자원, 마지막에 지하 표시
                for (int pass = 0; pass < 3; pass++)
                {
                    for (int i = 0; i < v._marks.Count; i++)
                    {
                        Mark m = v._marks[i];
                        int want = m.kind == 3 ? 0 : m.kind == 1 ? 2 : 1;
                        if (want != pass) continue;
                        Vector2 c = v.WorldToContent(m.world);
                        if (!visible.Contains(c)) continue;

                        if (m.kind == 3)
                        {
                            float r = Mathf.Max(2.2f, s * 0.38f);
                            p.fillColor = m.color;
                            p.BeginPath(); p.Arc(c, r, 0f, 360f); p.Fill();
                            continue;
                        }
                        if (m.kind == 2)
                        {
                            p.fillColor = m.color; p.strokeColor = dark; p.lineWidth = 1.5f;
                            p.BeginPath();
                            p.MoveTo(c + new Vector2(-s, -s * 0.75f)); p.LineTo(c + new Vector2(s, -s * 0.75f));
                            p.LineTo(c + new Vector2(s, s * 0.75f)); p.LineTo(c + new Vector2(-s, s * 0.75f));
                            p.ClosePath(); p.Fill(); p.Stroke();
                            continue;
                        }
                        Glyph.DrawDiamond(p, c, s, m.color, m.kind == 1);
                    }
                }
            }
        }

        /// <summary>범례/지도에 쓰는 자원 마름모. 지하면 속이 어둡고 테두리만 색, 아래에 ▼.</summary>
        private class Glyph : VisualElement
        {
            private readonly Color _color;
            private readonly bool _under;

            public Glyph(Color color, bool under)
            {
                _color = color; _under = under;
                pickingMode = PickingMode.Ignore;
                style.width = 26; style.height = 26;
                generateVisualContent += ctx => DrawDiamond(ctx.painter2D, new Vector2(13f, _under ? 10f : 13f), 8f, _color, _under);
            }

            public static void DrawDiamond(Painter2D p, Vector2 c, float s, Color color, bool under)
            {
                var dark = new Color(0.05f, 0.05f, 0.07f, 0.92f);
                p.BeginPath();
                p.MoveTo(c + new Vector2(0f, -s)); p.LineTo(c + new Vector2(s, 0f));
                p.LineTo(c + new Vector2(0f, s)); p.LineTo(c + new Vector2(-s, 0f));
                p.ClosePath();
                if (under)
                {
                    p.fillColor = new Color(color.r * 0.25f, color.g * 0.25f, color.b * 0.3f, 0.95f);
                    p.Fill();
                    p.strokeColor = color; p.lineWidth = 2.2f; p.Stroke();
                    // ▼ (아래에 있다)
                    float t = s * 0.6f;
                    Vector2 a = c + new Vector2(0f, s + 2f);
                    p.fillColor = new Color(0.85f, 0.93f, 1f, 1f);
                    p.strokeColor = dark; p.lineWidth = 1.2f;
                    p.BeginPath();
                    p.MoveTo(a + new Vector2(-t, 0f)); p.LineTo(a + new Vector2(t, 0f)); p.LineTo(a + new Vector2(0f, t * 1.1f));
                    p.ClosePath(); p.Fill(); p.Stroke();
                }
                else
                {
                    p.fillColor = color; p.Fill();
                    p.strokeColor = dark; p.lineWidth = 1.5f; p.Stroke();
                }
            }
        }

        /// <summary>위쪽을 가리키는 화살표 (회전으로 방향).</summary>
        private class Arrow : VisualElement
        {
            private readonly Color _color;

            public Arrow(Color color)
            {
                _color = color;
                pickingMode = PickingMode.Ignore;
                style.width = 22; style.height = 22;
                generateVisualContent += Draw;
            }

            private void Draw(MeshGenerationContext ctx)
            {
                Rect r = contentRect;
                Painter2D p = ctx.painter2D;
                p.fillColor = _color;
                p.strokeColor = new Color(0.04f, 0.05f, 0.08f, 0.95f);
                p.lineWidth = 2f;
                p.BeginPath();
                p.MoveTo(new Vector2(r.width * 0.5f, 0f));
                p.LineTo(new Vector2(r.width, r.height));
                p.LineTo(new Vector2(r.width * 0.5f, r.height * 0.72f));
                p.LineTo(new Vector2(0f, r.height));
                p.ClosePath();
                p.Fill();
                p.Stroke();
            }
        }

        // ---------------------------------------------------------------- 작은 도우미

        private Label MakeLabel(string text, float size, Color color)
        {
            var l = new Label(text) { pickingMode = PickingMode.Ignore };
            l.style.fontSize = size;
            l.style.color = color;
            l.style.unityFontStyleAndWeight = FontStyle.Bold;
            l.style.unityTextOutlineWidth = 1f;
            l.style.unityTextOutlineColor = new Color(0.03f, 0.04f, 0.08f, 0.95f);
            l.style.unityFontDefinition = _font;
            l.style.marginLeft = 0; l.style.marginRight = 0; l.style.paddingLeft = 0; l.style.paddingRight = 0;
            return l;
        }

        private Label SectionTitle(string text)
        {
            var l = MakeLabel(text, 21, Gold);
            l.style.marginBottom = 6;
            return l;
        }

        private static VisualElement Separator()
        {
            var s = new VisualElement { pickingMode = PickingMode.Ignore };
            s.style.height = 1.5f;
            s.style.marginTop = 8; s.style.marginBottom = 10;
            s.style.backgroundColor = new Color(0.84f, 0.75f, 0.55f, 0.35f);
            return s;
        }

        private VisualElement LegendRow(VisualElement icon, string text)
        {
            var row = new VisualElement { pickingMode = PickingMode.Ignore };
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.marginBottom = 6;
            var holder = new VisualElement { pickingMode = PickingMode.Ignore };
            holder.style.width = 34;
            holder.style.alignItems = Align.Center;
            holder.style.justifyContent = Justify.Center;
            holder.Add(icon);
            row.Add(holder);
            var l = MakeLabel(text, 15, Cream);
            l.style.whiteSpace = WhiteSpace.Normal;
            l.style.flexShrink = 1;
            row.Add(l);
            return row;
        }

        private static VisualElement Dot(Color c, float size)
        {
            var d = new VisualElement { pickingMode = PickingMode.Ignore };
            d.style.width = size; d.style.height = size;
            d.style.backgroundColor = c;
            Round(d, size * 0.5f);
            Border(d, 2f, new Color(0.05f, 0.12f, 0.05f, 1f));
            return d;
        }

        private static VisualElement TruckSwatch()
        {
            var t = new VisualElement { pickingMode = PickingMode.Ignore };
            t.style.width = 26; t.style.height = 26;
            Sprite icon = UiIcons.Get("truck");
            if (icon != null)
            {
                t.style.backgroundImage = new StyleBackground(icon);
                t.style.unityBackgroundImageTintColor = TruckColor;
                t.style.unityBackgroundScaleMode = ScaleMode.ScaleToFit;
            }
            else { t.style.backgroundColor = TruckColor; Round(t, 13f); }
            return t;
        }

        private static VisualElement FogSwatch()
        {
            var f = new VisualElement { pickingMode = PickingMode.Ignore };
            f.style.width = 24; f.style.height = 18;
            f.style.backgroundColor = new Color(0.07f, 0.08f, 0.12f, 1f);
            Round(f, 4f);
            Border(f, 1.5f, new Color(1f, 1f, 1f, 0.25f));
            return f;
        }

        private VisualElement ToolButton(string text, System.Action onClick)
        {
            var b = new VisualElement();
            b.style.height = 40;
            b.style.minWidth = 44;
            b.style.paddingLeft = 12; b.style.paddingRight = 12;
            b.style.marginLeft = 8;
            b.style.alignItems = Align.Center;
            b.style.justifyContent = Justify.Center;
            b.style.backgroundColor = new Color(0.08f, 0.09f, 0.14f, 0.9f);
            Round(b, 10f);
            Border(b, 1.5f, new Color(0.84f, 0.75f, 0.55f, 0.8f));
            b.Add(MakeLabel(text, 18, Cream));
            b.RegisterCallback<ClickEvent>(e => { onClick(); e.StopPropagation(); });
            b.RegisterCallback<PointerDownEvent>(e => e.StopPropagation());   // 누를 때 지도 끌기가 시작되지 않게
            b.RegisterCallback<PointerEnterEvent>(_ => b.style.backgroundColor = new Color(0.18f, 0.16f, 0.12f, 0.95f));
            b.RegisterCallback<PointerLeaveEvent>(_ => b.style.backgroundColor = new Color(0.08f, 0.09f, 0.14f, 0.9f));
            return b;
        }

        private VisualElement SmallAction(string text, System.Action onClick)
        {
            var b = new VisualElement();
            b.style.paddingLeft = 10; b.style.paddingRight = 10; b.style.paddingTop = 4; b.style.paddingBottom = 4;
            b.style.marginLeft = 6;
            b.Add(MakeLabel(text, 15, new Color(0.95f, 0.85f, 0.6f)));
            b.RegisterCallback<ClickEvent>(_ => onClick());
            return b;
        }

        private static VisualElement Fill(VisualElement e)
        {
            e.style.position = Position.Absolute;
            e.style.left = 0; e.style.top = 0; e.style.right = 0; e.style.bottom = 0;
            return e;
        }

        private static void Round(VisualElement e, float r)
        {
            e.style.borderTopLeftRadius = e.style.borderTopRightRadius = e.style.borderBottomLeftRadius = e.style.borderBottomRightRadius = r;
        }

        private static void Border(VisualElement e, float w, Color c)
        {
            e.style.borderLeftWidth = e.style.borderRightWidth = e.style.borderTopWidth = e.style.borderBottomWidth = w;
            e.style.borderLeftColor = e.style.borderRightColor = e.style.borderTopColor = e.style.borderBottomColor = c;
        }
    }
}
