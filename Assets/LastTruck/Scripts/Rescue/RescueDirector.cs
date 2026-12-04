using System.Collections.Generic;
using CraftingSystem;
using Fusion;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.UIElements;

namespace LastTruck
{
    /// <summary>
    /// 최종 엔딩: 구조 무전기 → 폐허 마을 헬기 착륙장 → 구조 헬기.
    ///
    ///  1) 가는 길: 본토 동쪽 끝에서 바다를 건너는 다리, 그 너머 폐허 마을 골목마다 좀비가 잠복해 있다(RescueZone.lurkerSpots).
    ///     누군가 다리 근처(230m)에 오면 호스트가 깔아 두고, 매일 아침 죽은 자리를 다시 채운다.
    ///  2) 부르기: 구조 무전기를 든 사람이 착륙장 안에 2.5초 서 있으면 무전이 나가고 헬기가 출발한다 (EscapeDay일째 낮부터).
    ///  3) 버티기: 헬기 도착까지 6웨이브(웨이브마다 30초). 마을 곳곳(RescueZone.siegeSpawns)에서 2~3방향으로 몰려오고, 웨이브가 갈수록 많아지고 뛰는 좀비가 늘어난다.
    ///     착륙장 둘레 방어선(RescueZone.HoldRadius) 안에 살아 있는 사람이 아무도 없으면 헬기가 오지 않는다(카운트다운 멈춤) → 도망 다닐 수 없고 그 자리에서 처리하며 버텨야 한다.
    ///  4) 탈출: 헬기가 내려앉으면(9초) 착륙장 안에 살아 있는 사람이 있는 순간 모두 탈출 → 엔딩 (NetworkGameState.Escaped).
    ///
    /// 진행 상태는 NetworkGameState(RescueState/RescueRemaining, 호스트가 정함)로 모두에게 같게 보인다.
    /// 헬기/연출/HUD는 각자 화면에서 그 상태를 보고 그린다.
    /// </summary>
    public class RescueDirector : MonoBehaviour
    {
        public const int WaveCount = 6;
        public const float WaveSeconds = 30f;
        public const float InboundSeconds = WaveCount * WaveSeconds;   // 3분
        public const float LandSeconds = 9f;
        private const float CallHoldSeconds = 2.5f;
        private const float WakeDistance = 230f;
        private const float LurkerRunnerSpeed = 6.6f;

        // ---- 웨이브 구성 (웨이브 1~6). 인원이 많을수록 수가 늘어난다 (PlayerScale).
        private static readonly int[] WaveSize = { 9, 12, 15, 18, 22, 26 };
        private static readonly float[] WaveRunner = { 0.30f, 0.40f, 0.45f, 0.50f, 0.55f, 0.60f };    // 뛰는 좀비 비율
        private static readonly float[] WaveBerserk = { 0.10f, 0.12f, 0.15f, 0.18f, 0.20f, 0.20f };
        private static readonly float[] WaveTank = { 0f, 0f, 0.05f, 0.06f, 0.08f, 0.10f };
        private static readonly int[] WaveFronts = { 2, 2, 2, 3, 3, 4 };                               // 몰려오는 방향 수
        private const float BurstInterval = 1.1f;          // 웨이브 안에서 몇 마리씩 나오는 간격
        private const float RunnerSpeedMin = 6.2f, RunnerSpeedMax = 7.4f;
        private const float HunterDetect = 120f;

        private static RescueDirector _instance;
        private static int _localState;          // 네트워크 상태가 없을 때(오프라인)만 쓴다
        private static float _localRemaining;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (_instance != null) return;
            var go = new GameObject("RescueDirector");
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<RescueDirector>();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() { _instance = null; _localState = 0; _localRemaining = 0f; }

        // ================================================================ 상태 조회

        private static Networking.NetworkGameState Net
        {
            get
            {
                Networking.NetworkGameState s = Networking.NetworkGameState.Instance;
                return s != null && s.Object != null && s.Object.IsValid ? s : null;
            }
        }

        /// <summary>0 없음, 1 헬기 오는 중, 2 착륙 중, 3 착륙함.</summary>
        public static int State => Net != null ? Net.RescueState : _localState;
        /// <summary>도착(또는 착륙)까지 남은 초.</summary>
        public static float Remaining => Net != null ? Net.RescueRemaining : _localRemaining;
        private static bool IsHost => Net != null ? Net.HasStateAuthority : !Networking.GameLauncher.IsOnlineSession;

        private static void SetState(int state, float remaining)
        {
            if (Net != null) { if (!Net.HasStateAuthority) return; Net.RescueState = state; Net.RescueRemaining = remaining; }
            else { _localState = state; _localRemaining = remaining; }
        }

        /// <summary>탈출: 헬기가 착륙했고, 착륙장 안에 살아 있는 사람이 있다 (호스트/싱글이 판정).</summary>
        public static bool EscapeConditionMet()
        {
            RescueZone zone = RescueZone.Instance;
            if (zone == null || State != 3) return false;
            foreach (Networking.NetworkPlayer p in Networking.NetworkPlayer.All)
                if (p != null && p.IsAlive && Flat(p.transform.position, zone.transform.position) <= RescueZone.Radius * 1.25f) return true;
            return false;
        }

        // ================================================================ 호스트: 부르기

