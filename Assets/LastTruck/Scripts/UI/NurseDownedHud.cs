using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using LastTruck.Networking;

namespace LastTruck
{
    /// <summary>
    /// 간호사 전용: 동료가 기절하면 화면 위쪽 가운데(타이머 아래)에 카드로 알려 준다. LastTruckHud가 만들고 매 프레임 Tick을 부른다.
    ///
    ///  [카드]  기절한 동료의 캐릭터 사진 + 이름 + "기절했습니다"
    ///          - 간호사 구조 범위 안:  "[E] 길게 눌러 살리기 · 12m"   (실제 살리기 진행 막대는 기존 PlayerStatusHud에도 그대로 나온다)
    ///          - 구조 범위 밖:        "구조 범위 밖 · 35m  (20m 안으로 가까이)"
    ///          - 다른 사람이 살리는 중: "OO이(가) 살리는 중..." + 진행 막대
    ///  여러 명이 기절하면 카드가 아래로 쌓인다 (최대 3장). 살아나면 사라진다.
    ///  간호사가 아닌 캐릭터에게는 보이지 않는다.
    ///
    ///  [미리보기 - 에디터/개발 빌드 전용]  F7: 내 앞 12m에 "테스트 동료"를 기절 상태로 놓는다 (빨간 기둥으로 위치 표시).
    ///      걸어서 20m 밖으로 나가면 "범위 밖", 안으로 들어오면 "E 길게 눌러 살리기"로 바뀐다.
    ///      범위 안에서 E를 3초 누르고 있으면 살아난다. F7를 다시 누르면 지운다. 멀티플레이가 아니어도, 간호사가 아니어도 볼 수 있다.
    /// </summary>
    public class NurseDownedHud
    {
        private static readonly Color Red = new Color(1f, 0.42f, 0.38f, 1f);
        private static readonly Color Green = new Color(0.45f, 1f, 0.62f, 1f);
        private static readonly Color Amber = new Color(1f, 0.78f, 0.34f, 1f);
        private static readonly Color Cream = new Color(0.97f, 0.93f, 0.82f, 1f);
        private static readonly Color Outline = new Color(0.04f, 0.06f, 0.11f, 0.95f);

        private const int MaxCards = 3;
        private const float BaseTop = 108f;   // 평소: 타이머 바로 아래
        private float _top = BaseTop;
        private const float DefaultNurseMultiplier = 8f;   // 미리보기에서 간호사가 아닐 때 쓸 배율 (간호사 기본값)
        private const float PreviewReviveSeconds = 3f;

        private readonly StyleFontDefinition _font;
        private VisualElement _column;
        private readonly List<Card> _cards = new List<Card>();

        private float _nextNurseCheck;
        private float _nurseMultiplier = 1f;   // 1 = 간호사 아님

        private class Card
        {
            public VisualElement Root, Portrait, BarBack, BarFill, Alert;
            public Label Name, Status;
            public object Key;
            public float Age;
        }

        private struct Downed
        {
            public object Key;
            public string Name;
            public Sprite Portrait;
            public Vector3 Position;
            public float BaseRange;
            public string ReviverName;   // 다른 사람이 살리는 중이면 그 사람 이름
            public float Progress01;
        }

        public NurseDownedHud(StyleFontDefinition font) { _font = font; }

        public void Build(VisualElement root)
        {
            _column = new VisualElement { pickingMode = PickingMode.Ignore };
            _column.style.position = Position.Absolute;
            _column.style.left = 0; _column.style.right = 0; _column.style.top = BaseTop;   // 위쪽 가운데 타이머 바로 아래 (트럭 체력 막대/공격 배너가 뜨면 그 아래로)
            _column.style.alignItems = Align.Center;
            root.Add(_column);
            for (int i = 0; i < MaxCards; i++) _cards.Add(MakeCard());
        }

        // ================================================================ 갱신

