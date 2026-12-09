using System.Collections.Generic;
using System.Text;
using CraftingSystem;
using Fusion;
using UnityEngine;

namespace LastTruck.Networking
{
    /// <summary>
    /// 개발자 명령 (채팅창에 "/"로 시작하게 입력). 방장만 쓸 수 있다 — 호스트가 실행하고 결과를 모두에게 알린다.
    /// 다른 사람이 입력하면 그 사람에게만 "방장만 쓸 수 있어요"가 간다 (NetworkGameState.RPC_SendChat).
    ///  /help                      명령 목록
    ///  /giveall [개수]            카탈로그의 모든 아이템/무기/도구를 트럭 인벤토리에 넣는다
    ///  /cleartruck                트럭 인벤토리 비우기
    ///  /night [회차]              바로 밤 시작 (회차를 주면 그 밤의 웨이브 구성으로)
    ///  /day [일차]                바로 낮으로 (일차를 주면 그 일차의 낮으로 이동)
    ///  /time [초]                 낮 남은 시간 설정 (낮일 때)
    ///  /weather [맑음|안개|비|폭풍|눈|자동]   날씨 바꾸기 (모두에게)
    ///  /spawn [종류] [수]         내 앞에 좀비 소환 (종류: 워커/탱커/붐버/버서커/빅보이/스나이퍼/타겟터/오염체, 생략하면 이번 밤 구성)
    ///  /killall                   살아 있는 몬스터 모두 처치
    ///  /ending                    엔딩(탈출 성공) 바로 보기 — 게임이 끝난다
    ///  /god [이름]                무적 켜기/끄기 (이름을 빼면 나)
    ///  /heal [이름|all]           체력 가득 (이름을 빼면 나)
    ///  /revive [이름|all]         기절한 사람 살리기
    ///  /hp [이름] 숫자             체력 설정 (0 ~ 최대, 0 = 기절)
    ///  /truckhp [값|n%]           트럭 내구도 설정
    ///  /tp truck                  나를 트럭 옆으로
    ///  /tp 이름                   나를 그 사람 옆으로
    ///  /tp 이름1 이름2|truck      이름1을 이름2(또는 트럭) 옆으로  예) /tp 도현 승재
    ///  /speed [배수]              게임 속도 (혼자 할 때만, 1 = 보통)
    /// </summary>
    public static class DebugCommands
    {
        public const string HelpText =
            "명령: /day [일차], /night [회차], /time [초], /weather [맑음|안개|비|폭풍|눈|자동], /spawn [종류] [수], /killall, " +
            "/god [이름], /heal [이름|all], /revive [이름|all], /hp [이름] <0~최대>, /truckhp [값|n%], /tp truck, /tp 이름, /tp 이름1 이름2, " +
            "/ending, /giveall [개수], /cleartruck, /speed [배수]";

        #region 자동완성 (채팅창이 쓴다)

        /// <summary>명령 이름 / 인자 모양 / 설명 (채팅 자동완성 목록 순서).</summary>
        private static readonly string[][] Commands =
        {
            new[] { "day", "[일차]", "바로 낮으로 (일차로 이동)" },
            new[] { "night", "[회차]", "바로 밤 시작" },
            new[] { "time", "<초>", "낮 남은 시간 설정" },
            new[] { "weather", "<날씨>", "날씨 바꾸기" },
            new[] { "spawn", "[종류] [수]", "내 앞에 좀비 소환" },
            new[] { "killall", "", "몬스터 모두 처치" },
            new[] { "god", "[이름|truck]", "무적 켜기/끄기" },
            new[] { "heal", "[이름|all]", "체력 가득" },
            new[] { "revive", "[이름|all]", "기절한 사람 살리기" },
            new[] { "hp", "[이름] <0~최대>", "체력 설정 (0 = 기절)" },
            new[] { "truckhp", "<값|n%>", "트럭 내구도 설정" },
            new[] { "tp", "<이름|truck> [이름|truck]", "순간이동" },
            new[] { "ending", "", "엔딩 바로 보기 (게임 끝)" },
            new[] { "giveall", "[개수]", "모든 아이템을 트럭에" },
            new[] { "cleartruck", "", "트럭 인벤토리 비우기" },
            new[] { "speed", "<배수>", "게임 속도 (혼자만)" },
            new[] { "help", "", "명령 목록" },
        };

