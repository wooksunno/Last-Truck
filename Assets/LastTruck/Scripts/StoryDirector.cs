using CraftingSystem;
using UnityEngine;

namespace LastTruck
{
    /// <summary>
    /// 탈출 서사. "이 구역을 벗어날 탈출 게이트는 7일째 낮에 열린다. 그때까지 부품 3종(엔진 코어/연료 탱크/신호기)을 만들어 트럭에 싣고 버텨라."
    ///
    ///  - 낮/밤이 바뀔 때마다 무전·일지 대사를 HUD 배너에 띄운다 (BeatFor) + 목표 줄(GoalLine: 부품 n/3, 게이트 개방까지, 방향/거리).
    ///  - 탈출 조건: 게이트가 열렸고(EscapeDay일째 낮 이후) + 트럭이 멀쩡하고 + 부품 3종이 트럭 보관함에 있고 + 트럭이 게이트 구역에 도착.
    ///  - 싱글플레이는 여기서 바로 엔딩을 띄우고, 멀티플레이는 호스트의 NetworkGameState가 이 조건(EscapeConditionMet)을 보고
    ///    모두에게 같은 "탈출 성공"을 알린다.
    /// 맵에 EscapeGate 오브젝트가 없으면 탈출 목표 없이 대사만 나온다 (기존처럼 무한 반복).
    /// </summary>
    public class StoryDirector : MonoBehaviour
    {
        public const int EscapeDay = 7;   // 이 날 낮부터 구조 헬기를 부를 수 있다

        // 탈출 부품 3종 → 조립해서 구조 무전기 (임무 카드에는 4줄로 보인다)
        private static readonly string[] PartIds = { ItemIds.EscapeEngineCore, ItemIds.EscapeFuelTank, ItemIds.EscapeBeacon };
        private static readonly string[] PartNames = { "엔진 코어", "연료 탱크", "신호기", "구조 무전기" };

        /// <summary>탈출 목표(헬기 착륙장)가 맵에 있는가.</summary>
        public static bool HasEscapeTarget => RescueZone.Instance != null || EscapeGate.Instance != null;

        /// <summary>
        /// 구조 무전기를 이미 만들었다고 볼 수 있는가: 헬기를 불렀거나, 트럭 보관함/내 가방에 무전기가 있다.
        /// (다른 사람 가방은 알 수 없지만, 부품 3종이 사라졌으니 그 사람이 만든 것 → 부품 칸은 그대로 채워 둔다)
        /// </summary>
        public static bool RadioReady
        {
            get
            {
                if (RescueDirector.State >= 1) return true;
                ItemCatalog catalog = ItemCatalog.GetOrCreate();
                ItemData radio = catalog != null ? catalog.GetItem(ItemIds.RescueRadio) : null;
                if (radio == null) return false;
                if (_instance != null && _instance.Storage() != null && _instance.Storage().GetItemCount(radio) > 0) return true;
                Networking.NetworkPlayer me = Networking.NetworkPlayer.Local;
                PlayerInventory bag = me != null ? me.GetComponent<PlayerInventory>() : FindFirstObjectByType<PlayerInventory>();
                return bag != null && (bag.GetItemCount(radio) > 0 || (bag.Pouch != null && bag.Pouch.GetItemCount(radio) > 0));
            }
        }

        private static StoryDirector _instance;
        private TruckInformation _truck;
        private TruckInventory _storage;
        private float _nextCheck;
        private bool _escapedShown;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (_instance != null) return;
            var go = new GameObject("StoryDirector");
            DontDestroyOnLoad(go);
            go.AddComponent<StoryDirector>();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() { _instance = null; }

        private void Awake()
        {
            if (_instance != null && _instance != this) { Destroy(gameObject); return; }
            _instance = this;
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
        }

        private void Update()
        {
            // 멀티플레이는 호스트의 NetworkGameState가 판정한다. 싱글플레이만 여기서 바로 엔딩.
            if (_escapedShown || Networking.GameLauncher.IsOnlineSession) return;
            if (Time.unscaledTime < _nextCheck) return;
            _nextCheck = Time.unscaledTime + 0.4f;

            if (EscapeConditionMet())
            {
                _escapedShown = true;
                ShowEnding(true);
            }
        }

        // ---------------------------------------------------------------- 탈출 조건

        /// <summary>탈출 게이트가 열렸는가 (EscapeDay일째 낮부터).</summary>
        public static bool GateIsOpen
        {
            get
            {
                GameManager gm = GameManager.Instance;
                return gm != null && !gm.IsWaitingForNetworkStart && gm.CurrentCycle >= EscapeDay;
            }
        }