        public void Tick()
        {
            if (_column == null) return;
            float dt = Time.unscaledDeltaTime;

            Transform me = FindLocalTransform();
            UpdateNurseCheck();
            UpdatePreview(me, dt);

            var list = new List<Downed>();
            bool show = me != null && !NetworkGameState.IsGameOver && (_nurseMultiplier > 1.01f || s_PreviewActive);
            if (show)
            {
                CollectRealDowned(list);
                if (s_PreviewActive) list.Add(PreviewEntry());
            }

            UpdateColumnTop(dt);

            for (int i = 0; i < _cards.Count; i++)
            {
                Card card = _cards[i];
                if (i >= list.Count)
                {
                    if (card.Root.style.display != DisplayStyle.None) card.Root.style.display = DisplayStyle.None;
                    card.Key = null;
                    continue;
                }
                Downed d = list[i];
                if (!Equals(card.Key, d.Key)) { card.Key = d.Key; card.Age = 0f; }   // 새로 기절한 사람 → 튀어나오기
                card.Age += dt;
                Fill(card, d, me);
                Animate(card);
            }
        }

        /// <summary>밤에 트럭 체력 막대 / "트럭 공격받는 중" 배너가 뜨면 그 아래로 부드럽게 내려간다 (겹치지 않게).</summary>
        private void UpdateColumnTop(float dt)
        {
            float target = BaseTop;
            float boss = TruckBossBar.VisibleBottom;
            float alarm = TruckAlarm.VisibleBottom;
            if (boss > 0f) target = Mathf.Max(target, boss + 10f);
            if (alarm > 0f) target = Mathf.Max(target, alarm + 10f);
            _top = Mathf.Lerp(_top, target, 1f - Mathf.Exp(-10f * dt));
            _column.style.top = _top;
        }

        private void Fill(Card card, Downed d, Transform me)
        {
            card.Root.style.display = DisplayStyle.Flex;
            card.Name.text = d.Name;
            card.Portrait.style.backgroundImage = d.Portrait != null ? new StyleBackground(d.Portrait) : new StyleBackground(StyleKeyword.None);

            Vector3 delta = d.Position - me.position;
            delta.y = 0f;
            float distance = delta.magnitude;
            float multiplier = _nurseMultiplier > 1.01f ? _nurseMultiplier : DefaultNurseMultiplier;
            float range = d.BaseRange * multiplier;

            bool beingRevived = !string.IsNullOrEmpty(d.ReviverName);
            if (beingRevived)
            {
                card.Status.text = d.ReviverName == "내가" ? "살리는 중... (계속 누르고 있기)" : $"{d.ReviverName}이(가) 살리는 중...";
                card.Status.style.color = Cream;
            }
            else if (distance <= range)
            {
                card.Status.text = $"{KeyBindings.Hint(GameAction.Interact)} 길게 눌러 살리기 · {distance:0}m";
                card.Status.style.color = Green;
            }
            else
            {
                card.Status.text = $"구조 범위 밖 · {distance:0}m  ({range:0}m 안으로 가까이)";
                card.Status.style.color = Amber;
            }

            bool bar = beingRevived || d.Progress01 > 0f;
            card.BarBack.style.display = bar ? DisplayStyle.Flex : DisplayStyle.None;
            card.BarFill.style.width = Length.Percent(Mathf.Clamp01(d.Progress01) * 100f);
        }

        private static void Animate(Card card)
        {
            const float popIn = 0.35f;
            float t = Mathf.Clamp01(card.Age / popIn);
            float e = EaseOutBack(t);
            card.Root.style.translate = new Translate(0f, Mathf.LerpUnclamped(-40f, 0f, e));
            card.Root.style.scale = new Scale(new Vector3(Mathf.LerpUnclamped(0.85f, 1f, e), Mathf.LerpUnclamped(0.85f, 1f, e), 1f));
            card.Root.style.opacity = Mathf.Clamp01(t * 2.5f);
            // 기절 표시 테두리가 천천히 깜빡인다 (눈에 띄게)
            float pulse = 0.55f + 0.45f * Mathf.Abs(Mathf.Sin(Time.unscaledTime * 3f));
            Color c = new Color(Red.r, Red.g, Red.b, pulse);
            card.Portrait.style.borderTopColor = card.Portrait.style.borderBottomColor =
                card.Portrait.style.borderLeftColor = card.Portrait.style.borderRightColor = c;

            // 느낌표: 또렷하게 깜빡깜빡 (켜짐/꺼짐이 분명하게) + 켜질 때 살짝 커짐
            float blink = Mathf.Repeat(Time.unscaledTime * 2.2f, 1f);
            bool on = blink < 0.6f;
            card.Alert.style.opacity = on ? 1f : 0.15f;
            float s = on ? 1f + 0.15f * Mathf.Sin(blink / 0.6f * Mathf.PI) : 1f;
            card.Alert.style.scale = new Scale(new Vector3(s, s, 1f));
        }