        /// <summary>호스트: source가 무전기로 헬기를 불렀다. 조건(착륙장 안, 탈출일, 아직 안 부름)을 다시 확인한다.</summary>
        public static void HostStartRescue(PlayerRef source)
        {
            RescueZone zone = RescueZone.Instance;
            if (zone == null || State != 0 || !StoryDirector.GateIsOpen) return;
            Networking.NetworkPlayer caller = Networking.NetworkPlayer.Find(source);
            if (caller == null || Flat(caller.transform.position, zone.transform.position) > RescueZone.Radius * 1.5f) return;
            BeginRescue();
        }

        private static void BeginRescue()
        {
            SetState(1, InboundSeconds);
            if (_instance != null) _instance.ResetWaves(true);
        }

        /// <summary>착륙장 둘레 방어선 안에 살아 있는 사람이 있는가 (없으면 헬기 카운트다운이 멈춘다). 모든 화면에서 같은 값.</summary>
        public static bool DefenseHeld()
        {
            RescueZone zone = RescueZone.Instance;
            if (zone == null) return false;
            foreach (Networking.NetworkPlayer p in Networking.NetworkPlayer.All)
                if (p != null && p.IsAlive && Flat(p.transform.position, zone.transform.position) <= RescueZone.HoldRadius) return true;
            return false;
        }

        /// <summary>지금 웨이브 (0부터, 헬기가 내려오는 중/착륙 뒤는 WaveCount = 마지막 돌격).</summary>
        public static int CurrentWave(int state, float remaining)
        {
            if (state >= 2) return WaveCount;
            if (state != 1) return -1;
            return Mathf.Clamp(Mathf.FloorToInt((InboundSeconds - remaining) / WaveSeconds), 0, WaveCount - 1);
        }

        // ================================================================ 매 프레임

        private GameManager _gm;
        private int _lastCycle = -1;

        private void Update()
        {
            GameManager gm = GameManager.Instance;
            if (gm == null || gm.IsWaitingForNetworkStart)
            {
                HideHud();
                HideHeli();
                return;
            }
            if (gm != _gm)
            {
                // 새 게임: 기록을 지운다
                _gm = gm;
                _lastCycle = -1;
                _lurkers.Clear();
                _siege.Clear();
                _shownState = 0;
                _shownWave = -1;
                ResetWaves(false);
                if (Net == null) { _localState = 0; _localRemaining = 0f; }
            }

            float dt = Time.deltaTime;
            RescueZone zone = RescueZone.Instance;
            if (zone == null) { HideHud(); return; }

            if (IsHost && !Networking.NetworkGameState.IsGameOver && !Networking.NetworkGameState.IsHeld) HostTick(gm, zone, dt);
            ClientTick(gm, zone, dt);
        }

        // ================================================================ 호스트: 진행 / 좀비

        private struct Lurker { public Vector3 pos; public int kind; public float speed; public Networking.NetworkMonster alive; }
        private readonly List<Lurker> _lurkers = new List<Lurker>();
        private readonly List<Networking.NetworkMonster> _siege = new List<Networking.NetworkMonster>();
        private bool _lurkersPlaced;
        private float _siegeNext;
        private float _nextLurkCheck;

        private void HostTick(GameManager gm, RescueZone zone, float dt)
        {
            // 진행: 방어선 안에 아무도 없으면 헬기가 오지 않는다 (카운트다운 멈춤)
            int state = State;
            float rem = Remaining;
            bool held = DefenseHeld();
            if (state == 1)
            {
                if (held) rem -= dt;
                if (rem <= 0f) SetState(2, LandSeconds); else SetState(1, rem);
            }
            else if (state == 2)
            {
                if (held) rem -= dt;
                if (rem <= 0f) SetState(3, 0f); else SetState(2, rem);
            }

            // 마을 잠복 좀비: 누군가 다리 근처에 오면 깔고, 매일 아침 빈자리를 채운다
            if (Time.time >= _nextLurkCheck)
            {
                _nextLurkCheck = Time.time + 1f;
                if (_lurkers.Count == 0) BuildLurkerList(zone);
                bool near = AnyPlayerWithin(zone.bridgeStart, WakeDistance) || AnyPlayerWithin(zone.transform.position, WakeDistance + 120f);
                bool newDay = gm.CurrentCycle != _lastCycle && gm.CurrentPhase == GameManager.GamePhase.Day;
                if (near && (!_lurkersPlaced || newDay))
                {
                    _lurkersPlaced = true;
                    _lastCycle = gm.CurrentCycle;
                    FillLurkers();
                }
            }

            // 헬기를 기다리는 동안: 웨이브로 몰려온다
            if (state >= 1) HostSiege(zone, state, rem, held);
        }

        private void BuildLurkerList(RescueZone zone)
        {
            _lurkers.Clear();
            if (zone.lurkerSpots == null) return;
            Vector3 pad = zone.transform.position;
            for (int i = 0; i < zone.lurkerSpots.Length; i++)
            {
                Vector3 p = zone.lurkerSpots[i];
                float toPad = Flat(p, pad);
                // 착륙장에 가까울수록 센 놈들: 버서커/탱커가 섞이고, 다리 위와 골목에는 뛰는 좀비
                int kind = (int)Networking.MonsterKind.Walker;
                float speed = 0f;
                if (toPad < 60f && i % 4 == 0) kind = (int)Networking.MonsterKind.Tank;
                else if (toPad < 90f && i % 3 == 0) kind = (int)Networking.MonsterKind.Berserker;
                else if (i % 5 == 0) speed = LurkerRunnerSpeed;
                _lurkers.Add(new Lurker { pos = p, kind = kind, speed = speed });
            }
        }