        /// <summary>탈출 작전을 보여 줄 때인가: 모든 생존 조건을 돌파한 뒤(EscapeDay일째 낮부터). 그전에는 임무 UI에 생존 조건만 나온다.</summary>
        public static bool EscapeVisible
        {
            get { return HasEscapeTarget && GateIsOpen; }
        }

        /// <summary>트럭 보관함에 있는 탈출 부품 종류 수 (0~3). 무전기를 이미 만들었으면 3.</summary>
        public static int PartsHave()
        {
            if (_instance == null) return 0;
            if (RadioReady) return PartIds.Length;
            TruckInventory storage = _instance.Storage();
            if (storage == null) return 0;

            ItemCatalog catalog = ItemCatalog.GetOrCreate();
            int have = 0;
            foreach (string id in PartIds)
            {
                ItemData item = catalog != null ? catalog.GetItem(id) : null;
                if (item != null && storage.GetItemCount(item) > 0) have++;
            }
            return have;
        }

        // ---------------------------------------------------------------- 임무 UI(MissionHud)가 쓰는 조회

        /// <summary>임무 카드 줄 수: 부품 3종 + 구조 무전기.</summary>
        public static int PartCount => PartNames.Length;
        public static string PartName(int i) => PartNames[i];

        /// <summary>i번째 줄이 준비됐는가 (부품: 트럭 보관함에 있음 / 무전기: 만들었음).</summary>
        public static bool PartOwned(int i)
        {
            if (_instance == null) return false;
            if (RadioReady) return true;
            if (i >= PartIds.Length) return false;
            TruckInventory storage = _instance.Storage();
            ItemCatalog catalog = ItemCatalog.GetOrCreate();
            ItemData item = catalog != null ? catalog.GetItem(PartIds[i]) : null;
            return storage != null && item != null && storage.GetItemCount(item) > 0;
        }

        public static Sprite PartIcon(int i)
        {
            ItemCatalog catalog = ItemCatalog.GetOrCreate();
            string id = i < PartIds.Length ? PartIds[i] : ItemIds.RescueRadio;
            ItemData item = catalog != null ? catalog.GetItem(id) : null;
            return item != null ? item.icon : null;
        }

        /// <summary>탈출 목표 위치 (헬기 착륙장, 없으면 예전 게이트).</summary>
        private static Transform EscapeTarget => RescueZone.Instance != null ? RescueZone.Instance.transform : (EscapeGate.Instance != null ? EscapeGate.Instance.transform : null);

        /// <summary>임무 카드의 짧은 목표 글 (예: "헬기 착륙장 320m").</summary>
        public static string TargetShort(int meters) =>
            (RescueZone.Instance != null ? (RescueDirector.State >= 1 ? "착륙장을 지켜라! " : "헬기 착륙장 ") : "게이트 개방! ") + meters + "m";

        /// <summary>내 캐릭터(없으면 트럭/카메라)에서 탈출 목표까지의 거리(m)와 방위(도, +Z=북, 시계방향). 목표가 없으면 false.</summary>
        public static bool TryGateBearing(out float distance, out float bearingDegrees)
        {
            distance = 0f; bearingDegrees = 0f;
            Transform target = EscapeTarget;
            if (target == null || _instance == null) return false;

            Networking.NetworkPlayer me = Networking.NetworkPlayer.Local;
            TruckInformation truck = _instance.Truck();
            Vector3 from = me != null ? me.transform.position
                         : truck != null ? truck.transform.position
                         : (Camera.main != null ? Camera.main.transform.position : target.position);
            Vector3 d = target.position - from;
            distance = new Vector2(d.x, d.z).magnitude;
            bearingDegrees = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;
            return true;
        }

        /// <summary>어떤 부품이 모자란지 (예: "연료 탱크, 신호기"). 다 있으면 빈 문자열.</summary>
        public static string MissingParts()
        {
            if (_instance == null || RadioReady) return "";
            TruckInventory storage = _instance.Storage();
            ItemCatalog catalog = ItemCatalog.GetOrCreate();
            var missing = new System.Collections.Generic.List<string>();
            for (int i = 0; i < PartIds.Length; i++)
            {
                ItemData item = catalog != null ? catalog.GetItem(PartIds[i]) : null;
                if (item == null || storage == null || storage.GetItemCount(item) <= 0) missing.Add(PartNames[i]);
            }
            return string.Join(", ", missing);
        }

