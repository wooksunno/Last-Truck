using System.Collections.Generic;
using CraftingSystem;
using UnityEngine;

namespace LastTruck
{
    /// <summary>
    /// 트럭 메뉴 둘러보기 + 가공 튜토리얼.
    ///
    /// 둘러보기 (트럭 카드에서 Tab을 누른 뒤부터)
    ///   원형 메뉴의 6칸 중 잠긴 가공을 뺀 5칸(보관함 → 제작 → 도감 → 강화 → 도전과제)을 차례로 직접 들어가 보게 한다.
    ///   - 원형 메뉴가 열려 있으면: 그 칸에 빛 테를 두르고 "마우스를 ○○으로 움직여 클릭" 길잡이 카드 (게임을 멈추지 않는다).
    ///     다른 칸은 확정되지 않는다 (TruckRadialMenu.OnlyIndex).
    ///   - 메뉴가 닫혀 있고 트럭 근처면: "Tab으로 트럭 메뉴를 열어요" 길잡이 카드.
    ///   - 그 칸을 고르면 창이 열리고, 그 창을 설명하는 카드(게임 멈춤)가 뜬다. 마지막 장에서 Tab을 누르면 창이 닫히고
    ///     원형 메뉴가 다시 열리며 다음 칸으로 넘어간다. 도전과제 설명에서 "모닥불 설치하기"를 다음 목표로 알려 주고 끝난다.
    ///
    /// 가공 (도전과제 "모닥불 설치하기"를 깨면)
    ///   "가공이 열렸어요" 카드 → (트럭 창이 열려 있으면 가공 탭 클릭 / 아니면 Tab → 원형 메뉴의 가공 칸 길잡이) → 가공 창 설명.
    ///
    /// 둘러보기 진행 칸은 PlayerPrefs에 남겨서, 도중에 게임을 껐다 켜도 이어서 한다.
    /// </summary>
    public partial class TutorialDirector
    {
        private static readonly int[] TourOrder = { 0, 1, 3, 4, 5 };   // 2(가공)는 잠겨 있어서 뺀다
        private static readonly string[] RadialNames = { "보관함", "제작", "가공", "도감", "강화", "도전과제" };
        private static readonly string[] RadialDirs = { "위로", "오른쪽 위로", "오른쪽 아래로", "아래로", "왼쪽 아래로", "왼쪽 위로" };
        private static readonly string[] RadialAbout =
        {
            "재료를 트럭에 맡겨 두는 곳이에요.",
            "도구·무기·설비를 만드는 곳이에요.",
            "원석을 쓸 수 있는 재료로 바꾸는 곳이에요.",
            "모든 아이템의 재료와 얻는 법이 있어요.",
            "재료를 내고 트럭을 튼튼하게 만들어요.",
            "지금 해야 할 일과 보상을 알려 줘요.",
        };
        private const string TourStepKey = PrefsPrefix + "tourStep";

        private int _explainFor = -1;          // 원형 메뉴에서 이 칸을 골랐다 → 창이 열리면 설명 카드
        private float _explainWaitUntil;
        private float _processReadyAt = -1f;   // 모닥불 도전과제를 깬 뒤 (달성 알림이 지나가고) 가공 카드를 띄울 시각
        private string _guideKey;
        private TutorialOverlay.Page _guidePage;

        private static int TourStep
        {
            get => PlayerPrefs.GetInt(TourStepKey, 0);
            set { PlayerPrefs.SetInt(TourStepKey, value); PlayerPrefs.Save(); }
        }

        private static bool TourActive => Seen("truck") && !Seen("truckTour");

        private void OnEnable() { TruckRadialMenu.Selected += OnRadialSelected; }
        private void OnDisable()
        {
            TruckRadialMenu.Selected -= OnRadialSelected;
            if (_pausedGame) LastTruck.Networking.NetworkPause.End(PauseReason);
            _pausedGame = false;
        }

        /// <summary>지금 원형 메뉴에서 골라야 할 칸 (-1이면 없음).</summary>
        private int GuideTarget()
        {
            if (TourActive)
            {
                int step = TourStep;
                if (step >= 0 && step < TourOrder.Length) return TourOrder[step];
            }
            if (Seen("processCard") && !Seen("process")) return 2;   // 가공 카드를 봤고 아직 가공 칸에 안 들어갔다
            return -1;
        }