        private static readonly string[] WeatherWords = { "맑음", "안개", "비", "폭풍", "눈", "자동" };
        private static readonly string[] KindWords = { "워커", "탱커", "붐버", "버서커", "빅보이", "스나이퍼", "타겟터", "오염체" };

        /// <summary>자동완성 후보 한 줄: 넣을 글자 + 옆에 흐리게 보일 설명.</summary>
        public struct Suggestion
        {
            public string Text;
            public string Hint;
        }

        /// <summary>
        /// 채팅 입력("/..." )에 맞는 후보. 첫 단어는 명령 이름, 그 뒤는 명령마다 고를 수 있는 값(날씨/좀비 종류/플레이어 이름/truck/all).
        /// usage: 지금 명령의 사용법 (후보가 없을 때 보여 준다). "/"로 시작하지 않으면 빈 목록.
        /// </summary>
        public static List<Suggestion> Suggest(string input, out string usage)
        {
            usage = null;
            var list = new List<Suggestion>();
            if (string.IsNullOrEmpty(input) || input[0] != '/') return list;

            string body = input.Substring(1);
            bool endsWithSpace = body.EndsWith(" ");
            string[] parts = body.Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries);
            int argIndex = endsWithSpace ? parts.Length : parts.Length - 1;   // 지금 쓰는 단어 번호 (0 = 명령 이름)
            string current = endsWithSpace || parts.Length == 0 ? string.Empty : parts[parts.Length - 1].ToLowerInvariant();

            if (argIndex <= 0)
            {
                foreach (string[] c in Commands)
                    if (c[0].StartsWith(current)) list.Add(new Suggestion { Text = c[0], Hint = (c[1].Length > 0 ? c[1] + "  " : "") + c[2] });
                return list;
            }

            string name = parts[0].ToLowerInvariant();
            string[] info = null;
            foreach (string[] c in Commands) if (c[0] == name) { info = c; break; }
            if (info == null) return list;
            usage = "/" + info[0] + (info[1].Length > 0 ? " " + info[1] : "") + "  — " + info[2];

            IEnumerable<string> words = null;
            switch (name)
            {
                case "weather": if (argIndex == 1) words = WeatherWords; break;
                case "spawn": if (argIndex == 1) words = KindWords; break;
                case "god": if (argIndex == 1) words = PlayerWords(true, false); break;
                case "heal":
                case "revive": if (argIndex == 1) words = PlayerWords(false, true); break;
                case "hp": if (argIndex == 1) words = PlayerWords(false, false); break;
                case "tp": if (argIndex <= 2) words = PlayerWords(true, false); break;
            }
            if (words == null) return list;
            foreach (string w in words)
                if (w.ToLowerInvariant().StartsWith(current)) list.Add(new Suggestion { Text = w, Hint = string.Empty });
            return list;
        }

        /// <summary>명령 이름에 인자가 있는가 (자동완성 후 띄어쓰기를 붙일지).</summary>
        public static bool TakesArguments(string name)
        {
            foreach (string[] c in Commands) if (c[0] == name) return c[1].Length > 0;
            return false;
        }

        private static IEnumerable<string> PlayerWords(bool truck, bool all)
        {
            foreach (NetworkPlayer p in NetworkPlayer.All)
                if (p != null && p.Object != null && p.Object.IsValid) yield return p.Nickname.ToString();
            if (truck) yield return "truck";
            if (all) yield return "all";
        }

        #endregion

        #region 무적 (호스트만 기억)

        private static readonly HashSet<PlayerRef> GodPlayers = new HashSet<PlayerRef>();

        /// <summary>호스트: 트럭 무적 (/god truck). TruckInformation.Take_Damage가 본다.</summary>
        public static bool TruckGod { get; private set; }

