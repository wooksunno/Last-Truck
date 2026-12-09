using LastTruck;
using Photon.Realtime;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace CraftingSystem
{
    /// <summary>
    /// 플레이어 인벤토리(우하단) + 트럭/시설 팝업 UI.
    /// </summary>
    public partial class GameUIController : MonoBehaviour
    {
        public static GameUIController Instance { get; private set; }

        [SerializeField] private PlayerInventory playerInventory;
        [SerializeField] private Font uiFont;

        [Header("에디터에서 미리 그려둔 UI (비워두면 예전처럼 코드로 생성)")]
        [SerializeField] private PlayerInventoryHUD inventoryHud;
        [SerializeField] private Canvas authoredPopupCanvas;
        [SerializeField] private RectTransform authoredPopupRoot;
        [SerializeField] private Text authoredPopupTitle;
        [SerializeField] private RectTransform authoredPopupBody;
        [SerializeField] private ScrollRect authoredPopupScroll;
        [SerializeField] private Button authoredCloseButton;
        [SerializeField] private Button authoredJournalButton;
        [Tooltip("코드로 만드는 패널/버튼/슬롯에 씌울 둥근 9-slice 스프라이트")]
        [SerializeField] private Sprite roundedSprite;
        [SerializeField] private Sprite roundedRingSprite;
        [SerializeField] private Sprite triangleSprite;
        [SerializeField] private Sprite tabSprite;
        [Tooltip("개발용 치트 버튼(원재료 +10) 표시. 끄면 화면에서 사라진다. 완전히 빼려면 CraftingCheats.cs 삭제 + [CHEAT] 블록 삭제.")]
        [SerializeField] private bool showCheatButtons = true;

        private int _craftCat = -1;
        private bool _codexFromCraft;
        private TruckProcessView.Refs _truckRefs, _facilityRefs;
        private TruckCodexView _codexView;
        private Canvas _canvas;
        private RectTransform _playerSlotRoot;
        private GameObject _popupRoot;
        private Text _popupTitle;
        private RectTransform _popupBody;
        private ScrollRect _popupScrollRect;
        private Button _closeButton;

        private ProcessingFacility _activeFacility;
        private TruckStation _activeTruck;
        private PlayerInventory _activePlayer;
        private RecipeData _selectedRecipe;
        private bool _truckCodexOpen;
        private ItemData _codexSelectedItem;
        private bool _craftingPanelOpen;
        private CraftingCategory _craftingCategory = CraftingCategory.Tools;
        private ItemData _withdrawItem;
        // 보관함 정렬/분류: 열 때마다 초기화되지 않도록 기억해 둔다
        private int _storageCategory = -1;   // -1 = 전체, 0~7 = TruckCodexView.CategoryNames 순서
        private int _storageSort;            // 0 = 종류순, 1 = 이름순, 2 = 수량순
        private static readonly string[] StorageSortLabels = { "종류순", "이름순", "수량 많은 순" };
        private PouchInventory _activePouch;
        

        // 트럭 가공 탭 (실제 가공 시설과 동일한 UI/로직을 트럭 인벤토리 대상으로 재사용)
        private bool _truckProcessingPanelOpen;
        private FacilityType _truckProcessingFacility = FacilityType.Campfire;
        // 트럭 가공은 설비(모닥불, 숫돌 연마대 ...)마다 여러 칸이 따로 돌아간다 (아래 "트럭 가공" 구역 참고)
        private string _truckProcessMessage;

        private static string FacilityDisplayName(FacilityType type)
        {
            switch (type)
            {
                case FacilityType.Campfire: return "모닥불";
                case FacilityType.Grindstone: return "숫돌 연마대";
                case FacilityType.RollerPress: return "롤러 프레스기";
                case FacilityType.PrecisionCutter: return "절삭기";
                case FacilityType.ChemicalRefinery: return "화학 정제탑";
                case FacilityType.SuperheatedFurnace: return "초고온 용광로";
                case FacilityType.LeatherTanningRack: return "가죽 무두질 건조대";
                default: return type.ToString();
            }
        }
private int _withdrawMax;
        private InventorySlot _withdrawSlot;   // 배낭에서 꺼내려고 누른 칸 (같은 아이템이 여러 칸이면 이 칸에서 먼저 뺀다)

        private enum CraftingCategory
        {
            Tools,
            Weapons,
            Materials
        }

        private Text _facilityCountdownText;

        private class FacilityJob
        {
            public RecipeData recipe;
            public float remaining;
            public float total;
            public int pending;
            public int ready;
            public bool running;
            public int version;   // 취소 등으로 진행 코루틴을 끊을 때 올린다
        }

        private readonly Dictionary<ProcessingFacility, FacilityJob> _facilityJobs = new Dictionary<ProcessingFacility, FacilityJob>();

        private class ChainStep
        {
            public ItemData item;
            public RecipeData viaRecipe;
        }

        /// <summary>게임 입력을 막아야 하는 창이 열려 있는가: 이 컨트롤러의 창(트럭 창 등) 또는 ESC 설정 메뉴.
        /// 다른 스크립트(공격/채집/이동 등)는 이것만 보면 된다.</summary>
        public bool IsPopupOpen => IsOwnPopupOpen || LastTruck.SettingsMenu.IsOpen || LastTruck.TutorialDirector.IsBlockingInput || LastTruck.WorldMapView.IsBlockingInput;
        /// <summary>이 컨트롤러가 띄운 창(트럭 창/시설/파우치 등)이 열려 있는가 (설정 메뉴 제외).</summary>
        public bool IsOwnPopupOpen => _popupRoot != null && _popupRoot.activeSelf;
        /// <summary>가죽 파우치 배낭 창이 열려 있는가.</summary>
        public bool IsPouchOpen => IsOwnPopupOpen && _activePouch != null;

        private GameObject _truckHint;

        /// <summary>"[Tab] 트럭 거점" 안내가 지금 화면에 떠 있는가 (트럭 체력 막대가 안내와 겹치지 않게 피하는 데 쓴다).</summary>
        public bool TruckHintVisible => _truckHint != null && _truckHint.activeSelf;

        /// <summary>트럭 근처에서 "[Tab] 트럭 거점" 안내를 트럭 위쪽(월드 좌표)에 띄운다.</summary>
        public void SetTruckHint(bool show, Vector3 worldAnchor)
        {
            // 원형 메뉴나 트럭 창이 열려 있으면 숨긴다 (uGUI 안내가 UI Toolkit 메뉴 위에 그려져 가렸다)
            if (LastTruck.TruckRadialMenu.IsOpen || IsOwnPopupOpen)
                show = false;
            // ESC 설정 메뉴 / 나가기 확인 / 시스템 팝업이 떠 있을 때도 숨긴다
            if (LastTruck.SettingsMenu.IsOpen || (LastTruck.Networking.SystemUI.Instance != null && LastTruck.Networking.SystemUI.Instance.IsPopupVisible))
                show = false;
            Camera cam = Camera.main;
            Vector3 screen = Vector3.zero;
            if (show)
            {
                if (cam == null) show = false;
                else
                {
                    screen = cam.WorldToScreenPoint(worldAnchor);
                    if (screen.z <= 0.1f) show = false;
                }
            }

            if (_truckHint == null)
            {
                if (!show || _canvas == null)
                    return;

                RectTransform pill = CraftUI.Panel(_canvas.GetComponent<RectTransform>(), "TruckHint", new Color(0.12f, 0.095f, 0.08f, 0.9f));
                pill.anchorMin = pill.anchorMax = new Vector2(0f, 0f);
                pill.pivot = new Vector2(0.5f, 0f);
                pill.sizeDelta = new Vector2(330f, 56f);
                if (roundedRingSprite != null)
                {
                    RectTransform ring = CraftUI.Mk("Border", pill);
                    CraftUI.Stretch(ring);
                    CraftUI.Img(ring, roundedRingSprite, new Color(0.96f, 0.75f, 0.35f, 0.85f));
                }
                RectTransform key = CraftUI.Mk("Key", pill);
                key.anchorMin = key.anchorMax = new Vector2(0f, 0.5f);
                key.pivot = new Vector2(0f, 0.5f);
                key.anchoredPosition = new Vector2(12f, 0f);
                key.sizeDelta = new Vector2(64f, 34f);
                CraftUI.Img(key, CraftUI.Round, new Color(0.96f, 0.75f, 0.35f, 1f));
                RectTransform keyText = CraftUI.Mk("Text", key);
                CraftUI.Stretch(keyText);
                CraftUI.Txt(keyText, KeyBindings.DisplayName(KeyBindings.Get(GameAction.Inventory)), 20, FontStyle.Bold,   // 설정 창에서 바꾼 인벤토리 키
                    new Color(0.18f, 0.12f, 0.06f), TextAnchor.MiddleCenter);

                // UI 스킨이 있으면 나무 판 + 단추 모양으로 (금색 링은 숨긴다)
                var skin = LastTruck.LastTruckUiSkin.Get();
                if (skin != null && LastTruck.UiSkinUtil.SetSliced(pill.GetComponent<Image>(), skin.panelBrownDark, new Color(0.62f, 0.52f, 0.46f, 1f), 1.7f))
                {
                    Transform ringT = pill.Find("Border");
                    if (ringT != null) ringT.gameObject.SetActive(false);
                    LastTruck.UiSkinUtil.SkinButton(key.GetComponent<Image>(), new Color(0.78f, 0.56f, 0.2f));
                }
                RectTransform label = CraftUI.Mk("Label", pill);
                CraftUI.Stretch(label, 88f, 0f, 10f, 0f);
                UnityEngine.UI.Image hintIcon = LastTruck.UiIcons.Make(label, "truck", new Vector2(44f, 44f));
                if (hintIcon != null)
                {
                    // 글자 대신 트럭 그림 (Tab 키 + 트럭)
                    var hrt = (RectTransform)hintIcon.transform;
                    hrt.anchorMin = hrt.anchorMax = new Vector2(0f, 0.5f); hrt.pivot = new Vector2(0f, 0.5f);
                    hrt.anchoredPosition = new Vector2(2f, 0f);
                    pill.sizeDelta = new Vector2(190f, 56f);
                }
                else
                {
                    CraftUI.Txt(label, "트럭 거점 열기", 22, FontStyle.Bold, CraftUI.Cream, TextAnchor.MiddleLeft);
                }
                _truckHint = pill.gameObject;
            }

            if (_truckHint.activeSelf != show)
                _truckHint.SetActive(show);

            if (show)
            {
                // 화면 밖으로 나가지 않게 가둔다 (오버레이 캔버스에서는 position이 화면 픽셀)
                float x = Mathf.Clamp(screen.x, 180f, Screen.width - 180f);
                // 위쪽은 낮/밤 판과 목표 배너가 있는 자리라 그 아래로 가둔다
                float y = Mathf.Clamp(screen.y, 20f, Screen.height - Screen.height * 0.26f);
                _truckHint.transform.position = new Vector3(x, y, 0f);
            }
        }

        public void Initialize(PlayerInventory inventory)
        {
            playerInventory = inventory;
            EnsureFont();
            CraftUI.Init(uiFont, roundedSprite, roundedRingSprite, tabSprite, triangleSprite);
            EnsureEventSystem();

            if (_canvas == null)
            {
                for (int i = transform.childCount - 1; i >= 0; i--)
                {
                    Transform child = transform.GetChild(i);
                    if (Application.isPlaying)
                        Destroy(child.gameObject);
                    else
                        DestroyImmediate(child.gameObject);
                }
            }

            BuildCanvas();
            BindPlayerInventory();
            RefreshPlayerInventoryUI();
            ClosePopup();
        }

        private void Awake()
        {
            Instance = this;
            EnsureFont();
        }

        private void EnsureFont()
        {
            // 한글이 선명하게 보이도록 프로젝트 폰트(Pretendard)를 우선 사용한다.
            Font preferred = LastTruck.Networking.InGameFonts.LegacyFont;
            if (preferred != null)
                uiFont = preferred;

            if (uiFont == null)
                uiFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (uiFont == null)
                uiFont = Resources.GetBuiltinResource<Font>("Arial.ttf");
        }

        private void OnDestroy()
        {
            if (Instance == this)
                Instance = null;

            WatchTruckInventory(null);

            if (playerInventory != null)
            {
                playerInventory.Changed -= RefreshPlayerInventoryUI;
                playerInventory.SelectedSlotChanged -= RefreshPlayerInventoryUI;
            }
        }

        public void OpenFacilityPanel(ProcessingFacility facility, PlayerInventory player)
        {
            _activeFacility = facility;
            _activeTruck = null;
            _activePlayer = player;
            _selectedRecipe = null;
            _craftingPanelOpen = false;
            _truckProcessingPanelOpen = false; _truckUpgradeOpen = false; _truckAchievementsOpen = false;
            ShowPopup($"{facility.InteractLabel} 가공", BuildFacilityContent);
        }

public void OpenPouchPanel(PouchInventory pouch, PlayerInventory player)
        {
            _activePouch = pouch;
            _activeFacility = null;
            _activeTruck = null;
            _activePlayer = player;
            _selectedRecipe = null;
            _craftingPanelOpen = false;
            _truckProcessingPanelOpen = false; _truckUpgradeOpen = false; _truckAchievementsOpen = false;
            _truckCodexOpen = false;
            _codexSelectedItem = null;
            _withdrawItem = null;
            ShowPopup("가죽 파우치", BuildPouchContent);
        }


        public void OpenTruckPanel(TruckStation truck, PlayerInventory player)
        {
            _activeTruck = truck;
            _activeFacility = null;
            _activePlayer = player;
            _selectedRecipe = null;
            _truckCodexOpen = false;
            _codexSelectedItem = null;
            _craftingPanelOpen = false;
            _truckProcessingPanelOpen = false; _truckUpgradeOpen = false; _truckAchievementsOpen = false;
            _withdrawItem = null;
            ShowPopup("트럭 거점", BuildTruckContent);
        }

        /// <summary>
        /// 인벤토리 옆 '제작' 버튼으로 트럭 방문 없이 바로 조립 목록을 연다.
        /// </summary>
        public void OpenCraftingPanel()
        {
            if (playerInventory == null)
                return;

            if (_activeTruck == null)
                _activeTruck = FindFirstObjectByType<TruckStation>();

            _activePlayer = playerInventory;
            _activeFacility = null;
            _truckCodexOpen = false;
            _codexSelectedItem = null;
            _craftingPanelOpen = true;
            _truckProcessingPanelOpen = false; _truckUpgradeOpen = false; _truckAchievementsOpen = false;
            _selectedRecipe = null;
            ShowPopup("제작", BuildTruckContent);
        }

/// <summary>
        /// 트럭의 '가공' 버튼으로 실제 시설을 방문하지 않고도 트럭 인벤토리로 가공한다.
        /// 한 번이라도 실제 시설에서 성공한(RecipeUnlocks에 등록된) 레시피만 선택할 수 있다.
        /// </summary>
        public void OpenTruckProcessingPanel()
        {
            if (_activeTruck == null)
                _activeTruck = FindFirstObjectByType<TruckStation>();

            if (_activeTruck == null)
                return;

            // 설비를 제작해야 가공 탭을 쓸 수 있다
            if (!TruckFacilities.AnyBuilt(_activeTruck.TruckInventory))
            {
                ShowPopupToast("설비를 제작하면 가공 탭이 열립니다.  (제작 탭 → 설비)");
                return;
            }

            _activePlayer = playerInventory;
            _activeFacility = null;
            _truckCodexOpen = false;
            _codexSelectedItem = null;
            _craftingPanelOpen = false;
            _truckProcessingPanelOpen = true; _truckUpgradeOpen = false; _truckAchievementsOpen = false;
            _selectedRecipe = null;
            ShowPopup("트럭 거점", BuildTruckContent);
        }


        /// <summary>
        /// 헤더의 '도감' 버튼으로 어디서든(시설/제작 패널 포함) 제작 링크 도감을 연다.
        /// </summary>
        public void OpenJournal()
        {
            if (_activeTruck == null)
                _activeTruck = FindFirstObjectByType<TruckStation>();
            if (_activeTruck == null)
                return;

            _activePlayer = playerInventory;
            _activeFacility = null;
            _craftingPanelOpen = false;
            _truckProcessingPanelOpen = false; _truckUpgradeOpen = false; _truckAchievementsOpen = false;
            _truckCodexOpen = true;
            _codexSelectedItem = null;
            _codexFromCraft = false;
            _selectedRecipe = null;
            ShowPopup("트럭 거점", BuildTruckContent);
        }

        public void ClosePopup()
        {
            HideStorageToolkit();
            if (_popupRoot != null)
                _popupRoot.SetActive(false);

            if (playerInventory != null)
            {
                var playerMove = playerInventory.GetComponent<PlayerMove>();
                if (playerMove != null) playerMove.IsUIOpen = false;
            }

            _activeFacility = null;
            _activeTruck = null;
            _selectedRecipe = null;
            _codexSelectedItem = null;
            _truckCodexOpen = false;
            _craftingPanelOpen = false;
            _truckProcessingPanelOpen = false; _truckUpgradeOpen = false; _truckAchievementsOpen = false;
            _withdrawItem = null;
            _activePouch = null;
            _codexFromCraft = false;
        }

private void ShowPopup(string title, System.Action builder)
        {
            _lastPopupTitle = title;
            _lastPopupBuilder = builder;
            _storageToolkitActive = false;   // 보관함 탭을 UI Toolkit으로 그리면 BuildTruckContent가 다시 켠다
            WatchTruckInventory(_activeTruck != null ? _activeTruck.TruckInventory : null);

            _popupRoot.SetActive(true);

            if (playerInventory != null)
            {
                var playerMove = playerInventory.GetComponent<PlayerMove>();
                if (playerMove != null) playerMove.IsUIOpen = true;
            }

            _popupTitle.text = title;

            RectTransform popupRect = _popupRoot.GetComponent<RectTransform>();
            popupRect.sizeDelta = PopupSizeForState();

            ClearChildren(_popupBody);
            try
            {
                builder?.Invoke();
            }
            catch (System.Exception e)
            {
                // 화면을 그리다 오류가 나도 창이 까맣게 비지 않도록 안내를 띄우고, 원인은 콘솔에 남긴다.
                Debug.LogException(e);
                CreateLabel(_popupBody, "화면을 그리는 중 오류가 났습니다. (콘솔 확인)", 16, FontStyle.Bold);
            }
            UpdateTruckTabs();
            ApplyPopupLayer(popupRect);

            // 방금 다시 그렸으므로, 그 사이 들어온 "다시 그려 주세요" 요청은 이미 반영된 것이다
            // (재료를 빼면서 생기는 인벤토리 변경 이벤트 때문에 한 번 더 그리는 낭비를 막는다).
            _truckViewDirty = false;

            // 스크롤이 꺼진 화면(도감/제작/가공)은 스크롤 기능 자체를 끄고 내용을 맨 위에 고정한다
            // (켜 두면 내용 크기가 창과 같을 때 위치 계산이 틀어져 내용이 사라져 보이는 것을 막는다)
            if (_popupScrollRect != null && _popupScrollRect.content != null)
            {
                bool scrolls = _popupScrollRect.vertical;
                if (!scrolls)
                {
                    _popupScrollRect.StopMovement();
                    _popupScrollRect.content.anchoredPosition = Vector2.zero;
                }
                _popupScrollRect.enabled = scrolls;
            }
        }

        // ---------- 팝업 오른쪽 책갈피 탭 (트럭 거점 / 제작 / 가공 / 도감) ----------
        private static readonly string[] TruckTabLabels = { "보관함", "제작", "가공", "도감", "강화", "도전과제" };
        // 책갈피가 위에서부터 놓이는 순서: 도전과제(5번)는 도감 바로 아래에 둔다 (번호는 원형 메뉴와 맞추려고 그대로 둔다)
        private static readonly int[] TruckTabOrder = { 0, 1, 2, 3, 5, 4 };
        private bool _truckAchievementsOpen;
        // 책갈피/원형 메뉴에 쓰는 그림 이름 (Resources/UI/Icons)
        public static readonly string[] TabIconNames = { "crate", "hammer", "gear", "book", "upgrade", "medal" };
        private static readonly Color[] TruckTabColors =
        {
            new Color(0.50f, 0.74f, 0.96f), new Color(0.96f, 0.78f, 0.40f),
            new Color(0.96f, 0.55f, 0.50f), new Color(0.70f, 0.62f, 0.96f),
            new Color(0.52f, 0.86f, 0.62f),
            new Color(1f, 0.8f, 0.34f),
        };
        private GameObject _truckTabs;
        private readonly RectTransform[] _truckTabRoots = new RectTransform[6];
        private readonly Image[] _truckTabBgs = new Image[6];

        private int CurrentTruckTab()
        {
            if (_truckAchievementsOpen) return 5;
            if (_truckUpgradeOpen) return 4;
            if (_truckCodexOpen) return 3;
            if (_truckProcessingPanelOpen) return 2;
            if (_craftingPanelOpen) return 1;
            return 0;
        }

        /// <summary>원형 메뉴에서 고른 창(0 보관함 / 1 제작 / 2 가공 / 3 도감 / 4 강화)을 바로 연다.</summary>
        public void OpenTruckAt(TruckStation truck, PlayerInventory player, int tabIndex)
        {
            OpenTruckPanel(truck, player);
            if (tabIndex > 0)
                OnTruckTab(tabIndex);
        }

        private void OnTruckTab(int index)
        {
            switch (index)
            {
                case 0:
                    _craftingPanelOpen = false;
                    _truckProcessingPanelOpen = false; _truckUpgradeOpen = false; _truckAchievementsOpen = false;
                    _truckCodexOpen = false;
                    _selectedRecipe = null;
                    _codexSelectedItem = null;
                    _codexFromCraft = false;
                    _truckProcessMessage = null;
                    ShowPopup("트럭 거점", BuildTruckContent);
                    break;
                case 1: OpenCraftingPanel(); break;
                case 2:
                    // 설비를 하나도 제작하지 않았으면 가공 탭은 닫혀 있다
                    if (!TruckFacilities.AnyBuilt(ActiveTruckInventory))
                    {
                        ShowPopupToast("설비를 제작하면 가공 탭이 열립니다.  (제작 탭 → 설비)");
                        break;
                    }
                    OpenTruckProcessingPanel();
                    break;
                case 3: OpenJournal(); break;
                case 4: OpenTruckUpgradePanel(); break;
                case 5: OpenTruckAchievementsPanel(); break;
            }
        }

        // ---------- 팝업 위쪽에 잠깐 뜨는 안내 문구 ----------
        private Text _toastText;
        private float _toastUntil;

        private void ShowPopupToast(string message)
        {
            // 보관함 탭(UI Toolkit)이 보이는 동안 uGUI 창은 투명하므로 화면 안내 토스트로 띄운다
            if (_storageToolkitActive)
            {
                LastTruck.HudToast.Show(message);
                return;
            }
            if (_popupRoot == null)
                return;

            if (_toastText == null)
            {
                RectTransform box = CraftUI.Mk("Toast", _popupRoot.transform);
                box.anchorMin = box.anchorMax = new Vector2(0.5f, 1f);
                box.pivot = new Vector2(0.5f, 1f);
                box.anchoredPosition = new Vector2(0f, -58f);
                box.sizeDelta = new Vector2(720f, 42f);
                CraftUI.Img(box, CraftUI.Round, new Color(0.06f, 0.05f, 0.04f, 0.96f));
                RectTransform tx = CraftUI.Mk("Text", box);
                CraftUI.Stretch(tx, 10f, 0f, 10f, 0f);
                _toastText = CraftUI.Txt(tx, "", 18, FontStyle.Bold, new Color(1f, 0.82f, 0.45f), TextAnchor.MiddleCenter);
            }

            _toastText.text = message;
            _toastText.transform.parent.gameObject.SetActive(true);
            _toastText.transform.parent.SetAsLastSibling();
            _toastUntil = Time.unscaledTime + 3f;
        }

        private void UpdatePopupToast()
        {
            if (_toastText != null && _toastText.transform.parent.gameObject.activeSelf && Time.unscaledTime > _toastUntil)
                _toastText.transform.parent.gameObject.SetActive(false);
        }

        private void UpdateTruckTabs()
        {
            bool show = _activeTruck != null && _activeFacility == null && _popupRoot != null;

            // 헤더의 "도감" 버튼은 책갈피가 대신하므로 숨긴다
            if (_popupRoot != null)
            {
                Transform journal = _popupRoot.transform.Find("JournalButton");
                if (journal != null)
                    journal.gameObject.SetActive(!show);
            }

            if (_truckTabs == null)
            {
                if (!show)
                    return;

                RectTransform holder = CraftUI.Mk("TruckTabs", _popupRoot.transform);
                holder.anchorMin = holder.anchorMax = new Vector2(1f, 1f);
                holder.pivot = new Vector2(0f, 1f);
                holder.anchoredPosition = Vector2.zero;
                holder.sizeDelta = new Vector2(1f, 1f);
                _truckTabs = holder.gameObject;

                for (int i = 0; i < TruckTabLabels.Length; i++)
                {
                    int idx = i;
                    RectTransform root = CraftUI.Mk("Tab_" + TruckTabLabels[i], holder);
                    root.anchorMin = root.anchorMax = new Vector2(0f, 1f);
                    root.pivot = new Vector2(0f, 1f);
                    root.anchoredPosition = new Vector2(-6f, -(96f + System.Array.IndexOf(TruckTabOrder, i) * 78f));
                    root.sizeDelta = new Vector2(104f, 66f);

                    // 위쪽 모서리가 둥근 탭 스프라이트를 시계 방향으로 90도 돌려 '오른쪽이 둥근' 책갈피로 쓴다
                    RectTransform bg = CraftUI.Mk("Bg", root);
                    bg.anchorMin = bg.anchorMax = new Vector2(0.5f, 0.5f);
                    bg.pivot = new Vector2(0.5f, 0.5f);
                    bg.anchoredPosition = Vector2.zero;
                    bg.localRotation = Quaternion.Euler(0f, 0f, -90f);
                    _truckTabBgs[i] = CraftUI.Img(bg, tabSprite != null ? tabSprite : roundedSprite, Color.white, true, true);
                    Button btn = root.gameObject.AddComponent<Button>();
                    btn.targetGraphic = _truckTabBgs[i];
                    ColorBlock cb = btn.colors;
                    cb.highlightedColor = CraftUI.CardHover; cb.pressedColor = new Color(0.85f, 0.85f, 0.85f, 1f);
                    btn.colors = cb;
                    btn.onClick.AddListener(() => OnTruckTab(idx));

                    RectTransform label = CraftUI.Mk("Label", root);
                    CraftUI.Stretch(label, 4f, 0f, 14f, 0f);
                    Text t = CraftUI.Txt(label, TruckTabLabels[i], 22, FontStyle.Bold, Color.white, TextAnchor.MiddleCenter);
                    t.name = "Label";

                    // 글자 대신 그림 (그림 파일이 없으면 글자 그대로)
                    UnityEngine.UI.Image tabIcon = LastTruck.UiIcons.Make(root, TabIconNames[i], new Vector2(48f, 48f));
                    if (tabIcon != null)
                    {
                        var irt = (RectTransform)tabIcon.transform;
                        irt.anchorMin = irt.anchorMax = new Vector2(0.44f, 0.5f);
                        irt.anchoredPosition = Vector2.zero;
                        tabIcon.name = "TabIcon";
                        t.text = "";
                    }
                    _truckTabRoots[i] = root;
                }
            }

            _truckTabs.SetActive(show);
            if (!show)
                return;

            int current = CurrentTruckTab();
            for (int i = 0; i < TruckTabLabels.Length; i++)
            {
                bool sel = i == current;
                float w = sel ? 116f : 92f;
                _truckTabRoots[i].sizeDelta = new Vector2(w, 66f);
                ((RectTransform)_truckTabBgs[i].transform).sizeDelta = new Vector2(66f, w);   // 회전 전 기준(가로/세로 뒤바뀜)
                Color c = TruckTabColors[i];
                _truckTabBgs[i].color = sel ? c : new Color(c.r * 0.5f, c.g * 0.5f, c.b * 0.5f, 0.95f);
                Text label = _truckTabRoots[i].Find("Label").GetComponent<Text>();
                label.color = sel ? new Color(0.18f, 0.12f, 0.06f) : CraftUI.Cream;
                Transform iconT = _truckTabRoots[i].Find("TabIcon");
                UnityEngine.UI.Image tabIcon = iconT != null ? iconT.GetComponent<UnityEngine.UI.Image>() : null;
                if (tabIcon != null) tabIcon.color = sel ? Color.white : new Color(1f, 1f, 1f, 0.8f);

                // 가공 탭(2번)은 설비를 하나도 제작하지 않았으면 잠긴 모습(회색)으로 보인다
                if (i == 2 && !TruckFacilities.AnyBuilt(ActiveTruckInventory))
                {
                    _truckTabBgs[i].color = new Color(0.30f, 0.30f, 0.32f, 0.9f);
                    label.color = new Color(0.62f, 0.62f, 0.66f);
                    if (tabIcon != null) tabIcon.color = new Color(0.55f, 0.55f, 0.6f, 0.8f);
                    else label.text = TruckTabLabels[2];
                }
                else if (i == 2 && tabIcon == null)
                {
                    label.text = TruckTabLabels[2];
                }
            }
        }

        // 화면별 팝업 크기: 도감/제작/가공은 넓게, 트럭 홈은 중간, 나머지는 기본
        private Vector2 PopupSizeForState()
        {
            if (_truckCodexOpen) return new Vector2(1400f, 860f);
            if (_craftingPanelOpen || _truckProcessingPanelOpen || _truckUpgradeOpen || _truckAchievementsOpen) return new Vector2(1200f, 780f);
            if (_activeFacility != null) return new Vector2(1060f, 700f);
            if (_activeTruck != null) return new Vector2(1100f, 780f);
            return new Vector2(560f, 640f);
        }

        // 본문(Body) 안쪽에 꽉 차게 넣을 수 있는 크기 (좌우 16 + 패딩, 위 62 + 아래 16 + 패딩)
        private Vector2 PopupInnerSize()
        {
            Vector2 s = PopupSizeForState();
            return new Vector2(s.x - 40f, s.y - 86f);
        }

        #region 트럭 인벤토리 실시간 갱신 (멀티플레이)

        // 다른 플레이어가 트럭에서 아이템을 넣고/빼면 호스트 → 모두에게 트럭 인벤토리가 동기화되고,
        // 그 Changed 이벤트를 받아 열려 있는 트럭 창을 다시 그린다 (같은 프레임에 여러 번 바뀌어도 한 번만).
        private TruckInventory _watchedTruckInventory;
        private bool _truckViewDirty;
        private string _lastPopupTitle;
        private System.Action _lastPopupBuilder;

        private void WatchTruckInventory(TruckInventory truckInventory)
        {
            if (_watchedTruckInventory == truckInventory)
                return;

            if (_watchedTruckInventory != null)
                _watchedTruckInventory.Changed -= OnWatchedTruckInventoryChanged;

            _watchedTruckInventory = truckInventory;

            if (_watchedTruckInventory != null)
                _watchedTruckInventory.Changed += OnWatchedTruckInventoryChanged;
        }

        private void OnWatchedTruckInventoryChanged() => _truckViewDirty = true;

        private void LateUpdate()
        {
            UpdateTruckProcessing();
            UpdatePopupToast();

            // 창이 다른 경로로 닫혔으면 UI Toolkit 보관함 창도 같이 닫는다
            if (_storageToolkitActive && !IsOwnPopupOpen)
                HideStorageToolkit();

            if (!_truckViewDirty)
                return;
            _truckViewDirty = false;

            if (!IsOwnPopupOpen || _activeTruck == null || _lastPopupBuilder == null)
                return;
            if (_lastPopupBuilder != (System.Action)BuildTruckContent)
                return;

            // 꺼내려던 아이템을 다른 사람이 다 가져갔으면 입력창을 닫는다.
            if (_withdrawItem != null && _activeTruck.TruckInventory != null &&
                _activeTruck.TruckInventory.GetItemCount(_withdrawItem) <= 0)
                _withdrawItem = null;

            // 스크롤 위치는 실제로 스크롤되는 화면(보관함)에서만 보존한다.
            // 가공/제작/도감처럼 내용이 창 크기와 같은 화면에서는 verticalNormalizedPosition이 0으로 나눠져
            // 엄청 큰 값(-1.2e7 등)이 나오고, 그걸 다시 넣으면 내용이 화면 밖으로 날아가 창이 까맣게 비어 보였다.
            bool keepScroll = _popupScrollRect != null && _popupScrollRect.vertical && _popupScrollRect.content != null &&
                              _popupScrollRect.viewport != null &&
                              _popupScrollRect.content.rect.height > _popupScrollRect.viewport.rect.height + 1f;
            float scroll = keepScroll ? _popupScrollRect.verticalNormalizedPosition : 1f;
            ShowPopup(_lastPopupTitle, _lastPopupBuilder);
            if (keepScroll && !float.IsNaN(scroll) && !float.IsInfinity(scroll))
            {
                Canvas.ForceUpdateCanvases();
                _popupScrollRect.verticalNormalizedPosition = Mathf.Clamp01(scroll);
            }
        }

        #endregion

        private void BindPlayerInventory()
        {
            if (playerInventory == null)
                return;

            playerInventory.Changed -= RefreshPlayerInventoryUI;
            playerInventory.Changed += RefreshPlayerInventoryUI;
            playerInventory.SelectedSlotChanged -= RefreshPlayerInventoryUI;
            playerInventory.SelectedSlotChanged += RefreshPlayerInventoryUI;

            if (inventoryHud != null)
                inventoryHud.Bind(playerInventory, OnInventoryHudSlotClicked);
        }

        // 에디터에서 그려둔 HUD 슬롯을 눌렀을 때: 팝업이 열려 있으면 해당 칸을 트럭/파우치로 옮기고, 아니면 그 칸을 손에 든다.
        private void OnInventoryHudSlotClicked(int index)
        {
            if (playerInventory == null)
                return;

            IReadOnlyList<InventorySlot> slots = playerInventory.Slots;
            InventorySlot slot = index < slots.Count ? slots[index] : null;
            bool empty = slot == null || slot.IsEmpty;

            if (_activeTruck != null && !empty)
            {
                // 멀티플레이: 호스트에게 요청 (모든 플레이어의 트럭 창에 반영된다)
                LastTruck.Networking.TruckInventorySync.Deposit(_activeTruck.TruckInventory, playerInventory, slot.item, slot.count, slot.CurrentDurability, slot);
                ShowPopup("트럭 거점", BuildTruckContent);
            }
            else if (_activePouch != null && !empty)
            {
                if (slot.item.itemID == ItemIds.LeatherPouchBackpack)
                    LastTruck.HudToast.Show("배낭을 배낭 안에 넣을 수는 없어요");
                else
                    TransferItem(playerInventory.Inventory, _activePouch.Inventory, slot.item, slot.count, slot.CurrentDurability, slot);
                ShowPopup("가죽 파우치", BuildPouchContent);
            }
            else
            {
                playerInventory.SelectSlot(index);
            }
        }

        private void RefreshPlayerInventoryUI()
        {
            if (inventoryHud != null)
            {
                inventoryHud.Refresh();
                return;
            }

            if (_playerSlotRoot == null || playerInventory == null)
                return;

            ClearChildren(_playerSlotRoot);

            IReadOnlyList<InventorySlot> slots = playerInventory.Slots;
            for (int i = 0; i < slots.Count; i++)
            {
                InventorySlot slot = slots[i];
                bool isSelected = i == playerInventory.SelectedSlotIndex;

                if (slot == null || slot.IsEmpty)
                {
                    CreateInventorySlotView(_playerSlotRoot, null, 0, 72f, isSelected: isSelected);
                    continue;
                }

                InventorySlot captured = slot;
                CreateInventorySlotView(_playerSlotRoot, slot.item, slot.count, 72f, () =>
                {
                    if (_activeTruck != null)
                    {
                        // 멀티플레이: 호스트에게 요청 (모든 플레이어의 트럭 창에 반영된다). 도구/무기는 닳은 정도도 같이 넘긴다.
                        LastTruck.Networking.TruckInventorySync.Deposit(_activeTruck.TruckInventory, playerInventory, captured.item, captured.count, captured.CurrentDurability, captured);
                        ShowPopup("트럭 거점", BuildTruckContent);
                    }
                    else if (_activePouch != null)
                    {
                        TransferItem(playerInventory.Inventory, _activePouch.Inventory, captured.item, captured.count, captured.CurrentDurability, captured);
                        ShowPopup("가죽 파우치", BuildPouchContent);
                    }
                }, isSelected, slot.DurabilityRatio);
            }
        }

        /// <summary>from: source에서 먼저 뺄 칸 (화면에서 누른 칸).</summary>
        private static void TransferItem(ItemStackInventory source, ItemStackInventory destination, ItemData item, int count, int durability = 0, InventorySlot from = null)
        {
            if (source == null || destination == null || item == null || count <= 0)
                return;

            // 실제로 들어간 개수만큼만 원래 칸에서 뺀다 (AddItem은 공간이 모자라면 일부만 넣고 false라서, 예전에는 그만큼 복사됐다)
            int moved = LastTruck.Networking.TruckInventorySync.MoveItems(source, destination, item, count, durability, from);
            if (moved <= 0)
                LastTruck.HudToast.Show("자리가 없어서 " + item.itemName + "을(를) 옮기지 못했어요");
            else if (moved < count)
                LastTruck.HudToast.Show("자리가 모자라서 " + item.itemName + " " + moved + "개만 옮겼어요");
        }

        private void BuildFacilityContent()
        {
            if (_activeFacility == null)
                return;

            if (_popupScrollRect != null)
                _popupScrollRect.vertical = false;

            if (_activeFacility.Recipes.Count == 0)
                _activeFacility.LoadRecipesFromCatalog();

            _facilityJobs.TryGetValue(_activeFacility, out FacilityJob job);
            bool processing = job != null;
            if (!processing && _selectedRecipe != null &&
                !new List<RecipeData>(_activeFacility.Recipes).Contains(_selectedRecipe))
                _selectedRecipe = null;

            Vector2 inner = PopupInnerSize();
            var m = new TruckProcessView.ProcessModel();
            m.title = _activeFacility.InteractLabel;
            m.titleIcon = TruckCodexView.FacilityIcon(_activeFacility.FacilityType);
            m.accent = TruckCodexView.CategoryColors[(int)_activeFacility.FacilityType % TruckCodexView.CategoryColors.Length];
            m.listTitle = "가공할 재료를 선택하세요";
            m.listHint = "재료를 고른 뒤 오른쪽의 '가공하기'를 누르세요";
            CharacterAbilityController facilityAbility = _activePlayer != null ? _activePlayer.GetComponent<CharacterAbilityController>() : null;   // 요리사 등 재료 할인

            foreach (RecipeData recipe in _activeFacility.Recipes)
            {
                if (recipe == null || recipe.inputs == null || recipe.inputs.Count == 0 ||
                    recipe.inputs[0] == null || recipe.inputs[0].item == null || recipe.output == null)
                    continue;

                RecipeData captured = recipe;
                m.cards.Add(new TruckProcessView.CardInfo
                {
                    input = recipe.inputs[0].item,
                    output = recipe.output.item,
                    inCount = recipe.inputs[0].count,
                    outCount = recipe.output.count,
                    can = _activePlayer != null && _activePlayer.HasIngredients(recipe, facilityAbility),
                    discounted = facilityAbility != null && facilityAbility.HasCraftingDiscount(recipe),
                    ingredientText = TruckFacilities.CostText(recipe, facilityAbility),
                    selected = !processing && _selectedRecipe == recipe,
                    onClick = () =>
                    {
                        if (processing)
                            return;
                        _selectedRecipe = captured;
                        ShowPopup($"{_activeFacility.InteractLabel} 가공", BuildFacilityContent);
                    },
                });
            }

            RecipeData shown = processing ? job.recipe : _selectedRecipe;
            if (shown != null && shown.inputs != null && shown.inputs.Count > 0 && shown.inputs[0] != null)
            {
                ItemData inItem = shown.inputs[0].item;
                int need = TruckFacilities.CostFor(shown, facilityAbility).Count > 0 ? TruckFacilities.CostFor(shown, facilityAbility)[0].count : shown.inputs[0].count;
                int have = _activePlayer != null && inItem != null ? _activePlayer.GetItemCount(inItem) : 0;
                m.inItem = inItem;
                m.inText = have + "/" + need;
                m.discountBadge = DiscountBadge(shown, facilityAbility);
                m.timeBadge = ProcessingTimeBadge(LastTruck.Networking.LocalPlayerLookup.AbilityController);   // 대장장이 등 가공 시간 단축
            }
            else
            {
                m.inText = "재료 선택";
            }

            if (shown != null && shown.output != null && shown.output.item != null)
            {
                m.outItem = shown.output.item;
                m.outText = "x" + shown.output.count;
            }
            else
            {
                m.outText = "-";
            }

            bool canProcess = shown != null && !processing && _activePlayer != null && _activePlayer.HasIngredients(shown, facilityAbility);
            if (processing)
            {
                m.timerText = Mathf.Max(0f, job.remaining).ToString("0.0") + "초";
                m.progress = job.total > 0.01f ? 1f - Mathf.Clamp01(job.remaining / job.total) : 0f;
                m.statusText = "가공 중...";
            }
            else
            {
                m.timerText = shown != null ? GetFinalProcessingSeconds(shown).ToString("0.#") + "초" : "-";
                m.statusText = shown != null ? "" : "재료를 선택하세요";
            }
            m.buttonLabel = processing ? "가공 중" : "가공하기";
            m.buttonEnabled = canProcess;
            RecipeData startRecipe = shown;
            m.onButton = () => StartFacilityProcessing(startRecipe);

            // 현장 시설도 UI Toolkit 창으로 그린다 (만들 수 없으면 아래 uGUI 그대로)
            if (EnsureToolkitWindow())
            {
                _facilityRefs = null;
                _facilityCountdownText = null;
                _storageView.ShowFacility(m, ClosePopup);
                _storageToolkitActive = true;
                return;
            }

            _facilityRefs = TruckProcessView.Build(_popupBody, inner.y, m, null);
            _facilityCountdownText = processing ? _facilityRefs.timer : null;
        }

        // (이전 코드 방식의 현장 가공 화면 - 새 TruckProcessView로 대체되어 더 이상 호출되지 않는다)
        private void BuildFacilityContentLegacy()
        {
            if (_activeFacility == null)
                return;

            if (_popupScrollRect != null)
                _popupScrollRect.vertical = true;

            if (_activeFacility.Recipes.Count == 0)
                _activeFacility.LoadRecipesFromCatalog();

            _facilityJobs.TryGetValue(_activeFacility, out FacilityJob activeJob);
            bool isProcessing = activeJob != null;

            if (!isProcessing && _selectedRecipe != null &&
                !new List<RecipeData>(_activeFacility.Recipes).Contains(_selectedRecipe))
                _selectedRecipe = null;

            CreateFurnacePanel(_popupBody, activeJob);

            CreateLabel(_popupBody, "가공할 재료를 선택하세요", 16, FontStyle.Bold);
            RectTransform grid = CreateScrollableGrid(_popupBody, "재료 선택", 4, 200f);
            foreach (RecipeData recipe in _activeFacility.Recipes)
            {
                if (recipe == null || recipe.inputs == null || recipe.inputs.Count == 0 ||
                    recipe.inputs[0] == null || recipe.inputs[0].item == null)
                    continue;

                bool canCraft = _activePlayer != null && _activePlayer.HasIngredients(recipe);
                bool isSelected = !isProcessing && _selectedRecipe == recipe;
                RecipeData captured = recipe;
                CreateRecipeSelectIcon(grid, recipe, canCraft, isSelected, () =>
                {
                    if (isProcessing)
                        return;
                    _selectedRecipe = captured;
                    ShowPopup($"{_activeFacility.InteractLabel} 가공", BuildFacilityContent);
                });
            }
        }

private void BuildPouchContent()
        {
            if (_activePouch == null || _activePlayer == null)
                return;

            // 가죽 파우치도 UI Toolkit 창으로 그린다 (만들 수 없으면 아래 uGUI 그대로)
            if (TryShowPouchToolkit())
                return;

            if (_popupScrollRect != null)
                _popupScrollRect.vertical = true;

            if (_withdrawItem != null)
                CreatePouchWithdrawPrompt(_popupBody, _activePouch);

            RectTransform pouchGrid = CreateScrollableGrid(_popupBody, "가죽 파우치", 6, 380f);
            foreach (InventorySlot slot in _activePouch.Slots)
            {
                if (slot == null || slot.IsEmpty)
                    continue;

                InventorySlot captured = slot;
                CreateInventorySlotView(pouchGrid, slot.item, slot.count, 64f, () =>
                {
                    if (captured.item != null && captured.item.maxStack <= 1 && _activePlayer != null)
                    {
                        TransferItem(_activePouch.Inventory, _activePlayer.Inventory, captured.item, captured.count, captured.CurrentDurability, captured);
                        ShowPopup("가죽 파우치", BuildPouchContent);
                        return;
                    }

                    _withdrawItem = captured.item;
                    _withdrawMax = captured.count;
                    _withdrawSlot = captured;
                    ShowPopup("가죽 파우치", BuildPouchContent);
                }, false, slot.DurabilityRatio);
            }
        }

private void CreatePouchWithdrawPrompt(RectTransform parent, PouchInventory pouchInv)
        {
            ItemData item = _withdrawItem;
            int max = pouchInv != null ? pouchInv.GetItemCount(item) : _withdrawMax;
            if (item == null || max <= 0)
            {
                _withdrawItem = null;
                return;
            }

            var container = new GameObject("PouchWithdrawPrompt", typeof(RectTransform), typeof(Image), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            container.transform.SetParent(parent, false);
            container.GetComponent<RectTransform>().sizeDelta = new Vector2(0, 80);
            container.GetComponent<Image>().color = new Color(1f, 1f, 1f, 0.06f);

            HorizontalLayoutGroup h = container.GetComponent<HorizontalLayoutGroup>();
            h.spacing = 12;
            h.padding = new RectOffset(12, 12, 10, 10);
            h.childAlignment = TextAnchor.MiddleLeft;
            h.childControlWidth = false;
            h.childControlHeight = false;

            LayoutElement cle = container.GetComponent<LayoutElement>();
            cle.preferredHeight = 80;
            cle.minHeight = 80;

            var iconGo = new GameObject("Icon", typeof(RectTransform), typeof(Image));
            iconGo.transform.SetParent(container.transform, false);
            iconGo.GetComponent<RectTransform>().sizeDelta = new Vector2(56f, 56f);
            Image iconImg = iconGo.GetComponent<Image>();
            iconImg.preserveAspect = true;
            iconImg.sprite = item.icon;
            iconImg.color = item.icon != null ? Color.white : new Color(0.7f, 0.7f, 0.75f);

            var labelGo = new GameObject("Label", typeof(RectTransform), typeof(Text));
            labelGo.transform.SetParent(container.transform, false);
            labelGo.GetComponent<RectTransform>().sizeDelta = new Vector2(150f, 56f);
            Text labelText = labelGo.GetComponent<Text>();
            labelText.font = uiFont;
            labelText.fontSize = 13;
            labelText.color = Color.white;
            labelText.alignment = TextAnchor.MiddleLeft;
            labelText.text = $"{item.itemName}\n보유 {max}개";

            InputField field = CreateNumberInputField(container.GetComponent<RectTransform>(), Mathf.Clamp(_withdrawMax, 1, max), max);

            CreateSmallActionButton(container.GetComponent<RectTransform>(), "확인", new Color(0.3f, 0.55f, 0.35f), () =>
            {
                if (!int.TryParse(field.text, out int amount))
                    amount = 1;
                amount = Mathf.Clamp(amount, 1, max);
                TransferItem(pouchInv.Inventory, _activePlayer.Inventory, item, amount, from: _withdrawSlot);
                _withdrawItem = null;
                ShowPopup("가죽 파우치", BuildPouchContent);
            });

            CreateSmallActionButton(container.GetComponent<RectTransform>(), "취소", new Color(0.35f, 0.3f, 0.3f), () =>
            {
                _withdrawItem = null;
                ShowPopup("가죽 파우치", BuildPouchContent);
            });
        }



        private void CreateFurnacePanel(RectTransform parent, FacilityJob activeJob)
        {
            var container = new GameObject("FurnacePanel", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            container.transform.SetParent(parent, false);
            container.GetComponent<RectTransform>().sizeDelta = new Vector2(0, 150);
            container.GetComponent<Image>().color = new Color(1f, 1f, 1f, 0.05f);
            LayoutElement cle = container.GetComponent<LayoutElement>();
            cle.preferredHeight = 150;
            cle.minHeight = 150;

            RectTransform containerRt = container.GetComponent<RectTransform>();

            bool isProcessing = activeJob != null;
            RecipeData recipe = isProcessing ? activeJob.recipe : _selectedRecipe;
            ItemData inputItem = null;
            int needCount = 0;
            if (recipe != null && recipe.inputs != null && recipe.inputs.Count > 0 && recipe.inputs[0] != null)
            {
                inputItem = recipe.inputs[0].item;
                needCount = recipe.inputs[0].count;
            }

            ItemData outputItem = recipe != null && recipe.output != null ? recipe.output.item : null;
            int outputCount = recipe != null && recipe.output != null ? recipe.output.count : 0;
            int haveCount = (_activePlayer != null && inputItem != null) ? _activePlayer.GetItemCount(inputItem) : 0;
            bool canProcess = recipe != null && !isProcessing &&
                              _activePlayer != null && _activePlayer.HasIngredients(recipe);

            CreateFurnaceSlot(containerRt, new Vector2(0f, 0.5f), new Vector2(90f, 0f), inputItem,
                inputItem != null ? $"{haveCount}/{needCount}" : "재료 선택");

            CreateFurnaceMiddle(containerRt, recipe, canProcess, isProcessing, activeJob);

            CreateFurnaceSlot(containerRt, new Vector2(1f, 0.5f), new Vector2(-90f, 0f), outputItem,
                outputItem != null ? $"x{outputCount}" : "-");
        }

        private GameObject CreateFurnaceSlot(RectTransform parent, Vector2 anchor, Vector2 anchoredPos, ItemData item, string subText)
        {
            var go = new GameObject("FurnaceSlot", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = anchor;
            rt.anchorMax = anchor;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = new Vector2(96f, 118f);
            go.GetComponent<Image>().color = new Color(0.12f, 0.13f, 0.16f, 0.95f);

            var iconGo = new GameObject("Icon", typeof(RectTransform), typeof(Image));
            iconGo.transform.SetParent(go.transform, false);
            RectTransform iconRt = iconGo.GetComponent<RectTransform>();
            iconRt.anchorMin = new Vector2(0.5f, 1f);
            iconRt.anchorMax = new Vector2(0.5f, 1f);
            iconRt.pivot = new Vector2(0.5f, 1f);
            iconRt.anchoredPosition = new Vector2(0, -10);
            iconRt.sizeDelta = new Vector2(64f, 64f);
            Image iconImg = iconGo.GetComponent<Image>();
            iconImg.preserveAspect = true;
            iconImg.sprite = item != null ? item.icon : null;
            iconImg.color = item != null
                ? (item.icon != null ? Color.white : new Color(0.7f, 0.7f, 0.75f))
                : new Color(0.4f, 0.4f, 0.45f, 0.5f);

            var textGo = new GameObject("Text", typeof(RectTransform), typeof(Text));
            textGo.transform.SetParent(go.transform, false);
            RectTransform textRt = textGo.GetComponent<RectTransform>();
            textRt.anchorMin = new Vector2(0, 0);
            textRt.anchorMax = new Vector2(1, 0);
            textRt.pivot = new Vector2(0.5f, 0f);
            textRt.anchoredPosition = new Vector2(0, 6);
            textRt.sizeDelta = new Vector2(-6, 28);
            Text text = textGo.GetComponent<Text>();
            text.font = uiFont;
            text.fontSize = 12;
            text.alignment = TextAnchor.MiddleCenter;
            text.color = Color.white;
            text.text = subText ?? "";
            return go;
        }

        private void CreateFurnaceMiddle(RectTransform parent, RecipeData recipe, bool canProcess, bool isProcessing, FacilityJob activeJob)
        {
            var go = new GameObject("FurnaceMiddle", typeof(RectTransform));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = Vector2.zero;
            rt.sizeDelta = new Vector2(150f, 118f);

            var arrowGo = new GameObject("Arrow", typeof(RectTransform), typeof(Text));
            arrowGo.transform.SetParent(go.transform, false);
            RectTransform arrowRt = arrowGo.GetComponent<RectTransform>();
            arrowRt.anchorMin = new Vector2(0, 1);
            arrowRt.anchorMax = new Vector2(1, 1);
            arrowRt.pivot = new Vector2(0.5f, 1f);
            arrowRt.anchoredPosition = Vector2.zero;
            arrowRt.sizeDelta = new Vector2(0, 26);
            Text arrowText = arrowGo.GetComponent<Text>();
            arrowText.font = uiFont;
            arrowText.fontSize = 20;
            arrowText.alignment = TextAnchor.MiddleCenter;
            arrowText.color = new Color(0.6f, 0.6f, 0.65f);
            arrowText.text = "→";

            var buttonGo = new GameObject("ProcessButton", typeof(RectTransform), typeof(Image), typeof(Button));
            buttonGo.transform.SetParent(go.transform, false);
            RectTransform buttonRt = buttonGo.GetComponent<RectTransform>();
            buttonRt.anchorMin = new Vector2(0.5f, 0.5f);
            buttonRt.anchorMax = new Vector2(0.5f, 0.5f);
            buttonRt.pivot = new Vector2(0.5f, 0.5f);
            buttonRt.anchoredPosition = new Vector2(0, -8);
            buttonRt.sizeDelta = new Vector2(126f, 44f);
            Image btnImg = buttonGo.GetComponent<Image>();
            btnImg.color = canProcess ? new Color(0.3f, 0.55f, 0.35f) : new Color(0.25f, 0.25f, 0.28f);
            Button btn = buttonGo.GetComponent<Button>();
            btn.targetGraphic = btnImg;
            btn.interactable = canProcess;
            RecipeData captured = recipe;
            btn.onClick.AddListener(() => StartFacilityProcessing(captured));

            CreateText(buttonGo.transform, "Label", isProcessing ? "가공 중" : "가공하기", 14, TextAnchor.MiddleCenter,
                Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            Text label = buttonGo.GetComponentInChildren<Text>();
            label.rectTransform.offsetMin = Vector2.zero;
            label.rectTransform.offsetMax = Vector2.zero;
            label.color = canProcess ? Color.white : new Color(0.6f, 0.6f, 0.6f);
            label.raycastTarget = false;

            var countdownGo = new GameObject("Countdown", typeof(RectTransform), typeof(Text));
            countdownGo.transform.SetParent(go.transform, false);
            RectTransform countdownRt = countdownGo.GetComponent<RectTransform>();
            countdownRt.anchorMin = new Vector2(0, 0);
            countdownRt.anchorMax = new Vector2(1, 0);
            countdownRt.pivot = new Vector2(0.5f, 0f);
            countdownRt.anchoredPosition = new Vector2(0, 4);
            countdownRt.sizeDelta = new Vector2(0, 20);
            Text countdownText = countdownGo.GetComponent<Text>();
            countdownText.font = uiFont;
            countdownText.fontSize = 12;
            countdownText.alignment = TextAnchor.MiddleCenter;
            countdownText.color = new Color(1f, 0.85f, 0.4f);
            countdownText.text = isProcessing && activeJob != null ? $"{Mathf.Max(0f, activeJob.remaining):0.0}초 남음" : "";
            _facilityCountdownText = isProcessing ? countdownText : null;
        }

        private void CreateRecipeSelectIcon(RectTransform parent, RecipeData recipe, bool canCraft, bool isSelected, UnityEngine.Events.UnityAction onClick)
        {
            ItemData input = recipe.inputs != null && recipe.inputs.Count > 0 ? recipe.inputs[0].item : null;
            if (input == null)
                return;

            var go = new GameObject($"Select_{recipe.recipeID}", typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            go.GetComponent<RectTransform>().sizeDelta = new Vector2(64f, 86f);

            Image bg = go.GetComponent<Image>();
            bg.color = canCraft ? new Color(0.95f, 0.85f, 0.35f, 0.85f) : new Color(0.15f, 0.16f, 0.2f, 0.85f);

            Button button = go.GetComponent<Button>();
            button.targetGraphic = bg;
            button.onClick.AddListener(onClick);

            if (isSelected)
            {
                Outline outline = go.AddComponent<Outline>();
                outline.effectColor = new Color(0.4f, 0.85f, 1f, 1f);
                outline.effectDistance = new Vector2(3f, 3f);
            }
            else if (canCraft)
            {
                Outline outline = go.AddComponent<Outline>();
                outline.effectColor = new Color(1f, 0.95f, 0.4f, 1f);
                outline.effectDistance = new Vector2(2f, 2f);
            }

            var iconGo = new GameObject("Icon", typeof(RectTransform), typeof(Image));
            iconGo.transform.SetParent(go.transform, false);
            RectTransform iconRt = iconGo.GetComponent<RectTransform>();
            iconRt.anchorMin = new Vector2(0.5f, 1f);
            iconRt.anchorMax = new Vector2(0.5f, 1f);
            iconRt.pivot = new Vector2(0.5f, 1f);
            iconRt.anchoredPosition = new Vector2(0, -4);
            iconRt.sizeDelta = new Vector2(48f, 48f);
            Image iconImg = iconGo.GetComponent<Image>();
            iconImg.preserveAspect = true;
            iconImg.sprite = input.icon;
            iconImg.color = input.icon != null ? Color.white : new Color(0.7f, 0.7f, 0.75f);
            iconImg.raycastTarget = false;

            var nameGo = new GameObject("Name", typeof(RectTransform), typeof(Text));
            nameGo.transform.SetParent(go.transform, false);
            RectTransform nameRt = nameGo.GetComponent<RectTransform>();
            nameRt.anchorMin = new Vector2(0, 0);
            nameRt.anchorMax = new Vector2(1, 0);
            nameRt.pivot = new Vector2(0.5f, 0f);
            nameRt.anchoredPosition = new Vector2(0, 2);
            nameRt.sizeDelta = new Vector2(-2, 22);
            Text nameText = nameGo.GetComponent<Text>();
            nameText.font = uiFont;
            nameText.fontSize = 10;
            nameText.alignment = TextAnchor.MiddleCenter;
            nameText.color = canCraft ? new Color(0.15f, 0.13f, 0.02f) : Color.white;
            nameText.text = input.itemName;
            nameText.raycastTarget = false;
        }

        private void StartFacilityProcessing(RecipeData recipe)
        {
            ProcessingFacility facility = _activeFacility;
            if (recipe == null || facility == null || _activePlayer == null || _facilityJobs.ContainsKey(facility))
                return;

            if (!_activePlayer.HasIngredients(recipe, _activePlayer.GetComponent<CharacterAbilityController>()))
            {
                Debug.LogWarning("재료가 부족합니다.");
                return;
            }

            PlayerInventory player = _activePlayer;

            if (recipe.processingSeconds <= 0f)
            {
                bool ok = facility.TryProcess(recipe, player);
                if (!ok)
                    Debug.LogWarning("재료가 부족합니다.");
                RefreshPlayerInventoryUI();
                ShowPopup($"{facility.InteractLabel} 가공", BuildFacilityContent);
                return;
            }

            // 대장장이/과학자 가공 시간 감소 (트럭 가공과 같은 규칙)
            float seconds = GetFinalProcessingSeconds(recipe);
            var job = new FacilityJob { recipe = recipe, remaining = seconds, total = seconds };
            _facilityJobs[facility] = job;
            ShowPopup($"{facility.InteractLabel} 가공", BuildFacilityContent);
            StartCoroutine(FacilityProcessRoutine(facility, player, recipe, job));
        }

        private IEnumerator FacilityProcessRoutine(ProcessingFacility facility, PlayerInventory player, RecipeData recipe, FacilityJob job)
        {
            while (job.remaining > 0f)
            {
                yield return null;
                job.remaining -= Time.deltaTime;
                if (_activeFacility == facility && IsOwnPopupOpen && _storageToolkitActive && _storageView != null)
                    _storageView.SetFacilityProgress($"{Mathf.Max(0f, job.remaining):0.0}초", job.total > 0.01f ? 1f - Mathf.Clamp01(job.remaining / job.total) : 0f);
                if (_activeFacility == facility && IsOwnPopupOpen && _facilityCountdownText != null)
                {
                    _facilityCountdownText.text = $"{Mathf.Max(0f, job.remaining):0.0}초";
                    if (_facilityRefs != null && job.total > 0.01f)
                        _facilityRefs.SetProgress(1f - Mathf.Clamp01(job.remaining / job.total));
                }
            }

            bool ok = facility.TryProcess(recipe, player);
            _facilityJobs.Remove(facility);

            if (!ok)
                Debug.LogWarning("재료가 부족합니다.");

            RefreshPlayerInventoryUI();

            if (_activeFacility == facility && IsOwnPopupOpen)
                ShowPopup($"{facility.InteractLabel} 가공", BuildFacilityContent);
        }

        private void BuildTruckContent()
        {
            if (_activeTruck == null)
                return;

            if (_truckAchievementsOpen)
            {
                BuildTruckAchievementsPanel();
                return;
            }

            if (_truckUpgradeOpen)
            {
                BuildTruckUpgradePanel();
                return;
            }

            if (_truckCodexOpen)
            {
                BuildTruckCodex();
                return;
            }

            if (_craftingPanelOpen)
            {
                BuildCraftingPanel();
                return;
            }

            if (_truckProcessingPanelOpen)
            {
                BuildTruckProcessingPanel();
                return;
            }

            // 보관함 탭은 UI Toolkit 창으로 그린다 (만들 수 없으면 아래 uGUI 그대로)
            if (TryShowStorageToolkit(_activeTruck.TruckInventory))
                return;

            if (_popupScrollRect != null)
                _popupScrollRect.vertical = true;

            TruckInventory truckInv = _activeTruck.TruckInventory;
            TruckCraftingManager craft = _activeTruck.CraftingManager;
            if (craft != null && craft.Recipes.Count == 0)
                craft.LoadAssemblyRecipesFromCatalog();

            if (_selectedRecipe != null)
                CreateRecipePreview(_popupBody, _selectedRecipe, truckInv, craft);

            if (_withdrawItem != null)
                CreateWithdrawPrompt(_popupBody, truckInv);

            // 제작/가공/도감 이동은 팝업 오른쪽의 책갈피 탭(UpdateTruckTabs)이 맡는다.
            // 보관함 칸을 크게(10열 × 92×128)
            BuildStorageToolbar(_popupBody, truckInv);

            RectTransform truckGrid = CreateScrollableGrid(_popupBody, "트럭 보관함", 10, 600f, new Vector2(92f, 128f));
            if (truckInv != null)
            {
                foreach (InventorySlot slot in GetStorageSlotsSorted(truckInv))
                {
                    InventorySlot captured = slot;
                    CreateInventorySlotView(truckGrid, slot.item, slot.count, 88f, () =>
                    {
                        // 설비는 트럭에 설치된 것이라 꺼낼 수 없다 (꺼내면 가공 탭이 닫힌다)
                        if (TruckFacilities.IsFacilityItem(captured.item))
                        {
                            ShowPopupToast("설비는 트럭에 설치되어 있어 꺼낼 수 없습니다.");
                            return;
                        }

                        // 도구/무기처럼 겹쳐지지 않는(최대 1개) 아이템은 수량을 묻지 않고 바로 인벤토리로 꺼낸다
                        if (captured.item != null && captured.item.maxStack <= 1)
                        {
                            PlayerInventory receiver = _activePlayer != null ? _activePlayer : playerInventory;
                            if (receiver != null)
                                LastTruck.Networking.TruckInventorySync.Withdraw(truckInv, receiver, captured.item, captured.count, captured.CurrentDurability);
                            ShowPopup("트럭 거점", BuildTruckContent);
                            return;
                        }

                        _withdrawItem = captured.item;
                        _withdrawMax = captured.count;
                        ShowPopup("트럭 거점", BuildTruckContent);
                    }, false, slot.DurabilityRatio);
                }
            }

            // [CHEAT] 개발용 원재료 +10 — 빼려면 이 블록과 CraftingCheats.cs를 지우면 된다
            if (showCheatButtons)
                CraftingCheats.BuildFooter(_popupBody, truckInv, () => ShowPopup("트럭 거점", BuildTruckContent));
            // [/CHEAT]
        }

        // ---------- 보관함 정렬 / 분류 ----------

        /// <summary>선택한 분류만 골라서, 선택한 순서로 정렬한 보관함 칸 목록.</summary>
        private List<InventorySlot> GetStorageSlotsSorted(TruckInventory truckInv)
        {
            var list = new List<InventorySlot>();
            foreach (InventorySlot slot in truckInv.Slots)
            {
                if (slot == null || slot.IsEmpty || slot.item == null)
                    continue;
                // 설비(모닥불 등)는 트럭에 설치된 것이라 보관함에는 보이지 않는다. 가공 탭에서 바로 쓴다.
                if (TruckFacilities.IsFacilityItem(slot.item))
                    continue;
                if (_storageCategory >= 0 && TruckCodexView.CategoryOf(slot.item) != _storageCategory)
                    continue;
                list.Add(slot);
            }

            // 도감(카탈로그)에 등록된 순서를 같은 분류 안의 기본 순서로 쓴다
            var order = new Dictionary<string, int>();
            int n = 0;
            foreach (ItemData it in ItemCatalog.GetOrCreate().Items)
                if (it != null && !order.ContainsKey(it.itemID)) order[it.itemID] = n++;
            System.Func<ItemData, int> orderOf = it => order.TryGetValue(it.itemID, out int v) ? v : int.MaxValue;

            switch (_storageSort)
            {
                case 1:   // 이름순
                    list.Sort((a, b) => string.CompareOrdinal(a.item.itemName, b.item.itemName));
                    break;
                case 2:   // 수량 많은 순
                    list.Sort((a, b) =>
                    {
                        int c = b.count.CompareTo(a.count);
                        return c != 0 ? c : string.CompareOrdinal(a.item.itemName, b.item.itemName);
                    });
                    break;
                default:  // 종류순: 분류 → 도감 순서
                    list.Sort((a, b) =>
                    {
                        int c = TruckCodexView.CategoryOf(a.item).CompareTo(TruckCodexView.CategoryOf(b.item));
                        return c != 0 ? c : orderOf(a.item).CompareTo(orderOf(b.item));
                    });
                    break;
            }
            return list;
        }

        /// <summary>보관함 위쪽: 분류 탭(전체/원재료/…)과 정렬 방식 버튼.</summary>
        private void BuildStorageToolbar(RectTransform parent, TruckInventory truckInv)
        {
            string[] names = TruckCodexView.CategoryNames;
            Color[] colors = TruckCodexView.CategoryColors;

            // 분류별 개수
            int[] counts = new int[names.Length];
            int total = 0;
            if (truckInv != null)
            {
                foreach (InventorySlot slot in truckInv.Slots)
                {
                    if (slot == null || slot.IsEmpty || slot.item == null) continue;
                    if (TruckFacilities.IsFacilityItem(slot.item)) continue;   // 설비는 보관함에 보이지 않는다
                    counts[Mathf.Clamp(TruckCodexView.CategoryOf(slot.item), 0, names.Length - 1)]++;
                    total++;
                }
            }

            // 분류 칩에 쓸 대표 아이템 그림 (글자 대신)
            ItemCatalog catalog = ItemCatalog.GetOrCreate();
            string[] categoryItemIds = TruckCodexView.CategoryIconItems;
            Sprite[] categoryIcons = new Sprite[names.Length];
            bool useIcons = LastTruck.UiIcons.Get("grid") != null;
            for (int i = 0; i < names.Length && i < categoryItemIds.Length; i++)
            {
                ItemData rep = catalog.GetItem(categoryItemIds[i]);
                categoryIcons[i] = rep != null ? rep.icon : null;
                if (categoryIcons[i] == null) useIcons = false;
            }

            if (!useIcons)
            {
                // 그림이 없으면 예전 글자 칩 (분류 줄 + 정렬 줄)
                RectTransform catRow = CreateToolbarRow(parent, "StorageCategories");
                CreateToolbarChip(catRow, "전체 " + total, _storageCategory < 0, new Color(0.85f, 0.85f, 0.88f), 110f,
                    () => { _storageCategory = -1; ShowPopup("트럭 거점", BuildTruckContent); });
                for (int i = 0; i < names.Length; i++)
                {
                    int idx = i;
                    float w = Mathf.Max(96f, names[i].Length * 17f + 56f);
                    CreateToolbarChip(catRow, names[i] + " " + counts[i], _storageCategory == i, colors[i], w,
                        () => { _storageCategory = idx; ShowPopup("트럭 거점", BuildTruckContent); });
                }

                RectTransform sortRow = CreateToolbarRow(parent, "StorageSort");
                CreateToolbarLabel(sortRow, "정렬", 60f);
                for (int i = 0; i < StorageSortLabels.Length; i++)
                {
                    int idx = i;
                    CreateToolbarChip(sortRow, StorageSortLabels[i], _storageSort == i, new Color(0.95f, 0.78f, 0.35f), 120f,
                        () => { _storageSort = idx; ShowPopup("트럭 거점", BuildTruckContent); });
                }
                return;
            }

            // 그림 칩: [전체] [분류 8개: 대표 아이템 + 개수] ........ [정렬 3개: 종류/이름/수량]
            RectTransform row = CreateToolbarRow(parent, "StorageToolbar");
            CreateToolbarIconChip(row, LastTruck.UiIcons.Get("grid"), total.ToString(), _storageCategory < 0, new Color(0.85f, 0.85f, 0.88f), 92f,
                () => { _storageCategory = -1; ShowPopup("트럭 거점", BuildTruckContent); });
            for (int i = 0; i < names.Length; i++)
            {
                int idx = i;
                CreateToolbarIconChip(row, categoryIcons[i], counts[i].ToString(), _storageCategory == i, colors[i], 84f,
                    () => { _storageCategory = idx; ShowPopup("트럭 거점", BuildTruckContent); });
            }

            var spacer = new GameObject("Spacer", typeof(RectTransform), typeof(LayoutElement));
            spacer.transform.SetParent(row, false);
            spacer.GetComponent<LayoutElement>().preferredWidth = 24f;

            string[] sortIcons = { "grid", "sortname", "sortcount" };
            for (int i = 0; i < sortIcons.Length; i++)
            {
                int idx = i;
                CreateToolbarIconChip(row, LastTruck.UiIcons.Get(sortIcons[i]), null, _storageSort == i, new Color(0.95f, 0.78f, 0.35f), 60f,
                    () => { _storageSort = idx; ShowPopup("트럭 거점", BuildTruckContent); });
            }
        }

        /// <summary>그림 + (선택) 숫자만 있는 칩. 글자 없이 분류/정렬을 고른다.</summary>
        private void CreateToolbarIconChip(RectTransform row, Sprite icon, string countText, bool selected, Color accent, float width,
            UnityEngine.Events.UnityAction onClick)
        {
            Color bg = selected ? new Color(accent.r, accent.g, accent.b, 0.95f) : new Color(0.15f, 0.16f, 0.2f, 0.95f);
            Button b = CreateButton(row, "Chip", "", new Vector2(0, 0.5f), new Vector2(0, 0.5f),
                new Vector2(0, 0.5f), Vector2.zero, new Vector2(width, 40f), bg, onClick);
            LastTruck.UiSkinUtil.SkinChip(b.GetComponent<Image>(), selected, accent);

            Text t = b.GetComponentInChildren<Text>();
            bool hasCount = !string.IsNullOrEmpty(countText);
            if (t != null)
            {
                t.text = hasCount ? countText : "";
                t.fontSize = 16;
                t.fontStyle = FontStyle.Bold;
                t.alignment = TextAnchor.MiddleRight;
                t.color = selected ? new Color(0.15f, 0.12f, 0.09f) : new Color(1f, 0.95f, 0.82f);
                t.rectTransform.offsetMin = new Vector2(0f, 0f);
                t.rectTransform.offsetMax = new Vector2(-8f, 0f);
            }

            if (icon != null)
            {
                var go = new GameObject("Icon", typeof(RectTransform), typeof(Image));
                go.transform.SetParent(b.transform, false);
                var rt = (RectTransform)go.transform;
                if (hasCount) { rt.anchorMin = rt.anchorMax = new Vector2(0f, 0.5f); rt.pivot = new Vector2(0f, 0.5f); rt.anchoredPosition = new Vector2(8f, 0f); }
                else { rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f); rt.pivot = new Vector2(0.5f, 0.5f); rt.anchoredPosition = Vector2.zero; }
                rt.sizeDelta = new Vector2(30f, 30f);
                var img = go.GetComponent<Image>();
                img.sprite = icon;
                img.preserveAspect = true;
                img.raycastTarget = false;
            }
        }

        private RectTransform CreateToolbarRow(RectTransform parent, string name)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            HorizontalLayoutGroup h = go.GetComponent<HorizontalLayoutGroup>();
            h.spacing = 6;
            h.padding = new RectOffset(2, 2, 2, 2);
            h.childAlignment = TextAnchor.MiddleLeft;
            h.childControlWidth = false;
            h.childControlHeight = false;
            h.childForceExpandWidth = false;
            h.childForceExpandHeight = false;
            LayoutElement le = go.GetComponent<LayoutElement>();
            le.preferredHeight = 44;
            le.minHeight = 44;
            return go.GetComponent<RectTransform>();
        }

        private void CreateToolbarLabel(RectTransform row, string message, float width)
        {
            Text t = CreateText(row, "Label", message, 16, TextAnchor.MiddleCenter,
                new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(0, 0.5f), Vector2.zero, new Vector2(width, 38f));
            t.fontStyle = FontStyle.Bold;
            t.color = new Color(1f, 0.9f, 0.6f);
        }

        private void CreateToolbarChip(RectTransform row, string label, bool selected, Color accent, float width,
            UnityEngine.Events.UnityAction onClick)
        {
            Color bg = selected ? new Color(accent.r, accent.g, accent.b, 0.95f) : new Color(0.15f, 0.16f, 0.2f, 0.95f);
            Button b = CreateButton(row, "Chip_" + label, label, new Vector2(0, 0.5f), new Vector2(0, 0.5f),
                new Vector2(0, 0.5f), Vector2.zero, new Vector2(width, 38f), bg, onClick);
            bool skinned = LastTruck.UiSkinUtil.SkinChip(b.GetComponent<Image>(), selected, accent);
            Text t = b.GetComponentInChildren<Text>();
            if (t != null)
            {
                t.fontSize = 15;
                t.fontStyle = selected ? FontStyle.Bold : FontStyle.Normal;
                t.color = selected ? new Color(0.15f, 0.12f, 0.09f) : new Color(0.9f, 0.88f, 0.82f);
            }
            if (!selected && !skinned)
            {
                // 선택 안 된 칩은 분류 색을 가는 띠로만 보여준다
                Outline o = b.gameObject.AddComponent<Outline>();
                o.effectColor = new Color(accent.r, accent.g, accent.b, 0.6f);
                o.effectDistance = new Vector2(1.5f, -1.5f);
            }
        }

        private void CreateWithdrawPrompt(RectTransform parent, TruckInventory truckInv)
        {
            ItemData item = _withdrawItem;
            int max = truckInv != null ? truckInv.GetItemCount(item) : _withdrawMax;
            if (item == null || max <= 0)
            {
                _withdrawItem = null;
                return;
            }

            var container = new GameObject("WithdrawPrompt", typeof(RectTransform), typeof(Image), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            container.transform.SetParent(parent, false);
            container.GetComponent<RectTransform>().sizeDelta = new Vector2(0, 80);
            container.GetComponent<Image>().color = new Color(1f, 1f, 1f, 0.06f);

            HorizontalLayoutGroup h = container.GetComponent<HorizontalLayoutGroup>();
            h.spacing = 12;
            h.padding = new RectOffset(12, 12, 10, 10);
            h.childAlignment = TextAnchor.MiddleLeft;
            h.childControlWidth = false;
            h.childControlHeight = false;

            LayoutElement cle = container.GetComponent<LayoutElement>();
            cle.preferredHeight = 80;
            cle.minHeight = 80;

            var iconGo = new GameObject("Icon", typeof(RectTransform), typeof(Image));
            iconGo.transform.SetParent(container.transform, false);
            iconGo.GetComponent<RectTransform>().sizeDelta = new Vector2(56f, 56f);
            Image iconImg = iconGo.GetComponent<Image>();
            iconImg.preserveAspect = true;
            iconImg.sprite = item.icon;
            iconImg.color = item.icon != null ? Color.white : new Color(0.7f, 0.7f, 0.75f);

            var labelGo = new GameObject("Label", typeof(RectTransform), typeof(Text));
            labelGo.transform.SetParent(container.transform, false);
            labelGo.GetComponent<RectTransform>().sizeDelta = new Vector2(150f, 56f);
            Text labelText = labelGo.GetComponent<Text>();
            labelText.font = uiFont;
            labelText.fontSize = 13;
            labelText.color = Color.white;
            labelText.alignment = TextAnchor.MiddleLeft;
            labelText.text = $"{item.itemName}\n보유 {max}개";

            InputField field = CreateNumberInputField(container.GetComponent<RectTransform>(), Mathf.Clamp(_withdrawMax, 1, max), max);

            CreateSmallActionButton(container.GetComponent<RectTransform>(), "확인", new Color(0.3f, 0.55f, 0.35f), () =>
            {
                if (!int.TryParse(field.text, out int amount))
                    amount = 1;
                amount = Mathf.Clamp(amount, 1, max);
                LastTruck.Networking.TruckInventorySync.Withdraw(truckInv, _activePlayer, item, amount);
                _withdrawItem = null;
                ShowPopup("트럭 거점", BuildTruckContent);
            });

            CreateSmallActionButton(container.GetComponent<RectTransform>(), "취소", new Color(0.35f, 0.3f, 0.3f), () =>
            {
                _withdrawItem = null;
                ShowPopup("트럭 거점", BuildTruckContent);
            });
        }

        private InputField CreateNumberInputField(RectTransform parent, int defaultValue, int maxValue)
        {
            var go = new GameObject("QuantityInput", typeof(RectTransform), typeof(Image), typeof(InputField));
            go.transform.SetParent(parent, false);
            go.GetComponent<RectTransform>().sizeDelta = new Vector2(80f, 44f);
            go.GetComponent<Image>().color = new Color(0.18f, 0.19f, 0.23f, 1f);

            var textGo = new GameObject("Text", typeof(RectTransform), typeof(Text));
            textGo.transform.SetParent(go.transform, false);
            RectTransform textRt = textGo.GetComponent<RectTransform>();
            textRt.anchorMin = Vector2.zero;
            textRt.anchorMax = Vector2.one;
            textRt.offsetMin = new Vector2(8, 4);
            textRt.offsetMax = new Vector2(-8, -4);
            Text text = textGo.GetComponent<Text>();
            text.font = uiFont;
            text.fontSize = 16;
            text.color = Color.white;
            text.alignment = TextAnchor.MiddleCenter;
            text.supportRichText = false;

            InputField field = go.GetComponent<InputField>();
            field.textComponent = text;
            field.contentType = InputField.ContentType.IntegerNumber;
            field.characterLimit = Mathf.Max(1, maxValue.ToString().Length);
            field.text = defaultValue.ToString();

            return field;
        }

        private static void CreateFlexibleSpacer(RectTransform parent)
        {
            var go = new GameObject("Spacer", typeof(RectTransform), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            go.GetComponent<LayoutElement>().flexibleWidth = 1;
        }

        private void BuildCraftingPanel()
        {
            // 제작 탭은 UI Toolkit 창으로 그린다 (만들 수 없으면 아래 uGUI 그대로)
            if (TryShowCraftToolkit())
                return;

            if (_popupScrollRect != null)
                _popupScrollRect.vertical = false;

            TruckInventory truckInv = _activeTruck != null ? _activeTruck.TruckInventory : null;
            TruckCraftingManager craft = _activeTruck != null ? _activeTruck.CraftingManager : null;
            if (craft != null && craft.Recipes.Count == 0)
                craft.LoadAssemblyRecipesFromCatalog();

            CharacterAbilityController abilityController = LastTruck.Networking.LocalPlayerLookup.AbilityController;
            Vector2 inner = PopupInnerSize();

            var view = new TruckCraftView(inner.x, inner.y, truckInv, craft, abilityController, _craftCat, _selectedRecipe,
                onBack: null,   // 책갈피 탭으로 이동하므로 뒤로 버튼이 필요 없다
                onCategory: cat =>
                {
                    _craftCat = cat;
                    _selectedRecipe = null;
                    ShowPopup("제작", BuildTruckContent);
                },
                onSelect: recipe =>
                {
                    _selectedRecipe = recipe;
                    ShowPopup("제작", BuildTruckContent);
                },
                onCraft: recipe =>
                {
                    if (craft != null)
                    {
                        LastTruck.Networking.TruckInventorySync.Craft(craft, recipe);
                        AnnounceFacilityBuilt(recipe);
                    }
                    ShowPopup("제작", BuildTruckContent);
                },
                onCodex: item =>
                {
                    _craftingPanelOpen = false;
                    _truckCodexOpen = true;
                    _codexFromCraft = true;
                    _codexSelectedItem = item;
                    ShowPopup("트럭 거점", BuildTruckContent);
                });
            view.Build(_popupBody);
        }

        // (이전 코드 방식의 제작 화면 - 새 TruckCraftView로 대체되어 더 이상 호출되지 않는다)
        private void BuildCraftingPanelLegacy()
        {
            if (_popupScrollRect != null)
                _popupScrollRect.vertical = true;

            TruckInventory truckInv = _activeTruck != null ? _activeTruck.TruckInventory : null;
            TruckCraftingManager craft = _activeTruck != null ? _activeTruck.CraftingManager : null;
            if (craft != null && craft.Recipes.Count == 0)
                craft.LoadAssemblyRecipesFromCatalog();

            CharacterAbilityController abilityController = LastTruck.Networking.LocalPlayerLookup.AbilityController;

            RectTransform tabRow = CreateRow(_popupBody);
            CreateSmallActionButton(tabRow, "← 뒤로", new Color(0.3f, 0.3f, 0.35f), () =>
            {
                
            _truckProcessingPanelOpen = false; _truckUpgradeOpen = false; _truckAchievementsOpen = false;
            _craftingPanelOpen = false;
                _selectedRecipe = null;
                ShowPopup("트럭 거점", BuildTruckContent);
            });
            CreateCategoryTab(tabRow, "도구", CraftingCategory.Tools);
            CreateCategoryTab(tabRow, "무기", CraftingCategory.Weapons);
            CreateCategoryTab(tabRow, "재료", CraftingCategory.Materials);

            if (_selectedRecipe != null)
                CreateRecipePreview(_popupBody, _selectedRecipe, truckInv, craft);

            RectTransform grid = CreateScrollableGrid(_popupBody, "아이템", 5, 300f);
            if (craft != null)
            {
                foreach (RecipeData recipe in craft.Recipes)
                {
                    if (recipe == null || recipe.output == null || recipe.output.item == null)
                        continue;
                    if (!MatchesCraftingCategory(recipe.output.item, _craftingCategory))
                        continue;

                    //bool canCraft = truckInv != null && truckInv.HasIngredients(recipe);
                    bool canCraft = truckInv != null && truckInv.HasIngredients(recipe, abilityController);
                    if (!canCraft) continue;   // 지금 만들 수 있는 것만 보여 준다 (전체 목록은 도감)
                    RecipeData captured = recipe;
                    CreateCraftIconView(grid, recipe, canCraft, () =>
                    {
                        _selectedRecipe = captured;
                        ShowPopup("제작", BuildTruckContent);
                    });
                }
            }
        }

        private void CreateCategoryTab(RectTransform parent, string label, CraftingCategory category)
        {
            bool selected = _craftingCategory == category;
            CreateSmallActionButton(parent, label, selected ? new Color(0.35f, 0.42f, 0.62f) : new Color(0.22f, 0.22f, 0.26f), () =>
            {
                if (_craftingCategory == category)
                    return;
                _craftingCategory = category;
                _selectedRecipe = null;
                ShowPopup("제작", BuildTruckContent);
            });
        }

        // ===== 트럭 가공: 설비마다 여러 칸 (설비를 제작해야 열린다) =====

        private readonly TruckProcessingLocal _localProcessing = new TruckProcessingLocal();
        private int _seenLocalRevision = -1;
        private RecipeData _selectedProcessRecipe;     // (예전 uGUI 화면용) 왼쪽 목록에서 고른 가공 재료 (빈 칸을 누르면 여기에 넣는다)
        private FacilityType _selectedProcessFacility;
        private ItemData _processPickItem;             // 새 가공 화면: 아이템 하나로 만들 수 있는 가공법이 여러 개일 때 고르는 중인 아이템
        private int _procFocus = -1;   // 큰 가공 화면에 보여 주는 칸 번호
        private readonly float[] _procPlacedAt = new float[TruckFacilities.MaxSlots];   // 칸별로 방금 넣은 시각 (재료가 톡 들어가는 연출용)

        private static int FacilitySlotOf(FacilityType type) => TruckFacilities.IndexOf(type);

        private TruckInventory ActiveTruckInventory => _activeTruck != null ? _activeTruck.TruckInventory : null;

        private bool IsFacilityBuilt(FacilityType type) => TruckFacilities.IsBuilt(ActiveTruckInventory, type);

        /// <summary>설치(제작)된 설비 목록. 가공 탭의 시설 탭으로 쓴다.</summary>
        private List<FacilityType> BuiltFacilities()
        {
            var list = new List<FacilityType>();
            foreach (FacilityType f in TruckFacilities.All)
                if (IsFacilityBuilt(f)) list.Add(f);
            return list;
        }

        private static bool NetworkProcessing => LastTruck.Networking.NetworkTruckProcessing.IsActive;

        private int ProcSlotCount(FacilityType f)
        {
            int idx = FacilitySlotOf(f);
            return NetworkProcessing ? LastTruck.Networking.NetworkTruckProcessing.Instance.SlotCount(idx) : _localProcessing.SlotCount(idx);
        }

        private ProcessSlotView ProcSlot(FacilityType f, int i)
        {
            int idx = FacilitySlotOf(f);
            return NetworkProcessing ? LastTruck.Networking.NetworkTruckProcessing.Instance.SlotView(idx, i) : _localProcessing.Slot(idx, i);
        }

        private int ProcRevision => NetworkProcessing ? LastTruck.Networking.NetworkTruckProcessing.Instance.StateRevision : _localProcessing.Revision;

        /// <summary>고유 능력으로 재료가 줄면 배지 문구(능력 이름만), 아니면 null.</summary>
        private static string DiscountBadge(RecipeData recipe, CharacterAbilityController ability)
        {
            int[] saved = TruckFacilities.Savings(recipe, ability);
            if (saved == null || ability == null || ability.CurrentAbility == null) return null;
            return ability.CurrentAbility.AbilityTitle;
        }

        /// <summary>고유 능력(대장장이 등)으로 가공 시간이 줄면 "단축", 아니면 null.</summary>
        private static string ProcessingTimeBadge(CharacterAbilityController ability)
        {
            if (ability == null) return null;
            return ability.GetCalculatedProcessingTime(100f, false) < 99.9f ? "단축" : null;
        }

        // 대장장이 능력 반영 최종 가공 시간
        private float GetFinalProcessingSeconds(RecipeData recipe)
        {
            if (recipe == null) return 0f;

            float baseSeconds = recipe.processingSeconds;
            CharacterAbilityController abilityController = LastTruck.Networking.LocalPlayerLookup.AbilityController;
            if (abilityController != null)
                return abilityController.GetCalculatedProcessingTime(baseSeconds, false);
            return baseSeconds;
        }

        private void BuildTruckProcessingPanel()
        {
            if (_popupScrollRect != null)
                _popupScrollRect.vertical = false;

            TruckInventory truckInv = ActiveTruckInventory;
            ItemCatalog catalog = ItemCatalog.GetOrCreate();
            Vector2 inner = PopupInnerSize();

            List<FacilityType> built = BuiltFacilities();
            if (built.Count == 0)
            {
                // 설비가 하나도 없으면 안내만 (정상적으로는 탭이 잠겨 있어 여기까지 오지 않는다)
                CreateLabel(_popupBody, "설치된 설비가 없습니다. 제작 탭의 '설비'에서 먼저 만드세요.", 18, FontStyle.Bold);
                return;
            }
            if (!built.Contains(_truckProcessingFacility))
                _truckProcessingFacility = built[0];
            if (_selectedProcessFacility != _truckProcessingFacility)
            {
                _selectedProcessFacility = _truckProcessingFacility;
                _selectedProcessRecipe = null;
                _processPickItem = null;
            }

            FacilityType fac = _truckProcessingFacility;
            int slotCount = ProcSlotCount(fac);

            var m = new TruckProcessView.ProcessModel();
            m.title = FacilityDisplayName(fac);
            m.titleIcon = TruckCodexView.FacilityIcon(fac);
            m.accent = TruckCodexView.CategoryColors[(int)fac % TruckCodexView.CategoryColors.Length];
            m.listTitle = "가공할 재료";
            m.listHint = "재료를 고른 뒤, 오른쪽의 빈 칸을 누르면 그 칸에서 가공이 시작됩니다. 칸마다 따로 가공합니다.";

            // 시설 탭: 설치된 설비만 (• 가공 중, ★ 받을 결과물 있음)
            m.tabs = new List<TruckProcessView.TabInfo>();
            foreach (FacilityType f in built)
            {
                FacilityType cap = f;
                int busy = 0, ready = 0;
                for (int i = 0; i < ProcSlotCount(f); i++)
                {
                    ProcessSlotView sv = ProcSlot(f, i);
                    if (sv.IsBusy) busy++;
                    if (sv.ready) ready++;
                }
                m.tabs.Add(new TruckProcessView.TabInfo
                {
                    label = FacilityDisplayName(f) + (ready > 0 ? " ★" : (busy > 0 ? " •" : "")),
                    color = TruckCodexView.CategoryColors[(int)f % TruckCodexView.CategoryColors.Length],
                    selected = f == fac,
                    onClick = () =>
                    {
                        if (_truckProcessingFacility == cap) return;
                        _truckProcessingFacility = cap;
                        _procFocus = -1;
                        _truckProcessMessage = null;
                        ShowPopup("트럭 거점", BuildTruckContent);
                    },
                });
            }

            // 가공 재료 카드 (고른 재료는 강조). 요리사 등 재료 할인은 내 캐릭터 능력 기준
            CharacterAbilityController processAbility = LastTruck.Networking.LocalPlayerLookup.AbilityController;
            m.discountBadge = DiscountBadge(_selectedProcessRecipe, processAbility);
            m.timeBadge = ProcessingTimeBadge(processAbility);   // 대장장이 등 가공 시간 단축
            foreach (RecipeData recipe in catalog.GetRecipesForFacility(fac))
            {
                if (recipe == null || recipe.inputs == null || recipe.inputs.Count == 0 ||
                    recipe.inputs[0] == null || recipe.inputs[0].item == null || recipe.output == null)
                    continue;

                RecipeData captured = recipe;
                m.cards.Add(new TruckProcessView.CardInfo
                {
                    input = recipe.inputs[0].item,
                    output = recipe.output.item,
                    inCount = recipe.inputs[0].count,
                    outCount = recipe.output.count,
                    can = truckInv != null && truckInv.HasIngredients(recipe, processAbility),
                    discounted = processAbility != null && processAbility.HasCraftingDiscount(recipe),
                    ingredientText = TruckFacilities.CostText(recipe, processAbility),
                    selected = _selectedProcessRecipe == recipe,
                    onClick = () =>
                    {
                        _selectedProcessRecipe = _selectedProcessRecipe == captured ? null : captured;   // 다시 누르면 선택 해제
                        _truckProcessMessage = null;
                        ShowPopup("트럭 거점", BuildTruckContent);
                    },
                });
            }

            // ── 새 가공 화면: 왼쪽 = 가진 아이템 (트럭 보관함 + 내 인벤토리), 누르면 바로 가공 칸에 들어간다 ──
            m.facility = fac;
            var byInput = new Dictionary<ItemData, List<RecipeData>>();
            foreach (RecipeData r in catalog.GetRecipesForFacility(fac))
            {
                if (r == null || r.inputs == null || r.inputs.Count == 0 || r.inputs[0] == null || r.inputs[0].item == null || r.output == null) continue;
                ItemData key = r.inputs[0].item;
                if (!byInput.TryGetValue(key, out List<RecipeData> list)) { list = new List<RecipeData>(); byInput[key] = list; }
                list.Add(r);
            }
            var ownedCount = new Dictionary<ItemData, int>();
            var ownedOrder = new List<ItemData>();
            if (truckInv != null)
            {
                AddOwnedItems(truckInv.Slots, ownedCount, ownedOrder);
                PlayerInventory bag = truckInv.Bag;   // 클라이언트는 호스트가 대신 처리하므로 내 인벤토리를 재료로 쓰지 않는다 (null)
                if (bag != null) AddOwnedItems(bag.Slots, ownedCount, ownedOrder);
            }
            m.owned = new List<TruckProcessView.OwnedInfo>();
            var rest = new List<TruckProcessView.OwnedInfo>();
            foreach (ItemData it in ownedOrder)
            {
                if (it == null || TruckFacilities.IsFacilityItem(it)) continue;   // 설비 아이템은 재료가 아니다
                ItemData captured = it;
                bool can = byInput.ContainsKey(it);
                if (!can) continue;   // 이 설비로 가공할 수 있는 아이템만 보여 준다
                var info = new TruckProcessView.OwnedInfo
                {
                    item = it,
                    count = ownedCount[it],
                    canProcess = can,
                    onClick = can ? (System.Action)(() => OnProcessOwnedClicked(captured)) : null,
                };
                (can ? m.owned : rest).Add(info);   // 가공할 수 있는 것을 먼저
            }
            m.owned.AddRange(rest);

            // 가공법이 여러 개인 아이템(예: 고기 → 스테이크 / 든든한 스튜)은 고르는 화면
            if (_processPickItem != null && byInput.TryGetValue(_processPickItem, out List<RecipeData> pickRecipes))
            {
                m.pickTitle = _processPickItem.itemName;
                m.pickCards = new List<TruckProcessView.CardInfo>();
                foreach (RecipeData r in pickRecipes)
                {
                    RecipeData cap = r;
                    m.pickCards.Add(new TruckProcessView.CardInfo
                    {
                        input = r.inputs[0].item,
                        output = r.output.item,
                        inCount = r.inputs[0].count,
                        outCount = r.output.count,
                        can = truckInv != null && truckInv.HasIngredients(r, processAbility),
                        discounted = processAbility != null && processAbility.HasCraftingDiscount(r),
                        ingredientText = TruckFacilities.CostText(r, processAbility),
                        onClick = () => { _processPickItem = null; PlaceAuto(cap); },
                    });
                }
                m.onPickBack = () => { _processPickItem = null; ShowPopup("트럭 거점", BuildTruckContent); };
            }
            else _processPickItem = null;

            // 칸
            m.slotHeader = "가공 칸 " + slotCount + "개 (최대 " + TruckFacilities.MaxSlots + "칸) · 칸당 " + TruckProcessingLocal.MaxPerSlot + "개";
            m.slotHint = _selectedProcessRecipe != null
                ? "선택: " + _selectedProcessRecipe.GetDisplayName() + "  →  칸을 누를 때마다 1개씩 넣습니다 (같은 재료 칸에 쌓임)"
                : "왼쪽에서 아이템을 누르면 칸에 들어가요. 같은 아이템은 한 칸에 겹쳐 쌓여요. 아래 칸을 누르면 그 칸의 가공 모습이 크게 나오고, 거기서 받기/취소를 할 수 있어요.";
            m.slots = new List<TruckProcessView.SlotInfo>();
            for (int i = 0; i < slotCount; i++)
            {
                int slotIndex = i;
                ProcessSlotView sv = ProcSlot(fac, i);
                var info = new TruckProcessView.SlotInfo
                {
                    onClick = () => OnProcessSlotClicked(slotIndex),
                    onFocus = () => OnProcessTileClicked(slotIndex),
                };
                info.queued = sv.queued;
                info.readyCount = sv.readyCount;
                if (!sv.IsEmpty && sv.recipe.output != null && sv.recipe.output.item != null)
                {
                    info.outCount = Mathf.Max(1, sv.recipe.output.count);
                    info.outName = sv.recipe.output.item.itemName;
                }
                if (!sv.IsEmpty && sv.recipe.inputs != null && sv.recipe.inputs.Count > 0 && sv.recipe.inputs[0] != null && sv.recipe.inputs[0].item != null)
                {
                    info.inItem = sv.recipe.inputs[0].item;
                    info.inCount = Mathf.Max(1, sv.recipe.inputs[0].count);
                    info.inName = info.inItem.itemName;
                }
                if (!sv.IsEmpty)
                {
                    FacilityType capFac = fac;
                    info.onCancel = sv.IsBusy ? (System.Action)(() => { _truckProcessMessage = null; CancelProcessSlot(capFac, slotIndex, ProcSlot(capFac, slotIndex)); }) : null;
                    info.onClaim = sv.ready ? (System.Action)(() => { _truckProcessMessage = null; ClaimProcessSlot(capFac, slotIndex, ProcSlot(capFac, slotIndex)); }) : null;
                }
                info.fresh = Time.unscaledTime - _procPlacedAt[Mathf.Clamp(i, 0, _procPlacedAt.Length - 1)] < 0.7f;
                if (sv.ready) m.readyTotal++;
                info.sameSelected = !sv.IsEmpty && _selectedProcessRecipe != null && sv.recipe == _selectedProcessRecipe;
                if (sv.IsEmpty)
                {
                    info.state = 0;
                }
                else if (!sv.IsBusy)
                {
                    info.state = 2;
                    info.output = sv.recipe.output != null ? sv.recipe.output.item : null;
                }
                else
                {
                    info.state = 1;
                    info.input = sv.recipe.inputs != null && sv.recipe.inputs.Count > 0 ? sv.recipe.inputs[0].item : null;
                    info.output = sv.recipe.output != null ? sv.recipe.output.item : null;
                    info.progress = sv.total > 0.01f ? 1f - Mathf.Clamp01(sv.remaining / sv.total) : 0f;
                    info.timerText = FormatClock(sv.remaining);
                }
                m.slots.Add(info);
            }

            // 큰 화면에 보여 줄 칸: 마지막에 넣거나 고른 칸 → 없으면 가공 중/완성된 첫 칸
            int focus = _procFocus;
            if (focus < 0 || focus >= m.slots.Count || m.slots[focus].state == 0)
            {
                focus = -1;
                for (int i = 0; i < m.slots.Count; i++)
                    if (m.slots[i].state != 0) { focus = i; break; }
            }
            _procFocus = focus;
            m.focus = focus;

            // 칸 늘리기
            var up = new TruckProcessView.UpgradeInfo();
            up.maxed = slotCount >= TruckFacilities.MaxSlots;
            if (!up.maxed)
            {
                up.title = "칸 늘리기  (" + slotCount + " → " + (slotCount + 1) + "칸)   설비 제작 재료 × " + slotCount;
                List<RecipeIngredient> cost = TruckFacilities.UpgradeCost(fac, slotCount);
                foreach (RecipeIngredient c in cost)
                    up.costs.Add(new TruckProcessView.CostLine { item = c.item, need = c.count, have = truckInv != null ? truckInv.GetMaterialCount(c.item) : 0 });
                up.canAfford = TruckFacilities.CanAfford(truckInv, cost);
                up.onClick = () => UpgradeFacilitySlots(fac);
            }
            m.upgrade = up;
            m.message = _truckProcessMessage;
            if (m.readyTotal > 0) m.onClaimAll = ClaimAllReadyProcessSlots;

            // 가공 탭은 UI Toolkit 창으로 그린다 (만들 수 없으면 아래 uGUI 그대로)
            if (EnsureToolkitWindow())
            {
                m.listTitle = "인벤토리";   // 새 화면: 레시피 카드가 아니라 내가 가진 아이템 (도감에 가공법이 다 나온다)
                m.listHint = "가공할 아이템을 누를 때마다 1개씩 들어가고, 같은 아이템은 한 칸에 겹쳐 쌓여요 (칸당 " + TruckProcessingLocal.MaxPerSlot + "개). 가공법이 없는 아이템은 눌러도 아무 일도 없어요.";
                _truckRefs = null;
                _storageView.ShowProcess(m, BuildToolkitTabs(truckInv, 2), ClosePopup);
                _storageToolkitActive = true;
                return;
            }
            _truckRefs = TruckProcessView.Build(_popupBody, inner.y, m, null);   // 책갈피 탭으로 이동하므로 뒤로 버튼 없음
        }

        /// <summary>
        /// 칸을 눌렀을 때:
        ///  - 빈 칸 → 고른 재료 1개로 가공 시작
        ///  - 같은 재료를 고른 채 가공 중인 칸 → 1개 더 넣기 (앞의 것이 끝나면 이어서 가공)
        ///  - 완성품이 있는 칸 → 결과물 받기
        ///  - 그 밖의 가공 중인 칸(재료 선택 없음/다른 재료) → 남은 재료 돌려받기
        /// (예전에는 가공 중인 칸을 다시 누르면 바로 재료가 빠져서 2개 이상 넣을 수 없었다)
        /// </summary>
        private void OnProcessSlotClicked(int slotIndex)
        {
            FacilityType fac = _truckProcessingFacility;
            ProcessSlotView sv = ProcSlot(fac, slotIndex);
            _truckProcessMessage = null;

            if (sv.IsEmpty)
            {
                if (_selectedProcessRecipe == null)
                {
                    _truckProcessMessage = "왼쪽에서 가공할 아이템을 누르면 빈 칸에 들어가요.";
                    ShowPopup("트럭 거점", BuildTruckContent);
                    return;
                }
                PlaceProcessing(fac, slotIndex, _selectedProcessRecipe);
            }
            else if (sv.IsBusy && _selectedProcessRecipe != null && sv.recipe == _selectedProcessRecipe)
            {
                PlaceProcessing(fac, slotIndex, _selectedProcessRecipe);
            }
            else if (sv.ready)
            {
                ClaimProcessSlot(fac, slotIndex, sv);
            }
            else
            {
                CancelProcessSlot(fac, slotIndex, sv);
            }
        }

        /// <summary>
        /// 큰 가공 화면 아래 칸 선택 줄에서 칸을 눌렀을 때.
        ///  - 빈 칸 + 고른 재료 → 넣는다 / 같은 재료를 가공 중인 칸 + 고른 재료 → 1개 더 넣는다
        ///  - 그 밖에는 그 칸을 큰 화면에 보여 준다 (취소/받기는 큰 화면의 버튼으로)
        /// </summary>
        private void OnProcessTileClicked(int slotIndex)
        {
            FacilityType fac = _truckProcessingFacility;
            ProcessSlotView sv = ProcSlot(fac, slotIndex);
            _truckProcessMessage = null;
            _procFocus = slotIndex;
            if (_selectedProcessRecipe != null && (sv.IsEmpty || (sv.IsBusy && sv.recipe == _selectedProcessRecipe)))
            {
                PlaceProcessing(fac, slotIndex, _selectedProcessRecipe);
                return;
            }
            ShowPopup("트럭 거점", BuildTruckContent);
        }

        // ── 새 가공 화면: 가진 아이템을 눌러 바로 넣기 ──

        private static void AddOwnedItems(IReadOnlyList<InventorySlot> slots, Dictionary<ItemData, int> counts, List<ItemData> order)
        {
            if (slots == null) return;
            foreach (InventorySlot s in slots)
            {
                if (s == null || s.IsEmpty || s.item == null) continue;
                if (!counts.ContainsKey(s.item)) { counts[s.item] = 0; order.Add(s.item); }
                counts[s.item] += s.count;
            }
        }

        /// <summary>
        /// 왼쪽 "가진 아이템"을 눌렀을 때.
        ///  - 이 설비에 가공법이 없으면 아무 일도 없다 (이 함수는 불리지도 않는다).
        ///  - 가공법이 하나면 바로 빈 칸에 넣는다.
        ///  - 가공법이 여럿이면(고기 → 스테이크 / 든든한 스튜) 어느 것으로 할지 고른다.
        /// </summary>
        private void OnProcessOwnedClicked(ItemData item)
        {
            if (item == null) return;
            FacilityType fac = _truckProcessingFacility;
            ItemCatalog catalog = ItemCatalog.GetOrCreate();
            TruckInventory truckInv = ActiveTruckInventory;
            CharacterAbilityController ability = LastTruck.Networking.LocalPlayerLookup.AbilityController;

            var recipes = new List<RecipeData>();
            foreach (RecipeData r in catalog.GetRecipesForFacility(fac))
                if (r != null && r.inputs != null && r.inputs.Count > 0 && r.inputs[0] != null && r.inputs[0].item == item && r.output != null)
                    recipes.Add(r);
            if (recipes.Count == 0) return;   // 가공해도 아무것도 안 나오는 아이템: 아무 일도 없다 (메시지도 그대로)
            _truckProcessMessage = null;

            var affordable = new List<RecipeData>();
            foreach (RecipeData r in recipes)
                if (truckInv != null && truckInv.HasIngredients(r, ability)) affordable.Add(r);

            if (affordable.Count == 0)
            {
                _truckProcessMessage = "재료가 모자라요: " + TruckFacilities.CostText(recipes[0], ability);
                ShowPopup("트럭 거점", BuildTruckContent);
                return;
            }
            if (affordable.Count == 1)
            {
                PlaceAuto(affordable[0]);
                return;
            }
            _processPickItem = item;   // 가공법을 고른다
            ShowPopup("트럭 거점", BuildTruckContent);
        }

        /// <summary>
        /// 누를 때마다 재료 1개를 넣는다. 같은 재료를 가공 중인 칸에 겹쳐 쌓고, 없거나 그 칸이 가득 찼을 때만 빈 칸을 쓴다.
        /// 재료가 모자라거나 칸이 가득 찼으면 이유를 알려 준다.
        /// </summary>
        private void PlaceAuto(RecipeData recipe)
        {
            if (recipe == null) return;
            FacilityType fac = _truckProcessingFacility;
            int count = ProcSlotCount(fac);
            int perSlot = TruckProcessingLocal.MaxPerSlot;

            // 몇 번 만들 수 있는가 (재료 할인 반영)
            TruckInventory truckInv = ActiveTruckInventory;
            CharacterAbilityController ability = LastTruck.Networking.LocalPlayerLookup.AbilityController;
            int canMake = int.MaxValue;
            foreach (RecipeIngredient c in TruckFacilities.CostFor(recipe, ability))
                canMake = Mathf.Min(canMake, truckInv != null && c.count > 0 ? truckInv.GetMaterialCount(c.item) / c.count : 0);
            if (canMake == int.MaxValue) canMake = 0;

            // 넣을 자리: 같은 재료 칸 먼저, 그다음 빈 칸
            var plan = new List<KeyValuePair<int, int>>();
            int left = canMake;
            for (int pass = 0; pass < 2 && left > 0; pass++)
                for (int i = 0; i < count && left > 0; i++)
                {
                    ProcessSlotView sv = ProcSlot(fac, i);
                    int room = pass == 0
                        ? (!sv.IsEmpty && sv.recipe == recipe ? perSlot - (sv.queued + sv.readyCount) : 0)
                        : (sv.IsEmpty ? perSlot : 0);
                    int put = Mathf.Min(room, left);
                    if (put <= 0) continue;
                    plan.Add(new KeyValuePair<int, int>(i, put));
                    left -= put;
                }

            if (plan.Count == 0)
            {
                _truckProcessMessage = canMake <= 0
                    ? "재료가 모자라요: " + TruckFacilities.CostText(recipe, ability)
                    : "칸이 가득 찼어요 (칸당 " + perSlot + "개). 다 된 칸을 받거나 칸을 늘려 보세요.";
                ShowPopup("트럭 거점", BuildTruckContent);
                return;
            }

            // 누를 때마다 1개씩 넣는다 (한 번에 다 넣는 방식은 피드백으로 되돌렸다).
            // 넣을 칸: 같은 재료를 가공 중인 칸에 겹쳐 쌓는다 (plan의 앞쪽), 없으면 빈 칸.
            PlaceProcessing(fac, plan[0].Key, recipe);
        }

        /// <summary>완성된 칸을 한꺼번에 받는다.</summary>
        private void ClaimAllReadyProcessSlots()
        {
            FacilityType fac = _truckProcessingFacility;
            int count = ProcSlotCount(fac);
            for (int i = 0; i < count; i++)
            {
                ProcessSlotView sv = ProcSlot(fac, i);
                if (sv.ready) ClaimProcessSlot(fac, i, sv);
            }
        }

        private void PlaceProcessing(FacilityType fac, int slotIndex, RecipeData recipe)
        {
            TruckStation truck = _activeTruck;
            if (recipe == null || truck == null)
                return;
            _procPlacedAt[Mathf.Clamp(slotIndex, 0, _procPlacedAt.Length - 1)] = Time.unscaledTime;   // 재료가 톡 들어가는 연출 기준 시각
            _procFocus = slotIndex;   // 방금 넣은 칸을 큰 화면에 보여 준다

            // 멀티플레이: 호스트가 재료를 확인하고 뺀 뒤 모두에게 같은 칸 상태를 보여 준다.
            if (NetworkProcessing)
            {
                LastTruck.Networking.NetworkTruckProcessing.Instance.RequestPlace(recipe, FacilitySlotOf(fac), slotIndex, (ok, message) =>
                {
                    _truckProcessMessage = ok ? null : message;
                    if (_activeTruck == truck && IsOwnPopupOpen && _truckProcessingPanelOpen)
                        ShowPopup("트럭 거점", BuildTruckContent);
                });
                return;
            }

            TruckInventory truckInv = truck.TruckInventory;
            CharacterAbilityController ability = LastTruck.Networking.LocalPlayerLookup.AbilityController;   // 요리사 등 재료 할인
            if (truckInv == null || !truckInv.HasIngredients(recipe, ability))
            {
                _truckProcessMessage = "재료가 부족합니다.";
                ShowPopup("트럭 거점", BuildTruckContent);
                return;
            }

            ProcessSlotView current = _localProcessing.Slot(FacilitySlotOf(fac), slotIndex);
            if (!current.IsEmpty && (current.recipe != recipe || current.queued + current.readyCount >= TruckProcessingLocal.MaxPerSlot))
            {
                _truckProcessMessage = current.recipe != recipe ? "다른 재료를 가공 중인 칸입니다." : "이 칸은 가득 찼어요 (칸당 " + TruckProcessingLocal.MaxPerSlot + "개).";
                ShowPopup("트럭 거점", BuildTruckContent);
                return;
            }

            // 싱글/호스트: 바로 재료를 빼고 시작한다 (같은 재료 칸이면 대기 개수 +1).
            int[] saved = TruckFacilities.Savings(recipe, ability);   // 할인으로 덜 낸 재료 (취소 시 낸 만큼만 환불)
            LastTruck.Networking.TruckInventorySync.ConsumeIngredients(truckInv, recipe, ok =>
            {
                if (ok)
                {
                    if (!_localProcessing.Place(FacilitySlotOf(fac), slotIndex, recipe, GetFinalProcessingSeconds(recipe), saved))
                        TruckFacilities.Refund(truckInv, recipe, saved);
                }
                else
                {
                    _truckProcessMessage = "재료가 부족합니다.";
                }
                if (_activeTruck == truck && IsOwnPopupOpen && _truckProcessingPanelOpen)
                    ShowPopup("트럭 거점", BuildTruckContent);
            });
        }

        private void CancelProcessSlot(FacilityType fac, int slotIndex, ProcessSlotView sv)
        {
            if (NetworkProcessing)
            {
                LastTruck.Networking.NetworkTruckProcessing.Instance.RequestCancel(FacilitySlotOf(fac), slotIndex);
                return;
            }

            // 할인으로 넣은 것은 낸 만큼만 돌려준다 (취소로 재료가 늘어나지 않게)
            if (_localProcessing.Cancel(FacilitySlotOf(fac), slotIndex, out RecipeData recipe, out int count, out int discounted, out int[] saved))
                for (int i = 0; i < count; i++)
                    TruckFacilities.Refund(ActiveTruckInventory, recipe, i < discounted ? saved : null);
            ShowPopup("트럭 거점", BuildTruckContent);
        }

        private void ClaimProcessSlot(FacilityType fac, int slotIndex, ProcessSlotView sv)
        {
            PlayerInventory player = _activePlayer != null ? _activePlayer : playerInventory;
            RecipeIngredient output = sv.recipe != null ? sv.recipe.output : null;
            if (player == null || output == null || output.item == null)
                return;

            bool toTruck = !LastTruck.Networking.TruckInventorySync.GoesToCrafterBag(output.item);   // 재료는 트럭 보관함으로 바로 (가방 자리 필요 없음)
            if (NetworkProcessing)
            {
                // 하나라도 들어갈 자리가 있으면 받는다 (못 들어간 나머지는 호스트가 칸으로 돌려놓는다)
                if (!toTruck && !LastTruck.Networking.NetworkGathering.HasRoomFor(player.Inventory, output.item, output.count))
                {
                    _truckProcessMessage = "인벤토리가 가득 찼습니다. 아래 내 인벤토리 칸을 눌러 트럭에 넣어 자리를 만드세요.";
                    ShowPopup("트럭 거점", BuildTruckContent);
                    return;
                }
                LastTruck.Networking.NetworkTruckProcessing.Instance.RequestClaim(FacilitySlotOf(fac), slotIndex);
                return;
            }

            if (!_localProcessing.Claim(FacilitySlotOf(fac), slotIndex, out RecipeData _, out int count))
                return;

            if (toTruck && ActiveTruckInventory != null)
            {
                ActiveTruckInventory.AddItem(output.item, count * Mathf.Max(1, output.count));
                LastTruck.HudToast.Show(output.item.itemName + " ×" + count * Mathf.Max(1, output.count) + "  → 트럭 보관함");
                ShowPopup("트럭 거점", BuildTruckContent);
                return;
            }

            // 들어가는 만큼만 받고, 남은 완성품은 칸에 되돌려 둔다
            int given = 0;
            while (given < count && player.AddItem(output.item, output.count))
                given++;
            if (given < count)
            {
                _localProcessing.ReturnReady(FacilitySlotOf(fac), slotIndex, sv.recipe, count - given);
                _truckProcessMessage = "인벤토리가 가득 찼습니다. 아래 내 인벤토리 칸을 눌러 트럭에 넣어 자리를 만드세요.";
            }
            ShowPopup("트럭 거점", BuildTruckContent);
        }

        /// <summary>설비 칸 1개 늘리기 (설비 제작 재료 × 현재 칸 수).</summary>
        private void UpgradeFacilitySlots(FacilityType fac)
        {
            TruckStation truck = _activeTruck;
            if (truck == null)
                return;

            if (NetworkProcessing)
            {
                LastTruck.Networking.NetworkTruckProcessing.Instance.RequestUpgrade(FacilitySlotOf(fac), (ok, message) =>
                {
                    _truckProcessMessage = ok ? null : message;
                    if (_activeTruck == truck && IsOwnPopupOpen && _truckProcessingPanelOpen)
                        ShowPopup("트럭 거점", BuildTruckContent);
                });
                return;
            }

            int current = _localProcessing.SlotCount(FacilitySlotOf(fac));
            if (current >= TruckFacilities.MaxSlots)
                return;

            if (!TruckFacilities.Pay(truck.TruckInventory, TruckFacilities.UpgradeCost(fac, current)))
            {
                _truckProcessMessage = "재료가 부족합니다.";
                ShowPopup("트럭 거점", BuildTruckContent);
                return;
            }

            _localProcessing.AddSlot(FacilitySlotOf(fac));
            _truckProcessMessage = null;
            ShowPopup("트럭 거점", BuildTruckContent);
        }

        /// <summary>
        /// 가공 시간 진행(싱글) + 상태가 바뀌면 열린 가공 화면을 다시 그리고, 남은 시간 표시는 매 프레임 갱신한다.
        /// (Update에서 부른다)
        /// </summary>
        private void UpdateTruckProcessing()
        {
            if (!NetworkProcessing)
                _localProcessing.Tick(Time.deltaTime);

            if (!_truckProcessingPanelOpen || !IsOwnPopupOpen)
                return;

            int rev = ProcRevision;
            if (rev != _seenLocalRevision)
            {
                _seenLocalRevision = rev;
                _truckViewDirty = true;
                return;
            }

            // 가공 중인 칸의 타이머/막대
            if (_storageToolkitActive && _storageView != null && _storageView.Mode == "process")
            {
                FacilityType tf = _truckProcessingFacility;
                for (int i = 0; i < ProcSlotCount(tf); i++)
                {
                    ProcessSlotView sv = ProcSlot(tf, i);
                    if (!sv.IsBusy) continue;
                    _storageView.SetProcessSlot(i, FormatClock(sv.remaining), sv.total > 0.01f ? 1f - Mathf.Clamp01(sv.remaining / sv.total) : 0f);
                }
                return;
            }
            if (_truckRefs != null && _truckRefs.slots.Count > 0)
            {
                FacilityType fac = _truckProcessingFacility;
                int count = Mathf.Min(ProcSlotCount(fac), _truckRefs.slots.Count);
                for (int i = 0; i < count; i++)
                {
                    ProcessSlotView sv = ProcSlot(fac, i);
                    if (!sv.IsBusy) continue;
                    _truckRefs.SetSlot(i, FormatClock(sv.remaining), sv.total > 0.01f ? 1f - Mathf.Clamp01(sv.remaining / sv.total) : 0f);
                }
            }
        }

        private static string FormatClock(float seconds)
        {
            int total = Mathf.CeilToInt(Mathf.Max(0f, seconds));
            return $"{total / 60}:{total % 60:00}";
        }



        private static bool MatchesCraftingCategory(ItemData item, CraftingCategory category)
        {
            switch (category)
            {
                case CraftingCategory.Tools:
                    return item.itemType == ItemType.Tool;
                case CraftingCategory.Weapons:
                    return item.itemType == ItemType.Finished;
                case CraftingCategory.Materials:
                    return item.itemType == ItemType.Raw || item.itemType == ItemType.Intermediate;
                default:
                    return true;
            }
        }

        private void CreateRecipePreview(RectTransform parent, RecipeData recipe, TruckInventory truckInv, TruckCraftingManager craft)
        {
            var container = new GameObject("RecipePreview", typeof(RectTransform), typeof(Image), typeof(VerticalLayoutGroup), typeof(LayoutElement));
            container.transform.SetParent(parent, false);
            container.GetComponent<RectTransform>().sizeDelta = new Vector2(0, 190);
            container.GetComponent<Image>().color = new Color(1f, 1f, 1f, 0.05f);

            VerticalLayoutGroup vlg = container.GetComponent<VerticalLayoutGroup>();
            vlg.spacing = 6;
            vlg.padding = new RectOffset(10, 10, 8, 8);
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            LayoutElement cle = container.GetComponent<LayoutElement>();
            cle.preferredHeight = 190;
            cle.minHeight = 190;

            CreateLabel(container.GetComponent<RectTransform>(), recipe.GetDisplayName(), 16, FontStyle.Bold);

            // 대장장이 능력 컨트롤러 및 무기 여부 판별
            CharacterAbilityController abilityController = LastTruck.Networking.LocalPlayerLookup.AbilityController;
            bool isWeapon = recipe.output != null && recipe.output.item != null &&
                           (recipe.output.item.itemType == ItemType.Weapon || recipe.output.item.isWeapon);

            bool canCraft = truckInv != null && truckInv.HasIngredients(recipe, abilityController);

            RectTransform ingredientRow = CreateRow(container.GetComponent<RectTransform>());
            foreach (RecipeIngredient ingredient in recipe.inputs)
            {
                if (ingredient == null || ingredient.item == null || ingredient.count <= 0)
                    continue;

                int have = truckInv != null ? truckInv.GetMaterialCount(ingredient.item) : 0;

                // UI 표시 수량 -> 할인 적용 수량
                int originalNeed = ingredient.count;
                int requiredNeed = originalNeed;

                if (abilityController != null)
                {
                    requiredNeed = abilityController.GetCalculatedCraftingCost(originalNeed, recipe.output != null ? recipe.output.item : null);
                }

                CreateIngredientPreviewSlot(ingredientRow, ingredient.item, have, requiredNeed, originalNeed);
            }

            CreateCraftConfirmButton(container.GetComponent<RectTransform>(), canCraft, () =>
            {
                if (craft != null)
                {
                    LastTruck.Networking.TruckInventorySync.Craft(craft, recipe);
                    AnnounceFacilityBuilt(recipe);
                }
                ShowPopup(_craftingPanelOpen ? "제작" : "트럭 거점", BuildTruckContent);
            });
        }

        /// <summary>설비(모닥불 등)를 만들면 보관함 대신 트럭에 바로 설치된다는 안내를 띄운다.</summary>
        private static void AnnounceFacilityBuilt(RecipeData recipe)
        {
            ItemData output = recipe != null && recipe.output != null ? recipe.output.item : null;
            if (output != null && TruckFacilities.IsFacilityItem(output))
                LastTruck.HudToast.Show(output.itemName + " 설치! 가공 탭에서 바로 쓸 수 있어요");
        }

        private void CreateIngredientPreviewSlot(RectTransform parent, ItemData item, int have, int need, int originalNeed = -1)
        {
            if (originalNeed <= 0) originalNeed = need;
            bool enough = have >= need;

            var go = new GameObject($"Ingredient_{item.itemID}", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            go.GetComponent<RectTransform>().sizeDelta = new Vector2(60f, 78f);
            go.GetComponent<Image>().color = new Color(0.15f, 0.16f, 0.2f, 0.9f);

            LayoutElement le = go.GetComponent<LayoutElement>();
            le.preferredWidth = 60;
            le.preferredHeight = 78;
            le.minWidth = 60;
            le.minHeight = 78;

            var iconGo = new GameObject("Icon", typeof(RectTransform), typeof(Image));
            iconGo.transform.SetParent(go.transform, false);
            RectTransform iconRt = iconGo.GetComponent<RectTransform>();
            iconRt.anchorMin = new Vector2(0.5f, 1f);
            iconRt.anchorMax = new Vector2(0.5f, 1f);
            iconRt.pivot = new Vector2(0.5f, 1f);
            iconRt.anchoredPosition = new Vector2(0, -4);
            iconRt.sizeDelta = new Vector2(44f, 44f);
            Image iconImg = iconGo.GetComponent<Image>();
            iconImg.preserveAspect = true;
            iconImg.sprite = item.icon;
            iconImg.color = item.icon != null ? Color.white : new Color(0.7f, 0.7f, 0.75f);

            var textGo = new GameObject("Count", typeof(RectTransform), typeof(Text));
            textGo.transform.SetParent(go.transform, false);
            RectTransform textRt = textGo.GetComponent<RectTransform>();
            textRt.anchorMin = new Vector2(0, 0);
            textRt.anchorMax = new Vector2(1, 0);
            textRt.pivot = new Vector2(0.5f, 0f);
            textRt.anchoredPosition = new Vector2(0, 2);
            textRt.sizeDelta = new Vector2(-4, 26);
            Text text = textGo.GetComponent<Text>();
            text.font = uiFont;
            text.fontSize = 11;
            text.alignment = TextAnchor.MiddleCenter;
            text.supportRichText = true;

            // 대장장이 할인(무기 제작) 적용 수치 취소선
            if (need < originalNeed)
            {
                string originalColorHex = "#888888";
                string discountColorHex = "#FFD700";

                text.color = enough ? new Color(0.55f, 0.95f, 0.55f) : new Color(0.95f, 0.4f, 0.4f);
                text.text = $"{have}/<color={originalColorHex}>{originalNeed}</color><color={discountColorHex}>→{need}</color>";
            }
            else
            {
                text.color = enough ? new Color(0.55f, 0.95f, 0.55f) : new Color(0.95f, 0.4f, 0.4f);
                text.text = $"{have}/{need}";
            }
        }

        private void CreateCraftConfirmButton(RectTransform parent, bool interactable, UnityEngine.Events.UnityAction onClick)
        {
            var go = new GameObject("CraftButton", typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            go.GetComponent<RectTransform>().sizeDelta = new Vector2(0, 44f);

            Image img = go.GetComponent<Image>();
            img.color = interactable ? new Color(0.3f, 0.55f, 0.35f) : new Color(0.25f, 0.25f, 0.28f);

            Button btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            btn.interactable = interactable;
            btn.onClick.AddListener(onClick);

            LayoutElement le = go.GetComponent<LayoutElement>();
            le.preferredHeight = 44;
            le.minHeight = 40;

            CreateText(go.transform, "Label", "제작", 15, TextAnchor.MiddleCenter,
                Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f),
                Vector2.zero, Vector2.zero);
            Text t = go.GetComponentInChildren<Text>();
            t.rectTransform.offsetMin = Vector2.zero;
            t.rectTransform.offsetMax = Vector2.zero;
            t.color = interactable ? Color.white : new Color(0.6f, 0.6f, 0.6f);
            t.raycastTarget = false;
        }

        private void BuildTruckCodex()
        {
            // 도감 탭은 UI Toolkit 창으로 그린다 (만들 수 없으면 아래 uGUI 그대로)
            if (TryShowCodexToolkit())
                return;

            // 도감은 안쪽에 자체 스크롤(분류 목록 / 제작 링크 그래프)을 가지므로 바깥 스크롤은 끈다.
            if (_popupScrollRect != null)
                _popupScrollRect.vertical = false;

            Vector2 inner = PopupInnerSize();
            _codexView = new TruckCodexView(inner.x, inner.y,
                onBack: () =>
                {
                    _truckCodexOpen = false;
                    _codexSelectedItem = null;
                    if (_codexFromCraft)
                    {
                        _codexFromCraft = false;
                        _craftingPanelOpen = true;
                        ShowPopup("제작", BuildTruckContent);
                    }
                    else
                    {
                        ShowPopup("트럭 거점", BuildTruckContent);
                    }
                },
                onSelected: item => _codexSelectedItem = item);
            _codexView.Build(_popupBody, _codexSelectedItem);
        }

        private void BuildCodexItemList()
        {
            RectTransform backRow = CreateRow(_popupBody);
            CreateSmallActionButton(backRow, "← 뒤로", new Color(0.3f, 0.3f, 0.35f), () =>
            {
                _truckCodexOpen = false;
                ShowPopup("트럭 거점", BuildTruckContent);
            });

            CreateLabel(_popupBody, "제작 도감 - 아이템을 선택하세요", 18, FontStyle.Bold);

            ItemCatalog catalog = ItemCatalog.GetOrCreate();
            foreach (ItemData item in catalog.Items)
            {
                if (item == null || FindRecipesProducing(item).Count == 0)
                    continue;

                ItemData captured = item;
                CreateCodexListEntry(_popupBody, item, () =>
                {
                    _codexSelectedItem = captured;
                    ShowPopup("트럭 거점", BuildTruckContent);
                });
            }
        }

        private void BuildCodexItemDetail(ItemData item)
        {
            RectTransform backRow = CreateRow(_popupBody);
            CreateSmallActionButton(backRow, "← 목록", new Color(0.3f, 0.3f, 0.35f), () =>
            {
                _codexSelectedItem = null;
                ShowPopup("트럭 거점", BuildTruckContent);
            });

            CreateLabel(_popupBody, $"{item.itemName} - 제작 링크", 18, FontStyle.Bold);

            List<RecipeData> producingRecipes = FindRecipesProducing(item);
            if (producingRecipes.Count == 0)
                CreateLabel(_popupBody, "원재료입니다 (별도의 제작 과정이 없습니다).", 13, FontStyle.Italic);

            for (int i = 0; i < producingRecipes.Count; i++)
            {
                RecipeData recipe = producingRecipes[i];
                if (recipe == null || recipe.inputs == null)
                    continue;

                string header = recipe.requiredFacility == FacilityType.None
                    ? "트럭 조립"
                    : $"{GetFacilityName(recipe.requiredFacility)} 가공";
                if (producingRecipes.Count > 1)
                    header += $" (방법 {i + 1}/{producingRecipes.Count})";
                CreateLabel(_popupBody, header, 14, FontStyle.Bold);

                foreach (RecipeIngredient ingredient in recipe.inputs)
                {
                    if (ingredient == null || ingredient.item == null)
                        continue;

                    List<ChainStep> chain = BuildBackwardChain(ingredient.item);
                    CreateChainLaneRow(_popupBody, chain, recipe, item);
                }
            }

            CreateUsedInSection(_popupBody, item);
        }

        private void CreateUsedInSection(RectTransform parent, ItemData item)
        {
            List<RecipeData> usingRecipes = FindRecipesUsing(item);
            if (usingRecipes.Count == 0)
            {
                CreateLabel(parent, "이 아이템으로 더 만들 수 있는 것이 없습니다 (최종 완제품).", 13, FontStyle.Italic);
                return;
            }

            CreateLabel(parent, "이 아이템의 활용처", 16, FontStyle.Bold);
            foreach (RecipeData r in usingRecipes)
            {
                if (r == null || r.output == null || r.output.item == null)
                    continue;

                RectTransform row = CreateHorizontalScrollRow(parent, 90f);
                CreateChainItemNode(row, item, false, () => NavigateToCodexItem(item));

                int altCount = FindRecipesProducing(r.output.item).Count;
                CreateArrowConnector(row);
                CreateChainFacilityNode(row, r.requiredFacility, altCount);
                CreateArrowConnector(row);

                ItemData resultItem = r.output.item;
                CreateChainItemNode(row, resultItem, false, () => NavigateToCodexItem(resultItem));
            }
        }

        private void CreateChainLaneRow(RectTransform parent, List<ChainStep> chain, RecipeData consumingRecipe, ItemData targetItem)
        {
            RectTransform row = CreateHorizontalScrollRow(parent, 90f);

            for (int i = 0; i < chain.Count; i++)
            {
                if (i > 0)
                {
                    int altCount = FindRecipesProducing(chain[i].item).Count;
                    CreateArrowConnector(row);
                    CreateChainFacilityNode(row, chain[i].viaRecipe.requiredFacility, altCount);
                    CreateArrowConnector(row);
                }

                ItemData nodeItem = chain[i].item;
                CreateChainItemNode(row, nodeItem, false, () => NavigateToCodexItem(nodeItem));
            }

            int altForTarget = FindRecipesProducing(targetItem).Count;
            CreateArrowConnector(row);
            CreateChainFacilityNode(row, consumingRecipe.requiredFacility, altForTarget);
            CreateArrowConnector(row);
            CreateChainItemNode(row, targetItem, true, () => NavigateToCodexItem(targetItem));
        }

        private void NavigateToCodexItem(ItemData item)
        {
            if (item == null)
                return;

            _codexSelectedItem = item;
            ShowPopup("트럭 거점", BuildTruckContent);
        }

        private static List<ChainStep> BuildBackwardChain(ItemData targetItem)
        {
            var chain = new List<ChainStep>();
            ItemData current = targetItem;
            for (int depth = 0; depth < 6 && current != null; depth++)
            {
                List<RecipeData> recipes = FindRecipesProducing(current);
                if (recipes.Count == 0)
                {
                    chain.Add(new ChainStep { item = current, viaRecipe = null });
                    break;
                }

                RecipeData primary = recipes[0];
                chain.Add(new ChainStep { item = current, viaRecipe = primary });

                if (primary.inputs == null || primary.inputs.Count != 1 ||
                    primary.inputs[0] == null || primary.inputs[0].item == null)
                    break;

                current = primary.inputs[0].item;
            }

            chain.Reverse();
            return chain;
        }

        private static List<RecipeData> FindRecipesProducing(ItemData item)
        {
            var result = new List<RecipeData>();
            if (item == null)
                return result;

            ItemCatalog catalog = ItemCatalog.GetOrCreate();
            foreach (RecipeData r in catalog.Recipes)
            {
                if (r != null && r.output != null && r.output.item == item)
                    result.Add(r);
            }

            return result;
        }

        private static List<RecipeData> FindRecipesUsing(ItemData item)
        {
            var result = new List<RecipeData>();
            if (item == null)
                return result;

            ItemCatalog catalog = ItemCatalog.GetOrCreate();
            foreach (RecipeData r in catalog.Recipes)
            {
                if (r == null || r.inputs == null)
                    continue;

                foreach (RecipeIngredient ing in r.inputs)
                {
                    if (ing != null && ing.item == item)
                    {
                        result.Add(r);
                        break;
                    }
                }
            }

            return result;
        }

        private static Color GetFacilityColor(FacilityType type)
        {
            switch (type)
            {
                case FacilityType.Campfire: return new Color(0.85f, 0.4f, 0.15f);
                case FacilityType.PrecisionCutter: return new Color(0.25f, 0.55f, 0.8f);
                case FacilityType.RollerPress: return new Color(0.5f, 0.7f, 0.3f);
                case FacilityType.None: return new Color(0.5f, 0.4f, 0.25f);
                default: return new Color(0.4f, 0.4f, 0.45f);
            }
        }

        private static string GetFacilityName(FacilityType type)
        {
            switch (type)
            {
                case FacilityType.Campfire: return "모닥불";
                case FacilityType.PrecisionCutter: return "절삭기";
                case FacilityType.RollerPress: return "롤러 프레스기";
                case FacilityType.None: return "트럭 조립";
                default: return type.ToString();
            }
        }

        private RectTransform CreateHorizontalScrollRow(RectTransform parent, float height)
        {
            var wrapperGo = new GameObject("ChainRow", typeof(RectTransform), typeof(LayoutElement));
            wrapperGo.transform.SetParent(parent, false);
            wrapperGo.GetComponent<RectTransform>().sizeDelta = new Vector2(0, height);
            LayoutElement wle = wrapperGo.GetComponent<LayoutElement>();
            wle.preferredHeight = height;
            wle.minHeight = height;

            var scrollGo = new GameObject("Scroll", typeof(RectTransform), typeof(ScrollRect));
            scrollGo.transform.SetParent(wrapperGo.transform, false);
            RectTransform scrollRt = scrollGo.GetComponent<RectTransform>();
            scrollRt.anchorMin = Vector2.zero;
            scrollRt.anchorMax = Vector2.one;
            scrollRt.offsetMin = Vector2.zero;
            scrollRt.offsetMax = Vector2.zero;

            var viewportGo = new GameObject("Viewport", typeof(RectTransform), typeof(RectMask2D), typeof(Image));
            viewportGo.transform.SetParent(scrollGo.transform, false);
            RectTransform viewportRt = viewportGo.GetComponent<RectTransform>();
            viewportRt.anchorMin = Vector2.zero;
            viewportRt.anchorMax = Vector2.one;
            viewportRt.offsetMin = Vector2.zero;
            viewportRt.offsetMax = Vector2.zero;
            viewportGo.GetComponent<Image>().color = new Color(1f, 1f, 1f, 0.02f);

            var contentGo = new GameObject("Content", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(ContentSizeFitter));
            contentGo.transform.SetParent(viewportGo.transform, false);
            RectTransform contentRt = contentGo.GetComponent<RectTransform>();
            contentRt.anchorMin = new Vector2(0, 0);
            contentRt.anchorMax = new Vector2(0, 1);
            contentRt.pivot = new Vector2(0, 0.5f);
            contentRt.anchoredPosition = Vector2.zero;

            HorizontalLayoutGroup h = contentGo.GetComponent<HorizontalLayoutGroup>();
            h.spacing = 0;
            h.childAlignment = TextAnchor.MiddleLeft;
            h.childForceExpandWidth = false;
            h.childForceExpandHeight = false;
            h.padding = new RectOffset(4, 4, 4, 4);

            ContentSizeFitter csf = contentGo.GetComponent<ContentSizeFitter>();
            csf.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            csf.verticalFit = ContentSizeFitter.FitMode.Unconstrained;

            ScrollRect sr = scrollGo.GetComponent<ScrollRect>();
            sr.content = contentRt;
            sr.viewport = viewportRt;
            sr.horizontal = true;
            sr.vertical = false;
            sr.movementType = ScrollRect.MovementType.Clamped;
            sr.scrollSensitivity = 24f;

            WheelToHorizontalScroll wheel = scrollGo.AddComponent<WheelToHorizontalScroll>();
            wheel.scrollRect = sr;

            return contentRt;
        }

        private void CreateChainItemNode(RectTransform parent, ItemData item, bool highlighted, UnityEngine.Events.UnityAction onClick)
        {
            if (item == null)
                return;

            var go = new GameObject($"Node_{item.itemID}", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            go.GetComponent<RectTransform>().sizeDelta = new Vector2(62f, 82f);

            Image bg = go.GetComponent<Image>();
            bg.color = highlighted ? new Color(0.95f, 0.85f, 0.35f, 0.35f) : new Color(0.15f, 0.16f, 0.2f, 0.9f);

            LayoutElement le = go.GetComponent<LayoutElement>();
            le.preferredWidth = 62;
            le.preferredHeight = 82;
            le.minWidth = 62;
            le.minHeight = 82;

            if (onClick != null)
            {
                Button btn = go.AddComponent<Button>();
                btn.targetGraphic = bg;
                btn.onClick.AddListener(onClick);
            }

            if (highlighted)
            {
                Outline outline = go.AddComponent<Outline>();
                outline.effectColor = new Color(1f, 0.9f, 0.3f, 1f);
                outline.effectDistance = new Vector2(2f, 2f);
            }

            var iconGo = new GameObject("Icon", typeof(RectTransform), typeof(Image));
            iconGo.transform.SetParent(go.transform, false);
            RectTransform iconRt = iconGo.GetComponent<RectTransform>();
            iconRt.anchorMin = new Vector2(0.5f, 1f);
            iconRt.anchorMax = new Vector2(0.5f, 1f);
            iconRt.pivot = new Vector2(0.5f, 1f);
            iconRt.anchoredPosition = new Vector2(0, -4);
            iconRt.sizeDelta = new Vector2(46f, 46f);
            Image iconImg = iconGo.GetComponent<Image>();
            iconImg.preserveAspect = true;
            iconImg.sprite = item.icon;
            iconImg.color = item.icon != null ? Color.white : new Color(0.7f, 0.7f, 0.75f);
            iconImg.raycastTarget = false;

            var nameGo = new GameObject("Name", typeof(RectTransform), typeof(Text));
            nameGo.transform.SetParent(go.transform, false);
            RectTransform nameRt = nameGo.GetComponent<RectTransform>();
            nameRt.anchorMin = new Vector2(0, 0);
            nameRt.anchorMax = new Vector2(1, 0);
            nameRt.pivot = new Vector2(0.5f, 0f);
            nameRt.anchoredPosition = new Vector2(0, 2);
            nameRt.sizeDelta = new Vector2(-2, 22);
            Text nameText = nameGo.GetComponent<Text>();
            nameText.font = uiFont;
            nameText.fontSize = 10;
            nameText.alignment = TextAnchor.MiddleCenter;
            nameText.color = Color.white;
            nameText.text = item.itemName;
            nameText.raycastTarget = false;
        }

        private void CreateChainFacilityNode(RectTransform parent, FacilityType type, int recipeAlternativeCount)
        {
            var go = new GameObject($"Facility_{type}", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            go.GetComponent<RectTransform>().sizeDelta = new Vector2(76f, 82f);
            go.GetComponent<Image>().color = GetFacilityColor(type);

            LayoutElement le = go.GetComponent<LayoutElement>();
            le.preferredWidth = 76;
            le.preferredHeight = 82;
            le.minWidth = 76;
            le.minHeight = 82;

            var nameGo = new GameObject("Name", typeof(RectTransform), typeof(Text));
            nameGo.transform.SetParent(go.transform, false);
            RectTransform nameRt = nameGo.GetComponent<RectTransform>();
            nameRt.anchorMin = new Vector2(0, 0.4f);
            nameRt.anchorMax = new Vector2(1, 1f);
            nameRt.pivot = new Vector2(0.5f, 0.5f);
            nameRt.anchoredPosition = Vector2.zero;
            nameRt.sizeDelta = new Vector2(-4, 0);
            Text nameText = nameGo.GetComponent<Text>();
            nameText.font = uiFont;
            nameText.fontSize = 11;
            nameText.fontStyle = FontStyle.Bold;
            nameText.alignment = TextAnchor.MiddleCenter;
            nameText.color = Color.white;
            nameText.text = GetFacilityName(type);

            if (recipeAlternativeCount > 1)
            {
                var badgeGo = new GameObject("Badge", typeof(RectTransform), typeof(Image));
                badgeGo.transform.SetParent(go.transform, false);
                RectTransform badgeRt = badgeGo.GetComponent<RectTransform>();
                badgeRt.anchorMin = new Vector2(0, 0);
                badgeRt.anchorMax = new Vector2(1, 0.4f);
                badgeRt.pivot = new Vector2(0.5f, 0f);
                badgeRt.anchoredPosition = new Vector2(0, 2);
                badgeRt.sizeDelta = new Vector2(-6, -2);
                badgeGo.GetComponent<Image>().color = new Color(0.95f, 0.85f, 0.25f, 0.9f);

                var badgeTextGo = new GameObject("Text", typeof(RectTransform), typeof(Text));
                badgeTextGo.transform.SetParent(badgeGo.transform, false);
                RectTransform btRt = badgeTextGo.GetComponent<RectTransform>();
                btRt.anchorMin = Vector2.zero;
                btRt.anchorMax = Vector2.one;
                btRt.offsetMin = Vector2.zero;
                btRt.offsetMax = Vector2.zero;
                Text bt = badgeTextGo.GetComponent<Text>();
                bt.font = uiFont;
                bt.fontSize = 9;
                bt.alignment = TextAnchor.MiddleCenter;
                bt.color = new Color(0.2f, 0.15f, 0.02f);
                bt.text = $"기타 {recipeAlternativeCount - 1}";
            }
        }

        private void CreateArrowConnector(RectTransform parent)
        {
            var go = new GameObject("Arrow", typeof(RectTransform), typeof(Text), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            LayoutElement le = go.GetComponent<LayoutElement>();
            le.preferredWidth = 24;
            le.preferredHeight = 82;
            le.minWidth = 20;
            Text t = go.GetComponent<Text>();
            t.font = uiFont;
            t.fontSize = 18;
            t.alignment = TextAnchor.MiddleCenter;
            t.color = new Color(0.6f, 0.6f, 0.65f);
            t.text = "→";
        }

        private void CreateCodexListEntry(RectTransform parent, ItemData item, UnityEngine.Events.UnityAction onClick)
        {
            var row = new GameObject($"CodexEntry_{item.itemID}", typeof(RectTransform), typeof(Image), typeof(Button), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            row.transform.SetParent(parent, false);
            row.GetComponent<RectTransform>().sizeDelta = new Vector2(0, 60);

            Image bg = row.GetComponent<Image>();
            bg.color = new Color(1f, 1f, 1f, 0.05f);
            Button btn = row.GetComponent<Button>();
            btn.targetGraphic = bg;
            btn.onClick.AddListener(onClick);

            HorizontalLayoutGroup h = row.GetComponent<HorizontalLayoutGroup>();
            h.spacing = 12;
            h.padding = new RectOffset(10, 10, 6, 6);
            h.childAlignment = TextAnchor.MiddleLeft;
            h.childForceExpandWidth = false;
            h.childForceExpandHeight = false;

            LayoutElement rowLe = row.GetComponent<LayoutElement>();
            rowLe.preferredHeight = 60;
            rowLe.minHeight = 60;

            var iconGo = new GameObject("Icon", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            iconGo.transform.SetParent(row.transform, false);
            LayoutElement iconLe = iconGo.GetComponent<LayoutElement>();
            iconLe.preferredWidth = 44;
            iconLe.preferredHeight = 44;
            iconLe.minWidth = 44;
            iconLe.minHeight = 44;
            Image iconImg = iconGo.GetComponent<Image>();
            iconImg.preserveAspect = true;
            iconImg.sprite = item.icon;
            iconImg.color = item.icon != null ? Color.white : new Color(0.7f, 0.7f, 0.75f);
            iconImg.raycastTarget = false;

            var textGo = new GameObject("Text", typeof(RectTransform), typeof(Text), typeof(LayoutElement));
            textGo.transform.SetParent(row.transform, false);
            LayoutElement textLe = textGo.GetComponent<LayoutElement>();
            textLe.flexibleWidth = 1;
            textLe.preferredHeight = 44;
            Text text = textGo.GetComponent<Text>();
            text.font = uiFont;
            text.fontSize = 15;
            text.color = Color.white;
            text.alignment = TextAnchor.MiddleLeft;
            text.text = item.itemName;
            text.raycastTarget = false;
        }

        private RectTransform CreateScrollableGrid(RectTransform parent, string title, int columns, float height = 380f,
            Vector2? cell = null)
        {
            var containerGo = new GameObject(title + "Container", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(LayoutElement));
            containerGo.transform.SetParent(parent, false);
            containerGo.GetComponent<RectTransform>().sizeDelta = new Vector2(0, height);
            VerticalLayoutGroup vlg = containerGo.GetComponent<VerticalLayoutGroup>();
            vlg.spacing = 4;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            LayoutElement containerLe = containerGo.GetComponent<LayoutElement>();
            containerLe.preferredHeight = height;
            containerLe.minHeight = height;

            CreateLabel(containerGo.GetComponent<RectTransform>(), title, 14, FontStyle.Bold);

            var scrollGo = new GameObject("ScrollView", typeof(RectTransform), typeof(ScrollRect), typeof(LayoutElement));
            scrollGo.transform.SetParent(containerGo.transform, false);
            scrollGo.GetComponent<LayoutElement>().flexibleHeight = 1;

            var viewportGo = new GameObject("Viewport", typeof(RectTransform), typeof(RectMask2D), typeof(Image));
            viewportGo.transform.SetParent(scrollGo.transform, false);
            RectTransform viewportRt = viewportGo.GetComponent<RectTransform>();
            viewportRt.anchorMin = Vector2.zero;
            viewportRt.anchorMax = Vector2.one;
            viewportRt.offsetMin = Vector2.zero;
            viewportRt.offsetMax = Vector2.zero;
            { Image vpImg = viewportGo.GetComponent<Image>(); vpImg.color = new Color(0f, 0f, 0f, 0.28f); ApplyRounded(vpImg); }

            var contentGo = new GameObject("Content", typeof(RectTransform), typeof(GridLayoutGroup), typeof(ContentSizeFitter));
            contentGo.transform.SetParent(viewportGo.transform, false);
            RectTransform contentRt = contentGo.GetComponent<RectTransform>();
            contentRt.anchorMin = new Vector2(0, 1);
            contentRt.anchorMax = new Vector2(1, 1);
            contentRt.pivot = new Vector2(0.5f, 1f);
            contentRt.anchoredPosition = Vector2.zero;
            contentRt.sizeDelta = Vector2.zero;

            GridLayoutGroup grid = contentGo.GetComponent<GridLayoutGroup>();
            grid.cellSize = cell ?? new Vector2(76f, 100f);
            grid.spacing = new Vector2(6f, 6f);
            grid.padding = new RectOffset(4, 4, 4, 4);
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            grid.constraintCount = columns;
            // 칸 크기를 직접 정한 큰 보관함은 가운데 정렬해서 왼쪽/오른쪽 여백이 같게 한다
            grid.childAlignment = cell.HasValue ? TextAnchor.UpperCenter : TextAnchor.UpperLeft;

            ContentSizeFitter csf = contentGo.GetComponent<ContentSizeFitter>();
            csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            csf.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;

            ScrollRect sr = scrollGo.GetComponent<ScrollRect>();
            sr.content = contentRt;
            sr.viewport = viewportRt;
            sr.horizontal = false;
            sr.vertical = true;
            sr.movementType = ScrollRect.MovementType.Clamped;
            sr.scrollSensitivity = 24f;

            return contentRt;
        }

        private void CreateCraftIconView(RectTransform parent, RecipeData recipe, bool canCraft, UnityEngine.Events.UnityAction onClick)
        {
            ItemData output = recipe.output != null ? recipe.output.item : null;
            if (output == null)
                return;

            var go = new GameObject($"Craft_{recipe.recipeID}", typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            go.GetComponent<RectTransform>().sizeDelta = new Vector2(64f, 86f);

            Image bg = go.GetComponent<Image>();
            bg.color = canCraft ? new Color(0.95f, 0.85f, 0.35f, 0.85f) : new Color(0.15f, 0.16f, 0.2f, 0.85f);

            Button button = go.GetComponent<Button>();
            button.targetGraphic = bg;
            button.onClick.AddListener(onClick);

            if (canCraft)
            {
                Outline outline = go.AddComponent<Outline>();
                outline.effectColor = new Color(1f, 0.95f, 0.4f, 1f);
                outline.effectDistance = new Vector2(3f, 3f);
            }

            var iconGo = new GameObject("Icon", typeof(RectTransform), typeof(Image));
            iconGo.transform.SetParent(go.transform, false);
            RectTransform iconRt = iconGo.GetComponent<RectTransform>();
            iconRt.anchorMin = new Vector2(0.5f, 1f);
            iconRt.anchorMax = new Vector2(0.5f, 1f);
            iconRt.pivot = new Vector2(0.5f, 1f);
            iconRt.anchoredPosition = new Vector2(0, -4);
            iconRt.sizeDelta = new Vector2(48f, 48f);
            Image iconImg = iconGo.GetComponent<Image>();
            iconImg.preserveAspect = true;
            iconImg.sprite = output.icon;
            iconImg.color = output.icon != null ? Color.white : new Color(0.7f, 0.7f, 0.75f);
            iconImg.raycastTarget = false;

            var nameGo = new GameObject("Name", typeof(RectTransform), typeof(Text));
            nameGo.transform.SetParent(go.transform, false);
            RectTransform nameRt = nameGo.GetComponent<RectTransform>();
            nameRt.anchorMin = new Vector2(0, 0);
            nameRt.anchorMax = new Vector2(1, 0);
            nameRt.pivot = new Vector2(0.5f, 0f);
            nameRt.anchoredPosition = new Vector2(0, 2);
            nameRt.sizeDelta = new Vector2(-4, 22);
            Text nameText = nameGo.GetComponent<Text>();
            nameText.font = uiFont;
            nameText.fontSize = 10;
            nameText.alignment = TextAnchor.MiddleCenter;
            nameText.color = canCraft ? new Color(0.15f, 0.13f, 0.02f) : Color.white;
            nameText.text = output.itemName;
            nameText.raycastTarget = false;
        }

        private void CreateSmallActionButton(RectTransform parent, string label, Color color, UnityEngine.Events.UnityAction onClick)
        {
            var go = new GameObject("SmallAction", typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            go.GetComponent<RectTransform>().sizeDelta = new Vector2(118f, 60f);

            Image img = go.GetComponent<Image>();
            img.color = color;
            Button btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            btn.onClick.AddListener(onClick);

            LayoutElement le = go.GetComponent<LayoutElement>();
            le.preferredWidth = 118;
            le.preferredHeight = 60;
            le.minWidth = 100;
            le.minHeight = 50;

            CreateText(go.transform, "Label", label, 13, TextAnchor.MiddleCenter,
                Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f),
                Vector2.zero, Vector2.zero);
            Text t = go.GetComponentInChildren<Text>();
            t.rectTransform.offsetMin = Vector2.zero;
            t.rectTransform.offsetMax = Vector2.zero;
            t.raycastTarget = false;
        }

        private void BuildCanvas()
        {
            if (_canvas != null)
                return;

            // 에디터에서 미리 그려둔 팝업 틀이 있으면 그대로 연결만 한다.
            if (authoredPopupCanvas != null && authoredPopupRoot != null && authoredPopupTitle != null
                && authoredPopupBody != null && authoredPopupScroll != null)
            {
                _canvas = authoredPopupCanvas;
                _popupRoot = authoredPopupRoot.gameObject;
                _popupTitle = authoredPopupTitle;
                _popupBody = authoredPopupBody;
                _popupScrollRect = authoredPopupScroll;
                _closeButton = authoredCloseButton;
                if (authoredCloseButton != null)
                {
                    authoredCloseButton.onClick.RemoveAllListeners();
                    authoredCloseButton.onClick.AddListener(ClosePopup);
                }
                if (authoredJournalButton != null)
                {
                    authoredJournalButton.onClick.RemoveAllListeners();
                    authoredJournalButton.onClick.AddListener(OpenJournal);
                }

                // UI 스킨(Kenney 나무 판 / 빨간 닫기 단추)이 있으면 입힌다. 없으면 예전 모양 그대로.
                LastTruck.UiSkinUtil.SkinWindow(_popupRoot);
                LastTruck.UiSkinUtil.SkinCloseButton(_closeButton);
                if (authoredJournalButton != null)
                    LastTruck.UiSkinUtil.SkinButton(authoredJournalButton.GetComponent<Image>(), new Color(0.72f, 0.52f, 0.2f));
                return;
            }

            var canvasGo = new GameObject("CraftingCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            _canvas = canvasGo.GetComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 100;

            CanvasScaler scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;

            // 우하단 플레이어 인벤토리 (3칸만 보이고 나머지는 드래그/휠 스크롤) - 에디터 HUD가 없을 때만 코드로 만든다
            if (inventoryHud == null)
            {
            GameObject playerPanel = CreatePanel(canvasGo.transform, "PlayerInventoryPanel",
                new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(1f, 0f),
                new Vector2(-20f, 20f), new Vector2(280f, 150f), new Color(0f, 0f, 0f, 0.65f));

            CreateText(playerPanel.transform, "PlayerInventoryTitle", "플레이어 인벤토리", 16, TextAnchor.UpperLeft,
                new Vector2(0, 1), new Vector2(1, 1), new Vector2(0.5f, 1f),
                new Vector2(12, -6), new Vector2(-24, 22));

            GameObject playerScrollGo = new GameObject("Scroll", typeof(RectTransform), typeof(ScrollRect));
            playerScrollGo.transform.SetParent(playerPanel.transform, false);
            RectTransform playerScrollRt = playerScrollGo.GetComponent<RectTransform>();
            playerScrollRt.anchorMin = new Vector2(0, 0);
            playerScrollRt.anchorMax = new Vector2(1, 1);
            playerScrollRt.offsetMin = new Vector2(10, 10);
            playerScrollRt.offsetMax = new Vector2(-10, -28);

            GameObject playerViewportGo = new GameObject("Viewport", typeof(RectTransform), typeof(RectMask2D), typeof(Image));
            playerViewportGo.transform.SetParent(playerScrollGo.transform, false);
            RectTransform playerViewportRt = playerViewportGo.GetComponent<RectTransform>();
            playerViewportRt.anchorMin = Vector2.zero;
            playerViewportRt.anchorMax = Vector2.one;
            playerViewportRt.offsetMin = Vector2.zero;
            playerViewportRt.offsetMax = Vector2.zero;
            playerViewportGo.GetComponent<Image>().color = new Color(1f, 1f, 1f, 0.02f);

            GameObject slotRootGo = new GameObject("Slots", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(ContentSizeFitter));
            slotRootGo.transform.SetParent(playerViewportGo.transform, false);
            _playerSlotRoot = slotRootGo.GetComponent<RectTransform>();
            _playerSlotRoot.anchorMin = new Vector2(0, 0);
            _playerSlotRoot.anchorMax = new Vector2(0, 1);
            _playerSlotRoot.pivot = new Vector2(0, 0.5f);
            _playerSlotRoot.anchoredPosition = Vector2.zero;

            HorizontalLayoutGroup h = slotRootGo.GetComponent<HorizontalLayoutGroup>();
            h.spacing = 8;
            h.childForceExpandWidth = false;
            h.childForceExpandHeight = false;
            h.childAlignment = TextAnchor.MiddleLeft;
            h.padding = new RectOffset(4, 4, 4, 4);

            ContentSizeFitter fit = slotRootGo.GetComponent<ContentSizeFitter>();
            fit.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            fit.verticalFit = ContentSizeFitter.FitMode.Unconstrained;

            ScrollRect playerScroll = playerScrollGo.GetComponent<ScrollRect>();
            playerScroll.content = _playerSlotRoot;
            playerScroll.viewport = playerViewportRt;
            playerScroll.horizontal = true;
            playerScroll.vertical = false;
            playerScroll.movementType = ScrollRect.MovementType.Clamped;
            playerScroll.scrollSensitivity = 24f;

            WheelToHorizontalScroll wheelAdapter = playerScrollGo.AddComponent<WheelToHorizontalScroll>();
            wheelAdapter.scrollRect = playerScroll;
            }

            // 중앙 팝업
            _popupRoot = CreatePanel(canvasGo.transform, "InteractionPopup",
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(560f, 640f), new Color(0.08f, 0.09f, 0.12f, 0.94f));

            _popupTitle = CreateText(_popupRoot.transform, "Title", "Popup", 24, TextAnchor.UpperCenter,
                new Vector2(0, 1), new Vector2(1, 1), new Vector2(0.5f, 1f),
                new Vector2(0, -12), new Vector2(-80, 36));

            _closeButton = CreateButton(_popupRoot.transform, "CloseButton", "X",
                new Vector2(1, 1), new Vector2(1, 1), new Vector2(1, 1),
                new Vector2(-12, -12), new Vector2(36, 36), new Color(0.55f, 0.2f, 0.2f), ClosePopup);

            CreateButton(_popupRoot.transform, "JournalButton", "도감",
                new Vector2(1, 1), new Vector2(1, 1), new Vector2(1, 1),
                new Vector2(-56, -12), new Vector2(70, 36), new Color(0.55f, 0.48f, 0.2f), OpenJournal);

            GameObject bodyGo = new GameObject("Body", typeof(RectTransform), typeof(ScrollRect), typeof(Image), typeof(RectMask2D));
            bodyGo.transform.SetParent(_popupRoot.transform, false);
            RectTransform bodyRect = bodyGo.GetComponent<RectTransform>();
            bodyRect.anchorMin = new Vector2(0, 0);
            bodyRect.anchorMax = new Vector2(1, 1);
            bodyRect.offsetMin = new Vector2(16, 16);
            bodyRect.offsetMax = new Vector2(-16, -56);
            bodyGo.GetComponent<Image>().color = new Color(1, 1, 1, 0.02f);

            GameObject contentGo = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            contentGo.transform.SetParent(bodyGo.transform, false);
            _popupBody = contentGo.GetComponent<RectTransform>();
            _popupBody.anchorMin = new Vector2(0, 1);
            _popupBody.anchorMax = new Vector2(1, 1);
            _popupBody.pivot = new Vector2(0.5f, 1f);
            _popupBody.anchoredPosition = Vector2.zero;
            _popupBody.sizeDelta = new Vector2(0, 0);

            VerticalLayoutGroup v = contentGo.GetComponent<VerticalLayoutGroup>();
            v.spacing = 8;
            v.childAlignment = TextAnchor.UpperCenter;
            v.childControlHeight = false;
            v.childControlWidth = true;
            v.childForceExpandHeight = false;
            v.childForceExpandWidth = true;
            v.padding = new RectOffset(4, 4, 4, 4);

            ContentSizeFitter bodyFit = contentGo.GetComponent<ContentSizeFitter>();
            bodyFit.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            bodyFit.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;

            ScrollRect scroll = bodyGo.GetComponent<ScrollRect>();
            scroll.viewport = bodyRect;
            scroll.content = _popupBody;
            scroll.horizontal = false;
            scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            _popupScrollRect = scroll;
        }

        private void EnsureEventSystem()
        {
            if (FindFirstObjectByType<EventSystem>() != null)
                return;

            new GameObject("EventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
        }

        private GameObject CreatePanel(
            Transform parent,
            string name,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 pivot,
            Vector2 anchoredPos,
            Vector2 size,
            Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.pivot = pivot;
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;
            Image panelImage = go.GetComponent<Image>();
            panelImage.color = color;
            ApplyRounded(panelImage);
            return go;
        }

        // 둥근 9-slice 스프라이트가 지정돼 있으면 코드로 만든 Image에 씌운다.
        private void ApplyRounded(Image image)
        {
            if (roundedSprite == null || image == null)
                return;
            image.sprite = roundedSprite;
            image.type = Image.Type.Sliced;
        }

        private Text CreateText(
            Transform parent,
            string name,
            string message,
            int fontSize,
            TextAnchor anchor,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 pivot,
            Vector2 anchoredPos,
            Vector2 size)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.pivot = pivot;
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;

            Text text = go.GetComponent<Text>();
            text.font = uiFont;
            text.fontSize = fontSize;
            text.alignment = anchor;
            text.color = Color.white;
            text.text = message;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            return text;
        }

        private void CreateLabel(RectTransform parent, string message, int fontSize, FontStyle style)
        {
            var go = new GameObject("Label", typeof(RectTransform), typeof(Text), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            Text text = go.GetComponent<Text>();
            text.font = uiFont;
            text.fontSize = fontSize;
            text.fontStyle = style;
            text.color = Color.white;
            text.text = message;
            text.alignment = TextAnchor.MiddleLeft;
            go.GetComponent<LayoutElement>().preferredHeight = style == FontStyle.Italic ? 28 : 32;
            go.GetComponent<LayoutElement>().minHeight = 24;
        }

        private RectTransform CreateRow(RectTransform parent)
        {
            var go = new GameObject("Row", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement), typeof(ContentSizeFitter));
            go.transform.SetParent(parent, false);
            HorizontalLayoutGroup h = go.GetComponent<HorizontalLayoutGroup>();
            h.spacing = 6;
            h.childForceExpandWidth = false;
            h.childForceExpandHeight = false;
            h.childAlignment = TextAnchor.MiddleLeft;
            LayoutElement le = go.GetComponent<LayoutElement>();
            le.minHeight = 70;
            le.preferredHeight = 78;
            ContentSizeFitter fit = go.GetComponent<ContentSizeFitter>();
            fit.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            fit.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            return go.GetComponent<RectTransform>();
        }

        private static readonly Color SlotNormalColor = new Color(0.15f, 0.16f, 0.2f, 0.95f);
        private static readonly Color SlotSelectedColor = new Color(0.95f, 0.75f, 0.2f, 0.95f);
        private static readonly Color SlotHighlightOutline = new Color(1f, 0.85f, 0.2f, 1f);

        private void CreateInventorySlotView(Transform parent, ItemData item, int count, float size,
            UnityEngine.Events.UnityAction onClick = null, bool isSelected = false, float durability01 = 1f)
        {
            var go = new GameObject(item != null ? $"Slot_{item.itemID}" : "Slot_Empty",
                typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            // 큰 칸(트럭 보관함)은 이름 글자도 키운다
            bool big = size >= 80f;
            float extra = big ? 38f : 28f;
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.sizeDelta = new Vector2(size, size + extra);
            Image slotBg = go.GetComponent<Image>();
            slotBg.color = isSelected ? SlotSelectedColor : SlotNormalColor;
            ApplyRounded(slotBg);
            if (LastTruck.UiSkinUtil.SkinSlotBackground(slotBg))
                slotBg.color = isSelected ? LastTruck.UiSkinUtil.SlotSelected : LastTruck.UiSkinUtil.SlotFilled;
            LayoutElement le = go.GetComponent<LayoutElement>();
            le.preferredWidth = size;
            le.preferredHeight = size + extra;
            le.minWidth = size;
            le.minHeight = size + extra - 8f;

            if (isSelected)
            {
                Outline outline = go.AddComponent<Outline>();
                outline.effectColor = SlotHighlightOutline;
                outline.effectDistance = new Vector2(4f, -4f);
                outline.useGraphicAlpha = false;
            }

            if (onClick != null)
            {
                Button slotButton = go.AddComponent<Button>();
                slotButton.targetGraphic = slotBg;
                slotButton.onClick.AddListener(onClick);
            }

            var iconGo = new GameObject("Icon", typeof(RectTransform), typeof(Image));
            iconGo.transform.SetParent(go.transform, false);
            RectTransform iconRt = iconGo.GetComponent<RectTransform>();
            iconRt.anchorMin = new Vector2(0.5f, 1f);
            iconRt.anchorMax = new Vector2(0.5f, 1f);
            iconRt.pivot = new Vector2(0.5f, 1f);
            iconRt.anchoredPosition = new Vector2(0, -4);
            iconRt.sizeDelta = new Vector2(size - 10, size - 10);
            Image iconImage = iconGo.GetComponent<Image>();
            iconImage.preserveAspect = true;
            iconImage.sprite = item != null ? item.icon : null;
            iconImage.color = item != null && item.icon != null ? Color.white : new Color(0.7f, 0.7f, 0.75f, item != null ? 1f : 0.25f);

            var nameGo = new GameObject("Name", typeof(RectTransform), typeof(Text));
            nameGo.transform.SetParent(go.transform, false);
            RectTransform nameRt = nameGo.GetComponent<RectTransform>();
            nameRt.anchorMin = new Vector2(0, 0);
            nameRt.anchorMax = new Vector2(1, 0);
            nameRt.pivot = new Vector2(0.5f, 0f);
            nameRt.anchoredPosition = new Vector2(0, 2);
            nameRt.sizeDelta = new Vector2(-4, big ? 36f : 26f);
            Text nameText = nameGo.GetComponent<Text>();
            nameText.font = uiFont;
            nameText.fontSize = big ? 14 : 11;
            nameText.alignment = TextAnchor.MiddleCenter;
            nameText.color = Color.white;
            nameText.text = item != null ? $"{item.itemName}\nx{count}" : "(빈 칸)";

            // 도구 내구도 막대 (아이콘 아래쪽)
            if (item != null && item.HasDurability)
            {
                float r = Mathf.Clamp01(durability01);
                var back = new GameObject("DurabilityBar", typeof(RectTransform), typeof(Image));
                back.transform.SetParent(go.transform, false);
                RectTransform brt = (RectTransform)back.transform;
                brt.anchorMin = new Vector2(0.12f, 0f); brt.anchorMax = new Vector2(0.88f, 0f);
                brt.pivot = new Vector2(0.5f, 0f);
                brt.anchoredPosition = new Vector2(0f, big ? 38f : 28f);
                brt.sizeDelta = new Vector2(0f, 6f);
                back.GetComponent<Image>().color = new Color(0.06f, 0.05f, 0.04f, 0.9f);
                back.GetComponent<Image>().raycastTarget = false;

                var fill = new GameObject("Fill", typeof(RectTransform), typeof(Image));
                fill.transform.SetParent(back.transform, false);
                RectTransform frt = (RectTransform)fill.transform;
                frt.anchorMin = Vector2.zero; frt.anchorMax = new Vector2(r, 1f);
                frt.offsetMin = new Vector2(1f, 1f); frt.offsetMax = new Vector2(-1f, -1f);
                Image fi = fill.GetComponent<Image>();
                fi.raycastTarget = false;
                fi.color = r > 0.5f ? Color.Lerp(new Color(0.95f, 0.8f, 0.25f), new Color(0.45f, 0.85f, 0.35f), (r - 0.5f) * 2f)
                                    : Color.Lerp(new Color(0.9f, 0.25f, 0.2f), new Color(0.95f, 0.8f, 0.25f), r * 2f);
            }
        }

        private void CreateActionButton(RectTransform parent, string label, Color color, UnityEngine.Events.UnityAction onClick)
        {
            Button button = CreateButton(parent, "Action", label,
                new Vector2(0, 1), new Vector2(1, 1), new Vector2(0.5f, 1f),
                Vector2.zero, new Vector2(0, 64), color, onClick);

            LayoutElement le = button.gameObject.AddComponent<LayoutElement>();
            le.preferredHeight = 64;
            le.minHeight = 56;

            RectTransform rt = button.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0, 1);
            rt.anchorMax = new Vector2(1, 1);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.sizeDelta = new Vector2(0, 64);

            Text text = button.GetComponentInChildren<Text>();
            if (text != null)
            {
                text.fontSize = 14;
                text.alignment = TextAnchor.MiddleLeft;
                RectTransform tr = text.rectTransform;
                tr.offsetMin = new Vector2(12, 4);
                tr.offsetMax = new Vector2(-12, -4);
            }
        }

        private Button CreateButton(
            Transform parent,
            string name,
            string label,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 pivot,
            Vector2 anchoredPos,
            Vector2 size,
            Color color,
            UnityEngine.Events.UnityAction onClick)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.pivot = pivot;
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;

            Image image = go.GetComponent<Image>();
            image.color = color;
            ApplyRounded(image);
            Button button = go.GetComponent<Button>();
            button.targetGraphic = image;
            button.onClick.AddListener(onClick);

            CreateText(go.transform, "Label", label, 16, TextAnchor.MiddleCenter,
                Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f),
                Vector2.zero, Vector2.zero);

            Text text = go.GetComponentInChildren<Text>();
            text.rectTransform.offsetMin = Vector2.zero;
            text.rectTransform.offsetMax = Vector2.zero;

            return button;
        }

        private static void ClearChildren(Transform parent)
        {
            for (int i = parent.childCount - 1; i >= 0; i--)
                Destroy(parent.GetChild(i).gameObject);
        }
    }
}
