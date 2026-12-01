using System.Collections.Generic;
using CraftingSystem;
using UnityEngine;
using UnityEngine.UIElements;

namespace LastTruck
{
    /// <summary>
    /// 트럭 메뉴 튜토리얼 (둘러보기 / 제작 / 가공) + 나무 길잡이.
    ///
    /// 둘러보기 (트럭 카드에서 Tab을 누른 뒤부터)
    ///   원형 메뉴에서 미리 알아 둘 4칸(보관함 → 도감 → 강화 → 도전과제)에 차례로 직접 들어가 보게 한다.
    ///   제작은 만들 재료가 생겼을 때, 가공은 원석을 캐거나 모닥불을 만들었을 때 따로 알려 준다.
    ///   - 원형 메뉴가 열려 있으면: 그 칸에 빛 테를 두르고 "마우스를 ○○로 움직여 클릭" 길잡이 카드 (게임을 멈추지 않는다).
    ///     다른 칸은 확정되지 않는다 (TruckRadialMenu.OnlyIndex).
    ///   - 메뉴가 닫혀 있고 트럭 근처면: "Tab으로 트럭 메뉴를 열어요" 길잡이 카드.
    ///   - 그 칸을 고르면 창이 열리고, 그 창을 설명하는 카드(게임 멈춤)가 뜬다. 마지막 장에서 Tab을 누르면 창이 닫히고
    ///     원형 메뉴가 다시 열리며 다음 칸으로 넘어간다. 도전과제에서 지금 할 일(반짝이는 줄)을 알려 주고 끝난다.
    ///
    /// 나무 길잡이: 둘러보기 뒤 (또는 트럭에서 떨어져 있으면) 가까운 나무를 가리키며 "다가가 보세요".
    ///   다가가서 나무에 윤곽선이 뜨면 나무 카드(윤곽선 = 캘 수 있다, E 꾹)로 넘어간다 (TutorialDirector.TryStart).
    ///
    /// 제작 (나무 곡괭이 재료가 모이면): "만들 수 있어요" 카드 → Tab → 원형 메뉴의 제작 칸 → 나무 곡괭이 카드 클릭 → 제작하기 클릭.
    /// 가공: 원석(구리 등)을 얻었는데 설비가 없으면 "모닥불을 만들면 가공이 열려요" 카드,
    ///       모닥불(설비)을 처음 만들면 "가공이 열렸어요" 카드 → (트럭 창이 열려 있으면 가공 탭 / 아니면 원형 메뉴의 가공 칸) → 가공 창 설명.
    ///
    /// 둘러보기 진행 칸은 PlayerPrefs에 남겨서, 도중에 게임을 껐다 켜도 이어서 한다.
    /// </summary>
    public partial class TutorialDirector
    {
        private static readonly int[] TourOrder = { 0, 3, 4, 5 };   // 제작(1)·가공(2)은 쓸 때가 되면 따로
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
        private static readonly string[] ProcessOres = { ItemIds.CopperOre, ItemIds.IronOre, ItemIds.PlatinumOre };
        private const string TourStepKey = PrefsPrefix + "tourStep";

        private int _explainFor = -1;          // 원형 메뉴에서 이 칸을 골랐다 → 창이 열리면 설명 카드
        private float _explainWaitUntil;
        private float _processReadyAt = -1f;   // 모닥불을 만든 뒤 (만든 효과/알림이 지나가고) 가공 카드를 띄울 시각
        private string _guideKey;
        private TutorialOverlay.Page _guidePage;
        private GatherableProp _guideTree;     // 나무 길잡이가 가리키는 나무 (0.5초마다 다시 고른다)
        private float _guideTreeAt;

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
            if (Seen("craftCard") && !Seen("craft")) return 1;       // 제작 카드를 봤고 아직 제작 칸에 안 들어갔다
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

        private bool NearTruck =>
            Truck != null && CraftingSystem.GatherRules.Player != null
            && HorizontalDistance(Truck.transform.position, CraftingSystem.GatherRules.Player.transform.position) < 9f;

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

            if (target >= 0 && TruckRadialMenu.IsOpen)
            {
                Guide("radial" + target, () => RadialGuidePage(target));
                return;
            }
            bool calm = !GamePopupOpen && !TruckRadialMenu.IsOpen && !GameManager.IsNight && CanInterrupt();   // 밤에는 싸움에 집중하게 둔다
            bool near = NearTruck;
            // 메뉴가 닫혀 있다: 트럭 근처면 "Tab으로 열기" 안내
            if (target >= 0 && near && calm) { Guide("tab" + target, () => TabGuidePage(target)); return; }

