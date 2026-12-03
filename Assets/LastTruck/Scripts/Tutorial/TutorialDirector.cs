using System;
using System.Collections.Generic;
using CraftingSystem;
using UnityEngine;
using UnityEngine.UIElements;

namespace LastTruck
{
    /// <summary>
    /// 튜토리얼 진행: 게임 흐름을 처음 하는 사람에게 "그 순간에" 알려 준다.
    ///  - 상황이 되면(나무 근처에 왔다, 트럭 창을 열었다, 곧 밤이다 …) 게임을 멈추고 그 대상을 강조한 카드를 띄운다 (TutorialOverlay).
    ///  - 장마다 정해진 키를 눌러야 넘어간다 (카드 아래 반짝이는 키): 설명 장은 Space, 트럭 메뉴는 Tab(넘기면 메뉴가 열린다),
    ///    채집은 E(알맞은 도구를 손에 들려 주고 누른 채면 바로 캔다), 가방은 숫자 키, 트럭 창(제작/가공/도감)은 강조한 탭 클릭.
    ///    다 보면 시간이 다시 흐른다.
    ///  - 혼자 할 때만 게임이 멈춘다 (NetworkPause.BeginQuiet). 여럿이 할 때는 다른 사람의 게임을 멈출 수 없어서 카드만 뜨고, 보는 동안 내 캐릭터만 서 있는다.
    ///  - 한 번 본 튜토리얼은 다시 나오지 않는다 (PlayerPrefs). 설정 메뉴 [튜토리얼 다시 보기]로 처음부터 다시 볼 수 있다.
    ///
    /// 순서 (대부분 상황이 올 때 뜬다)
    ///   intro       게임 시작 직후: 목표(트럭 지키기) → 낮/밤 시계 → 조작 키
    ///   (길잡이)    인트로·둘러보기 뒤: 가까운 나무를 가리키며 "다가가 보세요" (게임을 멈추지 않는다)
    ///   wood        나무에 윤곽선이 떴을 때: 윤곽선 = 지금 캘 수 있다 + E 꾹으로 베기
    ///   stone       돌 가까이: 나무 곡괭이가 있어야 캔다 + 도구별로 캘 수 있는 것 표
    ///   ore         광맥 가까이: 이 광석에 필요한 곡괭이
    ///   bag         처음 재료를 얻었을 때: 가방 칸 / 숫자 키 / Q 버리기
    ///   truck       트럭 가까이: Tab 트럭 메뉴
    ///   truckTour   트럭 카드에서 Tab 뒤: 원형 메뉴 4칸(보관함/도감/강화/도전과제)을 직접 들어가 보며 설명 (TutorialDirector.TruckTour.cs)
    ///   craft       나무 곡괭이를 만들 재료가 모였을 때: Tab → 제작 → 나무 곡괭이 고르기 → 제작하기
    ///   processNeed 원석(구리 등)을 처음 얻었는데 설비가 없을 때: 모닥불을 만들면 가공이 열려요
    ///   process     모닥불(설비)을 처음 만들었을 때: 가공이 열렸다 → 가공 칸/탭으로 들어가 설명
    ///   nightSoon   첫 밤 직전: 트럭으로 돌아가 지키기
    /// </summary>
    public partial class TutorialDirector : MonoBehaviour
    {
        #region 상수 / 정적

        private const string PrefsPrefix = "tut_v1_";
        private const string PauseReason = "tutorial";

        private static readonly string[] AllIds = { "intro", "wood", "stone", "ore", "bag", "truck", "truckWindow", "nightSoon", "truckTour", "craftCard", "craft", "processNeed", "processCard", "process" };

        private static TutorialDirector _instance;