        /// <summary>탈출 성공 조건: 게이트 열림 + 트럭 멀쩡 + 부품 3종 + 트럭이 게이트 구역 안. (싱글/호스트가 부른다)</summary>
        public static bool EscapeConditionMet()
        {
            // 최종 엔딩: 헬기 착륙장이 있으면 구조 헬기로만 탈출한다
            if (RescueZone.Instance != null) return RescueDirector.EscapeConditionMet();
            if (_instance == null || EscapeGate.Instance == null || !GateIsOpen) return false;
            TruckInformation truck = _instance.Truck();
            if (truck == null || truck.IsBroken) return false;
            if (HorizontalDistance(truck.transform.position, EscapeGate.Instance.transform.position) > EscapeGate.Radius) return false;
            return PartsHave() >= PartIds.Length;
        }

        private TruckInformation Truck()
        {
            if (_truck == null) _truck = FindFirstObjectByType<TruckInformation>();
            return _truck;
        }

        private TruckInventory Storage()
        {
            if (_storage == null) _storage = FindFirstObjectByType<TruckInventory>();
            return _storage;
        }

        private static float HorizontalDistance(Vector3 a, Vector3 b)
        {
            a.y = 0f; b.y = 0f;
            return Vector3.Distance(a, b);
        }

        // ---------------------------------------------------------------- 엔딩

        /// <summary>탈출 성공 화면. 싱글플레이면 Enter로 이어서 플레이할 수 있다.</summary>
        public static void ShowEnding(bool singlePlayer)
        {
            GameManager gm = GameManager.Instance;
            string body = EpilogueText(gm != null ? gm.CurrentCycle : EscapeDay);
            if (singlePlayer)
                LastTruckHud.ShowEnding("탈출 성공!", body, "Enter 키를 눌러 계속 플레이");
            else
            {
                // 설정 창과 같은 디자인의 알림 (못 만들면 예전 팝업)
                System.Action leave = () =>
                {
                    Networking.GameLauncher current = Networking.GameLauncher.Instance;
                    if (current != null) current.LeaveAfterGameOver();
                };
                if (!SettingsMenu.ShowAlert("탈출 성공!", body, "방 목록으로", leave, true))
                    Networking.SystemUI.Alert("탈출 성공!", body, leave, "방 목록으로");
            }
        }

        public static string EpilogueText(int cycle)
        {
            if (RescueZone.Instance != null)
                return cycle + "일째, 구조 헬기가 폐허 마을을 박차고 떠올랐습니다.\n\n"
                     + "[무전] …치직… 관제소다. 전원 탑승 확인. 살아 있었구나.\n"
                     + "[무전] 그 다리를 건너 그 마을을 뚫고 온 건 너희가 처음이다. 집으로 가자, 생존자들.";
            return cycle + "일째, 마지막 트럭이 빛의 문을 넘었습니다.\n\n"
                 + "[무전] …치직… 관제소다. 신호 확인. 살아 있었구나.\n"
                 + "[무전] 부품을 싣고 이 지옥을 뚫고 온 건 너희가 처음이다. 환영한다, 생존자들.";
        }

        // ---------------------------------------------------------------- 대사 / 목표

        /// <summary>낮/밤이 시작될 때 띄우는 무전·일지 대사. 없으면 null.</summary>
        public static string BeatFor(GameManager gm)
        {
            if (gm == null) return null;
            bool night = gm.CurrentPhase == GameManager.GamePhase.Night;
            int c = gm.CurrentCycle;
            bool hasGate = HasEscapeTarget;
            bool heli = RescueZone.Instance != null;

            // 탈출 작전은 모든 생존 조건을 돌파한 뒤(EscapeDay일째)에야 알려 준다. 그전에는 밤마다 주어지는 생존 조건만 이야기한다.
            SurvivalKind kind = SurvivalDirector.KindFor(c);
            string boss = SurvivalDirector.HasBossWave(c) ? " 중간보스까지 섞여 나온다!" : "";

            if (!night)
            {
                // 최종 엔딩 (구조 헬기)
                if (heli && c == EscapeDay)
                    return RadioReady
                        ? "[무전] 모든 밤을 버텼구나! 구조 헬기를 띄울 수 있다. 무전기를 들고 동쪽 바다 건너 폐허 마을 착륙장으로 와라. 다리부터 놈들 천지다… 각오해라."
                        : "[무전] 모든 밤을 버텼구나! 구조 헬기를 띄울 수 있다. 탈출 부품 3종으로 구조 무전기를 조립해서, 동쪽 바다 건너 폐허 마을 착륙장에서 신호를 보내라. (부족: " + MissingParts() + ")";
                if (heli && c > EscapeDay)
                    return "[무전] 헬기는 대기 중이다. 무전기를 들고 폐허 마을 착륙장(빛기둥)으로 와라!";
                if (hasGate && c == EscapeDay)
                    return PartsHave() >= PartIds.Length
                        ? "[무전] 모든 밤을 버텼구나! 탈출 게이트가 열렸다. 부품은 다 실었지? 트럭을 몰아 게이트로 달려라!"
                        : "[무전] 모든 밤을 버텼구나! 탈출 게이트가 열렸다. 하지만 부품이 모자라… 서둘러 만들어라! (부족: " + MissingParts() + ")";
                if (hasGate && c > EscapeDay)
                    return "[무전] 게이트는 아직 열려 있다. 부품을 싣고 달려라!";

                if (c == 1)
                    return "[무전] …치직… 생존자 있나? 날이 저물면 놈들이 몰려온다. 오늘 밤 임무는 '" + SurvivalDirector.Title(kind) + "'. " + SurvivalDirector.Tip(kind);
                return "[일지] " + c + "일째 낮. 오늘 밤 생존 조건은 '" + SurvivalDirector.Title(kind) + "'. " + SurvivalDirector.Tip(kind) + boss;
            }

            return "[무전] 조건 확인: " + SurvivalDirector.Title(kind) + ". " + SurvivalDirector.Detail(kind) + boss;
        }