        private void OnRadialSelected(int idx)
        {
            if (idx < 0 || idx != GuideTarget()) return;
            _explainFor = idx;
            _explainWaitUntil = Time.unscaledTime + 1f;
            TutorialOverlay.HideGuide();
        }

        /// <summary>매 프레임: 길잡이 카드 / 원형 메뉴 칸 제한 / 창이 열리면 설명 카드.</summary>
        private void UpdateTour()
        {
            if (TutorialOverlay.IsOpen) { TruckRadialMenu.OnlyIndex = -1; return; }
            if (GameManager.Instance == null || CraftingSystem.GatherRules.Player == null)
            {
                TruckRadialMenu.OnlyIndex = -1;
                TutorialOverlay.HideGuide();
                return;
            }

            // 칸을 골랐다: 창이 열리면 그 창 설명 (창이 안 열리면 잠깐 기다리다 포기)
            if (_explainFor >= 0)
            {
                TutorialOverlay.HideGuide();
                if (GamePopupOpen && (TruckWindowTab(RadialNames[_explainFor]) != null || Time.unscaledTime > _explainWaitUntil))
                {
                    int idx = _explainFor;
                    _explainFor = -1;
                    BeginExplain(idx);
                }
                else if (Time.unscaledTime > _explainWaitUntil + 2f) _explainFor = -1;
                return;
            }

            int target = GuideTarget();
            TruckRadialMenu.OnlyIndex = TruckRadialMenu.IsOpen ? target : -1;
            if (target < 0) { TutorialOverlay.HideGuide(); return; }

            if (TruckRadialMenu.IsOpen)
            {
                Guide("radial" + target, () => RadialGuidePage(target));
                return;
            }
            // 메뉴가 닫혀 있다: 트럭 근처이고 다른 창이 없을 때만 "Tab으로 열기" 안내 (밤에는 싸움에 집중하게 둔다)
            bool near = Truck != null && HorizontalDistance(Truck.transform.position, CraftingSystem.GatherRules.Player.transform.position) < 9f;
            if (near && !GamePopupOpen && !GameManager.IsNight && CanInterrupt())
                Guide("tab" + target, () => TabGuidePage(target));
            else
                TutorialOverlay.HideGuide();
        }

        private void Guide(string key, System.Func<TutorialOverlay.Page> make)
        {
            if (_guideKey != key || _guidePage == null) { _guideKey = key; _guidePage = make(); }
            TutorialOverlay.ShowGuide(_guidePage);
        }

        private string TourTag(int idx)
        {
            if (idx == 2) return "가공 튜토리얼";
            int n = System.Array.IndexOf(TourOrder, idx);
            return "트럭 메뉴 둘러보기  " + (n + 1) + " / " + TourOrder.Length;
        }

        private TutorialOverlay.Page RadialGuidePage(int idx)
        {
            return new TutorialOverlay.Page
            {
                tag = TourTag(idx),
                title = RadialNames[idx],
                body = RadialAbout[idx] + "\n마우스를 " + H(RadialDirs[idx]) + " 움직여 " + H(RadialNames[idx]) + " 칸을 고르고\n" + K("왼쪽 클릭") + "으로 들어가 보세요.",
                target = () => TruckRadialMenu.NodeRect(idx),
                avoid = TruckRadialMenu.WheelRect,
                keyCap = "클릭",
                keyHint = "빛나는 칸을 골라서 클릭",
            };
        }

        private TutorialOverlay.Page TabGuidePage(int idx)
        {
            return new TutorialOverlay.Page
            {
                tag = TourTag(idx),
                title = "트럭 메뉴 열기",
                body = "트럭 옆에서 " + K("Tab") + "을 눌러 메뉴를 열고\n" + H(RadialNames[idx]) + "에 들어가 보세요.",
                dock = true,
                keyCap = "Tab",
                keyHint = "눌러서 트럭 메뉴 열기",
            };
        }

        // ---------------------------------------------------------------- 창 설명 카드