        private void FillLurkers()
        {
            for (int i = 0; i < _lurkers.Count; i++)
            {
                Lurker l = _lurkers[i];
                if (IsAlive(l.alive)) continue;
                if (AnyPlayerWithin(l.pos, 30f)) continue;   // 눈앞에서 갑자기 생기지 않게
                if (!NavMesh.SamplePosition(l.pos, out NavMeshHit hit, 4f, NavMesh.AllAreas)) continue;
                GameObject go = Networking.NetworkMonsterSpawning.Spawn(hit.position, Quaternion.Euler(0f, Random.Range(0f, 360f), 0f),
                    (Networking.MonsterKind)l.kind, 1f, 1f, 1.18f, false);
                Networking.NetworkMonster m = go != null ? go.GetComponent<Networking.NetworkMonster>() : null;
                if (m != null) m.HostMakeLurker(hit.position, l.speed);
                l.alive = m;
                _lurkers[i] = l;
            }
        }

        // ---- 웨이브 (호스트)
        private int _hostWave = -1;          // 지금 내보내는 웨이브
        private int _waveQuota;              // 이번 웨이브에서 아직 안 나온 수
        private readonly List<float> _fronts = new List<float>();   // 이번 웨이브가 몰려오는 방향(착륙장 기준 각도, 도)

        private void ResetWaves(bool calling)
        {
            _hostWave = -1;
            _waveQuota = 0;
            _siegeNext = 0f;
            _fronts.Clear();
            // 무전 소리를 듣고 마을에 숨어 있던 놈들도 착륙장으로 깨어난다
            RescueZone zone = RescueZone.Instance;
            if (!calling || zone == null) return;
            for (int i = 0; i < _lurkers.Count; i++)
            {
                Networking.NetworkMonster m = _lurkers[i].alive;
                if (IsAlive(m) && Flat(m.transform.position, zone.transform.position) < 110f)
                    m.HostMakeHunter(zone.transform.position, HunterDetect, 1f);
            }
        }

        private static int AlivePlayers()
        {
            int n = 0;
            foreach (Networking.NetworkPlayer p in Networking.NetworkPlayer.All) if (p != null && p.IsAlive) n++;
            return Mathf.Max(1, n);
        }

        private void HostSiege(RescueZone zone, int state, float remaining, bool held)
        {
            _siege.RemoveAll(m => !IsAlive(m));
            if (zone.siegeSpawns == null || zone.siegeSpawns.Length == 0) return;

            int players = AlivePlayers();
            float scale = 0.75f + 0.25f * players;              // 1명 1.0 / 2명 1.25 / 4명 1.75
            int maxAlive = 18 + 6 * players;                    // 동시에 덤비는 수 상한: 1명 24 / 4명 42

            // 웨이브가 바뀌면: 새 수를 더하고, 몰려올 방향을 다시 고른다
            int wave = CurrentWave(state, remaining);
            if (wave != _hostWave)
            {
                _hostWave = wave;
                int idx = Mathf.Min(wave, WaveCount - 1);
                int size = wave >= WaveCount ? 14 : WaveSize[idx];   // 착륙 중 마지막 돌격
                _waveQuota = Mathf.Min(_waveQuota, 6) + Mathf.RoundToInt(size * scale);
                PickFronts(zone, wave >= WaveCount ? 4 : WaveFronts[idx]);
                _siegeNext = 0f;
            }

            // 방어선을 비우면 웨이브는 다 나와도 뛰는 놈들이 계속 뒤쫓는다 (멀리 도망가도 소용없다)
            if (_waveQuota <= 0 && !held && state <= 2) _waveQuota = 2;
            if (_waveQuota <= 0 || Time.time < _siegeNext) return;
            _siegeNext = Time.time + BurstInterval * Random.Range(0.8f, 1.25f);
            if (_siege.Count >= maxAlive) return;

            int w = Mathf.Min(Mathf.Max(wave, 0), WaveCount - 1);
            int burst = Mathf.Min(_waveQuota, Random.Range(2, 4) + (w >= 3 ? 1 : 0));
            Vector3 pad = zone.transform.position;
            for (int n = 0; n < burst && _siege.Count < maxAlive; n++)
            {
                Vector3 p = PickSpawn(zone);
                if (AnyPlayerWithin(p, 14f)) continue;
                if (!NavMesh.SamplePosition(p + Random.insideUnitSphere * 3f, out NavMeshHit hit, 5f, NavMesh.AllAreas)) continue;

                float r = Random.value;
                Networking.MonsterKind kind = Networking.MonsterKind.Walker;
                float run = 0f;
                if (r < WaveTank[w]) kind = Networking.MonsterKind.Tank;
                else if (r < WaveTank[w] + WaveBerserk[w]) kind = Networking.MonsterKind.Berserker;
                else if (r < WaveTank[w] + WaveBerserk[w] + WaveRunner[w] || !held) run = Random.Range(RunnerSpeedMin, RunnerSpeedMax);

                Quaternion face = Quaternion.LookRotation(Vector3.ProjectOnPlane(pad - hit.position, Vector3.up).normalized + Vector3.forward * 0.001f);
                GameObject go = Networking.NetworkMonsterSpawning.Spawn(hit.position, face, kind, 1f, 1f, 1.18f, false);
                Networking.NetworkMonster m = go != null ? go.GetComponent<Networking.NetworkMonster>() : null;
                if (m == null) continue;
                m.HostMakeHunter(pad, HunterDetect, 1.05f, run);
                _siege.Add(m);
                _waveQuota--;
            }
        }