        /// <summary>탈출 목표 한 줄 (부품 n/3 + 게이트 개방/방향/거리). 게이트가 없으면 null.</summary>
        public static string GoalLine(GameManager gm)
        {
            if (gm == null) return null;
            if (RescueZone.Instance != null) return RescueGoalLine(gm);
            if (EscapeGate.Instance == null) return null;

            int have = PartsHave();
            string parts = "탈출 부품 " + have + "/" + PartIds.Length;
            if (have < PartIds.Length)
            {
                string missing = MissingParts();
                if (!string.IsNullOrEmpty(missing)) parts += " (부족: " + missing + ")";
            }

            if (!GateIsOpen)
            {
                int daysLeft = EscapeDay - gm.CurrentCycle;
                bool night = gm.CurrentPhase == GameManager.GamePhase.Night;
                string when = night && daysLeft <= 1 ? "이 밤이 지나면 게이트가 열려요" : "게이트 개방까지 " + (night ? daysLeft : daysLeft) + "일";
                return when + "  ·  " + parts;
            }

            string where = "";
            if (_instance != null)
            {
                Transform from = _instance.Truck() != null ? _instance.Truck().transform : null;
                if (from != null)
                    where = "  ·  트럭에서 " + Compass(from.position, EscapeGate.Instance.transform.position) + " "
                          + Mathf.RoundToInt(HorizontalDistance(from.position, EscapeGate.Instance.transform.position)) + "m";
            }
            return "게이트 개방! 트럭을 게이트로" + where + "  ·  " + parts;
        }

        /// <summary>구조 헬기 목표 한 줄: 무전기 준비 → 착륙장 방향/거리 → 버티기.</summary>
        private static string RescueGoalLine(GameManager gm)
        {
            int state = RescueDirector.State;
            if (state == 1) return "헬기 도착까지 " + Mathf.CeilToInt(RescueDirector.Remaining) + "초 · 착륙장을 지켜라!";
            if (state >= 2) return "헬기 착륙! 착륙장 안으로 들어가면 탈출";

            string radio = RadioReady ? "구조 무전기 준비됨" : "탈출 부품 " + PartsHave() + "/3 → 구조 무전기 조립";
            if (!GateIsOpen)
            {
                int daysLeft = StoryDirector.EscapeDay - gm.CurrentCycle;
                bool night = gm.CurrentPhase == GameManager.GamePhase.Night;
                string when = night && daysLeft <= 1 ? "이 밤이 지나면 구조 헬기를 부를 수 있어요" : "구조 헬기까지 " + daysLeft + "일";
                return when + "  ·  " + radio;
            }

            string where = "";
            Networking.NetworkPlayer me = Networking.NetworkPlayer.Local;
            if (me != null)
                where = "  ·  " + Compass(me.transform.position, RescueZone.Instance.transform.position) + " "
                      + Mathf.RoundToInt(HorizontalDistance(me.transform.position, RescueZone.Instance.transform.position)) + "m";
            return "폐허 마을 착륙장에서 헬기를 불러라" + where + "  ·  " + radio;
        }

        private static readonly string[] Dirs = { "북", "북동", "동", "남동", "남", "남서", "서", "북서" };

        private static string Compass(Vector3 from, Vector3 to)
        {
            Vector3 d = to - from;
            float angle = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;   // +Z가 북, +X가 동
            int idx = Mathf.RoundToInt(angle / 45f);
            idx = ((idx % 8) + 8) % 8;
            return Dirs[idx] + "쪽";
        }
    }
}
