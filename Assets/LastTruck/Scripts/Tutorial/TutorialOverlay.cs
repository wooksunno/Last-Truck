using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace LastTruck
{
    /// <summary>
    /// 튜토리얼 화면 (UI Toolkit). 원신풍: 둥글고 반투명한 남색 카드 + 강조할 곳만 뚫린 어두운 막 + 그 둘레에서 숨 쉬는 빛 테두리.
    ///  - 화면 전체를 어둡게 덮고, 강조할 곳(화면 요소나 월드 물체)만 둥근 사각형으로 뚫는다 (Painter2D 짝홀 채우기).
    ///  - 카드는 강조한 곳 옆(아래/위/오른쪽/왼쪽 중 들어가는 쪽)에 붙고, 작은 마름모 꼬리가 그쪽을 가리킨다.
    ///  - 화면 아무 곳이나 누르거나 Space / Enter를 누르면 다음 장, 마지막 장이면 닫힌다. Esc는 이 튜토리얼의 남은 장을 건너뛴다.
    ///  - Time.timeScale = 0(혼자 할 때 게임이 멈춘 상태)에서도 움직이도록 모든 연출은 실제 시간(unscaled)으로 돌린다.
    /// TutorialDirector가 Show를 부른다.
    /// </summary>
    public class TutorialOverlay : MonoBehaviour
    {
        #region 데이터

        /// <summary>카드 안의 아이콘 줄: [왼쪽 아이콘] 왼쪽 글 ▸ [오른쪽 아이콘] 오른쪽 글 ······ 메모</summary>
        public class Row
        {
            public Sprite leftIcon;
            public string leftText;
            public Sprite rightIcon;
            public string rightText;
            public string note;
        }

        /// <summary>튜토리얼 한 장.</summary>
        public class Page
        {
            public string title;
            public string body;
            public List<Row> rows;
            /// <summary>강조할 곳 (화면 비율 0~1, 왼쪽 위 기준). null을 돌려주면 강조 없이 가운데 카드만.</summary>
            public Func<Rect?> target;
        }

        #endregion

        #region 색 / 크기

        private const string OverlaySettingsPath = "UI/LastTruckOverlayPanelSettings";

        private static readonly Color Dim = new Color(0.01f, 0.02f, 0.05f, 0.78f);
        private static readonly Color CardBg = new Color(0.07f, 0.09f, 0.15f, 0.90f);
        private static readonly Color CardEdge = new Color(1f, 1f, 1f, 0.16f);
        private static readonly Color Cream = new Color(0.96f, 0.92f, 0.83f, 1f);
        private static readonly Color Gold = new Color(0.93f, 0.79f, 0.50f, 1f);
        private static readonly Color BodyText = new Color(0.86f, 0.88f, 0.92f, 1f);
        private static readonly Color SubText = new Color(0.66f, 0.70f, 0.78f, 1f);
        private static readonly Color RowBg = new Color(1f, 1f, 1f, 0.06f);

        private const float CardWidth = 660f;
        private const float HoleRadius = 18f;
        private const float HolePad = 14f;
        private const float Gap = 30f;
        private const float Margin = 24f;

        #endregion

        #region 생성 / 조회

        private static TutorialOverlay _instance;

        public static bool IsOpen => _instance != null && _instance._open;

        /// <summary>마지막으로 닫힌 프레임 (닫는 클릭이 같은 프레임에 공격/채집으로 새지 않게 막을 때 쓴다).</summary>
        public static int ClosedFrame { get; private set; } = -10;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() { _instance = null; ClosedFrame = -10; }

        public static bool Show(List<Page> pages, Action onDone)
        {
            if (pages == null || pages.Count == 0) return false;
            if (_instance == null)
            {
                var go = new GameObject("TutorialOverlay");
                DontDestroyOnLoad(go);
                _instance = go.AddComponent<TutorialOverlay>();
            }
            if (!_instance._built) _instance.Build();
            if (!_instance._built) return false;
            _instance.Open(pages, onDone);
            return true;
        }

        #endregion

        #region 상태

        private bool _built;
        private bool _open;
        private bool _closing;
        private List<Page> _pages;
        private int _index;
        private Action _onDone;
        private float _pageShownAt;
        private float _fade;

        private VisualElement _root;
        private SpotLayer _spot;
        private VisualElement _card;
        private VisualElement _pointer;
        private Label _title;
        private Label _body;
        private VisualElement _rows;
        private VisualElement _dots;
        private Label _continue;
        private Label _tag;
        private StyleFontDefinition _font;

        private bool _hasHole;
        private Rect _hole;          // 지금 그리는 구멍 (부드럽게 따라간다)
        private Vector2 _cardPos;
        private bool _cardPlaced;

        #endregion

        #region 만들기

        private void Build()
        {
            PanelSettings settings = Resources.Load<PanelSettings>(OverlaySettingsPath);
            if (settings == null) { Debug.LogWarning("[Tutorial] 오버레이 패널 설정이 없어 튜토리얼을 띄울 수 없습니다."); return; }

            StyleFontDefinition? shared = LastTruckHud.SharedFont;
            LastTruckUiSkin skin = LastTruckUiSkin.Get();
            _font = shared.HasValue ? shared.Value
                : (skin != null && skin.font != null ? new StyleFontDefinition(skin.font) : new StyleFontDefinition(StyleKeyword.Null));

            var docGo = new GameObject("UIDocument_Tutorial");
            docGo.transform.SetParent(transform, false);
            var doc = docGo.AddComponent<UIDocument>();
            doc.panelSettings = settings;
            doc.sortingOrder = 80;   // 같은 오버레이 패널 안에서 설정 메뉴(50)보다 앞

            VisualElement docRoot = doc.rootVisualElement;
            docRoot.pickingMode = PickingMode.Ignore;

            _root = new VisualElement { name = "TutorialRoot", pickingMode = PickingMode.Position };
            Fill(_root);
            _root.style.display = DisplayStyle.None;
            docRoot.Add(_root);

            _spot = new SpotLayer { pickingMode = PickingMode.Ignore };
            Fill(_spot);
            _root.Add(_spot);

            BuildCard();

            _root.RegisterCallback<PointerDownEvent>(e => { if (e.button == 0) Advance(); });
            _built = true;
        }

        private void BuildCard()
        {
            _pointer = new VisualElement { pickingMode = PickingMode.Ignore };
            _pointer.style.position = Position.Absolute;
            _pointer.style.width = 20; _pointer.style.height = 20;
            _pointer.style.backgroundColor = CardBg;
            Border(_pointer, CardEdge, 1.5f, 3f);
            _pointer.style.rotate = new Rotate(45f);
            _root.Add(_pointer);

            _card = new VisualElement { pickingMode = PickingMode.Ignore };
            _card.style.position = Position.Absolute;
            _card.style.width = CardWidth;
            _card.style.backgroundColor = CardBg;
            Border(_card, CardEdge, 1.5f, 24f);
            _card.style.paddingLeft = 32; _card.style.paddingRight = 32;
            _card.style.paddingTop = 22; _card.style.paddingBottom = 20;
            _root.Add(_card);

            // 위쪽 금빛 작은 띠 ("튜토리얼")
            var tagRow = new VisualElement { pickingMode = PickingMode.Ignore };
            tagRow.style.flexDirection = FlexDirection.Row;
            tagRow.style.alignItems = Align.Center;
            _tag = MakeLabel("튜토리얼", 15, Gold);
            _tag.style.paddingLeft = 12; _tag.style.paddingRight = 12;
            _tag.style.paddingTop = 3; _tag.style.paddingBottom = 3;
            _tag.style.backgroundColor = new Color(Gold.r, Gold.g, Gold.b, 0.12f);
            Border(_tag, new Color(Gold.r, Gold.g, Gold.b, 0.55f), 1f, 12f);
            tagRow.Add(_tag);
            _card.Add(tagRow);

            _title = MakeLabel("", 31, Cream);
            _title.style.unityFontStyleAndWeight = FontStyle.Bold;
            _title.style.marginTop = 10;
            _card.Add(_title);

            _card.Add(Ornament());

            _body = MakeLabel("", 21, BodyText);
            _body.style.whiteSpace = WhiteSpace.Normal;
            _body.enableRichText = true;
            _card.Add(_body);

            _rows = new VisualElement { pickingMode = PickingMode.Ignore };
            _rows.style.marginTop = 12;
            _card.Add(_rows);

            var footer = new VisualElement { pickingMode = PickingMode.Ignore };
            footer.style.flexDirection = FlexDirection.Row;
            footer.style.alignItems = Align.Center;
            footer.style.justifyContent = Justify.SpaceBetween;
            footer.style.marginTop = 16;
            _dots = new VisualElement { pickingMode = PickingMode.Ignore };
            _dots.style.flexDirection = FlexDirection.Row;
            footer.Add(_dots);
            _continue = MakeLabel("", 17, SubText);
            footer.Add(_continue);
            _card.Add(footer);
        }

        /// <summary>제목 아래 장식 줄: 가는 금빛 선 가운데 작은 마름모.</summary>
        private static VisualElement Ornament()
        {
            var row = new VisualElement { pickingMode = PickingMode.Ignore };
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.marginTop = 10; row.style.marginBottom = 14;
            Color line = new Color(Gold.r, Gold.g, Gold.b, 0.40f);
            var a = new VisualElement { pickingMode = PickingMode.Ignore };
            a.style.flexGrow = 1; a.style.height = 1; a.style.backgroundColor = line;
            var d = new VisualElement { pickingMode = PickingMode.Ignore };
            d.style.width = 8; d.style.height = 8; d.style.marginLeft = 8; d.style.marginRight = 8;
            d.style.rotate = new Rotate(45f);
            d.style.backgroundColor = new Color(Gold.r, Gold.g, Gold.b, 0.85f);
            var b = new VisualElement { pickingMode = PickingMode.Ignore };
            b.style.flexGrow = 1; b.style.height = 1; b.style.backgroundColor = line;
            row.Add(a); row.Add(d); row.Add(b);
            return row;
        }

        private Label MakeLabel(string text, float size, Color color)
        {
            var l = new Label(text) { pickingMode = PickingMode.Ignore };
            l.style.unityFontDefinition = _font;
            l.style.fontSize = size;
            l.style.color = color;
            l.style.marginLeft = 0; l.style.marginRight = 0; l.style.marginTop = 0; l.style.marginBottom = 0;
            l.style.paddingLeft = 0; l.style.paddingRight = 0;
            return l;
        }

        private static void Fill(VisualElement e)
        {
            e.style.position = Position.Absolute;
            e.style.left = 0; e.style.top = 0; e.style.right = 0; e.style.bottom = 0;
        }

        private static void Border(VisualElement e, Color color, float width, float radius)
        {
            e.style.borderLeftWidth = e.style.borderRightWidth = e.style.borderTopWidth = e.style.borderBottomWidth = width;
            e.style.borderLeftColor = e.style.borderRightColor = e.style.borderTopColor = e.style.borderBottomColor = color;
            e.style.borderTopLeftRadius = e.style.borderTopRightRadius = e.style.borderBottomLeftRadius = e.style.borderBottomRightRadius = radius;
        }

        #endregion

        #region 열기 / 넘기기 / 닫기

        private void Open(List<Page> pages, Action onDone)
        {
            _pages = pages;
            _onDone = onDone;
            _open = true;
            _closing = false;
            _fade = 0f;
            _root.style.opacity = 0f;
            _root.style.display = DisplayStyle.Flex;
            _cardPlaced = false;
            _hasHole = false;
            ShowPage(0);
            LastTruck.Audio.Sfx.Play("ui_open", 0.6f, 1f, 0.1f);
        }

        private void ShowPage(int index)
        {
            _index = index;
            _pageShownAt = Time.unscaledTime;
            Page p = _pages[index];
            _title.text = p.title ?? "";
            _body.text = p.body ?? "";
            _body.style.display = string.IsNullOrEmpty(p.body) ? DisplayStyle.None : DisplayStyle.Flex;

            _rows.Clear();
            if (p.rows != null)
                foreach (Row r in p.rows) _rows.Add(MakeRow(r));
            _rows.style.display = _rows.childCount > 0 ? DisplayStyle.Flex : DisplayStyle.None;

            _dots.Clear();
            if (_pages.Count > 1)
            {
                for (int i = 0; i < _pages.Count; i++)
                {
                    var d = new VisualElement { pickingMode = PickingMode.Ignore };
                    bool on = i == index;
                    d.style.width = on ? 22 : 8; d.style.height = 8;
                    d.style.marginRight = 6;
                    d.style.borderTopLeftRadius = d.style.borderTopRightRadius = d.style.borderBottomLeftRadius = d.style.borderBottomRightRadius = 4;
                    d.style.backgroundColor = on ? Gold : new Color(1f, 1f, 1f, 0.25f);
                    _dots.Add(d);
                }
            }
            _continue.text = index < _pages.Count - 1 ? "클릭해서 계속  ▶" : "클릭해서 닫기";
        }

        private VisualElement MakeRow(Row r)
        {
            var row = new VisualElement { pickingMode = PickingMode.Ignore };
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.backgroundColor = RowBg;
            Border(row, new Color(1f, 1f, 1f, 0.07f), 1f, 16f);
            row.style.paddingLeft = 10; row.style.paddingRight = 14;
            row.style.paddingTop = 5; row.style.paddingBottom = 5;
            row.style.marginBottom = 6;

            AddItem(row, r.leftIcon, r.leftText);
            if (r.rightIcon != null || !string.IsNullOrEmpty(r.rightText))
            {
                Label arrow = MakeLabel("▶", 14, new Color(Gold.r, Gold.g, Gold.b, 0.8f));
                arrow.style.marginLeft = 12; arrow.style.marginRight = 12;
                row.Add(arrow);
                AddItem(row, r.rightIcon, r.rightText);
            }
            var spacer = new VisualElement { pickingMode = PickingMode.Ignore };
            spacer.style.flexGrow = 1;
            row.Add(spacer);
            if (!string.IsNullOrEmpty(r.note))
            {
                Label note = MakeLabel(r.note, 16, SubText);
                row.Add(note);
            }
            return row;
        }

        private void AddItem(VisualElement row, Sprite icon, string text)
        {
            if (icon != null)
            {
                var circle = new VisualElement { pickingMode = PickingMode.Ignore };
                circle.style.width = 40; circle.style.height = 40;
                circle.style.backgroundColor = new Color(1f, 1f, 1f, 0.08f);
                Border(circle, new Color(Gold.r, Gold.g, Gold.b, 0.35f), 1f, 20f);
                circle.style.alignItems = Align.Center;
                circle.style.justifyContent = Justify.Center;
                var img = new VisualElement { pickingMode = PickingMode.Ignore };
                img.style.width = 30; img.style.height = 30;
                img.style.backgroundImage = new StyleBackground(icon);
                circle.Add(img);
                row.Add(circle);
            }
            if (!string.IsNullOrEmpty(text))
            {
                Label l = MakeLabel(text, 19, Cream);
                l.style.marginLeft = icon != null ? 9 : 0;
                row.Add(l);
            }
        }

        private void Advance()
        {
            if (!_open || _closing) return;
            if (Time.unscaledTime - _pageShownAt < 0.35f) return;   // 연타로 넘어가 버리지 않게
            LastTruck.Audio.Sfx.Play("ui_click", 0.7f, 1f, 0.05f);
            if (_index < _pages.Count - 1) ShowPage(_index + 1);
            else BeginClose();
        }

        private void BeginClose()
        {
            if (_closing) return;
            _closing = true;
        }

        private void FinishClose()
        {
            _open = false;
            _closing = false;
            _root.style.display = DisplayStyle.None;
            ClosedFrame = Time.frameCount;
            Action done = _onDone;
            _onDone = null;
            _pages = null;
            done?.Invoke();
        }

        #endregion

        #region 매 프레임

        private void Update()
        {
            if (!_open) return;
            float dt = Time.unscaledDeltaTime;

            if (Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) Advance();
            if (Input.GetKeyDown(KeyCode.Escape) && !_closing) BeginClose();

            _fade = Mathf.MoveTowards(_fade, _closing ? 0f : 1f, dt * (_closing ? 6f : 4.5f));
            _root.style.opacity = _fade;
            if (_closing && _fade <= 0f) { FinishClose(); return; }

            Vector2 size = _root.layout.size;
            if (float.IsNaN(size.x) || size.x < 10f) return;

            // 강조할 곳 (화면 비율 → 이 패널 좌표)
            Rect? want = null;
            Page page = _pages[_index];
            if (page.target != null)
            {
                Rect? n = null;
                try { n = page.target(); } catch (Exception) { n = null; }
                if (n.HasValue)
                {
                    Rect v = n.Value;
                    want = new Rect(v.x * size.x - HolePad, v.y * size.y - HolePad, v.width * size.x + HolePad * 2f, v.height * size.y + HolePad * 2f);
                }
            }

            if (want.HasValue)
            {
                if (!_hasHole) { _hole = Grow(want.Value, 60f); _hasHole = true; }   // 처음엔 넓게 시작해서 조여 든다
                float k = 1f - Mathf.Exp(-12f * dt);
                _hole = new Rect(Vector2.Lerp(_hole.position, want.Value.position, k), Vector2.Lerp(_hole.size, want.Value.size, k));
            }
            else _hasHole = false;

            float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 3.4f);
            _spot.Set(_hasHole, _hole, pulse);

            PlaceCard(size);

            // "클릭해서 계속" 천천히 깜빡임
            float blink = 0.55f + 0.45f * (0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 2.6f));
            _continue.style.opacity = blink;
        }

        private static Rect Grow(Rect r, float by) => new Rect(r.x - by, r.y - by, r.width + by * 2f, r.height + by * 2f);

        /// <summary>카드를 강조한 곳 옆 빈자리에 붙이고, 꼬리(마름모)가 그쪽을 가리키게 한다.</summary>
        private void PlaceCard(Vector2 screen)
        {
            float cw = _card.layout.width, ch = _card.layout.height;
            if (float.IsNaN(cw) || cw < 10f) { cw = CardWidth; ch = 300f; }

            Vector2 pos;
            int side = -1;   // 0 아래, 1 위, 2 오른쪽, 3 왼쪽 (카드가 구멍의 어느 쪽에 있는가)
            if (!_hasHole)
            {
                pos = new Vector2((screen.x - cw) * 0.5f, (screen.y - ch) * 0.5f);
            }
            else
            {
                Rect h = _hole;
                bool upper = h.center.y < screen.y * 0.5f;
                int[] order = upper ? new[] { 0, 1, 2, 3 } : new[] { 1, 0, 2, 3 };
                pos = new Vector2((screen.x - cw) * 0.5f, screen.y - ch - Margin);
                foreach (int s in order)
                {
                    Vector2 c;
                    if (s == 0) c = new Vector2(h.center.x - cw * 0.5f, h.yMax + Gap);
                    else if (s == 1) c = new Vector2(h.center.x - cw * 0.5f, h.yMin - Gap - ch);
                    else if (s == 2) c = new Vector2(h.xMax + Gap, h.center.y - ch * 0.5f);
                    else c = new Vector2(h.xMin - Gap - cw, h.center.y - ch * 0.5f);
                    c.x = Mathf.Clamp(c.x, Margin, screen.x - cw - Margin);
                    c.y = Mathf.Clamp(c.y, Margin, screen.y - ch - Margin);
                    Rect cr = new Rect(c, new Vector2(cw, ch));
                    if (!cr.Overlaps(h)) { pos = c; side = s; break; }
                }
            }

            if (!_cardPlaced) { _cardPos = pos + new Vector2(0f, 14f); _cardPlaced = true; }
            _cardPos = Vector2.Lerp(_cardPos, pos, 1f - Mathf.Exp(-14f * Time.unscaledDeltaTime));
            _card.style.left = _cardPos.x;
            _card.style.top = _cardPos.y;

            if (side < 0) { _pointer.style.display = DisplayStyle.None; return; }
            _pointer.style.display = DisplayStyle.Flex;
            Vector2 tip;
            Rect hr = _hole;
            if (side == 0) tip = new Vector2(Mathf.Clamp(hr.center.x, _cardPos.x + 36f, _cardPos.x + cw - 36f), _cardPos.y);
            else if (side == 1) tip = new Vector2(Mathf.Clamp(hr.center.x, _cardPos.x + 36f, _cardPos.x + cw - 36f), _cardPos.y + ch);
            else if (side == 2) tip = new Vector2(_cardPos.x, Mathf.Clamp(hr.center.y, _cardPos.y + 30f, _cardPos.y + ch - 30f));
            else tip = new Vector2(_cardPos.x + cw, Mathf.Clamp(hr.center.y, _cardPos.y + 30f, _cardPos.y + ch - 30f));
            _pointer.style.left = tip.x - 10f;
            _pointer.style.top = tip.y - 10f;
        }

        #endregion

        #region 강조 막 (어두운 막 + 구멍 + 빛 테두리)

        private class SpotLayer : VisualElement
        {
            private bool _hasHole;
            private Rect _hole;
            private float _pulse;

            public SpotLayer() { generateVisualContent += Draw; }

            public void Set(bool hasHole, Rect hole, float pulse)
            {
                _hasHole = hasHole; _hole = hole; _pulse = pulse;
                MarkDirtyRepaint();
            }

            private void Draw(MeshGenerationContext mgc)
            {
                Rect area = contentRect;
                if (area.width < 1f) return;
                Painter2D p = mgc.painter2D;

                // 1) 어두운 막 (구멍은 짝홀 규칙으로 뚫는다)
                p.fillColor = Dim;
                p.BeginPath();
                p.MoveTo(new Vector2(0, 0));
                p.LineTo(new Vector2(area.width, 0));
                p.LineTo(new Vector2(area.width, area.height));
                p.LineTo(new Vector2(0, area.height));
                p.ClosePath();
                if (_hasHole) RoundRect(p, _hole, HoleRadius);
                p.Fill(FillRule.OddEven);

                if (!_hasHole) return;

                // 2) 구멍 안쪽 가장자리를 살짝 흐리게 (경계가 칼같이 끊기지 않게)
                for (int i = 0; i < 4; i++)
                {
                    float inset = 1.5f + i * 3f;
                    Rect r = new Rect(_hole.x + inset, _hole.y + inset, _hole.width - inset * 2f, _hole.height - inset * 2f);
                    if (r.width < 8f || r.height < 8f) break;
                    p.strokeColor = new Color(Dim.r, Dim.g, Dim.b, Dim.a * (0.42f - i * 0.1f));
                    p.lineWidth = 3.2f;
                    p.BeginPath();
                    RoundRect(p, r, Mathf.Max(4f, HoleRadius - inset));
                    p.Stroke();
                }

                // 3) 숨 쉬는 빛 테두리 두 겹
                float g1 = 3f + _pulse * 3f;
                p.strokeColor = new Color(1f, 0.95f, 0.80f, 0.95f - _pulse * 0.35f);
                p.lineWidth = 2.4f;
                p.BeginPath();
                RoundRect(p, Expand(_hole, g1), HoleRadius + g1);
                p.Stroke();

                float g2 = 9f + _pulse * 9f;
                p.strokeColor = new Color(Gold.r, Gold.g, Gold.b, 0.45f * (1f - _pulse));
                p.lineWidth = 1.6f;
                p.BeginPath();
                RoundRect(p, Expand(_hole, g2), HoleRadius + g2);
                p.Stroke();

                // 4) 네 모서리 금빛 꺾쇠
                Rect c = Expand(_hole, 12f + _pulse * 2f);
                float len = Mathf.Min(24f, Mathf.Min(c.width, c.height) * 0.3f);
                p.strokeColor = new Color(Gold.r, Gold.g, Gold.b, 0.95f);
                p.lineWidth = 3f;
                p.lineCap = LineCap.Round;
                Corner(p, new Vector2(c.xMin, c.yMin + len), new Vector2(c.xMin, c.yMin), new Vector2(c.xMin + len, c.yMin));
                Corner(p, new Vector2(c.xMax - len, c.yMin), new Vector2(c.xMax, c.yMin), new Vector2(c.xMax, c.yMin + len));
                Corner(p, new Vector2(c.xMax, c.yMax - len), new Vector2(c.xMax, c.yMax), new Vector2(c.xMax - len, c.yMax));
                Corner(p, new Vector2(c.xMin + len, c.yMax), new Vector2(c.xMin, c.yMax), new Vector2(c.xMin, c.yMax - len));
            }

            private static Rect Expand(Rect r, float by) => new Rect(r.x - by, r.y - by, r.width + by * 2f, r.height + by * 2f);

            private static void Corner(Painter2D p, Vector2 a, Vector2 b, Vector2 c)
            {
                p.BeginPath();
                p.MoveTo(a); p.LineTo(b); p.LineTo(c);
                p.Stroke();
            }

            private static void RoundRect(Painter2D p, Rect r, float rad)
            {
                rad = Mathf.Min(rad, r.width * 0.5f, r.height * 0.5f);
                float x = r.x, y = r.y, w = r.width, h = r.height;
                p.MoveTo(new Vector2(x + rad, y));
                p.LineTo(new Vector2(x + w - rad, y));
                p.ArcTo(new Vector2(x + w, y), new Vector2(x + w, y + rad), rad);
                p.LineTo(new Vector2(x + w, y + h - rad));
                p.ArcTo(new Vector2(x + w, y + h), new Vector2(x + w - rad, y + h), rad);
                p.LineTo(new Vector2(x + rad, y + h));
                p.ArcTo(new Vector2(x, y + h), new Vector2(x, y + h - rad), rad);
                p.LineTo(new Vector2(x, y + rad));
                p.ArcTo(new Vector2(x, y), new Vector2(x + rad, y), rad);
                p.ClosePath();
            }
        }

        #endregion
    }
}