        /// <summary>이번 웨이브가 몰려올 방향 count개 (서로 너무 붙지 않게).</summary>
        private void PickFronts(RescueZone zone, int count)
        {
            _fronts.Clear();
            Vector3 pad = zone.transform.position;
            for (int tries = 0; tries < 40 && _fronts.Count < count; tries++)
            {
                Vector3 s = zone.siegeSpawns[Random.Range(0, zone.siegeSpawns.Length)];
                float a = Mathf.Atan2(s.z - pad.z, s.x - pad.x) * Mathf.Rad2Deg;
                bool close = false;
                foreach (float f in _fronts) if (Mathf.Abs(Mathf.DeltaAngle(f, a)) < 360f / (count + 1) * 0.8f) { close = true; break; }
                if (!close) _fronts.Add(a);
            }
        }

        /// <summary>몰려올 방향 중 하나에 가까운 출현 자리 (방향이 없으면 아무 데나).</summary>
        private Vector3 PickSpawn(RescueZone zone)
        {
            Vector3[] spawns = zone.siegeSpawns;
            if (_fronts.Count == 0 || Random.value < 0.15f) return spawns[Random.Range(0, spawns.Length)];
            float front = _fronts[Random.Range(0, _fronts.Count)];
            Vector3 pad = zone.transform.position;
            int best = 0;
            float bestScore = float.MaxValue;
            for (int i = 0; i < spawns.Length; i++)
            {
                float a = Mathf.Atan2(spawns[i].z - pad.z, spawns[i].x - pad.x) * Mathf.Rad2Deg;
                float score = Mathf.Abs(Mathf.DeltaAngle(front, a)) + Random.Range(0f, 25f);
                if (score < bestScore) { bestScore = score; best = i; }
            }
            return spawns[best];
        }

        private static bool IsAlive(Networking.NetworkMonster m)
        {
            if (m == null || m.Object == null || !m.Object.IsValid) return false;
            Networking.NetworkHealth h = m.GetComponent<Networking.NetworkHealth>();
            return h == null || !h.IsDead;
        }

        private static bool AnyPlayerWithin(Vector3 p, float r)
        {
            foreach (Networking.NetworkPlayer pl in Networking.NetworkPlayer.All)
                if (pl != null && Flat(pl.transform.position, p) < r) return true;
            return false;
        }

        private static float Flat(Vector3 a, Vector3 b) { a.y = 0f; b.y = 0f; return Vector3.Distance(a, b); }

        // ================================================================ 모든 화면: 부르기 / 연출 / HUD

        private int _shownState;
        private int _shownWave = -1;
        private bool _wasHeld = true;
        private float _shownRemaining = -1f;
        private float _hold;
        private float _requestCooldown;

        private void ClientTick(GameManager gm, RescueZone zone, float dt)
        {
            int state = State;
            float rem = Remaining;
            AnnounceChanges(state, rem);

            Networking.NetworkPlayer me = Networking.NetworkPlayer.Local;
            float myDist = me != null ? Flat(me.transform.position, zone.transform.position) : 9999f;
            bool inZone = me != null && me.IsAlive && myDist <= RescueZone.Radius;

            // ---- 부르기 (아직 안 불렀고, 내가 착륙장 안에 있을 때)
            string prompt = null;
            float holdProgress = -1f;
            _requestCooldown -= dt;
            if (state == 0 && inZone)
            {
                ItemData radio = ItemCatalog.GetOrCreate()?.GetItem(ItemIds.RescueRadio);
                PlayerInventory bag = me.GetComponent<PlayerInventory>();
                bool hasRadio = radio != null && bag != null && (bag.GetItemCount(radio) > 0 || (bag.Pouch != null && bag.Pouch.GetItemCount(radio) > 0));
                if (!StoryDirector.GateIsOpen)
                {
                    prompt = "관제소 헬기는 " + StoryDirector.EscapeDay + "일째 낮부터 뜰 수 있어요";
                    _hold = 0f;
                }
                else if (!hasRadio)
                {
                    prompt = "구조 무전기가 있어야 헬기를 부를 수 있어요 (탈출 부품 3종으로 조립)";
                    _hold = 0f;
                }
                else if (_requestCooldown <= 0f)
                {
                    _hold += dt;
                    holdProgress = Mathf.Clamp01(_hold / CallHoldSeconds);
                    prompt = "구조 무전기로 신호를 보내는 중…";
                    if (_hold >= CallHoldSeconds)
                    {
                        _hold = 0f;
                        _requestCooldown = 3f;
                        if (bag.GetItemCount(radio) > 0) bag.RemoveItem(radio, 1); else bag.Pouch.RemoveItem(radio, 1);
                        if (Net != null) Net.RequestRescue();
                        else BeginRescue();
                        Audio.Sfx.Play("bell", 1f, 0.8f, 0.5f);
                    }
                }
            }
            else _hold = 0f;

            if (state == 3 && !inZone && me != null && me.IsAlive)
                prompt = "헬기에 타세요! 착륙장 안으로 (" + Mathf.RoundToInt(myDist) + "m)";

            // 방어선: 비우면 헬기가 오지 않는다
            bool held = state != 1 && state != 2 || DefenseHeld();
            if ((state == 1 || state == 2) && me != null && me.IsAlive && myDist > RescueZone.HoldRadius)
            {
                int back = Mathf.CeilToInt(myDist - RescueZone.HoldRadius);
                prompt = held ? "방어선 밖이에요! 착륙장 쪽으로 돌아가세요 (" + back + "m)"
                              : "방어선이 비었어요! 아무도 없으면 헬기가 오지 않아요 (" + back + "m)";
            }
            if (state >= 1 && state <= 2 && _wasHeld && !held)
                LastTruckHud.ShowRadio("[무전] 착륙장이 비었다! 아무도 없으면 내려갈 수 없다, 돌아가!");
            _wasHeld = held;

            UpdateHud(state, rem, myDist, prompt, holdProgress, held);
            UpdateHeli(zone, state, rem, dt);
        }

