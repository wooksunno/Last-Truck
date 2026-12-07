using System;
using UnityEngine;

/// <summary>
/// 낮/밤 사이클 관리 및 밤 턴의 몬스터 킬 쿼터를 판정하는 싱글플레이용 매니저.
///
/// [설계 원칙]
/// - 몬스터 스폰/킬카운트 시스템은 이미 구현되어 있다고 가정하고,
///   이 매니저는 "언제 스폰을 시작/중단할지", "언제 낮/밤을 전환할지"만 판단한다.
///   실제 스폰 로직, 킬 판정 로직은 아래 이벤트/메서드를 통해 기존 시스템과 연결하면 된다.
///
/// [멀티플레이]
/// - 호스트: 이 스크립트가 원래대로 낮/밤을 진행한다. 단, 모든 참가자가 로딩을 마친 뒤
///   NetworkGameState가 BeginNetworkGame()을 불러야 시작한다.
/// - 클라이언트: 직접 진행하지 않고(IsNetworkMirror), 호스트 값을 ApplyNetworkState()로 받아
///   같은 이벤트(OnDayStarted/OnNightStarted/...)를 발생시킨다 → 시계 UI, 조명 등은 그대로 동작.
/// - 밤 몬스터 쿼터는 접속 인원(PlayerCount)에 따라 늘어난다 (quotaMultiplierByPlayerCount).
/// </summary>
public class GameManager : MonoBehaviour
{
    public enum GamePhase
    {
        Day,
        Night
    }

    [Header("낮 설정 (Inspector 조절)")]
    [Tooltip("낮 턴의 지속 시간 (초). 실시간 타이머 기준.")]
    [SerializeField] private float dayDurationSeconds = 300f;

    [Tooltip("초반 낮 길이 (초). 1번째 낮, 2번째 낮, ... 목록보다 뒤의 낮은 dayDurationSeconds.\n" +
             "처음 하는 사람이 설비 → 구리 → 곡괭이 → 철까지 가기 전에 밤이 와 버린다는 피드백으로 초반 낮을 길게 둔다.")]
    [SerializeField] private float[] earlyDayDurations = { 480f, 420f, 360f };

    /// <summary>
    /// 지금 낮의 길이 (초). 회차(CurrentCycle)로만 정해지므로 멀티플레이 클라이언트도 호스트와 같다.
    /// 외부(시계 UI/연출)에서 낮 진행률을 계산할 때 쓴다.
    /// </summary>
    public float DayDurationSeconds => DayLengthFor(CurrentCycle);

    public float DayLengthFor(int cycle)
    {
        if (earlyDayDurations != null && cycle >= 1 && cycle <= earlyDayDurations.Length && earlyDayDurations[cycle - 1] > 0f)
            return Mathf.Max(dayDurationSeconds, earlyDayDurations[cycle - 1]);
        return dayDurationSeconds;
    }

    [Header("해질녘 (낮 → 밤을 천천히)")]
    [Tooltip("낮이 끝나기 이 시간(초) 전부터 해가 기울기 시작해 낮이 끝나는 순간 완전한 밤이 된다.")]
    [SerializeField] private float duskSeconds = 90f;

    /// <summary>
    /// 해질녘 진행률 (0 = 한낮, 1 = 밤). 낮 남은 시간에서 계산하므로 멀티플레이 클라이언트도 호스트와 같다.
    /// 조명/하늘/그림자 연출(AtmosphereController, DayNightController)이 이 값을 따라간다.
    /// </summary>
    public float DuskProgress
    {
        get
        {
            if (_waitingForNetworkStart || (IsNetworkMirror && !_mirrorStarted)) return 0f;
            if (CurrentPhase == GamePhase.Night) return 1f;
            float dusk = Mathf.Min(duskSeconds, DayDurationSeconds * 0.5f);
            return dusk <= 0f ? 0f : Mathf.Clamp01(1f - DayTimeRemaining / dusk);
        }
    }