        // ================================================================ 데이터

        private static void CollectRealDowned(List<Downed> list)
        {
            NetworkPlayer local = NetworkPlayer.Local;
            CharacterCatalog catalog = CharacterCatalog.Instance;
            foreach (NetworkPlayer p in NetworkPlayer.All)
            {
                if (p == null || p == local || !p.IsDowned) continue;
                string reviverName = null;
                if (p.Reviver != Fusion.PlayerRef.None)
                {
                    NetworkPlayer reviver = NetworkPlayer.Find(p.Reviver);
                    reviverName = reviver == local ? "내가" : (reviver != null ? reviver.Nickname.ToString() : "동료");
                }
                list.Add(new Downed
                {
                    Key = p,
                    Name = string.IsNullOrEmpty(p.Nickname.ToString()) ? "동료" : p.Nickname.ToString(),
                    Portrait = catalog != null ? catalog.GetHeadshot(p.CharacterIndex) : null,
                    Position = p.transform.position,
                    BaseRange = p.ReviveRange,
                    ReviverName = reviverName,
                    Progress01 = p.ReviveProgress01,
                });
                if (list.Count >= MaxCards) break;
            }
        }

        private void UpdateNurseCheck()
        {
            if (Time.unscaledTime < _nextNurseCheck) return;
            _nextNurseCheck = Time.unscaledTime + 0.5f;
            CharacterAbilityController ability = LocalPlayerLookup.AbilityController;
            CharacterAbility current = ability != null && ability.enabled ? ability.CurrentAbility : null;
            _nurseMultiplier = current != null ? current.RescueRangeMultiplier : 1f;
        }

        private static Transform FindLocalTransform()
        {
            if (NetworkPlayer.Local != null) return NetworkPlayer.Local.transform;
            if (PlayerStats.OfflineLocal != null) return PlayerStats.OfflineLocal.transform;
            if (s_FallbackStats == null && Time.unscaledTime >= s_NextFallbackSearch)
            {
                s_NextFallbackSearch = Time.unscaledTime + 1f;
                s_FallbackStats = Object.FindFirstObjectByType<PlayerStats>();
            }
            return s_FallbackStats != null ? s_FallbackStats.transform : null;
        }

        private static PlayerStats s_FallbackStats;
        private static float s_NextFallbackSearch;

        // ================================================================ 미리보기 (F7)

        private static bool s_PreviewActive;
        private static Vector3 s_PreviewPos;
        private static Sprite s_PreviewPortrait;
        private static string s_PreviewName;
        private static float s_PreviewProgress;
        private static GameObject s_PreviewMarker;

        /// <summary>미리보기 켜기/끄기 (에디터/개발 빌드에서 F7).</summary>
        public static void TogglePreview(Transform me)
        {
            if (s_PreviewActive) { StopPreview(); return; }
            if (me == null) return;
            Vector3 forward = me.forward; forward.y = 0f;
            if (forward.sqrMagnitude < 0.01f) forward = Vector3.forward;
            s_PreviewPos = me.position + forward.normalized * 12f;
            s_PreviewProgress = 0f;
            s_PreviewActive = true;

            // 사진: 목록에서 간호사가 아닌 캐릭터 하나
            CharacterCatalog catalog = CharacterCatalog.Instance;
            s_PreviewPortrait = null;
            s_PreviewName = "테스트 동료";
            if (catalog != null && catalog.Characters != null)
                for (int i = 0; i < catalog.Characters.Count; i++)
                {
                    CharacterStatsData data = catalog.Characters[i];
                    if (data != null && data.portrait != null && data.name != "CharacterData_Nurse")
                    {
                        s_PreviewPortrait = catalog.GetHeadshot(i);
                        s_PreviewName = "테스트 동료 (" + data.DisplayName + ")";
                        break;
                    }
                }

            // 위치 표시용 빨간 기둥
            s_PreviewMarker = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            s_PreviewMarker.name = "NurseHudPreview_DownedTeammate";
            Object.Destroy(s_PreviewMarker.GetComponent<Collider>());
            s_PreviewMarker.transform.position = s_PreviewPos + Vector3.up * 1f;
            var renderer = s_PreviewMarker.GetComponent<Renderer>();
            if (renderer != null) renderer.material.color = new Color(1f, 0.25f, 0.2f, 1f);
            HudToast.Show("간호사 UI 미리보기: 앞쪽 12m에 기절한 테스트 동료 (F7로 끄기)", 3f);
        }