        private void AnnounceChanges(int state, float rem)
        {
            if (state != _shownState)
            {
                if (state == 1 && _shownState == 0)
                {
                    LastTruckHud.ShowRadio("[무전] …치직… 신호 잡았다! 구조 헬기 출발, 3분 버텨라! 착륙장 둘레 빨간 표지 안을 지켜야 내려갈 수 있다. 무전 소리에 놈들이 몰려온다!");
                    _shownWave = 0;
                }
                else if (state == 2)
                    LastTruckHud.ShowRadio("[무전] 내려간다! 마지막이다, 착륙장을 지켜!");
                else if (state == 3)
                {
                    LastTruckHud.ShowRadio("[무전] 문 열었다! 모두 착륙장으로! 지금이다!");
                    Audio.Sfx.Play("notify_done", 1f, 1f, 0.5f);
                }
                _shownState = state;
            }
            // 웨이브가 바뀔 때 (첫 웨이브는 출발 무전이 대신한다)
            int wave = CurrentWave(state, rem);
            if (state == 1 && wave > _shownWave && _shownWave >= 0)
            {
                _shownWave = wave;
                LastTruckHud.ShowRadio(WaveLine(wave));
                Audio.Sfx.Play("bell", 0.9f, 0.6f, 0.4f);
            }
            if (state == 1 && _shownRemaining > 12f && rem <= 12f) LastTruckHud.ShowRadio("[무전] 헬기가 보인다! 조금만 더!");
            _shownRemaining = state == 1 ? rem : -1f;
        }

        private static string WaveLine(int wave)
        {
            switch (wave)
            {
                case 1: return "[무전] 웨이브 2/6 — 다음 무리가 온다! 뛰는 놈들이 섞였다!";
                case 2: return "[무전] 웨이브 3/6 — 덩치 큰 놈이 보인다! 탄약 아껴라!";
                case 3: return "[무전] 웨이브 4/6 — 세 방향에서 온다! 등 맞대고 버텨!";
                case 4: return "[무전] 웨이브 5/6 — 절반 넘었다! 놈들이 미쳐 날뛴다!";
                default: return "[무전] 마지막 웨이브! 사방에서 몰려온다, 30초만 버텨라!";
            }
        }

        // ================================================================ HUD

        private const string SettingsPath = "UI/LastTruckHudPanelSettings";
        private VisualElement _hudRoot, _barBox, _barFill, _promptBox, _promptFill;
        private Label _barLabel, _promptLabel;
        private bool _hudBuilt;