            // 나무 길잡이: 인트로를 봤고 아직 나무를 안 베어 봤다. 트럭 옆이면 둘러보기를 먼저 끝낸 뒤에
            bool woodTime = Seen("intro") && !Seen("wood") && (near ? Seen("truckTour") : true);
            if (woodTime && calm) { Guide("wood", WoodGuidePage); return; }

            TutorialOverlay.HideGuide();
        }

        private void Guide(string key, System.Func<TutorialOverlay.Page> make)
        {
            if (_guideKey != key || _guidePage == null) { _guideKey = key; _guidePage = make(); }
            TutorialOverlay.ShowGuide(_guidePage);
        }

        private string TourTag(int idx)
        {
            if (idx == 1) return "제작 튜토리얼";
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

        // ---------------------------------------------------------------- 나무 길잡이

        private TutorialOverlay.Page WoodGuidePage()
        {
            return new TutorialOverlay.Page
            {
                title = "나무를 베어 볼까요?",
                body = "모든 제작의 시작은 " + H("나무") + "예요.\n빛나는 테두리가 보일 때까지 나무에 바짝 다가가 보세요.",
                target = () => { GatherableProp t = GuideTree(); return t != null ? WorldRect(t.Root, 4f) : null; },
                dock = true,
                keyCap = "W A S D",
                keyHint = "나무로 걸어가기",
            };
        }

        /// <summary>화면 안에 보이는 가장 가까운 나무 (40m 안). 0.5초마다 다시 고른다.</summary>
        private GatherableProp GuideTree()
        {
            if (Time.unscaledTime >= _guideTreeAt || _guideTree == null || _guideTree.IsDone)
            {
                _guideTreeAt = Time.unscaledTime + 0.5f;
                GameObject player = CraftingSystem.GatherRules.Player;
                _guideTree = player != null ? NearestProp(player.transform.position, ItemIds.Wood, 40f) : null;
            }
            return _guideTree;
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
                    pages.AddRange(CraftExplainPages(c));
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
                {
                    string now = ProgressMissions.GetInfo(ProgressMissions.CurrentIndex).title;
                    pages.Add(new TutorialOverlay.Page
                    {
                        title = "도전과제",
                        body = "지금 해야 할 일을 차례로 알려 줘요.\n지금은 반짝이는 " + H(string.IsNullOrEmpty(now) ? "첫 도전과제" : now) + "부터 해 봐요.\n"
                             + "달성하면 보상이 " + H("트럭 보관함") + "에 들어오고 다음 도전과제가 열려요.",
                        target = () => (string.IsNullOrEmpty(now) ? null : UiRect(TruckWindowRow(now))) ?? UiRect(TruckWindowTab(label)),
                        keyHint = "눌러서 닫기 — 이제 나무를 베러 가요",
                    });
                    break;
                }
                case 2:
                    pages.AddRange(ProcessExplainPages(c));
                    break;
            }
            if (pages.Count == 0) return;
            foreach (TutorialOverlay.Page pg in pages) if (pg.tag == null) pg.tag = TourTag(idx);

            TutorialOverlay.Page last = pages[pages.Count - 1];
            int tourPos = System.Array.IndexOf(TourOrder, idx);
            if (TourActive && tourPos >= 0)
            {
                // 둘러보기 한 칸 끝 (설명을 Esc로 건너뛰어도 다음 칸으로)
                int step = tourPos + 1;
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
            else if (idx == 1) MarkSeen("craft");
            else if (idx == 2) MarkSeen("process");
            Begin(null, pages);
        }

        /// <summary>제작 창: 나무 곡괭이 카드 클릭 → 제작하기 클릭 → 가방에 들어왔다.</summary>
        private static List<TutorialOverlay.Page> CraftExplainPages(ItemCatalog c)
        {
            ItemData pick = c.GetItem(ItemIds.WoodPickaxe);
            string name = pick != null ? pick.itemName : "나무 곡괭이";
            return new List<TutorialOverlay.Page>
            {
                new TutorialOverlay.Page
                {
                    title = "만들 것 고르기",
                    body = "왼쪽에 만들 수 있는 아이템이 있어요.\n" + H("초록 점") + "은 지금 재료가 다 있다는 뜻이에요.\n빛나는 " + H(name) + "를 눌러 골라 보세요.",
                    target = () => UiRect(CraftCard(name)),
                    clickHole = true,
                    onClick = () => PressButton(CraftCard(name)),
                    keyHint = "빛나는 " + name + "를 눌러 보세요",
                },
                new TutorialOverlay.Page
                {
                    title = "제작하기",
                    body = "오른쪽에 필요한 재료와 지금 가진 수가 보여요.\n재료가 다 있으면 " + H("제작하기") + "를 눌러요.\n" + H("트럭 보관함") + "과 내 가방의 재료를 같이 써요.",
                    target = () => UiRect(MakeButton()),
                    clickHole = true,
                    onClick = () => PressButton(MakeButton()),
                    keyHint = "빛나는 제작하기를 눌러 보세요",
                },
                new TutorialOverlay.Page
                {
                    title = "다 만들었어요!",
                    body = H(name) + "가 가방에 들어왔어요.\n숫자 키로 손에 들고 " + H("돌") + " 앞에서 " + K("E") + "를 꾹 누르면 캘 수 있어요.\n같은 방법으로 도구·무기·설비를 만들어 가요.",
                    target = () => UiRect(HotbarPanel()),
                },
            };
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

        // ---------------------------------------------------------------- 트럭 창 안 찾기 / 누르기

        private static VisualElement TruckWindowRoot()
        {
            TruckStorageView view = FindFirstObjectByType<TruckStorageView>();
            if (view == null || !view.IsVisible) return null;
            UIDocument doc = view.GetComponent<UIDocument>();
            return doc != null ? doc.rootVisualElement : null;
        }

        /// <summary>트럭 창 안에서 이 글자가 든 줄 (도전과제 목록의 한 줄 등). 글자 칸에서 위로 올라가며 폭이 넓은 첫 부모.</summary>
        private static VisualElement TruckWindowRow(string text)
        {
            VisualElement root = TruckWindowRoot();
            if (root == null) return null;
            foreach (Label l in root.Query<Label>().ToList())
            {
                if (l.text == null || !l.text.Contains(text)) continue;
                VisualElement e = l;
                for (int i = 0; i < 4 && e != null; i++, e = e.parent)
                    if (e.worldBound.width >= 450f) return e;
                return l;
            }
            return null;
        }

        /// <summary>제작 창 왼쪽의 아이템 카드 (이름으로).</summary>
        private static VisualElement CraftCard(string itemName)
        {
            VisualElement root = TruckWindowRoot();
            if (root == null) return null;
            foreach (VisualElement card in root.Query(className: "tw-card").ToList())
            {
                Label name = card.Q<Label>(className: "tw-card-name");
                if (name != null && name.text == itemName) return card;
            }
            return null;
        }

        /// <summary>제작 창 오른쪽 아래 "제작하기" 버튼.</summary>
        private static VisualElement MakeButton()
        {
            VisualElement root = TruckWindowRoot();
            return root != null ? root.Q(className: "tw-make") : null;
        }

        /// <summary>트럭 창의 버튼을 대신 눌러 준다 (튜토리얼 막 위에서 강조한 곳을 클릭했을 때).</summary>
        private static void PressButton(VisualElement button)
        {
            if (button == null) return;
            using (NavigationSubmitEvent ev = NavigationSubmitEvent.GetPooled())
            {
                ev.target = button;
                button.SendEvent(ev);
            }
        }

        /// <summary>트럭 창을 닫고 원형 메뉴를 다시 연다 (둘러보기 다음 칸).</summary>
        private static void ReopenTruckMenu()
        {
            if (GameUIController.Instance != null && GameUIController.Instance.IsOwnPopupOpen) GameUIController.Instance.ClosePopup();
            OpenTruckMenu();
        }

        // ---------------------------------------------------------------- 가방 + 트럭 보관함 세기

        private static int OwnedCount(string itemId)
        {
            ItemData item = ItemCatalog.GetOrCreate().GetItem(itemId);
            if (item == null) return 0;
            GameObject player = CraftingSystem.GatherRules.Player;
            PlayerInventory bag = player != null ? player.GetComponent<PlayerInventory>() : null;
            TruckInventory truck = FindFirstObjectByType<TruckInventory>();
            return (bag != null ? bag.GetItemCount(item) : 0) + (truck != null ? truck.GetItemCount(item) : 0);
        }

        /// <summary>레시피 재료 개수 (outputId를 만드는 데 inputId가 몇 개). 레시피를 못 찾으면 fallback.</summary>
        private static int RecipeNeed(string outputId, string inputId, int fallback)
        {
            foreach (RecipeData r in ItemCatalog.GetOrCreate().Recipes)
            {
                if (r == null || r.output == null || r.output.item == null || r.output.item.itemID != outputId) continue;
                foreach (RecipeIngredient ing in r.inputs)
                    if (ing != null && ing.item != null && ing.item.itemID == inputId) return ing.count;
            }
            return fallback;
        }

        // ---------------------------------------------------------------- 제작 (나무 곡괭이 재료가 모이면)

        /// <summary>나무 곡괭이를 만들 나무가 모였으면 제작 카드를 띄운다. 띄웠으면 true.</summary>
        private bool TryStartCraft()
        {
            if (Seen("craftCard") || Seen("craft")) return false;
            if (TourActive) return false;   // 둘러보기를 먼저 끝낸다
            if (OwnedCount(ItemIds.WoodPickaxe) > 0) { MarkSeen("craftCard"); MarkSeen("craft"); return false; }   // 이미 있다
            int need = RecipeNeed(ItemIds.WoodPickaxe, ItemIds.Wood, 6);
            int have = OwnedCount(ItemIds.Wood);
            if (have < need) return false;

            ItemCatalog c = ItemCatalog.GetOrCreate();
            var card = new TutorialOverlay.Page
            {
                tag = "제작 튜토리얼",
                title = "나무 곡괭이를 만들 수 있어요!",
                body = "나무가 " + have + "개 모였어요.\n트럭에서 " + H("나무 곡괭이") + "를 만들면 " + H("돌") + "을 캘 수 있어요.",
                rows = new List<TutorialOverlay.Row> { RecipeRow(c, ItemIds.WoodPickaxe) },
            };
            if (NearTruck)
            {
                card.keys = new[] { KeyCode.Tab };
                card.keyCap = "Tab";
                card.keyHint = "눌러서 트럭 메뉴 열기";
                card.onKey = _ => _later = OpenTruckMenu;
            }
            else card.keyHint = "트럭으로 가서 Tab → 제작  (눌러서 닫기)";   // 트럭에 가면 길잡이가 이어 준다 (GuideTarget)
            Begin("craftCard", new List<TutorialOverlay.Page> { card });
            return true;
        }

        // ---------------------------------------------------------------- 가공 (원석을 얻었을 때 / 모닥불을 만들었을 때)

        /// <summary>
        /// 설비가 있으면 "가공이 열렸어요" 카드, 없는데 원석을 얻었으면 "모닥불을 만들면 가공이 열려요" 카드. 띄웠으면 true.
        /// </summary>
        private bool TryStartProcess()
        {
            if (Seen("processCard") || Seen("process")) return false;
            if (TourActive) return false;   // 둘러보기를 먼저 끝낸다

            TruckInventory truck = FindFirstObjectByType<TruckInventory>();
            bool built = truck != null && TruckFacilities.AnyBuilt(truck);
            ItemCatalog c = ItemCatalog.GetOrCreate();

            if (!built)
            {
                _processReadyAt = -1f;
                if (Seen("processNeed") || GamePopupOpen) return false;
                string oreId = null;
                foreach (string id in ProcessOres) if (OwnedCount(id) > 0) { oreId = id; break; }
                if (oreId == null) return false;

                ItemData ore = c.GetItem(oreId);
                var rows = new List<TutorialOverlay.Row>();
                foreach (TutorialOverlay.Row r in ProcessRows(c)) if (r.leftText == (ore != null ? ore.itemName : null)) rows.Add(r);
                rows.Add(RecipeRow(c, ItemIds.Campfire));
                Begin("processNeed", new List<TutorialOverlay.Page>
                {
                    new TutorialOverlay.Page
                    {
                        tag = "가공 튜토리얼",
                        title = (ore != null ? ore.itemName : "원석") + "을 얻었어요",
                        body = "원석은 그대로는 도구 재료로 못 써요. 트럭에서 " + H("가공") + "해야 해요.\n가공은 " + H("모닥불") + " 같은 설비를 만들면 열려요.\n"
                             + "트럭 " + K("Tab") + " → " + H("제작") + " → " + H("설비") + "에서 모닥불을 만들어 보세요.",
                        rows = rows,
                        target = () => UiRect(HotbarPanel()),
                    },
                });
                return true;
            }

            if (_processReadyAt < 0f) { _processReadyAt = Time.unscaledTime + 2.5f; return false; }   // 설비를 만든 연출·알림이 먼저 지나가게
            if (Time.unscaledTime < _processReadyAt) return false;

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
            if (GamePopupOpen) return false;   // 다른 창이 열려 있으면 닫힐 때까지 기다린다

            // 창이 닫혀 있다: 트럭 근처면 Tab으로 바로 원형 메뉴, 아니면 트럭에 가면 길잡이가 이어 준다
            if (NearTruck)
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
