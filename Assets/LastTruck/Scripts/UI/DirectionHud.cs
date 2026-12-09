using System.Collections.Generic;
using LastTruck.Networking;
using UnityEngine;
using UnityEngine.UIElements;

namespace LastTruck
{
    /// <summary>
    /// 트럭과 동료가 어느 쪽에 있는지 알려 주는 표시.
    ///  - 화면 밖: 화면 둘레(타원)를 따라 도는 동그란 표시 + 그쪽을 가리키는 화살촉 + 거리(m)
    ///  - 화면 안: 거리만 작게 (트럭 내구도 막대 / 동료 이름표 바로 위)
    ///  - 동료는 사람마다 색이 다르고, 기절하면 빨간 십자로 바뀌어 두근거린다.
    ///  - 아주 가까우면, 트럭에 타 있으면(트럭), 창이나 지도가 열려 있으면 숨긴다.
    /// LastTruckHud가 만들고 매 프레임 Tick을 부른다.
    /// </summary>
    public class DirectionHud
    {
        private const float NearHide = 8f, NearShow = 14f;      // 이 거리 사이에서 서서히 나타난다(m)
        private const float NameplateRange = 60f;               // 동료 이름표(TeammateNameplates)가 보이는 거리
        private const float RadiusX = 0.40f, RadiusY = 0.33f;   // 표시가 도는 타원 (화면 크기 대비). 가장자리의 다른 HUD와 겹치지 않는 크기
        private const float Disc = 58f, Orbit = 108f;

        private static readonly Color TruckColor = new Color(1f, 0.8f, 0.34f);
        private static readonly Color DownedColor = new Color(1f, 0.38f, 0.34f);
        private static readonly Color Cream = new Color(0.97f, 0.93f, 0.82f);
        private static readonly Color[] MateColors =
        {
            new Color(0.45f, 0.78f, 1f), new Color(0.52f, 0.93f, 0.55f), new Color(0.83f, 0.66f, 1f),
        };

        private readonly StyleFontDefinition _font;
        private VisualElement _root;
        private Marker _truckMarker;
        private readonly Dictionary<NetworkPlayer, Marker> _mates = new Dictionary<NetworkPlayer, Marker>();
        private readonly List<NetworkPlayer> _gone = new List<NetworkPlayer>();

        public DirectionHud(StyleFontDefinition font)
        {
            _font = font;
        }

        public void Build(VisualElement root)
        {
            _root = new VisualElement { pickingMode = PickingMode.Ignore, name = "DirectionHud" };
            _root.style.position = Position.Absolute;
            _root.style.left = _root.style.top = _root.style.right = _root.style.bottom = 0;
            root.Add(_root);

            _truckMarker = new Marker(_font);
            _truckMarker.SetLook("truck", TruckColor);
            _root.Add(_truckMarker);
        }

        /// <param name="me">내 캐릭터 (없으면 전부 숨긴다)</param>
        /// <param name="truck">트럭 (없으면 null)</param>
        /// <param name="truckTop">트럭 맨 위의 높이 (내구도 막대와 같은 기준)</param>
        /// <param name="seated">내가 트럭에 타 있는가</param>
        public void Tick(Transform me, Transform truck, float truckTop, bool seated)
        {
            Camera cam = Camera.main;
            var ui = CraftingSystem.GameUIController.Instance;
            bool show = me != null && cam != null && _root.panel != null && !WorldMapView.IsOpen && !(ui != null && ui.IsPopupOpen);
            _root.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
            if (!show) return;

            float dt = Time.unscaledDeltaTime;

            if (truck != null && !seated)
            {
                float top = float.IsNaN(truckTop) ? truck.position.y + 3.5f : truckTop;
                Vector3 world = new Vector3(truck.position.x, top + 0.45f, truck.position.z);
                // 화면 안에서는 내구도 막대(위로 36)가 있으므로 그 위에 거리만
                Place(_truckMarker, cam, world, Vector3.Distance(me.position, truck.position), null, true, 46f, false, dt);
            }
            else _truckMarker.Hide();

            TickMates(cam, me, seated, dt);
        }