        private bool EnsureHud()
        {
            if (_hudBuilt) return true;
            PanelSettings settings = Resources.Load<PanelSettings>(SettingsPath);
            if (settings == null) return false;
            var doc = gameObject.AddComponent<UIDocument>();
            doc.panelSettings = settings;
            doc.sortingOrder = 6;
            _hudRoot = doc.rootVisualElement;
            _hudRoot.pickingMode = PickingMode.Ignore;
            _hudRoot.style.position = Position.Absolute;
            _hudRoot.style.left = 0; _hudRoot.style.right = 0; _hudRoot.style.top = 0; _hudRoot.style.bottom = 0;
            StyleFontDefinition? font = LastTruckHud.SharedFont;

            // 위쪽: 헬기 도착까지 (밤 경고 자리와 같은 높이)
            _barBox = new VisualElement { pickingMode = PickingMode.Ignore };
            _barBox.style.position = Position.Absolute;
            _barBox.style.top = 262; _barBox.style.width = 560;
            _barBox.style.left = new Length(50f, LengthUnit.Percent); _barBox.style.marginLeft = -280;
            _barBox.style.display = DisplayStyle.None;
            _barLabel = MakeLabel(26, new Color(1f, 0.9f, 0.7f), font);
            _barBox.Add(_barLabel);
            var track = new VisualElement { pickingMode = PickingMode.Ignore };
            track.style.height = 14; track.style.marginTop = 4;
            track.style.backgroundColor = new Color(0.05f, 0.06f, 0.1f, 0.85f);
            Round(track, 7);
            track.style.borderTopWidth = track.style.borderBottomWidth = track.style.borderLeftWidth = track.style.borderRightWidth = 2;
            track.style.borderTopColor = track.style.borderBottomColor = track.style.borderLeftColor = track.style.borderRightColor = new Color(1f, 0.8f, 0.45f, 0.9f);
            _barFill = new VisualElement { pickingMode = PickingMode.Ignore };
            _barFill.style.height = new Length(100f, LengthUnit.Percent);
            _barFill.style.backgroundColor = new Color(1f, 0.62f, 0.25f);
            Round(_barFill, 5);
            track.Add(_barFill);
            _barBox.Add(track);
            _hudRoot.Add(_barBox);

            // 가운데 아래: 안내 (+ 신호 보내는 진행)
            _promptBox = new VisualElement { pickingMode = PickingMode.Ignore };
            _promptBox.style.position = Position.Absolute;
            _promptBox.style.top = new Length(64f, LengthUnit.Percent);
            _promptBox.style.left = 0; _promptBox.style.right = 0;
            _promptBox.style.alignItems = Align.Center;
            _promptBox.style.display = DisplayStyle.None;
            _promptLabel = MakeLabel(24, new Color(1f, 0.95f, 0.85f), font);
            _promptLabel.style.backgroundColor = new Color(0.04f, 0.04f, 0.08f, 0.78f);
            _promptLabel.style.paddingLeft = 20; _promptLabel.style.paddingRight = 20; _promptLabel.style.paddingTop = 6; _promptLabel.style.paddingBottom = 6;
            Round(_promptLabel, 18);
            _promptBox.Add(_promptLabel);
            var ptrack = new VisualElement { pickingMode = PickingMode.Ignore };
            ptrack.style.width = 320; ptrack.style.height = 10; ptrack.style.marginTop = 6;
            ptrack.style.backgroundColor = new Color(0.05f, 0.06f, 0.1f, 0.85f);
            Round(ptrack, 5);
            _promptFill = new VisualElement { pickingMode = PickingMode.Ignore };
            _promptFill.style.height = new Length(100f, LengthUnit.Percent);
            _promptFill.style.backgroundColor = new Color(0.45f, 0.95f, 0.55f);
            Round(_promptFill, 5);
            ptrack.Add(_promptFill);
            _promptBox.Add(ptrack);
            _hudRoot.Add(_promptBox);

            _hudBuilt = true;
            return true;
        }

        private void UpdateHud(int state, float rem, float myDist, string prompt, float holdProgress, bool held)
        {
            if (!EnsureHud()) return;

            if (state >= 1)
            {
                _barBox.style.display = DisplayStyle.Flex;
                string where = state == 3 && myDist > RescueZone.Radius ? "  ·  착륙장까지 " + Mathf.RoundToInt(myDist) + "m" : "";
                Color fill = held ? new Color(1f, 0.62f, 0.25f) : new Color(1f, 0.25f, 0.2f);
                if (state == 1)
                {
                    int s = Mathf.CeilToInt(rem);
                    string time = (s / 60) + ":" + (s % 60).ToString("00");
                    string wave = "웨이브 " + (CurrentWave(state, rem) + 1) + "/" + WaveCount;
                    _barLabel.text = held ? wave + "  ·  구조 헬기 도착까지 " + time
                                          : "방어선이 비었어요! 헬기 멈춤  ·  " + time;
                    _barFill.style.width = new Length(Mathf.Clamp01(1f - rem / InboundSeconds) * 100f, LengthUnit.Percent);
                    _barFill.style.backgroundColor = fill;
                }
                else if (state == 2)
                {
                    _barLabel.text = held ? "헬기가 내려앉고 있어요! 버텨요!" : "방어선이 비었어요! 헬기가 내려오지 못해요";
                    _barFill.style.width = new Length(100f, LengthUnit.Percent);
                    _barFill.style.backgroundColor = fill;
                }
                else
                {
                    _barLabel.text = "헬기 착륙! 착륙장 안으로 들어가면 탈출" + where;
                    _barFill.style.width = new Length(100f, LengthUnit.Percent);
                    _barFill.style.backgroundColor = new Color(0.45f, 0.95f, 0.55f);
                }
                _barBox.style.opacity = state == 3 || !held ? 0.7f + 0.3f * Mathf.Abs(Mathf.Sin(Time.unscaledTime * 4f)) : 1f;
            }
            else _barBox.style.display = DisplayStyle.None;

            if (!string.IsNullOrEmpty(prompt))
            {
                _promptBox.style.display = DisplayStyle.Flex;
                _promptLabel.text = prompt;
                bool showProgress = holdProgress >= 0f;
                _promptFill.parent.style.display = showProgress ? DisplayStyle.Flex : DisplayStyle.None;
                if (showProgress) _promptFill.style.width = new Length(holdProgress * 100f, LengthUnit.Percent);
            }
            else _promptBox.style.display = DisplayStyle.None;
        }

        private void HideHud()
        {
            if (!_hudBuilt) return;
            _barBox.style.display = DisplayStyle.None;
            _promptBox.style.display = DisplayStyle.None;
        }

        private static Label MakeLabel(int size, Color color, StyleFontDefinition? font)
        {
            var l = new Label { pickingMode = PickingMode.Ignore };
            l.style.fontSize = size;
            l.style.color = color;
            l.style.unityFontStyleAndWeight = FontStyle.Bold;
            l.style.unityTextAlign = TextAnchor.MiddleCenter;
            l.style.unityTextOutlineWidth = 1.4f;
            l.style.unityTextOutlineColor = new Color(0.03f, 0.03f, 0.06f, 0.95f);
            if (font.HasValue) l.style.unityFontDefinition = font.Value;
            return l;
        }