    [Header("밤 설정 (Inspector 조절)")]
    [Tooltip("사이클(밤 회차)당 기본 몬스터 총 스폰 쿼터.")]
    [SerializeField] private int baseNightMonsterQuota = 10;

    [Tooltip("밤 사이클이 반복될수록 쿼터가 증가하는 값 (사이클당 가산). 필요 없으면 0으로 설정.")]
    [SerializeField] private int quotaIncreasePerCycle = 3;

    [Header("초반 밤 완화 (아직 무기가 없어서 첫 밤이 너무 힘들다는 피드백)")]
    [Tooltip("1번째 밤, 2번째 밤, ... 의 몬스터 쿼터 배율. 목록 길이보다 큰 회차는 완화 없이 원래 쿼터.")]
    [SerializeField] private float[] earlyNightQuotaScale = { 0.5f, 0.7f, 0.85f };

    /// <summary>초반 밤(완화 구간)인가. 스폰 속도를 늦추는 데 쓴다.</summary>
    public bool IsEarlyNight => earlyNightQuotaScale != null && CurrentCycle >= 1 && CurrentCycle <= earlyNightQuotaScale.Length;

    /// <summary>초반 밤에 스폰 속도를 얼마나 늦출지 (1이 보통, 클수록 느림). 후반 회차는 1.</summary>
    public float EarlyNightPaceMultiplier
    {
        get
        {
            if (!IsEarlyNight) return 1f;
            // 첫 밤이 가장 느리고 회차가 올라갈수록 보통 속도에 가까워진다
            return Mathf.Lerp(1.8f, 1.1f, (CurrentCycle - 1) / Mathf.Max(1f, earlyNightQuotaScale.Length - 1f));
        }
    }

    [Header("멀티플레이 인원 보정")]
    [Tooltip("접속 인원별 몬스터 쿼터 배율. 0번 = 1인, 1번 = 2인, 2번 = 3인, 3번 = 4인.")]
    [SerializeField] private float[] quotaMultiplierByPlayerCount = { 1f, 1.4f, 1.7f, 2f };

    /// <summary>
    /// 씬에 하나만 존재한다고 가정하는 싱글톤 참조.
    /// 스포너/킬카운트 등 외부 스크립트가 인스펙터 연결 없이도 쉽게 접근할 수 있도록 제공.
    /// </summary>
    public static GameManager Instance { get; private set; }

    /// <summary>지금이 밤인가 (매니저가 없으면 false). 멀티플레이 클라이언트도 호스트 값을 따라간다.</summary>
    public static bool IsNight => Instance != null && Instance.CurrentPhase == GamePhase.Night;

    // ---------------------------------------------------------------
    // 현재 상태 (읽기 전용으로 외부에 노출 - UI 등에서 참조)
    // ---------------------------------------------------------------
    public GamePhase CurrentPhase { get; private set; }
    public int CurrentCycle { get; private set; } // 몇 번째 낮/밤인지 (1부터 시작)
    public int NightMonsterQuota { get; private set; } // 이번 밤의 총 스폰 쿼터
    public int NightMonstersKilled { get; private set; } // 이번 밤에 처치한 수
    public float DayTimeRemaining { get; private set; } // 낮 턴 남은 시간

    /// <summary>현재 접속 인원 (멀티플레이 호스트가 매 틱 갱신, 싱글플레이 = 1).</summary>
    public int PlayerCount { get; set; } = 1;

    /// <summary>멀티플레이 클라이언트: 직접 진행하지 않고 호스트 값을 따라가는 중.</summary>
    public bool IsNetworkMirror { get; private set; }

    /// <summary>멀티플레이: 모든 참가자가 준비될 때까지 시작을 미루는 중.</summary>
    public bool IsWaitingForNetworkStart => _waitingForNetworkStart;