        private void TickMates(Camera cam, Transform me, bool seated, float dt)
        {
            int index = 0;
            IReadOnlyList<NetworkPlayer> all = NetworkPlayer.All;
            for (int i = 0; i < all.Count; i++)
            {
                NetworkPlayer p = all[i];
                if (p == null || p.IsLocal) continue;
                Color color = MateColors[index++ % MateColors.Length];

                if (!_mates.TryGetValue(p, out Marker m))
                {
                    m = new Marker(_font);
                    _mates[p] = m;
                    _root.Add(m);
                }

                // 트럭에 탄 동료는 트럭 표시가 대신한다 (나도 타 있으면 바로 옆이다)
                if (p.IsSeated) { m.Hide(); continue; }

                bool downed = p.IsDowned;
                m.SetLook(downed ? "aid_cross" : "user", downed ? DownedColor : color);
                float distance = Vector3.Distance(me.position, p.transform.position);
                Place(m, cam, p.transform.position + Vector3.up * 2.3f, distance, p.Nickname.ToString(), distance < NameplateRange, 40f, downed, dt);
            }

            _gone.Clear();
            foreach (KeyValuePair<NetworkPlayer, Marker> kv in _mates)
            {
                bool listed = false;
                for (int i = 0; i < all.Count && !listed; i++) listed = all[i] == kv.Key;
                if (!listed) _gone.Add(kv.Key);
            }
            foreach (NetworkPlayer p in _gone)
            {
                _mates[p].RemoveFromHierarchy();
                _mates.Remove(p);
            }
        }

        /// <param name="hasOwnPlate">화면 안에서는 다른 표시(막대/이름표)가 이미 있다 → 거리만 보여 준다</param>
        /// <param name="lift">화면 안에서 거리 글자를 띄우는 높이(px)</param>
        private void Place(Marker m, Camera cam, Vector3 world, float distance, string name, bool hasOwnPlate, float lift, bool urgent, float dt)
        {
            float alpha = urgent ? 1f : Mathf.InverseLerp(NearHide, NearShow, distance);
            if (alpha <= 0.01f) { m.Hide(); return; }

            float w = _root.layout.width, h = _root.layout.height;
            if (!(w > 1f) || !(h > 1f)) { m.Hide(); return; }

            Vector3 v = cam.WorldToViewportPoint(world);
            bool onScreen = v.z > 0f && v.x > 0.05f && v.x < 0.95f && v.y > 0.05f && v.y < 0.95f;

            Vector2 pos;
            float angle = 0f;
            if (onScreen)
            {
                pos = RuntimePanelUtils.CameraTransformWorldToPanel(_root.panel, world, cam);
                pos.y -= lift;
            }
            else
            {
                // 카메라가 보는 화면에서의 방향 (뒤에 있으면 아래쪽으로 나온다)
                Vector3 local = cam.transform.InverseTransformPoint(world);
                Vector2 dir = new Vector2(local.x, -local.y);
                dir = dir.sqrMagnitude > 0.0001f ? dir.normalized : Vector2.up;

                float rx = w * RadiusX, ry = h * RadiusY;
                float t = 1f / Mathf.Sqrt(dir.x * dir.x / (rx * rx) + dir.y * dir.y / (ry * ry));
                pos = new Vector2(w * 0.5f, h * 0.5f) + dir * t;
                angle = Mathf.Atan2(dir.x, -dir.y) * Mathf.Rad2Deg;
            }

            m.Show(pos, angle, onScreen, hasOwnPlate, distance, name, alpha, urgent, dt);
        }

        // ------------------------------------------------------------ 표시 하나

        private class Marker : VisualElement
        {
            private readonly VisualElement _disc, _icon, _orbit;
            private readonly Arrow _arrow;
            private readonly Label _label;
            private Vector2 _pos;
            private bool _shown, _wasOnScreen;
            private string _iconName;
            private Color _color;
            private int _meters = -1;
            private string _name;

            public Marker(StyleFontDefinition font)
            {
                pickingMode = PickingMode.Ignore;
                style.position = Position.Absolute;
                style.left = style.top = 0;
                style.width = style.height = 0;   // 크기 0인 점을 옮기고, 그림은 그 점을 가운데로 그린다
                style.overflow = Overflow.Visible;
                style.display = DisplayStyle.None;

                // 화살촉은 동그라미 둘레를 돈다
                _orbit = Centered(Orbit);
                _arrow = new Arrow { pickingMode = PickingMode.Ignore };
                _arrow.style.position = Position.Absolute;
                _arrow.style.width = 32;
                _arrow.style.height = 20;
                _arrow.style.left = Orbit * 0.5f - 16f;
                _arrow.style.top = 0;
                _orbit.Add(_arrow);
                Add(_orbit);

                _disc = Centered(Disc);
                _disc.style.backgroundColor = new Color(0.16f, 0.11f, 0.07f, 0.86f);
                _disc.style.borderTopLeftRadius = _disc.style.borderTopRightRadius = _disc.style.borderBottomLeftRadius = _disc.style.borderBottomRightRadius = Disc * 0.5f;
                _disc.style.borderTopWidth = _disc.style.borderBottomWidth = _disc.style.borderLeftWidth = _disc.style.borderRightWidth = 3;
                _disc.style.alignItems = Align.Center;
                _disc.style.justifyContent = Justify.Center;
                _icon = new VisualElement { pickingMode = PickingMode.Ignore };
                _icon.style.width = _icon.style.height = 36;
                _disc.Add(_icon);
                Add(_disc);

                _label = new Label { pickingMode = PickingMode.Ignore };
                _label.style.position = Position.Absolute;
                _label.style.width = 200;
                _label.style.left = -100;
                _label.style.unityTextAlign = TextAnchor.MiddleCenter;
                _label.style.unityFontDefinition = font;
                _label.style.unityFontStyleAndWeight = FontStyle.Bold;
                _label.style.fontSize = 20;
                _label.style.color = Cream;
                _label.style.unityTextOutlineWidth = 1.2f;
                _label.style.unityTextOutlineColor = new Color(0.15f, 0.09f, 0.03f, 0.95f);
                Add(_label);
            }