        private static void Round(VisualElement e, float r)
        {
            e.style.borderTopLeftRadius = r; e.style.borderTopRightRadius = r;
            e.style.borderBottomLeftRadius = r; e.style.borderBottomRightRadius = r;
        }

        // ================================================================ 헬기 (각자 화면에서 상태를 보고 움직인다)

        private Transform _heli, _rotor, _tailRotor;
        private AudioSource _heliAudio;
        private ParticleSystem _dust;

        private void UpdateHeli(RescueZone zone, int state, float rem, float dt)
        {
            bool visible = (state == 1 && rem < 35f) || state >= 2;
            if (!visible) { HideHeli(); return; }
            if (_heli == null) BuildHeli();
            _heli.gameObject.SetActive(true);

            Vector3 pad = zone.transform.position;
            Vector3 dir = zone.approachDirection; dir.y = 0f;
            dir = dir.sqrMagnitude > 0.01f ? dir.normalized : Vector3.right;
            Vector3 far = pad + dir * 420f + Vector3.up * 90f;
            Vector3 hover = pad + Vector3.up * 26f;
            Vector3 ground = pad + Vector3.up * 0.25f;

            Vector3 pos; Quaternion rot;
            float faceYaw = Mathf.Atan2(-dir.x, -dir.z) * Mathf.Rad2Deg;   // 착륙장 쪽을 보며 온다
            if (state == 1)
            {
                float t = Smooth(1f - rem / 35f);
                pos = Vector3.Lerp(far, hover, t);
                rot = Quaternion.Euler(Mathf.Lerp(14f, 4f, t), faceYaw, 0f);   // 앞으로 숙이고 날아온다
            }
            else if (state == 2)
            {
                float t = Smooth(1f - rem / LandSeconds);
                pos = Vector3.Lerp(hover, ground, t);
                rot = Quaternion.Euler(0f, faceYaw + 40f * t, 0f);
            }
            else
            {
                pos = ground + Vector3.up * (0.05f * Mathf.Sin(Time.time * 3f));
                rot = Quaternion.Euler(0f, faceYaw + 40f, 0f);
            }
            _heli.SetPositionAndRotation(pos, rot);
            _rotor.localRotation = Quaternion.Euler(0f, Time.time * 1100f, 0f);
            _tailRotor.localRotation = Quaternion.Euler(Time.time * 1600f, 0f, 0f);

            if (_heliAudio != null)
            {
                if (!_heliAudio.isPlaying) _heliAudio.Play();
                _heliAudio.volume = 0.9f * Audio.Sfx.Volume;
            }
            if (_dust != null)
            {
                bool low = pos.y - pad.y < 14f;
                if (low && !_dust.isPlaying) _dust.Play();
                else if (!low && _dust.isPlaying) _dust.Stop();
                _dust.transform.position = new Vector3(pos.x, pad.y + 0.2f, pos.z);
            }
        }

        private void HideHeli()
        {
            if (_heli != null && _heli.gameObject.activeSelf) _heli.gameObject.SetActive(false);
        }

        private static float Smooth(float t) { t = Mathf.Clamp01(t); return t * t * (3f - 2f * t); }