    private bool _waitingForNetworkStart;
    private bool _mirrorStarted;

    // ---------------------------------------------------------------
    // 외부(기존 스폰/킬카운트 시스템)에서 구독할 이벤트
    // ---------------------------------------------------------------

    /// <summary>밤이 시작될 때 발생. 인자는 이번 밤의 총 스폰 쿼터.
    /// 기존 몬스터 스포너 스크립트가 이 이벤트를 구독해서 스폰을 시작하면 됨.</summary>
    public event Action<int> OnNightStarted;

    /// <summary>낮이 시작될 때 발생. 인자는 새로 시작하는 낮의 사이클 번호.</summary>
    public event Action<int> OnDayStarted;

    /// <summary>밤이 끝났을 때(쿼터 달성) 발생. 스포너 쪽에서 잔여 스폰 취소 등에 사용 가능.</summary>
    public event Action OnNightEnded;

    /// <summary>낮/밤 페이즈가 바뀔 때마다 발생. UI/연출(하늘색 변화, 사운드 등) 연결용.</summary>
    public event Action<GamePhase> OnPhaseChanged;

    #region 생명주기

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Debug.LogWarning("[GameManager] 씬에 GameManager가 이미 존재합니다. 중복된 오브젝트를 제거합니다.");
            Destroy(gameObject);
            return;
        }

        Instance = this;
    }

    private void Start()
    {
        CurrentCycle = 1;

        // 멀티플레이: 모든 참가자가 로딩을 마칠 때까지 기다린다 (NetworkGameState가 시작시킴).
        if (LastTruck.Networking.GameLauncher.IsOnlineSession)
        {
            _waitingForNetworkStart = true;
            return;
        }

        StartDay();
    }

    private void Update()
    {
        if (_waitingForNetworkStart || IsNetworkMirror)
            return;

        // 멀티플레이 게임 오버 후에는 진행을 멈춘다.
        if (LastTruck.Networking.NetworkGameState.IsGameOver)
            return;

        switch (CurrentPhase)
        {
            case GamePhase.Day:
                TickDay();
                break;

            case GamePhase.Night:
                TickNight();
                break;
        }
    }

    #endregion

    #region 낮 로직

    private void StartDay()
    {
        CurrentPhase = GamePhase.Day;
        DayTimeRemaining = DayDurationSeconds;

        OnDayStarted?.Invoke(CurrentCycle);
        OnPhaseChanged?.Invoke(CurrentPhase);
        // TODO: 여기서 트럭 이동 가능 상태, 채집 가능 상태 등 낮 전용 시스템 활성화 트리거
    }

    private void TickDay()
    {
        DayTimeRemaining -= Time.deltaTime;

        if (DayTimeRemaining <= 0f)
        {
            StartNight();
        }
    }

    #endregion

    #region 밤 로직

    private void StartNight()
    {
        CurrentPhase = GamePhase.Night;
        NightMonstersKilled = 0;
        NightMonsterQuota = CalculateNightQuota(CurrentCycle);
        LastTruck.SurvivalDirector.NightIsStarting(this);   // 생존 조건이 이번 밤의 진행을 맡는다 (쿼터/스폰/종료)

        OnNightStarted?.Invoke(NightMonsterQuota);
        OnPhaseChanged?.Invoke(CurrentPhase);
        // TODO: 여기서 플레이어 이동 제한(파밍 불가) 등 밤 전용 시스템 활성화 트리거
    }

    private void TickNight()
    {
        // 생존 조건(SurvivalDirector)이 밤을 진행하는 중이면 그쪽이 ForceEndNight()로 끝낸다.
        if (LastTruck.SurvivalDirector.ControlsNight) return;

        // 밤은 고정 시간이 아니라 "쿼터를 다 채웠는가"로 종료 판정.
        // 실제 몬스터 스폰/처치는 외부 시스템이 담당하고, 이 매니저는 판정만 함.
        if (NightMonstersKilled >= NightMonsterQuota)
        {
            EndNight();
        }
    }

    /// <summary>생존 조건을 달성(또는 실패)해서 밤을 끝낸다 (호스트/싱글플레이만).</summary>
    public void ForceEndNight()
    {
        if (IsNetworkMirror || _waitingForNetworkStart || CurrentPhase != GamePhase.Night)
            return;
        EndNight();
    }

    /// <summary>이번 밤의 표시용 쿼터(킬 목표)를 바꾼다. 킬 조건이 아닌 밤은 아주 큰 값으로 두어 킬 수가 잘리지 않게 한다.</summary>
    public void OverrideNightQuota(int quota)
    {
        if (IsNetworkMirror) return;
        NightMonsterQuota = Mathf.Max(1, quota);
    }

    /// <summary>접속 인원에 따른 몬스터 수 배율 (1인 = 1).</summary>
    public float PlayerCountMultiplier
    {
        get
        {
            if (quotaMultiplierByPlayerCount == null || quotaMultiplierByPlayerCount.Length == 0 || PlayerCount <= 1) return 1f;
            return quotaMultiplierByPlayerCount[Mathf.Clamp(PlayerCount - 1, 0, quotaMultiplierByPlayerCount.Length - 1)];
        }
    }

    /// <summary>
    /// 테스트용(채팅 명령 /night): 바로 밤으로 넘긴다. night > 0이면 그 회차의 밤으로 (웨이브 구성/쿼터가 그 밤 기준).
    /// 이미 밤이면 지금 밤을 끝내고 새 밤을 시작한다. 호스트(또는 싱글)에서만.
    /// </summary>
    public void DebugStartNight(int night)
    {
        if (IsNetworkMirror || _waitingForNetworkStart) return;
        if (CurrentPhase == GamePhase.Night) OnNightEnded?.Invoke();
        if (night > 0) CurrentCycle = night;
        StartNight();
    }

    /// <summary>
    /// 개발자 명령(/day): 바로 낮으로. day > 0이면 그 일차의 낮으로. 밤이었으면 밤을 끝낸 것으로 친다(OnNightEnded). 호스트(또는 싱글)에서만.
    /// </summary>
    public void DebugStartDay(int day)
    {
        if (IsNetworkMirror || _waitingForNetworkStart) return;
        if (CurrentPhase == GamePhase.Night) OnNightEnded?.Invoke();
        if (day > 0) CurrentCycle = day;
        StartDay();
    }

    /// <summary>개발자 명령(/time): 낮 남은 시간을 seconds초로 (낮일 때만). 호스트(또는 싱글)에서만.</summary>
    public bool DebugSetDayTime(float seconds)
    {
        if (IsNetworkMirror || _waitingForNetworkStart || CurrentPhase != GamePhase.Day) return false;
        DayTimeRemaining = Mathf.Max(1f, seconds);
        return true;
    }

    private void EndNight()
    {
        OnNightEnded?.Invoke();

        CurrentCycle++;
        StartDay();
    }

    /// <summary>
    /// 사이클(밤 회차)에 따른 몬스터 총 스폰 쿼터 계산.
    /// </summary>
    private int CalculateNightQuota(int cycle)
    {
        int quota = baseNightMonsterQuota + quotaIncreasePerCycle * (cycle - 1);

        // 초반 밤은 몬스터를 줄여 준다
        if (earlyNightQuotaScale != null && cycle >= 1 && cycle <= earlyNightQuotaScale.Length)
            quota = Mathf.Max(3, Mathf.RoundToInt(quota * earlyNightQuotaScale[cycle - 1]));

        // 멀티플레이: 인원이 많을수록 몬스터를 더 많이 (1인 기준 배율 1)
        if (quotaMultiplierByPlayerCount != null && quotaMultiplierByPlayerCount.Length > 0 && PlayerCount > 1)
        {
            int index = Mathf.Clamp(PlayerCount - 1, 0, quotaMultiplierByPlayerCount.Length - 1);
            quota = Mathf.Max(1, Mathf.RoundToInt(quota * quotaMultiplierByPlayerCount[index]));
        }
        // 좀비 수 조절(MonsterBalance): 밤 쿼터 ×2
        return LastTruck.Networking.MonsterBalance.Count(quota);
    }

    #endregion

    #region 외부(기존 킬카운트 시스템)에서 호출할 공개 메서드


    /// <summary>
    /// 몬스터 한 마리가 처치되었을 때 기존 킬카운트 시스템이 호출해주는 함수.
    /// </summary>
    public void NotifyMonsterKilled()
    {
        if (IsNetworkMirror || _waitingForNetworkStart)
            return; // 멀티플레이 클라이언트는 호스트 값을 따른다.

        if (CurrentPhase != GamePhase.Night)
            return; // 밤이 아닐 때는 카운트하지 않음 (방어 로직)

        NightMonstersKilled = Mathf.Min(NightMonstersKilled + 1, NightMonsterQuota);
    }

    #endregion

    #region 멀티플레이 (NetworkGameState가 호출)

    /// <summary>호스트: 모든 참가자가 준비되면 첫 낮을 시작한다.</summary>
    public void BeginNetworkGame()
    {
        if (!_waitingForNetworkStart)
            return;

        _waitingForNetworkStart = false;
        CurrentCycle = 1;
        StartDay();
    }

    /// <summary>방장 변경으로 이 컴퓨터가 새 방장이 되어 낮/밤 진행을 이어받았을 때 발생 (몬스터 스포너가 남은 밤 쿼터를 이어서 스폰).</summary>
    public event Action HostTakenOver;

    /// <summary>
    /// 멀티플레이 방장 변경: 지금까지 따라가던(미러) 값을 그대로 이어받아 이 컴퓨터가 직접 진행한다.
    /// 페이즈 이벤트는 다시 발생시키지 않는다 (이미 같은 페이즈를 보고 있으므로).
    /// </summary>
    public void TakeOverAsHost()
    {
        if (!IsNetworkMirror && !_waitingForNetworkStart)
            return;

        IsNetworkMirror = false;
        _waitingForNetworkStart = false;
        _mirrorStarted = false;
        HostTakenOver?.Invoke();
    }

    /// <summary>클라이언트: 이제부터 호스트 값을 따라간다.</summary>
    public void SetNetworkMirror()
    {
        IsNetworkMirror = true;
        _waitingForNetworkStart = false;
    }

    /// <summary>
    /// 클라이언트: 호스트의 현재 상태를 반영한다. 페이즈가 바뀌었으면 호스트와 같은 이벤트를 발생시킨다.
    /// started가 false면(아직 준비 대기 중) 아무것도 하지 않는다.
    /// </summary>
    public void ApplyNetworkState(GamePhase phase, int cycle, float dayTimeRemaining, int quota, int killed, bool started)
    {
        if (!IsNetworkMirror || !started)
            return;

        bool firstSync = !_mirrorStarted;
        bool phaseChanged = firstSync || phase != CurrentPhase || cycle != CurrentCycle;
        GamePhase previous = CurrentPhase;

        CurrentCycle = cycle;
        DayTimeRemaining = dayTimeRemaining;
        NightMonsterQuota = quota;
        NightMonstersKilled = killed;
        CurrentPhase = phase;
        _mirrorStarted = true;

        if (!phaseChanged)
            return;

        if (phase == GamePhase.Day)
        {
            if (!firstSync && previous == GamePhase.Night)
                OnNightEnded?.Invoke();
            OnDayStarted?.Invoke(cycle);
        }
        else
        {
            OnNightStarted?.Invoke(quota);
        }
        OnPhaseChanged?.Invoke(phase);
    }

    #endregion
}