        /// <summary>튜토리얼 카드가 떠 있는가 (닫힌 바로 다음 프레임까지 true: 닫는 클릭이 공격/채집으로 새지 않게).</summary>
        public static bool IsBlockingInput => TutorialOverlay.IsOpen || Time.frameCount <= TutorialOverlay.ClosedFrame + 1;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Boot()
        {
            if (_instance != null) return;
            var go = new GameObject("TutorialDirector");
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<TutorialDirector>();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => _instance = null;

        /// <summary>모든 튜토리얼을 처음부터 다시 보게 한다 (설정 메뉴).</summary>
        public static void ResetAll()
        {
            foreach (string id in AllIds) PlayerPrefs.DeleteKey(PrefsPrefix + id);
            PlayerPrefs.DeleteKey(TourStepKey);
            PlayerPrefs.Save();
            if (_instance != null)
            {
                _instance._readyAt = Time.unscaledTime + 0.6f;
                _instance._baselineItems = -1;
                _instance._explainFor = -1;
                _instance._processReadyAt = -1f;
            }
        }

        private static bool Seen(string id) => PlayerPrefs.GetInt(PrefsPrefix + id, 0) == 1;

        private static void MarkSeen(string id)
        {
            PlayerPrefs.SetInt(PrefsPrefix + id, 1);
            PlayerPrefs.Save();
        }

        #endregion

        #region 상태

        private float _readyAt = -1f;      // 게임이 시작되고 이 시각이 지나야 튜토리얼을 띄운다
        private float _nextCheck;
        private int _baselineItems = -1;   // 시작할 때 가방에 있던 재료 수 (처음 재료를 "얻은" 순간을 알기 위해)
        private bool _pausedGame;
        private bool _prevUiOpen;
        private PlayerMove _uiMove;
        private TruckInformation _truck;
        private Unity.Cinemachine.CinemachineBrain _brain;
        private bool _prevIgnoreTimeScale;
        private Unity.Cinemachine.CinemachineOrbitalFollow _orbit;
        private float _prevPitch;
        private Action _later;

        #endregion

        #region 매 프레임: 띄울 때가 됐는지

        private void Update()
        {
            // 카드를 넘긴 키의 할 일 (Tab → 트럭 메뉴 열기 등): 카드가 닫히고 입력 막기가 풀린 뒤에 한다
            if (_later != null && !TutorialOverlay.IsOpen && !IsBlockingInput)
            {
                Action a = _later;
                _later = null;
                try { a(); } catch (Exception e) { Debug.LogException(e); }
            }

            UpdateTour();   // 트럭 메뉴 둘러보기 / 가공 길잡이 (원형 메뉴가 열려 있어도 돈다)

            if (TutorialOverlay.IsOpen) return;

            if (GameManager.Instance == null || CraftingSystem.GatherRules.Player == null)
            {
                _readyAt = -1f;
                _baselineItems = -1;
                return;
            }

            if (!CanInterrupt()) return;

            if (_readyAt < 0f) { _readyAt = Time.unscaledTime + 2.5f; return; }
            if (Time.unscaledTime < _readyAt) return;
            if (_baselineItems < 0) _baselineItems = ItemTotal();

            if (Time.unscaledTime < _nextCheck) return;
            _nextCheck = Time.unscaledTime + 0.25f;

            TryStart();
        }

        /// <summary>지금 카드를 띄워도 되는가 (다른 창/메뉴, 기절, 트럭 탑승, 게임 오버, 방장 변경 중이면 안 된다).</summary>
        private static bool CanInterrupt()
        {
            if (LastTruck.Networking.NetworkPause.IsPaused) return false;
            if (LastTruck.Networking.NetworkGameState.IsGameOver) return false;
            if (!LastTruck.Networking.NetworkGameState.AllowPlayerControl) return false;
            if (GameManager.Instance.IsWaitingForNetworkStart) return false;
            if (SettingsMenu.IsOpen || TruckRadialMenu.IsOpen || WorldMapView.IsOpen) return false;
            if (LastTruckHud.RadioBusy) return false;   // 무전 자막이 끝난 뒤에 (겹치면 둘 다 안 읽힌다)

            LastTruck.Networking.SystemUI system = LastTruck.Networking.SystemUI.Instance;
            if (system != null && (system.IsPopupVisible || system.IsLoadingVisible)) return false;

            LastTruck.Networking.NetworkPlayer local = LastTruck.Networking.NetworkPlayer.Local;
            if (local != null)
            {
                if (local.IsDowned) return false;
                if (local.Object != null && local.Object.IsValid && LastTruck.Networking.NetworkTruck.IsSeated(local.Object.InputAuthority)) return false;
            }
            PlayerStats offline = PlayerStats.OfflineLocal;
            if (offline != null && offline.IsDownedOffline) return false;
            return true;
        }

        private static bool GamePopupOpen => GameUIController.Instance != null && GameUIController.Instance.IsOwnPopupOpen;

        private void TryStart()
        {
            // 트럭 창이 열려 있을 때 뜨는 튜토리얼은 가공(모닥불 도전과제를 깬 순간)뿐. 창 설명은 둘러보기(UpdateTour)가 한다
            if (GamePopupOpen)
            {
                TryStartProcess();
                return;
            }

            if (!Seen("intro")) { Begin("intro", IntroPages()); return; }

            if (!Seen("nightSoon") && !GameManager.IsNight && GameManager.Instance.DayTimeRemaining > 1f && GameManager.Instance.DayTimeRemaining < 20f)
            {
                Begin("nightSoon", NightPages());
                return;
            }
            if (GameManager.IsNight) return;   // 밤에는 싸움에 집중하게 둔다
            if (TryStartProcess()) return;

            GameObject player = CraftingSystem.GatherRules.Player;
            Vector3 pos = player.transform.position;

            // 트럭 카드(→ 메뉴 둘러보기)가 먼저: 시작하자마자 트럭 옆에 있으니 거점부터 알려 준다
            if (!Seen("truck"))
            {
                TruckInformation truck = Truck;
                if (truck != null && HorizontalDistance(truck.transform.position, pos) < 9f) { Begin("truck", TruckPages()); return; }
            }

            if (!Seen("bag") && ItemTotal() > _baselineItems && HotbarPanel() != null) { Begin("bag", BagPages()); return; }
            if (TryStartCraft()) return;   // 가방 카드(첫 재료) 다음에

            if (!Seen("wood"))
            {
                // 나무에 다가가 윤곽선이 뜬 순간 (= 지금 캘 수 있다)
                if (GatherOutlineHighlighter.Active is GatherableProp tree && tree.ItemId == ItemIds.Wood && !tree.IsDone)
                { Begin("wood", WoodPages(tree)); return; }
            }
            if (!Seen("stone") && BestSlot(PickaxeFor(1)) >= 0)   // 곡괭이를 만든 뒤에 돌 가까이 가면
            {
                GatherableProp rock = NearestProp(pos, ItemIds.Stone, 7f);
                if (rock != null) { Begin("stone", StonePages(rock)); return; }
            }
            if (!Seen("ore"))
            {
                SpecialResourceNode ore = NearestOre(pos, 12f);
                if (ore != null) { Begin("ore", OrePages(ore)); return; }
            }
        }

        #endregion

        #region 띄우기 / 닫기 (게임 멈춤)

        private void Begin(string id, List<TutorialOverlay.Page> pages)
        {
            if (pages == null || pages.Count == 0) { if (id != null) MarkSeen(id); return; }

            // 혼자 할 때만 게임 전체를 멈춘다
            _pausedGame = IsSolo;
            if (_pausedGame) LastTruck.Networking.NetworkPause.BeginQuiet(PauseReason);

            // 캐릭터를 세우고 커서를 풀어 준다 (트럭 창이 열려 있었다면 그 상태를 기억했다가 돌려놓는다)
            _uiMove = CraftingSystem.GatherRules.Player != null ? CraftingSystem.GatherRules.Player.GetComponent<PlayerMove>() : null;
            if (_uiMove != null) { _prevUiOpen = _uiMove.IsUIOpen; _uiMove.IsUIOpen = true; }

            // 게임이 멈춰 있어도 카메라는 대상 쪽으로 돌아갈 수 있게
            _brain = FindFirstObjectByType<Unity.Cinemachine.CinemachineBrain>();
            if (_brain != null) { _prevIgnoreTimeScale = _brain.IgnoreTimeScale; _brain.IgnoreTimeScale = true; }
            _orbit = FindFirstObjectByType<Unity.Cinemachine.CinemachineOrbitalFollow>();
            if (_orbit != null) _prevPitch = _orbit.VerticalAxis.Value;

            if (id != null) MarkSeen(id);   // id가 없으면 기록하지 않는 카드 (둘러보기 창 설명 — 진행은 따로 남긴다)
            TutorialOverlay.HideGuide();
            if (!TutorialOverlay.Show(pages, End)) End();
        }

        private void End()
        {
            LastTruckHud.HighlightKeys();   // 기본 조작에서 반짝이던 키캡 끄기
            if (_pausedGame) LastTruck.Networking.NetworkPause.End(PauseReason);
            _pausedGame = false;
            if (_uiMove != null) _uiMove.IsUIOpen = _prevUiOpen || GamePopupOpen;
            _uiMove = null;
            if (_brain != null) _brain.IgnoreTimeScale = _prevIgnoreTimeScale;
            _brain = null;
            // 위아래 각도는 원래대로 (언덕 위 트럭을 보느라 올려다본 채로 남지 않게). 좌우는 돌린 쪽을 그대로 둔다.
            if (_orbit != null) { var v = _orbit.VerticalAxis; v.Value = _prevPitch; _orbit.VerticalAxis = v; }
            _orbit = null;
            _nextCheck = Time.unscaledTime + 1.2f;   // 바로 다음 카드가 연달아 튀어나오지 않게
        }

        private static bool IsSolo
        {
            get
            {
                if (!LastTruck.Networking.GameLauncher.IsOnlineSession) return true;
                LastTruck.Networking.GameLauncher launcher = LastTruck.Networking.GameLauncher.Instance;
                return launcher != null && launcher.RoomPlayerCount <= 1;
            }
        }

        #endregion

        #region 내용

        private static string K(string key) => "<color=#F3CF7A>[" + key + "]</color>";
        private static string H(string text) => "<color=#F3CF7A>" + text + "</color>";

        private List<TutorialOverlay.Page> IntroPages()
        {
            return new List<TutorialOverlay.Page>
            {
                new TutorialOverlay.Page
                {
                    title = "라스트 트럭에 오신 걸 환영해요",
                    body = "이 트럭이 우리의 거점이에요.\n낮에는 재료를 모아 트럭을 키우고,\n밤에는 몰려오는 좀비에게서 트럭을 지켜야 해요.\n" + H("트럭이 부서지면 게임이 끝나요."),
                    target = Focus(() => Truck != null ? Truck.gameObject : null),
                },
                new TutorialOverlay.Page
                {
                    title = "낮과 밤",
                    body = "화면 위 시계가 남은 낮 시간을 알려 줘요.\n시계가 다 돌면 밤이 시작되고,\n좀비가 트럭을 노리고 몰려와요.",
                    target = () => UiRect(LastTruckHud.Badge),
                },
                // 기본 조작: 화면 오른쪽 키 안내를 줄별로 강조하며 (그 키캡도 금빛으로 반짝인다)
                new TutorialOverlay.Page
                {
                    title = "움직이기",
                    body = "화면 오른쪽에 늘 키 안내가 있어요.\n" + K("W A S D") + "로 걷고, " + K("Shift") + "를 누른 채면 달려요.\n" + K("Space") + "로 뛰어올라요.",
                    target = () => KeyRowsRect("WASD", "Shift", "Space"),
                    avoid = () => KeyRowsRect("WASD", "Shift", "Space", "E", "클릭", "Tab", "B", "M", "J", "K"),   // 카드는 키 안내 전체의 왼쪽에 (안내를 가리지 않게)
                    onShow = () => LastTruckHud.HighlightKeys("WASD", "Shift", "Space"),
                    keys = new[] { KeyCode.W, KeyCode.A, KeyCode.S, KeyCode.D }, keyCap = "W A S D", keyHint = "아무 방향키나 눌러 보기",
                },
                new TutorialOverlay.Page
                {
                    title = "채집과 공격",
                    body = K("E") + "를 꾹 누르고 있으면 나무·돌·광석을 캐요.\n" + K("왼쪽 클릭") + "으로 공격하거나\n손에 든 도구·아이템을 써요.",
                    target = () => KeyRowsRect("E", "클릭"),
                    avoid = () => KeyRowsRect("WASD", "Shift", "Space", "E", "클릭", "Tab", "B", "M", "J", "K"),   // 카드는 키 안내 전체의 왼쪽에 (안내를 가리지 않게)
                    onShow = () => LastTruckHud.HighlightKeys("E", "클릭"),
                    keys = new[] { KeyCode.E }, keyCap = "E", keyHint = "눌러서 계속  ▶",
                },
                new TutorialOverlay.Page
                {
                    title = "메뉴 키",
                    body = K("Tab") + " 트럭 메뉴 (트럭 근처에서)   " + K("B") + " 배낭\n" + K("M") + " 지도   " + K("J") + " 임무 확인   " + K("K") + " 생존 임무\n"
                         + "잊어버려도 오른쪽 키 안내를 보면 돼요.",
                    target = () => KeyRowsRect("Tab", "B", "M", "J", "K"),
                    avoid = () => KeyRowsRect("WASD", "Shift", "Space", "E", "클릭", "Tab", "B", "M", "J", "K"),   // 카드는 키 안내 전체의 왼쪽에 (안내를 가리지 않게)
                    onShow = () => LastTruckHud.HighlightKeys("Tab", "B", "M", "J", "K"),
                },
            };
        }

        /// <summary>오른쪽 키 안내에서 이 키들의 줄을 모두 감싸는 곳 (화면 비율).</summary>
        private static Rect? KeyRowsRect(params string[] keys)
        {
            Rect? all = null;
            foreach (string k in keys)
            {
                Rect? r = UiRect(LastTruckHud.KeyHintRow(k));
                if (!r.HasValue) continue;
                all = all.HasValue ? Rect.MinMaxRect(Mathf.Min(all.Value.xMin, r.Value.xMin), Mathf.Min(all.Value.yMin, r.Value.yMin),
                                                     Mathf.Max(all.Value.xMax, r.Value.xMax), Mathf.Max(all.Value.yMax, r.Value.yMax)) : r;
            }
            return all;
        }

        private List<TutorialOverlay.Page> WoodPages(GatherableProp tree)
        {
            ItemCatalog c = ItemCatalog.GetOrCreate();
            return new List<TutorialOverlay.Page>
            {
                new TutorialOverlay.Page
                {
                    title = "나무 베기",
                    body = "나무 둘레에 " + H("하얀 테두리") + "가 빛나죠?\n테두리가 빛나면 " + H("지금 캘 수 있다") + "는 뜻이에요.\n(맞는 도구가 없으면 빛나지 않아요)\n"
                         + K("E") + "를 꾹 누르고 있으면 베어져요. " + H("돌도끼") + "를 들면 훨씬 빨라요.",
                    rows = new List<TutorialOverlay.Row>
                    {
                        RowOf(c, ItemIds.Wood, null, "맨손으로 채집"),
                        RowOf(c, ItemIds.StoneAxe, ItemIds.Wood, "더 빠르게"),
                    },
                    target = Focus(() => tree != null && !tree.IsDone ? tree.Root : null, 24f, 3f),
                    keys = new[] { KeyCode.E }, keyCap = "E", keyHint = "꾹 눌러서 베기 시작",
                    onKey = _ => HoldBest(item => item.itemID == ItemIds.IronAxe ? 2 : item.itemID == ItemIds.StoneAxe ? 1 : 0),
                },
            };
        }

        /// <summary>
        /// 채집 장: 가방에 알맞은 도구가 있으면 E로 넘기고, 넘길 때 그 도구를 손에 들려 준다 (E를 계속 누르고 있으면 바로 캐기 시작).
        /// 도구가 없으면 Space로 넘기고 "트럭에서 만들어요" 안내만.
        /// </summary>
        private static void GatherKey(TutorialOverlay.Page page, Func<ItemData, int> score, string verb)
        {
            if (BestSlot(score) >= 0)
            {
                page.keys = new[] { KeyCode.E };
                page.keyCap = "E";
                page.keyHint = "꾹 눌러서 " + verb + " 시작";
                page.onKey = _ => HoldBest(score);
            }
            else page.keyHint = "도구를 만들러 가 볼까요?  (눌러서 닫기)";
        }

        /// <summary>가방에서 점수가 가장 높은(0보다 큰) 칸. 없으면 -1.</summary>
        private static int BestSlot(Func<ItemData, int> score)
        {
            GameObject player = CraftingSystem.GatherRules.Player;
            PlayerInventory inv = player != null ? player.GetComponent<PlayerInventory>() : null;
            if (inv == null) return -1;
            int best = -1, bestScore = 0;
            var slots = inv.Slots;
            for (int i = 0; i < slots.Count && i < inv.MaxSlots; i++)
            {
                if (slots[i] == null || slots[i].IsEmpty || slots[i].item == null) continue;
                int s = score(slots[i].item);
                if (s > bestScore) { bestScore = s; best = i; }
            }
            return best;
        }

        /// <summary>그 도구를 손에 든다 (이미 알맞은 걸 들고 있으면 그대로).</summary>
        private static void HoldBest(Func<ItemData, int> score)
        {
            GameObject player = CraftingSystem.GatherRules.Player;
            PlayerInventory inv = player != null ? player.GetComponent<PlayerInventory>() : null;
            if (inv == null) return;
            int best = BestSlot(score);
            if (best < 0) return;
            ItemData held = inv.SelectedItem;
            if (held != null && score(held) >= score(inv.Slots[best].item)) return;
            inv.SelectSlot(best);
        }

        /// <summary>곡괭이 점수: 요구 등급 이상이면 등급이 낮은 것부터 (좋은 도구는 아껴 쓰게). 모자라면 0.</summary>
        private static Func<ItemData, int> PickaxeFor(int tier)
        {
            return item => item.toolTier >= Mathf.Max(1, tier) && !Combat.WeaponController.IsAxe(item.itemID) ? 100 - item.toolTier : 0;
        }

        private List<TutorialOverlay.Page> StonePages(GatherableProp rock)
        {
            ItemCatalog c = ItemCatalog.GetOrCreate();
            // 표 두 장을 먼저 보고, 마지막 장에서 돌을 강조하며 E로 바로 캐기 시작 (E를 누른 채 카드가 닫히면 그대로 캔다)
            var dig = new TutorialOverlay.Page
            {
                title = "돌 캐기",
                body = "돌은 맨손으로는 캘 수 없어요.\n" + H("나무 곡괭이") + "를 손에 들고 " + K("E") + "를 꾹 누르세요.\n"
                     + "나무 곡괭이는 트럭 " + H("제작") + "에서 만들어요.\n도구가 맞지 않으면 아주 오래 걸리고\n아무것도 얻지 못해요.",
                rows = new List<TutorialOverlay.Row> { RecipeRow(c, ItemIds.WoodPickaxe) },
                target = Focus(() => rock != null && !rock.IsDone ? rock.Root : null, 24f, 2.5f),
            };
            GatherKey(dig, PickaxeFor(1), "캐기");
            return new List<TutorialOverlay.Page> { ToolTablePage(c), SpecialToolPage(c), dig };
        }

        private List<TutorialOverlay.Page> OrePages(SpecialResourceNode ore)
        {
            ItemCatalog c = ItemCatalog.GetOrCreate();
            string oreName = ore.Item != null ? ore.Item.itemName : "광석";
            string toolId = ToolIdForTier(ore.RequiredTier);
            ItemData tool = toolId != null ? c.GetItem(toolId) : null;
            var dig = new TutorialOverlay.Page
            {
                title = "광맥 발견",
                body = H(oreName) + " 광맥이에요.\n" + (tool != null ? H(tool.itemName) + " 이상을 손에 들고\n" : "알맞은 곡괭이를 손에 들고\n") + K("E") + "를 꾹 눌러 캐요.\n"
                     + "캔 원석은 트럭에서 " + H("가공") + "해야\n도구 재료로 쓸 수 있어요.",
                rows = new List<TutorialOverlay.Row> { new TutorialOverlay.Row { leftIcon = tool != null ? tool.icon : null, leftText = tool != null ? tool.itemName : "곡괭이", rightIcon = ore.Item != null ? ore.Item.icon : null, rightText = oreName } },
                target = Focus(() => ore != null && !ore.IsDepleted ? ore.gameObject : null, 24f, 2.5f),
            };
            GatherKey(dig, PickaxeFor(ore.RequiredTier), "캐기");
            var pages = new List<TutorialOverlay.Page>();
            if (!Seen("stone")) pages.Add(ToolTablePage(c));   // 표를 먼저, 광맥 장(E로 캐기 시작)을 마지막에
            pages.Add(dig);
            return pages;
        }

        private List<TutorialOverlay.Page> BagPages()
        {
            int slots = 8;
            GameObject player = CraftingSystem.GatherRules.Player;
            PlayerInventory inv = player != null ? player.GetComponent<PlayerInventory>() : null;
            if (inv != null) slots = Mathf.Clamp(inv.MaxSlots, 1, 8);
            return new List<TutorialOverlay.Page>
            {
                new TutorialOverlay.Page
                {
                    title = "가방",
                    body = "모은 재료는 아래 가방 칸에 들어가요.\n" + K("1") + " ~ " + K(slots.ToString()) + " 숫자 키로 손에 들 칸을 고르고,\n" + K("Q") + "로 버릴 수 있어요.",
                    target = () => UiRect(HotbarPanel()),
                    // 숫자 키는 가방(PlayerInventory)이 직접 받아 칸을 고른다 — 카드는 넘기기만
                    keys = NumberKeys(slots), keyCap = "1 ~ " + slots, keyHint = "아무 숫자나 눌러서 칸 골라 보기",
                },
                new TutorialOverlay.Page
                {
                    title = "트럭 보관함에 넣기",
                    body = "캔 재료는 트럭 " + H("보관함") + "에 넣어 둘 수 있어요.\n트럭 옆에서 " + K("Tab") + " → " + H("보관함") + "을 열고 가방 칸을 누르면 들어가요.\n"
                         + "가방 칸이 모자랄 때 맡겨 두세요. " + H("제작") + "할 때는 보관함 재료도 같이 써요.",
                    target = Focus(() => Truck != null ? Truck.gameObject : null),
                },
            };
        }

        private static KeyCode[] NumberKeys(int count)
        {
            var keys = new KeyCode[Mathf.Clamp(count, 1, 9)];
            for (int i = 0; i < keys.Length; i++) keys[i] = KeyCode.Alpha1 + i;
            return keys;
        }

        private List<TutorialOverlay.Page> TruckPages()
        {
            return new List<TutorialOverlay.Page>
            {
                new TutorialOverlay.Page
                {
                    title = "트럭 메뉴",
                    body = "트럭 가까이에서 " + K("Tab") + "을 누르면\n트럭 메뉴가 열려요. 마우스를 원하는 쪽으로 움직인 뒤\n클릭(또는 Tab을 떼기)해서 골라요.\n\n"
                         + H("보관함") + " 재료 맡기기 · " + H("제작") + " 도구·설비 만들기\n" + H("가공") + " 원석 제련 · " + H("강화") + " 트럭 업그레이드",
                    target = Focus(() => Truck != null ? Truck.gameObject : null),
                    keys = new[] { KeyCode.Tab }, keyCap = "Tab", keyHint = "눌러서 트럭 메뉴 열기",
                    onKey = _ => _later = OpenTruckMenu,
                },
            };
        }

        /// <summary>Tab으로 트럭 카드를 넘기면 그 Tab이 트럭 메뉴를 연 것처럼 원형 메뉴를 열어 준다.</summary>
        private static void OpenTruckMenu()
        {
            GameObject player = CraftingSystem.GatherRules.Player;
            PlayerInventory inv = player != null ? player.GetComponent<PlayerInventory>() : null;
            TruckStation station = FindFirstObjectByType<TruckStation>();
            if (inv == null || station == null || TruckRadialMenu.IsOpen) return;
            if (GameUIController.Instance != null && GameUIController.Instance.IsPopupOpen) return;
            // 아직 Tab을 누르고 있으면 평소처럼 "누른 채 고르고 떼서 확정", 이미 뗐으면 클릭으로 고르기
            TruckRadialMenu.Open(station, inv, !Input.GetKey(KeyCode.Tab));
        }

        /// <summary>트럭 창의 탭 버튼을 대신 눌러 준다 (튜토리얼 막 위에서 강조한 탭을 클릭했을 때).</summary>
        private static void PressTab(string label)
        {
            VisualElement tab = TruckWindowTab(label);
            if (tab == null) return;
            using (NavigationSubmitEvent ev = NavigationSubmitEvent.GetPooled())
            {
                ev.target = tab;
                tab.SendEvent(ev);
            }
        }

        private List<TutorialOverlay.Page> NightPages()
        {
            return new List<TutorialOverlay.Page>
            {
                new TutorialOverlay.Page
                {
                    title = "곧 밤이에요",
                    body = "밤이 되면 좀비가 몰려와 트럭을 공격해요.\n" + H("트럭 곁으로 돌아가") + " 좀비를 막아 내세요.\n밤을 버티면 다시 낮이 와요.",
                    target = () => UiRect(LastTruckHud.Badge),
                },
            };
        }

        /// <summary>곡괭이별로 캘 수 있는 광석 표.</summary>
        private TutorialOverlay.Page ToolTablePage(ItemCatalog c)
        {
            return new TutorialOverlay.Page
            {
                title = "도구마다 캘 수 있는 것",
                body = "더 좋은 곡괭이가 있어야 더 귀한 광석을 캘 수 있어요.\n" + H("좋은 곡괭이는 가공한 재료로 만들어요.") + "\n캐기 → 가공 → 제작을 반복하며 올라가요.",
                rows = new List<TutorialOverlay.Row>
                {
                    RowOf(c, ItemIds.WoodPickaxe, ItemIds.Stone, null),
                    RowOf(c, ItemIds.StonePickaxe, ItemIds.CopperOre, null),
                    RowOf(c, ItemIds.CopperPickaxe, ItemIds.IronOre, null),
                    RowOf(c, ItemIds.IronPickaxe, ItemIds.PlatinumOre, null),
                    RowOf(c, ItemIds.PlatinumDrill, ItemIds.Diamond, null),
                },
            };
        }

        private TutorialOverlay.Page SpecialToolPage(ItemCatalog c)
        {
            return new TutorialOverlay.Page
            {
                title = "전용 도구",
                body = "곡괭이 말고도 채집을 돕는 도구가 있어요.",
                rows = new List<TutorialOverlay.Row>
                {
                    RowOf(c, ItemIds.StoneAxe, ItemIds.Wood, "더 빠르게"),
                    RowOf(c, ItemIds.HerbHoe, ItemIds.Herb, "더 빠르게"),
                    RowOf(c, ItemIds.CopperHandPump, ItemIds.Oil, "폐건물 지대"),
                },
            };
        }

        /// <summary>가공 예시: 원석 ▸ 재료 (설비 이름).</summary>
        private static List<TutorialOverlay.Row> ProcessRows(ItemCatalog c)
        {
            var rows = new List<TutorialOverlay.Row>();
            AddProcessRow(rows, c, ItemIds.CopperOre, ItemIds.Copper, FacilityType.Campfire);
            AddProcessRow(rows, c, ItemIds.IronOre, ItemIds.Iron, FacilityType.Campfire);
            AddProcessRow(rows, c, ItemIds.Copper, ItemIds.CopperBlade, FacilityType.Grindstone);
            AddProcessRow(rows, c, ItemIds.PlatinumOre, ItemIds.PurePlatinum, FacilityType.SuperheatedFurnace);
            return rows;
        }

        private static void AddProcessRow(List<TutorialOverlay.Row> rows, ItemCatalog c, string inId, string outId, FacilityType facility)
        {
            ItemData a = c.GetItem(inId), b = c.GetItem(outId);
            if (a == null || b == null) return;
            ItemData f = c.GetItem(TruckFacilities.ItemIdOf(facility));
            rows.Add(new TutorialOverlay.Row { leftIcon = a.icon, leftText = a.itemName, rightIcon = b.icon, rightText = b.itemName, note = f != null ? f.itemName : null });
        }

        private static TutorialOverlay.Row RowOf(ItemCatalog c, string leftId, string rightId, string note)
        {
            ItemData a = c.GetItem(leftId);
            ItemData b = rightId != null ? c.GetItem(rightId) : null;
            return new TutorialOverlay.Row
            {
                leftIcon = a != null ? a.icon : null, leftText = a != null ? a.itemName : leftId,
                rightIcon = b != null ? b.icon : null, rightText = b != null ? b.itemName : null,
                note = note,
            };
        }

        /// <summary>만들 물건 한 줄: [아이콘] 이름 ······ 재료 목록.</summary>
        private static TutorialOverlay.Row RecipeRow(ItemCatalog c, string outputId)
        {
            ItemData item = c.GetItem(outputId);
            string need = null;
            foreach (RecipeData r in c.Recipes)
            {
                if (r == null || r.output == null || r.output.item == null || r.output.item.itemID != outputId) continue;
                var parts = new List<string>();
                foreach (RecipeIngredient ing in r.inputs)
                    if (ing != null && ing.item != null) parts.Add(ing.item.itemName + " " + ing.count);
                need = string.Join(" · ", parts);
                break;
            }
            return new TutorialOverlay.Row { leftIcon = item != null ? item.icon : null, leftText = item != null ? item.itemName : outputId, note = need };
        }

        private static string ToolIdForTier(int tier)
        {
            switch (tier)
            {
                case 1: return ItemIds.WoodPickaxe;
                case 2: return ItemIds.StonePickaxe;
                case 3: return ItemIds.CopperPickaxe;
                case 4: return ItemIds.IronPickaxe;
                case 5: return ItemIds.PlatinumDrill;
                case 6: return ItemIds.DiamondCrusher;
                default: return null;
            }
        }

        #endregion

        #region 찾기

        private TruckInformation Truck
        {
            get
            {
                if (_truck == null) _truck = FindFirstObjectByType<TruckInformation>();
                return _truck;
            }
        }

        private static float HorizontalDistance(Vector3 a, Vector3 b)
        {
            a.y = 0f; b.y = 0f;
            return Vector3.Distance(a, b);
        }

        private static int ItemTotal()
        {
            GameObject player = CraftingSystem.GatherRules.Player;
            PlayerInventory inv = player != null ? player.GetComponent<PlayerInventory>() : null;
            if (inv == null) return 0;
            int total = 0;
            var slots = inv.Slots;
            for (int i = 0; i < slots.Count; i++)
                if (!slots[i].IsEmpty) total += slots[i].count;
            return total;
        }

        private static GatherableProp NearestProp(Vector3 pos, string itemId, float range)
        {
            GatherableProp best = null;
            float bestD = range;
            foreach (GatherableProp p in GatherableProp.AllProps)
            {
                if (p == null || p.IsDone || p.ItemId != itemId || !p.isActiveAndEnabled) continue;
                Vector3 at = p.Root != null ? p.Root.transform.position : p.transform.position;
                float d = HorizontalDistance(at, pos);
                if (d < bestD && OnScreen(at)) { bestD = d; best = p; }
            }
            return best;
        }

        private static SpecialResourceNode NearestOre(Vector3 pos, float range)
        {
            SpecialResourceNode best = null;
            float bestD = range;
            foreach (SpecialResourceNode n in SpecialResourceNode.AllNodes)
            {
                if (n == null || n.IsDepleted || n.Item == null || n.RequiredTier < 2 || !n.isActiveAndEnabled) continue;
                float d = HorizontalDistance(n.transform.position, pos);
                if (d < bestD && OnScreen(n.transform.position)) { bestD = d; best = n; }
            }
            return best;
        }

        private static bool OnScreen(Vector3 world)
        {
            Camera cam = Camera.main;
            if (cam == null) return false;
            Vector3 v = cam.WorldToViewportPoint(world + Vector3.up * 0.6f);
            return v.z > 0f && v.x > 0.12f && v.x < 0.88f && v.y > 0.12f && v.y < 0.88f;
        }

        private static VisualElement HotbarPanel()
        {
            InventoryHotbarView view = FindFirstObjectByType<InventoryHotbarView>();
            UIDocument doc = view != null ? view.GetComponent<UIDocument>() : null;
            return doc != null ? doc.rootVisualElement.Q(className: "inv-panel") : null;
        }

        private static VisualElement TruckWindowTab(string label)
        {
            TruckStorageView view = FindFirstObjectByType<TruckStorageView>();
            if (view == null || !view.IsVisible) return null;
            UIDocument doc = view.GetComponent<UIDocument>();
            return doc != null ? doc.rootVisualElement.Q("tw-tab-" + label) : null;
        }

        #endregion

        #region 카메라 돌리기

        /// <summary>
        /// 월드 물체 강조 + 카메라 돌리기: 장이 열렸을 때 대상이 화면 가운데 쪽에 없으면 (뒤에 있거나 가장자리)
        /// 카메라를 대상 쪽으로 부드럽게 돌린다. 대상이 화면 안에 들어와야 강조 구멍이 생긴다.
        /// </summary>
        /// <param name="sideDeg">0이 아니면 대상을 화면 가운데가 아니라 캐릭터 옆에 오도록 그만큼 비껴 돌린다 (캐릭터가 가리지 않게). 이때는 항상 돌린다.</param>
        /// <param name="maxHeight">0보다 크면 발밑부터 이 높이(m)까지만 강조한다 (큰 나무는 줄기 쪽만).</param>
        private static Func<Rect?> Focus(Func<GameObject> get, float sideDeg = 0f, float maxHeight = 0f)
        {
            bool decided = false, steer = false;
            return () =>
            {
                GameObject go = get();
                if (go == null) return null;
                Camera cam = Camera.main;
                if (cam == null) return null;
                Vector3 center = go.transform.position + Vector3.up * (maxHeight > 0f ? maxHeight * 0.5f : 1f);
                Vector3 v = cam.WorldToViewportPoint(center);
                bool centered = v.z > 0f && v.x > 0.2f && v.x < 0.8f && v.y > 0.15f && v.y < 0.85f;
                if (!decided) { decided = true; steer = sideDeg != 0f || !centered; }
                if (steer) steer = SteerCamera(center, sideDeg);
                bool visible = v.z > 0f && v.x > -0.05f && v.x < 1.05f && v.y > -0.05f && v.y < 1.05f;
                return visible && !steer ? WorldRect(go, maxHeight) : null;
            };
        }

        /// <summary>카메라 좌우 회전을 대상 방향으로 조금 돌린다. 다 돌았으면 false.</summary>
        private static bool SteerCamera(Vector3 target, float sideDeg = 0f)
        {
            var orbit = FindFirstObjectByType<Unity.Cinemachine.CinemachineOrbitalFollow>();
            GameObject player = CraftingSystem.GatherRules.Player;
            if (orbit == null || player == null) return false;
            Vector3 d = target - player.transform.position;
            d.y = 0f;
            if (d.sqrMagnitude < 0.01f) return false;
            float want = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg + sideDeg;
            var axis = orbit.HorizontalAxis;
            float delta = Mathf.DeltaAngle(axis.Value, want);
            if (Mathf.Abs(delta) < 1.5f)
            {
                // 좌우는 다 돌았다: 대상이 화면 위/아래로 벗어나 있으면 위아래 각도를 맞춘다 (언덕 위 트럭 등)
                Camera cam = Camera.main;
                if (cam == null) return false;
                float vy = cam.WorldToViewportPoint(target).y;
                if (vy > 0.25f && vy < 0.72f) return false;
                var vertical = orbit.VerticalAxis;
                float before = vertical.Value;
                vertical.Value = Mathf.Clamp(vertical.Value + (vy >= 0.72f ? -35f : 35f) * Time.unscaledDeltaTime, vertical.Range.x, vertical.Range.y);
                orbit.VerticalAxis = vertical;
                return Mathf.Abs(vertical.Value - before) > 0.0001f;   // 더 못 돌리면 끝
            }
            float step = delta * (1f - Mathf.Exp(-5f * Time.unscaledDeltaTime));
            step = Mathf.Sign(step) * Mathf.Max(Mathf.Abs(step), Mathf.Min(Mathf.Abs(delta), 40f * Time.unscaledDeltaTime));
            axis.Value = Mathf.Repeat(axis.Value + step + 180f, 360f) - 180f;
            orbit.HorizontalAxis = axis;
            return true;
        }

        #endregion

        #region 화면 위치 (화면 비율 0~1, 왼쪽 위 기준)

        /// <summary>UI 요소가 화면에서 차지하는 곳.</summary>
        private static Rect? UiRect(VisualElement e)
        {
            if (e == null || e.panel == null || e.resolvedStyle.display == DisplayStyle.None) return null;
            Vector2 size = e.panel.visualTree.layout.size;
            Rect b = e.worldBound;
            if (size.x < 1f || float.IsNaN(b.width) || b.width < 1f) return null;
            return new Rect(b.x / size.x, b.y / size.y, b.width / size.x, b.height / size.y);
        }

        /// <summary>월드 물체(렌더러들의 경계 상자)가 화면에서 차지하는 곳.</summary>
        private static Rect? WorldRect(GameObject go, float maxHeight = 0f)
        {
            if (go == null) return null;
            Camera cam = Camera.main;
            if (cam == null) return null;

            bool any = false;
            Bounds bounds = default;
            foreach (Renderer r in go.GetComponentsInChildren<Renderer>())
            {
                if (r == null || !r.enabled || r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer) continue;
                if (!any) { bounds = r.bounds; any = true; } else bounds.Encapsulate(r.bounds);
            }
            if (!any) bounds = new Bounds(go.transform.position + Vector3.up, Vector3.one * 1.5f);
            if (maxHeight > 0f)
            {
                // 발밑부터 maxHeight까지, 폭은 줄기/바위 크기 정도로만 (나무 잎이 화면을 다 덮지 않게)
                Vector3 at = go.transform.position;
                float bottom = bounds.min.y, top = Mathf.Min(bounds.max.y, bottom + maxHeight);
                float ex = Mathf.Min(bounds.extents.x, 1.3f), ez = Mathf.Min(bounds.extents.z, 1.3f);
                bounds = new Bounds(new Vector3(at.x, (bottom + top) * 0.5f, at.z), new Vector3(ex * 2f, top - bottom, ez * 2f));
            }

            Vector2 min = new Vector2(float.MaxValue, float.MaxValue), max = new Vector2(float.MinValue, float.MinValue);
            int front = 0;
            Vector3 c = bounds.center, e = bounds.extents;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = c + new Vector3((i & 1) == 0 ? -e.x : e.x, (i & 2) == 0 ? -e.y : e.y, (i & 4) == 0 ? -e.z : e.z);
                Vector3 s = cam.WorldToScreenPoint(corner);
                if (s.z <= 0f) continue;
                front++;
                min = Vector2.Min(min, s); max = Vector2.Max(max, s);
            }
            if (front == 0) return null;

            float w = Screen.width, h = Screen.height;
            float x0 = Mathf.Clamp(min.x / w, 0.02f, 0.98f), x1 = Mathf.Clamp(max.x / w, 0.02f, 0.98f);
            float y0 = Mathf.Clamp(1f - max.y / h, 0.03f, 0.97f), y1 = Mathf.Clamp(1f - min.y / h, 0.03f, 0.97f);
            if (x1 - x0 < 0.01f || y1 - y0 < 0.01f) return null;

            // 너무 작으면 키우고, 너무 크면 가운데 쪽으로 줄인다
            Vector2 center = new Vector2((x0 + x1) * 0.5f, (y0 + y1) * 0.5f);
            Vector2 sizeN = new Vector2(Mathf.Clamp(x1 - x0, 0.05f, 0.55f), Mathf.Clamp(y1 - y0, 0.08f, 0.6f));
            return new Rect(center - sizeN * 0.5f, sizeN);
        }

        #endregion
    }
}