        /// <summary>호스트: 이 플레이어가 무적인가 (NetworkHealth.ApplyDamage가 본다).</summary>
        public static bool IsGod(PlayerRef player) => player != PlayerRef.None && GodPlayers.Contains(player);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            GodPlayers.Clear();
            TruckGod = false;
            if (Time.timeScale != 1f) Time.timeScale = 1f;
        }

        #endregion

        #region 실행

        /// <summary>호스트: 명령을 실행하고 알릴 문구를 돌려준다 (null이면 알리지 않음). senderRef = 입력한 사람.</summary>
        public static string HostExecute(string command, string sender, PlayerRef senderRef)
        {
            string[] parts = command.Trim().TrimStart('/').Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return null;
            string name = parts[0].ToLowerInvariant();
            string arg1 = parts.Length > 1 ? parts[1] : null;
            string arg2 = parts.Length > 2 ? parts[2] : null;
            int number = arg1 != null && int.TryParse(arg1, out int parsed) ? parsed : 0;

            switch (name)
            {
                case "help":
                case "?":
                    return HelpText;
                case "giveall":
                    return GiveAll(number, sender);
                case "cleartruck":
                    return ClearTruck(sender);
                case "night":
                    return StartNight(number, sender);
                case "day":
                    return StartDay(number, sender);
                case "time":
                    return SetTime(arg1, sender);
                case "weather":
                    return SetWeather(arg1, sender);
                case "spawn":
                    return Spawn(arg1, arg2, sender, senderRef);
                case "killall":
                    return KillAll(sender);
                case "ending":
                    return Ending(sender);
                case "god":
                    return God(arg1, sender, senderRef);
                case "heal":
                    return Heal(arg1, sender, senderRef);
                case "revive":
                    return Revive(arg1, sender, senderRef);
                case "hp":
                    return SetHp(arg1, arg2, sender, senderRef);
                case "truckhp":
                    return TruckHp(arg1, sender);
                case "tp":
                    return Teleport(arg1, arg2, sender, senderRef);
                case "speed":
                    return Speed(arg1, sender);
                default:
                    return $"알 수 없는 명령: /{name} (/help)";
            }
        }

        #endregion

        #region 기존 명령 (아이템 / 밤 / 처치)

        private static TruckInventory FindTruckInventory() => Object.FindFirstObjectByType<TruckInventory>();

        private static string GiveAll(int amount, string sender)
        {
            TruckInventory truck = FindTruckInventory();
            ItemCatalog catalog = ItemCatalog.GetOrCreate();
            if (truck == null || catalog == null) return "트럭 인벤토리를 찾지 못했습니다.";

            int kinds = 0;
            int total = 0;
            foreach (ItemData item in catalog.Items)
            {
                if (item == null) continue;
                int added;
                if (item.HasDurability)
                {
                    // 도구/무기는 한 칸에 하나 → 1개씩 (최대 내구도)
                    added = TruckInventorySync.AddAndCount(truck.Inventory, item, 1, item.maxDurability);
                }
                else
                {
                    int count = amount > 0 ? amount : Mathf.Max(1, item.maxStack);   // 트럭은 칸당 무제한이라 기본은 아이템 한 묶음(99)
                    added = TruckInventorySync.AddAndCount(truck.Inventory, item, Mathf.Max(1, count));
                }
                if (added > 0)
                {
                    kinds++;
                    total += added;
                }
            }

            string full = truck.Inventory.UsedSlotCount >= truck.MaxSlots ? " (트럭 칸이 꽉 차서 일부는 못 넣음)" : string.Empty;
            return $"[개발자] {sender}: 트럭에 아이템 {kinds}종 {total}개를 넣었습니다{full}.";
        }

        private static string ClearTruck(string sender)
        {
            TruckInventory truck = FindTruckInventory();
            if (truck == null) return "트럭 인벤토리를 찾지 못했습니다.";
            truck.Inventory.ReplaceAll(new System.Collections.Generic.List<InventorySlot>());
            return $"[개발자] {sender}: 트럭 인벤토리를 비웠습니다.";
        }

        private static string StartNight(int night, string sender)
        {
            GameManager gm = GameManager.Instance;
            if (gm == null) return "게임 관리자를 찾지 못했습니다.";
            gm.DebugStartNight(night);
            return $"[개발자] {sender}: {gm.CurrentCycle}번째 밤을 시작합니다.";
        }

        private static string KillAll(string sender)
        {
            int count = 0;
            foreach (NetworkMonster monster in Object.FindObjectsByType<NetworkMonster>(FindObjectsSortMode.None))
            {
                NetworkHealth health = monster != null ? monster.GetComponent<NetworkHealth>() : null;
                if (health == null || health.IsDead || !health.HasStateAuthority) continue;
                health.ApplyDamage(health.Current + 1f, monster.transform.position + Vector3.up, false);
                count++;
            }
            return $"[개발자] {sender}: 몬스터 {count}마리를 처치했습니다.";
        }
        #endregion

        #region 낮 / 시간 / 날씨

        private static string StartDay(int day, string sender)
        {
            GameManager gm = GameManager.Instance;
            if (gm == null) return "게임 관리자를 찾지 못했습니다.";
            if (gm.CurrentPhase == GameManager.GamePhase.Night)
            {
                LastTruck.SurvivalDirector.DebugAbortNight();
                MonsterSpawner spawner = Object.FindFirstObjectByType<MonsterSpawner>();
                if (spawner != null) spawner.ClearAllMonsters();
            }
            gm.DebugStartDay(day);
            return $"[개발자] {sender}: {gm.CurrentCycle}일차 낮으로 바꿨습니다.";
        }

        private static string SetTime(string arg, string sender)
        {
            GameManager gm = GameManager.Instance;
            if (gm == null) return "게임 관리자를 찾지 못했습니다.";
            if (string.IsNullOrEmpty(arg) || !float.TryParse(arg, out float seconds) || seconds <= 0f)
                return $"낮 남은 시간: {Mathf.CeilToInt(gm.DayTimeRemaining)}초 (사용법: /time 초)";
            if (!gm.DebugSetDayTime(seconds)) return "지금은 낮이 아니라서 시간을 바꿀 수 없어요. (/day로 낮으로 바꾼 뒤)";
            return $"[개발자] {sender}: 낮 남은 시간을 {Mathf.RoundToInt(seconds)}초로 바꿨습니다.";
        }

        private static string SetWeather(string arg, string sender)
        {
            if (string.IsNullOrEmpty(arg)) return $"지금 날씨: {WeatherDirector.Label(WeatherDirector.Kind)} (사용법: /weather 맑음|안개|비|폭풍|눈|자동)";
            int kind;
            switch (arg.ToLowerInvariant())
            {
                case "맑음": case "clear": kind = (int)WeatherKind.Clear; break;
                case "안개": case "fog": kind = (int)WeatherKind.Fog; break;
                case "비": case "rain": kind = (int)WeatherKind.Rain; break;
                case "폭풍": case "폭풍우": case "storm": kind = (int)WeatherKind.Storm; break;
                case "눈": case "snow":
                    if (!WeatherDirector.SnowAvailable) return "이 맵에서는 눈 연출이 없어요.";
                    kind = (int)WeatherKind.Snow; break;
                case "자동": case "auto": kind = -1; break;
                default: return "날씨 이름: 맑음, 안개, 비, 폭풍, 눈, 자동";
            }
            NetworkGameState state = NetworkGameState.Instance;
            if (state != null) state.HostSetWeather(kind);
            else WeatherDirector.SetOverride(kind < 0 ? (WeatherKind?)null : (WeatherKind)kind);
            return kind < 0
                ? $"[개발자] {sender}: 날씨를 자동(일차 규칙)으로 돌렸습니다."
                : $"[개발자] {sender}: 날씨를 '{WeatherDirector.Label((WeatherKind)kind)}'(으)로 바꿨습니다.";
        }

        private static string Speed(string arg, string sender)
        {
            GameLauncher launcher = GameLauncher.Instance;
            if (launcher != null && launcher.RoomPlayerCount > 1) return "게임 속도는 혼자 할 때만 바꿀 수 있어요 (멀티플레이는 화면끼리 어긋난다).";
            if (string.IsNullOrEmpty(arg) || !float.TryParse(arg, out float scale)) return $"지금 게임 속도: {Time.timeScale:0.##}배 (사용법: /speed 배수)";
            Time.timeScale = Mathf.Clamp(scale, 0.1f, 5f);
            return $"[개발자] {sender}: 게임 속도 {Time.timeScale:0.##}배";
        }

        #endregion

        #region 좀비 / 엔딩 / 트럭

        private static string Spawn(string arg1, string arg2, string sender, PlayerRef senderRef)
        {
            NetworkPlayer me = NetworkPlayer.Find(senderRef) ?? NetworkPlayer.Local;
            if (me == null) return "내 캐릭터를 찾지 못했습니다.";

            MonsterKind? kind = null;
            int count = 1;
            if (!string.IsNullOrEmpty(arg1))
            {
                if (int.TryParse(arg1, out int n)) count = n;
                else
                {
                    kind = ParseKind(arg1);
                    if (kind == null) return "좀비 종류: 워커, 탱커, 붐버, 버서커, 빅보이, 스나이퍼, 타겟터, 오염체";
                    if (!string.IsNullOrEmpty(arg2) && int.TryParse(arg2, out int n2)) count = n2;
                }
            }
            count = Mathf.Clamp(count, 1, 50);

            Transform t = me.transform;
            int made = 0;
            for (int i = 0; i < count; i++)
            {
                // 내 앞 7m를 중심으로 반원 모양으로 흩어 놓는다
                float angle = (count == 1 ? 0f : Mathf.Lerp(-60f, 60f, i / (float)(count - 1))) + Random.Range(-6f, 6f);
                Vector3 dir = Quaternion.Euler(0f, angle, 0f) * t.forward;
                Vector3 pos = GroundAt(t.position + dir * (7f + (i % 3) * 1.5f));
                Vector3 face = new Vector3(-dir.x, 0f, -dir.z);
                Quaternion rot = face.sqrMagnitude > 0.0001f ? Quaternion.LookRotation(face) : Quaternion.identity;
                GameObject go = NetworkMonsterSpawning.Spawn(pos, rot, kind);
                if (go != null) made++;
            }
            if (made == 0) return "좀비를 소환하지 못했습니다. (방장만 가능, 네트워크 몬스터 프리팹 확인)";
            string kindName = kind.HasValue ? MonsterCatalog.Instance.Get(kind.Value).displayName : "이번 밤 구성";
            return $"[개발자] {sender}: {kindName} 좀비 {made}마리를 소환했습니다.";
        }

        private static MonsterKind? ParseKind(string text)
        {
            string t = text.Replace(" ", "").ToLowerInvariant();
            foreach (MonsterKind k in System.Enum.GetValues(typeof(MonsterKind)))
            {
                if (k.ToString().ToLowerInvariant() == t) return k;
                MonsterTypeData data = MonsterCatalog.Instance.Get(k);
                if (data != null && data.kind == k && data.displayName != null && data.displayName.Replace(" ", "").ToLowerInvariant() == t) return k;
            }
            return null;
        }

        private static string Ending(string sender)
        {
            NetworkGameState state = NetworkGameState.Instance;
            if (state != null)
            {
                if (!state.HostForceEnding()) return "이미 게임이 끝났습니다.";
                return $"[개발자] {sender}: 엔딩(탈출 성공)을 띄웁니다.";
            }
            LastTruck.StoryDirector.ShowEnding(true);
            return null;
        }

        private static string TruckHp(string arg, string sender)
        {
            LastTruck.TruckInformation truck = Object.FindFirstObjectByType<LastTruck.TruckInformation>();
            if (truck == null) return "트럭을 찾지 못했습니다.";
            if (string.IsNullOrEmpty(arg))
                return $"트럭 내구도: {Mathf.RoundToInt(truck.CurrentDurability)} / {Mathf.RoundToInt(truck.MaxDurability)} (사용법: /truckhp 값 또는 /truckhp 50%)";
            bool percent = arg.EndsWith("%");
            if (!float.TryParse(arg.TrimEnd('%'), out float value)) return "사용법: /truckhp 값 또는 /truckhp 50%";
            float target = percent ? truck.MaxDurability * value / 100f : value;
            target = Mathf.Clamp(target, 1f, truck.MaxDurability);
            truck.SetDurability(target);
            return $"[개발자] {sender}: 트럭 내구도를 {Mathf.RoundToInt(target)} / {Mathf.RoundToInt(truck.MaxDurability)}(으)로 바꿨습니다.";
        }

        #endregion

        #region 플레이어 (무적 / 회복 / 부활 / 순간이동)

        private static string God(string arg, string sender, PlayerRef senderRef)
        {
            if (!string.IsNullOrEmpty(arg) && IsTruckWord(arg))
            {
                TruckGod = !TruckGod;
                return $"[개발자] {sender}: 트럭 무적 {(TruckGod ? "켬" : "끔")}";
            }
            NetworkPlayer target = string.IsNullOrEmpty(arg) ? NetworkPlayer.Find(senderRef) : FindPlayer(arg, out string error);
            if (target == null) return string.IsNullOrEmpty(arg) ? "내 캐릭터를 찾지 못했습니다." : NotFound(arg);
            bool on = !GodPlayers.Contains(target.Owner);
            if (on) GodPlayers.Add(target.Owner); else GodPlayers.Remove(target.Owner);
            return $"[개발자] {sender}: {target.Nickname} 무적 {(on ? "켬" : "끔")}";
        }

        private static string Heal(string arg, string sender, PlayerRef senderRef)
        {
            List<NetworkPlayer> targets = Targets(arg, senderRef, out string error);
            if (targets == null) return error;
            int n = 0;
            foreach (NetworkPlayer p in targets)
            {
                NetworkHealth h = p != null ? p.GetComponent<NetworkHealth>() : null;
                if (h == null || h.IsDead) continue;
                h.HostHealFull();
                n++;
            }
            return n == 0 ? "회복할 사람이 없어요 (기절한 사람은 /revive)." : $"[개발자] {sender}: {Names(targets)} 체력을 가득 채웠습니다.";
        }

        private static string Revive(string arg, string sender, PlayerRef senderRef)
        {
            List<NetworkPlayer> targets = Targets(arg, senderRef, out string error);
            if (targets == null) return error;
            int n = 0;
            foreach (NetworkPlayer p in targets)
            {
                NetworkHealth h = p != null ? p.GetComponent<NetworkHealth>() : null;
                if (h == null || !h.IsDead) continue;
                h.Revive(1f);
                h.GrantInvincibility(2f);
                n++;
            }
            return n == 0 ? "기절한 사람이 없어요." : $"[개발자] {sender}: 기절한 {n}명을 살렸습니다.";
        }

        private static string SetHp(string arg1, string arg2, string sender, PlayerRef senderRef)
        {
            const string usage = "사용법: /hp 숫자 (나) 또는 /hp 이름 숫자  예) /hp 30, /hp 도현 0 (0 = 기절)";
            if (string.IsNullOrEmpty(arg1)) return usage;

            // 인자가 하나면 내 체력, 둘이면 이름 + 숫자
            string nameText = arg2 != null ? arg1 : null;
            string valueText = arg2 ?? arg1;

            NetworkPlayer target;
            if (nameText == null)
            {
                target = NetworkPlayer.Find(senderRef) ?? NetworkPlayer.Local;
                if (target == null) return "내 캐릭터를 찾지 못했습니다.";
            }
            else
            {
                target = FindPlayer(nameText, out _);
                if (target == null) return NotFound(nameText);
            }

            NetworkHealth h = target.GetComponent<NetworkHealth>();
            if (h == null || h.Object == null || !h.Object.IsValid) return $"{target.Nickname}님의 체력을 찾지 못했습니다.";
            int max = Mathf.RoundToInt(h.Max);

            if (!float.TryParse(valueText, out float value))
                return $"'{valueText}'은(는) 숫자가 아니에요. {usage}";
            if (value < 0f)
                return $"체력은 0보다 작게 할 수 없어요. (0 ~ {max})";
            if (value > h.Max + 0.001f)
                return $"체력은 최대 체력({max})보다 크게 할 수 없어요. (0 ~ {max})";

            h.HostSetHealth(value);
            if (value <= 0f)
                return $"[개발자] {sender}: {target.Nickname} 체력을 0으로 → 기절";
            return $"[개발자] {sender}: {target.Nickname} 체력을 {Mathf.RoundToInt(value)} / {max}(으)로 바꿨습니다.";
        }

        private static string Teleport(string arg1, string arg2, string sender, PlayerRef senderRef)
        {
            if (string.IsNullOrEmpty(arg1)) return "사용법: /tp truck, /tp 이름, /tp 이름1 이름2 (이름1을 이름2 옆으로), /tp 이름 truck";

            NetworkPlayer mover;
            string destText;
            if (string.IsNullOrEmpty(arg2)) { mover = NetworkPlayer.Find(senderRef); destText = arg1; }
            else { mover = FindPlayer(arg1, out _); destText = arg2; if (mover == null) return NotFound(arg1); }
            if (mover == null) return "내 캐릭터를 찾지 못했습니다.";
            if (mover.IsSeated) return $"{mover.Nickname}님이 트럭에 타고 있어요. 내린 뒤에 옮길 수 있어요.";

            Vector3 spot;
            string destName;
            if (IsTruckWord(destText))
            {
                LastTruck.TruckInformation truck = Object.FindFirstObjectByType<LastTruck.TruckInformation>();
                if (truck == null) return "트럭을 찾지 못했습니다.";
                spot = GroundAt(truck.transform.position - truck.transform.forward * 5f);
                destName = "트럭";
            }
            else
            {
                NetworkPlayer dest = FindPlayer(destText, out _);
                if (dest == null) return NotFound(destText);
                if (dest == mover) return "자기 자신에게는 순간이동할 수 없어요.";
                Transform dt = dest.IsSeated && NetworkTruck.TruckTransform != null ? NetworkTruck.TruckTransform : dest.transform;
                Vector3 side = dest.IsSeated ? -dt.forward * 5f : dt.right * 1.5f;
                spot = GroundAt(dt.position + side);
                destName = dest.Nickname.ToString();
            }

            var controller = mover.GetComponent<NetworkCharacterController>();
            if (controller == null) return "캐릭터를 옮기지 못했습니다.";
            controller.Teleport(spot, mover.transform.rotation);
            return $"[개발자] {sender}: {mover.Nickname} → {destName} 옆으로 순간이동";
        }

        private static bool IsTruckWord(string text)
        {
            string t = text.ToLowerInvariant();
            return t == "truck" || t == "트럭";
        }

        /// <summary>닉네임으로 찾기: 똑같은 이름 → 앞부분이 같은 이름 → 이름에 들어 있음 (하나만 맞을 때). "나"/"me" = 입력한 사람은 따로 처리.</summary>
        private static NetworkPlayer FindPlayer(string text, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(text)) return null;
            string t = text.Trim().ToLowerInvariant();
            if (t == "나" || t == "me")
                return NetworkPlayer.Local;

            NetworkPlayer prefix = null, contains = null;
            int prefixCount = 0, containsCount = 0;
            foreach (NetworkPlayer p in NetworkPlayer.All)
            {
                if (p == null || p.Object == null || !p.Object.IsValid) continue;
                string n = p.Nickname.ToString().ToLowerInvariant();
                if (n == t) return p;
                if (n.StartsWith(t)) { prefix = p; prefixCount++; }
                else if (n.Contains(t)) { contains = p; containsCount++; }
            }
            if (prefixCount == 1) return prefix;
            if (prefixCount == 0 && containsCount == 1) return contains;
            if (prefixCount + containsCount > 1) error = $"'{text}'에 맞는 사람이 여러 명이에요. 이름을 더 길게 써 주세요.";
            return null;
        }

        private static string NotFound(string text)
        {
            FindPlayer(text, out string error);
            if (!string.IsNullOrEmpty(error)) return error;
            var sb = new StringBuilder();
            foreach (NetworkPlayer p in NetworkPlayer.All)
            {
                if (p == null) continue;
                if (sb.Length > 0) sb.Append(", ");
                sb.Append(p.Nickname);
            }
            return $"'{text}' 플레이어를 찾지 못했어요. (지금 있는 사람: {sb})";
        }

        /// <summary>대상 목록: 비우면 나, "all"/"모두"면 전원, 아니면 이름. 못 찾으면 null + error.</summary>
        private static List<NetworkPlayer> Targets(string arg, PlayerRef senderRef, out string error)
        {
            error = null;
            var list = new List<NetworkPlayer>();
            if (string.IsNullOrEmpty(arg))
            {
                NetworkPlayer me = NetworkPlayer.Find(senderRef) ?? NetworkPlayer.Local;
                if (me == null) { error = "내 캐릭터를 찾지 못했습니다."; return null; }
                list.Add(me);
                return list;
            }
            string t = arg.ToLowerInvariant();
            if (t == "all" || t == "모두" || t == "전원")
            {
                foreach (NetworkPlayer p in NetworkPlayer.All) if (p != null) list.Add(p);
                return list;
            }
            NetworkPlayer one = FindPlayer(arg, out _);
            if (one == null) { error = NotFound(arg); return null; }
            list.Add(one);
            return list;
        }

        private static string Names(List<NetworkPlayer> players)
        {
            if (players.Count > 1) return "모두의";
            return players.Count == 1 && players[0] != null ? players[0].Nickname.ToString() + "의" : "";
        }

        /// <summary>그 자리 바닥 위 (못 찾으면 그대로).</summary>
        private static Vector3 GroundAt(Vector3 position)
        {
            if (Physics.Raycast(position + Vector3.up * 20f, Vector3.down, out RaycastHit hit, 60f, ~0, QueryTriggerInteraction.Ignore))
                return hit.point + Vector3.up * 0.3f;
            return position + Vector3.up * 0.3f;
        }

        #endregion
    }
}