        private static void StopPreview()
        {
            s_PreviewActive = false;
            s_PreviewProgress = 0f;
            if (s_PreviewMarker != null) Object.Destroy(s_PreviewMarker);
            s_PreviewMarker = null;
        }

        private void UpdatePreview(Transform me, float dt)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            bool typing = ChatHud.IsTyping;
            if (!typing && Input.GetKeyDown(KeyCode.F7)) TogglePreview(me);
#endif
            if (!s_PreviewActive) return;
            if (me == null) { StopPreview(); return; }

            // 범위 안에서 E를 꾹 누르면 살리기 (진행 막대) → 다 차면 살아남
            Vector3 delta = s_PreviewPos - me.position; delta.y = 0f;
            float multiplier = _nurseMultiplier > 1.01f ? _nurseMultiplier : DefaultNurseMultiplier;
            bool inRange = delta.magnitude <= 2.5f * multiplier;
            bool holding = inRange && KeyBindings.Held(GameAction.Interact);
            s_PreviewProgress = holding ? s_PreviewProgress + dt / PreviewReviveSeconds : 0f;
            if (s_PreviewProgress >= 1f)
            {
                StopPreview();
                HudToast.Show("테스트 동료를 살렸습니다 (미리보기)", 2.5f);
            }
        }

        private static Downed PreviewEntry()
        {
            return new Downed
            {
                Key = "preview",
                Name = s_PreviewName,
                Portrait = s_PreviewPortrait,
                Position = s_PreviewPos,
                BaseRange = 2.5f,
                ReviverName = s_PreviewProgress > 0f ? "내가" : null,
                Progress01 = s_PreviewProgress,
            };
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            s_PreviewActive = false;
            s_PreviewMarker = null;
            s_FallbackStats = null;
        }

        // ================================================================ 부품