        /// <summary>기본 도형으로 만든 군용 구조 헬기 (로우폴리 느낌). 나중에 모델로 바꾸려면 여기만 고치면 된다.</summary>
        private void BuildHeli()
        {
            var root = new GameObject("RescueHelicopter").transform;
            root.SetParent(transform, false);
            _heli = root;

            Material body = RescueZone.Lit(new Color(0.36f, 0.43f, 0.3f), Color.black);
            Material dark = RescueZone.Lit(new Color(0.12f, 0.13f, 0.14f), Color.black);
            Material glass = RescueZone.Lit(new Color(0.25f, 0.4f, 0.5f), new Color(0.05f, 0.1f, 0.14f));
            Material stripe = RescueZone.Lit(new Color(0.95f, 0.85f, 0.75f), Color.black);
            Material red = RescueZone.Lit(new Color(0.9f, 0.15f, 0.1f), new Color(1f, 0.1f, 0.05f));

            Part(root, PrimitiveType.Capsule, new Vector3(0f, 2.3f, 0f), new Vector3(90f, 0f, 0f), new Vector3(2.6f, 3.2f, 2.4f), body);        // 몸통 (길이 6.4)
            Part(root, PrimitiveType.Sphere, new Vector3(0f, 2.5f, 2.4f), Vector3.zero, new Vector3(2.2f, 1.7f, 2.2f), glass);                  // 조종석 유리
            Part(root, PrimitiveType.Cube, new Vector3(0f, 2.1f, -0.2f), Vector3.zero, new Vector3(2.62f, 0.35f, 2.6f), stripe);               // 옆 띠
            Part(root, PrimitiveType.Cylinder, new Vector3(0f, 2.7f, -5.2f), new Vector3(90f, 0f, 0f), new Vector3(0.55f, 2.6f, 0.55f), body); // 꼬리
            Part(root, PrimitiveType.Cube, new Vector3(0f, 3.6f, -7.6f), new Vector3(-20f, 0f, 0f), new Vector3(0.2f, 2.0f, 1.0f), body);      // 꼬리 날개
            Part(root, PrimitiveType.Cylinder, new Vector3(0f, 3.75f, 0f), Vector3.zero, new Vector3(0.35f, 0.4f, 0.35f), dark);              // 회전축
            Part(root, PrimitiveType.Sphere, new Vector3(0f, 1.0f, 2.6f), Vector3.zero, Vector3.one * 0.35f, red);                           // 비상등
            for (int s = -1; s <= 1; s += 2)
            {
                Part(root, PrimitiveType.Cylinder, new Vector3(1.25f * s, 0.25f, 0.2f), new Vector3(90f, 0f, 0f), new Vector3(0.18f, 2.6f, 0.18f), dark); // 착륙 스키드
                Part(root, PrimitiveType.Cube, new Vector3(1.05f * s, 0.85f, 1.3f), new Vector3(0f, 0f, 20f * s), new Vector3(0.12f, 1.2f, 0.12f), dark);
                Part(root, PrimitiveType.Cube, new Vector3(1.05f * s, 0.85f, -1.0f), new Vector3(0f, 0f, 20f * s), new Vector3(0.12f, 1.2f, 0.12f), dark);
            }

            _rotor = new GameObject("Rotor").transform;
            _rotor.SetParent(root, false);
            _rotor.localPosition = new Vector3(0f, 4.0f, 0f);
            Part(_rotor, PrimitiveType.Cube, Vector3.zero, Vector3.zero, new Vector3(13f, 0.08f, 0.45f), dark);
            Part(_rotor, PrimitiveType.Cube, Vector3.zero, new Vector3(0f, 90f, 0f), new Vector3(13f, 0.08f, 0.45f), dark);

            _tailRotor = new GameObject("TailRotor").transform;
            _tailRotor.SetParent(root, false);
            _tailRotor.localPosition = new Vector3(0.35f, 3.5f, -7.7f);
            Part(_tailRotor, PrimitiveType.Cube, Vector3.zero, Vector3.zero, new Vector3(0.06f, 2.2f, 0.25f), dark);

            root.localScale = Vector3.one * 1.35f;

            _heliAudio = root.gameObject.AddComponent<AudioSource>();
            _heliAudio.clip = MakeRotorClip();
            _heliAudio.loop = true;
            _heliAudio.spatialBlend = 1f;
            _heliAudio.rolloffMode = AudioRolloffMode.Linear;
            _heliAudio.minDistance = 20f;
            _heliAudio.maxDistance = 420f;
            _heliAudio.dopplerLevel = 0f;

            _dust = MakeDust();
        }

        private static void Part(Transform parent, PrimitiveType type, Vector3 pos, Vector3 euler, Vector3 scale, Material m)
        {
            GameObject go = GameObject.CreatePrimitive(type);
            Collider c = go.GetComponent<Collider>();
            if (c != null) Destroy(c);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = Quaternion.Euler(euler);
            go.transform.localScale = scale;
            go.GetComponent<Renderer>().sharedMaterial = m;
        }

        private ParticleSystem MakeDust()
        {
            var go = new GameObject("RotorDust");
            go.transform.SetParent(transform, false);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.loop = true; main.duration = 1f;
            main.startLifetime = new ParticleSystem.MinMaxCurve(1.2f, 2f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(6f, 11f);
            main.startSize = new ParticleSystem.MinMaxCurve(1.2f, 2.6f);
            main.startColor = new ParticleSystem.MinMaxGradient(new Color(0.75f, 0.68f, 0.55f, 0.45f));
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = 300;
            var em = ps.emission; em.rateOverTime = 70f;
            var shape = ps.shape; shape.shapeType = ParticleSystemShapeType.Circle; shape.radius = 3f;
            shape.rotation = new Vector3(-90f, 0f, 0f);
            shape.radiusThickness = 0.2f;
            var vel = ps.velocityOverLifetime; vel.enabled = true; vel.space = ParticleSystemSimulationSpace.Local;
            vel.radial = new ParticleSystem.MinMaxCurve(8f);
            var col = ps.colorOverLifetime; col.enabled = true;
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                      new[] { new GradientAlphaKey(0.8f, 0f), new GradientAlphaKey(0f, 1f) });
            col.color = g;
            go.GetComponent<ParticleSystemRenderer>().sharedMaterial = RescueZone.SoftParticle();
            return ps;
        }

        /// <summary>헬기 소리 (2초 반복): 프로펠러가 공기를 치는 "두두두" + 엔진 윙 소리. 파일 없이 코드로 만든다.</summary>
        private static AudioClip MakeRotorClip()
        {
            const int rate = 44100;
            int len = rate * 2;
            var data = new float[len];
            var rng = new System.Random(3);
            float lp = 0f;
            for (int i = 0; i < len; i++)
            {
                float t = (float)i / rate;
                float beat = Mathf.Repeat(t * 7f, 1f);                       // 초당 7번 두두두 (2초에 14번 → 이음매 없음)
                float env = Mathf.Exp(-beat * 9f);
                lp = lp * 0.9f + ((float)rng.NextDouble() * 2f - 1f) * 0.1f;   // 낮은 바람 잡음
                float thump = (Mathf.Sin(2f * Mathf.PI * 70f * t) * 0.6f + lp * 4f) * env;
                float whine = Mathf.Sin(2f * Mathf.PI * 340f * t) * 0.05f + Mathf.Sin(2f * Mathf.PI * 680f * t) * 0.02f;
                data[i] = (thump + whine) * 0.6f;
            }
            var clip = AudioClip.Create("RescueRotor", len, 1, rate, false);
            clip.SetData(data, 0);
            return clip;
        }
    }
}