        private void BeginExplain(int idx)
        {
            ItemCatalog c = ItemCatalog.GetOrCreate();
            string label = RadialNames[idx];
            System.Func<Rect?> tab = () => UiRect(TruckWindowTab(label));
            var pages = new List<TutorialOverlay.Page>();

            switch (idx)
            {
                case 0:
                    pages.Add(new TutorialOverlay.Page
                    {
                        title = "보관함",
                        body = "트럭에 재료를 맡겨 두는 곳이에요.\n아래 " + H("인벤토리 칸") + "을 누르면 보관함에 넣고,\n보관함 칸을 누르면 꺼내요.\n"
                             + H("제작") + "·" + H("가공") + "은 보관함 재료도 함께 쓰고, 도전과제 " + H("보상") + "도 여기로 들어와요.",
                        target = tab,
                    });
                    break;
                case 1:
                    pages.Add(new TutorialOverlay.Page
                    {
                        title = "제작",
                        body = "재료를 내고 도구·무기·설비를 만들어요.\n처음엔 " + H("나무 곡괭이") + "와 " + H("돌도끼") + "부터,\n그다음 " + H("모닥불") + "을 만들어 보세요.",
                        rows = new List<TutorialOverlay.Row> { RecipeRow(c, ItemIds.WoodPickaxe), RecipeRow(c, ItemIds.StoneAxe), RecipeRow(c, ItemIds.Campfire) },
                        target = tab,
                    });
                    break;
                case 3:
                    pages.Add(new TutorialOverlay.Page
                    {
                        title = "도감",
                        body = "모든 아이템의 재료와 얻는 법이 여기 있어요.\n무엇을 만들지 막히면 " + H("도감") + "을 열어 보세요.",
                        target = tab,
                    });
                    break;
                case 4:
                    pages.Add(new TutorialOverlay.Page
                    {
                        title = "강화",
                        body = "트럭을 키우는 곳이에요.\n왼쪽 " + H("파츠") + "(엔진·전면·장갑·지붕·적재함)는 제작해서 끼우고,\n오른쪽 " + H("레벨 강화") + "는 " + K("+") + "를 누르면 올라가요 (비용은 트럭 보관함에서).\n트럭이 튼튼할수록 밤을 버티기 쉬워요.",
                        target = tab,
                    });
                    break;
                case 5:
                    pages.Add(new TutorialOverlay.Page
                    {
                        title = "도전과제",
                        body = "지금 해야 할 일을 차례로 알려 줘요.\n하나씩 달성하면 보상이 " + H("트럭 보관함") + "에 들어오고\n다음 도전과제가 열려요.",
                        target = tab,
                    });
                    bool campfireDone = ProgressMissions.IsDone(ProgressMissions.CampfireTitle);
                    pages.Add(new TutorialOverlay.Page
                    {
                        title = campfireDone ? "모닥불이 있어요" : "다음 목표: 모닥불",
                        body = campfireDone
                            ? "벌써 " + H("모닥불") + "을 설치했네요!\n잠겨 있던 " + H("가공") + "이 열렸어요. 바로 이어서 알려 줄게요."
                            : "도전과제를 따라 " + H(ProgressMissions.CampfireTitle) + "까지 해 보세요.\n모닥불을 만들면 잠겨 있던 " + H("가공") + "이 열리고\n튜토리얼이 이어져요.",
                        rows = new List<TutorialOverlay.Row> { RecipeRow(c, ItemIds.Campfire) },
                        target = () => UiRect(TruckWindowRow(ProgressMissions.CampfireTitle)) ?? UiRect(TruckWindowTab(label)),
                    });
                    break;
                case 2:
                    pages.AddRange(ProcessExplainPages(c));
                    break;
            }
            if (pages.Count == 0) return;
            foreach (TutorialOverlay.Page pg in pages) if (pg.tag == null) pg.tag = TourTag(idx);

            TutorialOverlay.Page last = pages[pages.Count - 1];
            if (idx == 2)
            {
                MarkSeen("process");
            }
            else
            {
                // 둘러보기 한 칸 끝 (설명을 Esc로 건너뛰어도 다음 칸으로)
                int step = System.Array.IndexOf(TourOrder, idx) + 1;
                TourStep = step;
                if (step >= TourOrder.Length) MarkSeen("truckTour");
                else
                {
                    string next = RadialNames[TourOrder[step]];
                    last.keys = new[] { KeyCode.Tab };
                    last.keyCap = "Tab";
                    last.keyHint = "눌러서 다음 메뉴로 (" + next + ")";
                    last.onKey = _ => _later = ReopenTruckMenu;
                }
            }
            Begin(null, pages);
        }

