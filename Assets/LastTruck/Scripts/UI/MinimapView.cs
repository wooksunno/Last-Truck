using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace LastTruck
{
    /// <summary>
    /// 오른쪽 위 원형 미니맵 (UI Toolkit). 위치 계산은 CraftingSystem.MinimapUI가 하고, 이 화면은 받은 값으로 그리기만 한다.
    ///  - 좌표는 미니맵 중심 기준 픽셀 (오른쪽 +x, 위쪽 +y). 둥근 판 밖은 잘린다.
    ///  - 자원 점, 내 캐릭터 화살표(바라보는 방향), 트럭(범위 안: 아이콘 / 밖: 테두리 화살표), 동료 점.
    /// </summary>
    public class MinimapView : MonoBehaviour
    {
        private const string PanelSettingsPath = "UI/LastTruckHudPanelSettings";
        private const string UssPath = "UI/LastTruckMinimap";

        private VisualElement _frame, _map, _dots, _player, _truckArrow, _truckMarker, _terrain;
        private readonly List<VisualElement> _dotPool = new List<VisualElement>();
        private readonly Dictionary<int, VisualElement> _markers = new Dictionary<int, VisualElement>();
        private float _radius;

        public float Radius => _radius;

        public static MinimapView Create(float pixelRadius)
        {
            LastTruckUiSkin skin = LastTruckUiSkin.Get();
            PanelSettings settings = Resources.Load<PanelSettings>(PanelSettingsPath);
            StyleSheet uss = Resources.Load<StyleSheet>(UssPath);
            if (skin == null || settings == null || uss == null) return null;

            var go = new GameObject("UIDocument_Minimap");
            DontDestroyOnLoad(go);
            var view = go.AddComponent<MinimapView>();
            var doc = go.AddComponent<UIDocument>();
            doc.panelSettings = settings;
            doc.sortingOrder = 2;
            view.Build(doc.rootVisualElement, uss, skin, pixelRadius);
            return view;
        }

        private void Build(VisualElement root, StyleSheet uss, LastTruckUiSkin skin, float radius)
        {
            _radius = radius;
            root.styleSheets.Add(uss);
            root.AddToClassList("lt-root");
            root.pickingMode = PickingMode.Ignore;

            float size = radius * 2f;
            _frame = new VisualElement { pickingMode = PickingMode.Ignore };
            _frame.AddToClassList("mm-frame");
            _frame.style.width = size + 28f;
            _frame.style.height = size + 28f;
            root.Add(_frame);

            var shadow = new VisualElement { pickingMode = PickingMode.Ignore };
            shadow.AddToClassList("mm-shadow");
            _frame.Add(shadow);

            // 둥근 지도 (밖은 잘린다)
            _map = new VisualElement { pickingMode = PickingMode.Ignore };
            _map.AddToClassList("mm-map");
            _map.style.width = size;
            _map.style.height = size;
            _map.style.borderTopLeftRadius = _map.style.borderTopRightRadius = _map.style.borderBottomLeftRadius = _map.style.borderBottomRightRadius = radius;
            _frame.Add(_map);

            // 지도 바탕 (WorldMapData). 내 위치에 맞춰 SetWorldView가 옮긴다.
            // 미니맵은 안개(미탐색 어둡게) 없이 지도 전체를 밝게 보여 준다 — 가 본 곳 표시는 M 지도에서만.
            _terrain = new VisualElement { pickingMode = PickingMode.Ignore };
            _terrain.style.position = Position.Absolute;
            var terrainMap = new VisualElement { pickingMode = PickingMode.Ignore };
            FillParent(terrainMap);
            Texture2D mapTex = WorldMapData.MapTexture;
            if (mapTex != null) terrainMap.style.backgroundImage = new StyleBackground(mapTex);
            terrainMap.style.unityBackgroundScaleMode = ScaleMode.StretchToFill;
            _terrain.Add(terrainMap);
            _map.Add(_terrain);

            // 지도 그림(위에서 찍은 실제 땅 색)이 시작 지역처럼 짙은 흙빛이면 어둡게 보여서, 옅은 밝은 막을 한 겹 얹는다.
            // 못 가는 곳은 검은색 그대로 두려고 갈 수 있는 곳 모양(MaskTexture)으로만 얹는다.
            var brighten = new VisualElement { pickingMode = PickingMode.Ignore };
            FillParent(brighten);
            var brightColor = new Color(1f, 0.97f, 0.9f, 0.14f);
            Texture2D mask = WorldMapData.MaskTexture;
            if (mask != null)
            {
                brighten.style.backgroundImage = new StyleBackground(mask);
                brighten.style.unityBackgroundImageTintColor = brightColor;
                brighten.style.unityBackgroundScaleMode = ScaleMode.StretchToFill;
                _terrain.Add(brighten);
            }
            else
            {
                brighten.style.backgroundColor = brightColor;
                _map.Add(brighten);
            }

            // 가장자리만 살짝 어둡게 (지도가 둥근 테 안으로 자연스럽게 스며들게). 가운데는 그대로 밝다
            var vignette = new VisualElement { pickingMode = PickingMode.Ignore };
            FillParent(vignette);
            vignette.style.borderTopLeftRadius = vignette.style.borderTopRightRadius = vignette.style.borderBottomLeftRadius = vignette.style.borderBottomRightRadius = radius;
            vignette.style.borderLeftWidth = vignette.style.borderRightWidth = vignette.style.borderTopWidth = vignette.style.borderBottomWidth = 7f;
            vignette.style.borderLeftColor = vignette.style.borderRightColor = vignette.style.borderTopColor = vignette.style.borderBottomColor = new Color(0f, 0f, 0f, 0.16f);
            _map.Add(vignette);

            // 거리 고리 (반경 1/2)
            var ring = new VisualElement { pickingMode = PickingMode.Ignore };
            ring.AddToClassList("mm-range");
            ring.style.width = radius; ring.style.height = radius;
            ring.style.left = radius * 0.5f; ring.style.top = radius * 0.5f;
            ring.style.borderTopLeftRadius = ring.style.borderTopRightRadius = ring.style.borderBottomLeftRadius = ring.style.borderBottomRightRadius = radius * 0.5f;
            _map.Add(ring);

            _dots = new VisualElement { pickingMode = PickingMode.Ignore };
            _dots.AddToClassList("mm-layer");
            _map.Add(_dots);

            _truckMarker = new VisualElement { pickingMode = PickingMode.Ignore };
            _truckMarker.AddToClassList("mm-truck");
            Sprite truck = UiIcons.Get("truck");
            if (truck != null) _truckMarker.style.backgroundImage = new StyleBackground(truck);
            else _truckMarker.AddToClassList("mm-truck--dot");
            _map.Add(_truckMarker);

            _truckArrow = new Triangle(new Color(1f, 0.65f, 0.1f)) { pickingMode = PickingMode.Ignore };
            _truckArrow.AddToClassList("mm-truck-arrow");
            _map.Add(_truckArrow);

            _player = new Triangle(new Color(0.3f, 0.85f, 1f)) { pickingMode = PickingMode.Ignore };
            _player.AddToClassList("mm-player");
            _map.Add(_player);

            // 테두리 고리 + 북쪽 표시
            var frameRing = new VisualElement { pickingMode = PickingMode.Ignore };
            frameRing.AddToClassList("mm-ring");
            frameRing.AddToClassList("mm-ring--plain");   // 시계 판과 같은 금색 고리 (Kenney 고리 그림은 파란 화살표가 있어 어울리지 않았다)
            _frame.Add(frameRing);

            var north = new Label("N") { pickingMode = PickingMode.Ignore };
            north.AddToClassList("mm-north");
            if (LastTruckHud.SharedFont.HasValue) north.style.unityFontDefinition = LastTruckHud.SharedFont.Value;
            _frame.Add(north);

            BuildHint(root, skin, size + 28f);
        }

        // ------------------------------------------------------------------ 미니맵 아래 안내 (지도 열기 / 점 모양)

        /// <summary>미니맵 바로 아래: [M] 지도 안내 + "속이 빈 점 = 아래(동굴 속)" 범례. 표시 설정은 지도(M) 안으로 옮겼다.</summary>
        private void BuildHint(VisualElement root, LastTruckUiSkin skin, float frameSize)
        {
            var holder = new VisualElement { pickingMode = PickingMode.Ignore };
            holder.style.position = Position.Absolute;
            holder.style.right = 22;
            holder.style.top = 22 + frameSize + 4;
            holder.style.width = frameSize;
            holder.style.alignItems = Align.Center;
            root.Add(holder);
            _hint = holder;

            var pill = new VisualElement { pickingMode = PickingMode.Ignore };
            pill.style.flexDirection = FlexDirection.Row;
            pill.style.alignItems = Align.Center;
            pill.style.paddingLeft = 14; pill.style.paddingRight = 14;
            pill.style.height = 32;
            if (skin != null && skin.panelBrownDark != null) UiToolkitSkin.Slice(pill, skin.panelBrownDark, 0.3f, Color.white);
            pill.Add(MiniLabel("[M] 지도", 16, new Color(0.95f, 0.88f, 0.7f)));
            holder.Add(pill);

            var note = MiniLabel("내 높이의 자원만 보여요", 14, new Color(0.85f, 0.93f, 1f));
            note.style.marginTop = 4;
            holder.Add(note);
        }

        private VisualElement _hint;

        /// <summary>예전 미니맵 표시 설정 창이 커서를 원하던 자리. 지금은 지도(M)가 열려 있을 때 커서를 풀어 준다.</summary>
        public static bool WantsCursor => WorldMapView.IsOpen;

        private static Label MiniLabel(string text, float size, Color color)
        {
            var l = new Label(text) { pickingMode = PickingMode.Ignore };
            l.AddToClassList("lt-text");
            l.style.fontSize = size;
            l.style.color = color;
            l.style.unityFontStyleAndWeight = FontStyle.Bold;
            l.style.unityTextOutlineWidth = 1f;
            l.style.unityTextOutlineColor = new Color(0.03f, 0.05f, 0.1f, 0.95f);
            if (LastTruckHud.SharedFont.HasValue) l.style.unityFontDefinition = LastTruckHud.SharedFont.Value;
            return l;
        }

        public void SetVisible(bool visible)
        {
            if (_frame != null) _frame.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
            if (_hint != null) _hint.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void Place(VisualElement e, Vector2 pos, float size)
        {
            e.style.left = _radius + pos.x - size * 0.5f;
            e.style.top = _radius - pos.y - size * 0.5f;
        }

        /// <summary>내 캐릭터가 바라보는 방향 (월드 Y 회전, 도).</summary>
        public void SetPlayerHeading(float yawDeg)
        {
            if (_player == null) return;
            Place(_player, Vector2.zero, 18f);
            _player.style.rotate = new Rotate(new Angle(yawDeg, AngleUnit.Degree));
        }

        /// <summary>트럭: inside면 지도 위 위치에 아이콘, 아니면 테두리에서 방향(bearing, 도)을 가리키는 화살표.</summary>
        public void SetTruck(bool exists, bool inside, Vector2 pos, float bearingDeg)
        {
            if (_truckMarker == null) return;
            _truckMarker.style.display = exists && inside ? DisplayStyle.Flex : DisplayStyle.None;
            _truckArrow.style.display = exists && !inside ? DisplayStyle.Flex : DisplayStyle.None;
            if (!exists) return;
            if (inside) Place(_truckMarker, pos, 26f);
            else
            {
                float r = _radius - 14f, b = bearingDeg * Mathf.Deg2Rad;
                Place(_truckArrow, new Vector2(Mathf.Sin(b) * r, Mathf.Cos(b) * r), 22f);
                _truckArrow.style.rotate = new Rotate(new Angle(bearingDeg, AngleUnit.Degree));
            }
        }

        /// <summary>자원 점 i번을 놓는다. 다 놓은 뒤 HideDotsFrom(개수)로 남은 점을 숨긴다.</summary>
        public void SetDot(int i, Vector2 pos, Color color)
        {
            while (_dotPool.Count <= i)
            {
                var d = new VisualElement { pickingMode = PickingMode.Ignore };
                d.AddToClassList("mm-dot");
                _dots.Add(d);
                _dotPool.Add(d);
            }
            VisualElement dot = _dotPool[i];
            dot.style.display = DisplayStyle.Flex;
            dot.style.backgroundColor = color;
            Place(dot, pos, 9f);
        }

        /// <summary>가 본 곳 지도 바탕을 내 위치(center)가 미니맵 가운데에 오도록 옮긴다. ppm = 화면 픽셀 / 월드 m.</summary>
        public void SetWorldView(Vector3 center, float ppm)
        {
            if (_terrain == null) return;
            _terrain.style.width = WorldMapData.Width * ppm;
            _terrain.style.height = WorldMapData.Height * ppm;
            _terrain.style.left = _radius - (center.x - WorldMapData.Min.x) * ppm;
            _terrain.style.top = _radius - (WorldMapData.Max.y - center.z) * ppm;
        }

        private static void FillParent(VisualElement e)
        {
            e.style.position = Position.Absolute;
            e.style.left = 0; e.style.top = 0; e.style.right = 0; e.style.bottom = 0;
        }

        public void HideDotsFrom(int count)
        {
            for (int i = count; i < _dotPool.Count; i++)
                _dotPool[i].style.display = DisplayStyle.None;
        }

        /// <summary>동료 같은 추가 표시 (key별로 하나). 범위 밖은 부르는 쪽에서 테두리에 붙여서 넘긴다.</summary>
        public void SetMarker(int key, Vector2 pos, Color color, bool visible)
        {
            if (!_markers.TryGetValue(key, out VisualElement m))
            {
                m = new VisualElement { pickingMode = PickingMode.Ignore };
                m.AddToClassList("mm-mate");
                _map.Add(m);
                _markers[key] = m;
            }
            m.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
            if (!visible) return;
            m.style.backgroundColor = color;
            Place(m, pos, 13f);
            m.BringToFront();
            _player.BringToFront();
        }

        public void RemoveMarker(int key)
        {
            if (_markers.TryGetValue(key, out VisualElement m))
            {
                m.RemoveFromHierarchy();
                _markers.Remove(key);
            }
        }

        /// <summary>위쪽을 가리키는 삼각형 (회전으로 방향을 나타낸다).</summary>
        private class Triangle : VisualElement
        {
            private readonly Color _color;

            public Triangle(Color color)
            {
                _color = color;
                generateVisualContent += Draw;
            }

            private void Draw(MeshGenerationContext ctx)
            {
                Rect r = contentRect;
                var p = ctx.painter2D;
                p.fillColor = _color;
                p.strokeColor = new Color(0.08f, 0.06f, 0.04f, 0.9f);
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
    }
}