        private Card MakeCard()
        {
            var card = new Card();
            card.Root = new VisualElement { pickingMode = PickingMode.Ignore };
            card.Root.style.width = 560;
            card.Root.style.flexDirection = FlexDirection.Row;
            card.Root.style.alignItems = Align.Center;
            card.Root.style.marginBottom = 8;
            card.Root.style.paddingLeft = 14; card.Root.style.paddingRight = 18;
            card.Root.style.paddingTop = 10; card.Root.style.paddingBottom = 10;

            LastTruckUiSkin skin = LastTruckUiSkin.Get();
            bool poly = skin != null && skin.polyTheme && skin.hudBand != null;
            if (poly)
            {
                // 도전과제 알림과 같은 그늘 띠 + 위아래 가는 선 (빨강)
                card.Root.style.width = 700;
                card.Root.style.paddingLeft = 90; card.Root.style.paddingRight = 90;
                card.Root.style.backgroundImage = new StyleBackground(skin.hudBand);
                for (int i = 0; i < 2; i++)
                {
                    var line = new VisualElement { pickingMode = PickingMode.Ignore };
                    line.style.position = Position.Absolute;
                    line.style.left = 0; line.style.right = 0; line.style.height = 2;
                    if (i == 0) line.style.top = 3; else line.style.bottom = 3;
                    line.style.backgroundImage = new StyleBackground(skin.hudBand);
                    line.style.unityBackgroundImageTintColor = Red;
                    line.style.opacity = 0.9f;
                    card.Root.Add(line);
                }
            }
            else
            {
                card.Root.style.backgroundColor = new Color(0.07f, 0.09f, 0.15f, 0.94f);
                Radius(card.Root, 14);
                Border(card.Root, 3, Red);
            }

            // 캐릭터 사진
            card.Portrait = new VisualElement { pickingMode = PickingMode.Ignore };
            card.Portrait.style.width = 76; card.Portrait.style.height = 76;
            card.Portrait.style.flexShrink = 0;
            card.Portrait.style.marginRight = 14;
            card.Portrait.style.backgroundColor = new Color(0.16f, 0.06f, 0.06f, 0.9f);
            card.Portrait.style.unityBackgroundScaleMode = ScaleMode.ScaleToFit;
            Radius(card.Portrait, 10);
            Border(card.Portrait, 3, Red);
            card.Root.Add(card.Portrait);

            // 사진 왼쪽 위 깜빡이는 빨간 느낌표
            card.Alert = new VisualElement { pickingMode = PickingMode.Ignore };
            card.Alert.style.position = Position.Absolute;
            card.Alert.style.left = -10; card.Alert.style.top = -10;
            card.Alert.style.width = 30; card.Alert.style.height = 30;
            card.Alert.style.alignItems = Align.Center;
            card.Alert.style.justifyContent = Justify.Center;
            card.Alert.style.backgroundColor = new Color(0.86f, 0.12f, 0.1f, 1f);
            Radius(card.Alert, 15);
            Border(card.Alert, 2, new Color(1f, 0.92f, 0.85f, 1f));
            Label bang = Text("!", 20, Color.white);
            bang.style.unityTextAlign = TextAnchor.MiddleCenter;
            card.Alert.Add(bang);
            card.Portrait.Add(card.Alert);

            var col = new VisualElement { pickingMode = PickingMode.Ignore };
            col.style.flexGrow = 1; col.style.flexShrink = 1;

            var top = new VisualElement { pickingMode = PickingMode.Ignore };
            top.style.flexDirection = FlexDirection.Row;
            top.style.alignItems = Align.Center;
            card.Name = Text("", 27, Cream);
            card.Name.style.marginRight = 10;
            top.Add(card.Name);
            top.Add(Text("기절했습니다", 20, Red));
            col.Add(top);

            card.Status = Text("", 18, Green);
            card.Status.style.marginTop = 4;
            col.Add(card.Status);

            card.BarBack = new VisualElement { pickingMode = PickingMode.Ignore };
            card.BarBack.style.height = 8;
            card.BarBack.style.marginTop = 6;
            card.BarBack.style.backgroundColor = new Color(0f, 0f, 0f, 0.55f);
            Radius(card.BarBack, 4);
            card.BarFill = new VisualElement { pickingMode = PickingMode.Ignore };
            card.BarFill.style.height = Length.Percent(100);
            card.BarFill.style.width = Length.Percent(0);
            card.BarFill.style.backgroundColor = Green;
            Radius(card.BarFill, 4);
            card.BarBack.Add(card.BarFill);
            card.BarBack.style.display = DisplayStyle.None;
            col.Add(card.BarBack);

            card.Root.Add(col);
            card.Root.style.display = DisplayStyle.None;
            _column.Add(card.Root);
            return card;
        }

        private Label Text(string text, int size, Color color)
        {
            var l = new Label(text) { pickingMode = PickingMode.Ignore };
            l.style.unityFontDefinition = _font;
            l.style.fontSize = size;
            l.style.color = color;
            l.style.unityFontStyleAndWeight = FontStyle.Bold;
            l.style.unityTextOutlineWidth = Mathf.Clamp(size * 0.05f, 0.8f, 1.6f);
            l.style.unityTextOutlineColor = Outline;
            l.style.marginLeft = l.style.marginRight = l.style.marginTop = l.style.marginBottom = 0;
            l.style.paddingLeft = l.style.paddingRight = l.style.paddingTop = l.style.paddingBottom = 0;
            return l;
        }

        private static void Radius(VisualElement e, float r)
        {
            e.style.borderTopLeftRadius = e.style.borderTopRightRadius = e.style.borderBottomLeftRadius = e.style.borderBottomRightRadius = r;
        }

        private static void Border(VisualElement e, float w, Color c)
        {
            e.style.borderTopWidth = e.style.borderBottomWidth = e.style.borderLeftWidth = e.style.borderRightWidth = w;
            e.style.borderTopColor = e.style.borderBottomColor = e.style.borderLeftColor = e.style.borderRightColor = c;
        }

        private static float EaseOutBack(float t)
        {
            t = Mathf.Clamp01(t);
            const float c1 = 1.70158f, c3 = c1 + 1f;
            return 1f + c3 * Mathf.Pow(t - 1f, 3f) + c1 * Mathf.Pow(t - 1f, 2f);
        }
    }
}