        private static List<TutorialOverlay.Page> ProcessExplainPages(ItemCatalog c)
        {
            return new List<TutorialOverlay.Page>
            {
                new TutorialOverlay.Page
                {
                    title = "가공",
                    tag = "가공 튜토리얼",
                    body = "원석은 그대로 쓸 수 없어요.\n위에서 " + H("설비") + "(모닥불 등)를 고르고, 왼쪽 인벤토리의 원석을 누르면\n가공 칸에 들어가 시간이 지나면 쓸 수 있는 재료가 돼요.\n설비마다 만드는 재료가 달라요.",
                    rows = ProcessRows(c),
                    target = () => UiRect(TruckWindowTab("가공")),
                },
            };
        }

        /// <summary>트럭 창 안에서 이 글자가 든 줄 (도전과제 목록의 한 줄 등). 글자 칸에서 위로 올라가며 폭이 넓은 첫 부모.</summary>
        private static UnityEngine.UIElements.VisualElement TruckWindowRow(string text)
        {
            TruckStorageView view = FindFirstObjectByType<TruckStorageView>();
            if (view == null || !view.IsVisible) return null;
            UnityEngine.UIElements.UIDocument doc = view.GetComponent<UnityEngine.UIElements.UIDocument>();
            if (doc == null) return null;
            foreach (UnityEngine.UIElements.Label l in UnityEngine.UIElements.UQueryExtensions.Query<UnityEngine.UIElements.Label>(doc.rootVisualElement).ToList())
            {
                if (l.text == null || !l.text.Contains(text)) continue;
                UnityEngine.UIElements.VisualElement e = l;
                for (int i = 0; i < 4 && e != null; i++, e = e.parent)
                    if (e.worldBound.width >= 450f) return e;
                return l;
            }
            return null;
        }

        /// <summary>트럭 창을 닫고 원형 메뉴를 다시 연다 (둘러보기 다음 칸).</summary>
        private static void ReopenTruckMenu()
        {
            if (GameUIController.Instance != null && GameUIController.Instance.IsOwnPopupOpen) GameUIController.Instance.ClosePopup();
            OpenTruckMenu();
        }

        // ---------------------------------------------------------------- 가공 (모닥불 도전과제 뒤)

        /// <summary>모닥불 도전과제를 깼으면 가공 카드를 띄운다. 띄웠으면 true.</summary>
        private bool TryStartProcess()
        {
            if (Seen("processCard") || Seen("process")) return false;
            if (TourActive) return false;   // 둘러보기를 먼저 끝낸다
            if (!ProgressMissions.IsDone(ProgressMissions.CampfireTitle)) { _processReadyAt = -1f; return false; }
            if (_processReadyAt < 0f) { _processReadyAt = Time.unscaledTime + 2.5f; return false; }   // 도전과제 달성 알림이 먼저 지나가게
            if (Time.unscaledTime < _processReadyAt) return false;

            ItemCatalog c = ItemCatalog.GetOrCreate();
            var first = new TutorialOverlay.Page
            {
                tag = "가공 튜토리얼",
                title = "가공이 열렸어요!",
                body = H("모닥불") + "을 설치해서 잠겨 있던 " + H("가공") + "이 열렸어요.\n캐 온 원석을 여기서 도구 재료로 바꿔요.",
                rows = ProcessRows(c),
            };

            if (GamePopupOpen && TruckWindowTab("가공") != null)
            {
                // 트럭 창이 열려 있다: 오른쪽 가공 탭을 직접 눌러 들어가게
                first.target = () => UiRect(TruckWindowTab("가공"));
                first.clickHole = true;
                first.onClick = () => PressTab("가공");
                first.keyHint = "빛나는 가공 탭을 눌러 보세요";
                var pages = new List<TutorialOverlay.Page> { first };
                pages.AddRange(ProcessExplainPages(c));
                MarkSeen("processCard");
                Begin("process", pages);
                return true;
            }

            // 창이 닫혀 있다: 트럭 근처면 Tab으로 바로 원형 메뉴, 아니면 트럭에 가면 길잡이가 이어 준다
            bool near = Truck != null && HorizontalDistance(Truck.transform.position, CraftingSystem.GatherRules.Player.transform.position) < 9f;
            if (near)
            {
                first.keys = new[] { KeyCode.Tab };
                first.keyCap = "Tab";
                first.keyHint = "눌러서 트럭 메뉴 열기";
                first.onKey = _ => _later = OpenTruckMenu;
            }
            else first.keyHint = "트럭으로 가서 Tab → 가공  (눌러서 닫기)";
            Begin("processCard", new List<TutorialOverlay.Page> { first });
            return true;
        }
    }
}