            private static VisualElement Centered(float size)
            {
                var e = new VisualElement { pickingMode = PickingMode.Ignore };
                e.style.position = Position.Absolute;
                e.style.width = e.style.height = size;
                e.style.left = e.style.top = -size * 0.5f;
                return e;
            }

            public void SetLook(string icon, Color color)
            {
                if (_iconName != icon)
                {
                    _iconName = icon;
                    Sprite s = UiIcons.Get(icon);
                    _icon.style.backgroundImage = s != null ? new StyleBackground(s) : new StyleBackground(StyleKeyword.None);
                }
                if (_color == color) return;
                _color = color;
                _disc.style.borderTopColor = _disc.style.borderBottomColor = _disc.style.borderLeftColor = _disc.style.borderRightColor = color;
                // 트럭 그림은 원래 색이 있고, 사람/십자는 흰 그림이라 동료 색을 입힌다
                _icon.style.unityBackgroundImageTintColor = _iconName == "truck" ? Color.white : color;
                _arrow.SetColor(color);
            }

            public void Hide()
            {
                if (!_shown) return;
                _shown = false;
                style.display = DisplayStyle.None;
            }

            public void Show(Vector2 pos, float angle, bool onScreen, bool hasOwnPlate, float distance, string name, float alpha, bool urgent, float dt)
            {
                // 화면 안에서는 대상에 딱 붙고, 둘레를 돌 때는 부드럽게 미끄러진다
                _pos = !_shown || (onScreen && _wasOnScreen) ? pos : Vector2.Lerp(_pos, pos, 1f - Mathf.Exp(-16f * dt));
                _wasOnScreen = onScreen && (_wasOnScreen || (pos - _pos).sqrMagnitude < 16f);

                if (!_shown)
                {
                    _shown = true;
                    style.display = DisplayStyle.Flex;
                }

                bool disc = !onScreen || !hasOwnPlate;
                _disc.style.display = disc ? DisplayStyle.Flex : DisplayStyle.None;
                _orbit.style.display = onScreen ? DisplayStyle.None : DisplayStyle.Flex;
                _orbit.style.rotate = new Rotate(new Angle(angle, AngleUnit.Degree));
                // 아래쪽을 가리킬 때는 화살촉과 겹치지 않게 글자를 위로
                bool labelAbove = !onScreen && Mathf.Abs(Mathf.DeltaAngle(angle, 180f)) < 50f;
                _label.style.top = !disc ? -12f : labelAbove ? -Disc * 0.5f - 26f : Disc * 0.5f + 2f;

                int meters = Mathf.RoundToInt(distance);
                string shownName = disc ? name : null;
                if (meters != _meters || shownName != _name)
                {
                    _meters = meters;
                    _name = shownName;
                    _label.text = string.IsNullOrEmpty(shownName) ? meters + "m" : shownName + "  " + meters + "m";
                }

                style.opacity = alpha;
                float pulse = urgent ? 1f + 0.1f * Mathf.Sin(Time.unscaledTime * 7f) : 1f;
                style.scale = new Scale(new Vector3(pulse, pulse, 1f));
                style.translate = new Translate(_pos.x, _pos.y);
            }
        }

        /// <summary>위쪽을 가리키는 납작한 화살촉.</summary>
        private class Arrow : VisualElement
        {
            private Color _color = Color.white;

            public Arrow()
            {
                generateVisualContent += Draw;
            }

            public void SetColor(Color c)
            {
                _color = c;
                MarkDirtyRepaint();
            }

            private void Draw(MeshGenerationContext ctx)
            {
                Rect r = contentRect;
                Painter2D p = ctx.painter2D;
                p.fillColor = _color;
                p.strokeColor = new Color(0.12f, 0.08f, 0.04f, 0.9f);
                p.lineWidth = 2f;
                p.lineJoin = LineJoin.Round;
                p.BeginPath();
                p.MoveTo(new Vector2(r.width * 0.5f, 1f));
                p.LineTo(new Vector2(r.width - 1f, r.height - 1f));
                p.LineTo(new Vector2(r.width * 0.5f, r.height * 0.7f));
                p.LineTo(new Vector2(1f, r.height - 1f));
                p.ClosePath();
                p.Fill();
                p.Stroke();
            }
        }
    }
}
