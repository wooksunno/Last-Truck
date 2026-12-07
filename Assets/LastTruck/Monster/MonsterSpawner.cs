using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 플레이어를 중심으로 minDistance ~ maxDistance 사이의 원형 링(annulus) 안에서
/// 몬스터를 균등 분포로 스폰하는 컴포넌트.
///
/// - 스폰 위치는 스폰 시점에 1회만 계산되며(고정 방식), 이후 플레이어를 따라가지 않음.
/// - 장애물 체크는 하지 않고, 오직 "바닥(태그) 위인지"만 레이캐스트로 확인함.
/// - 몬스터는 한 번에 다 나오지 않고 minSpawnInterval~maxSpawnInterval 간격으로 하나씩 스폰됨.
///   firstSpawnDelay 뒤에 시작하고, waveSize마리마다 waveRestSeconds 동안 쉰다 (무리 단위로 몰려옴).
/// - 위치 탐색은 코루틴으로 매 프레임 한 번씩 시도하며, maxSearchAttempts 안에 유효한 위치를
///   못 찾으면 경고를 띄우고 해당 몬스터의 스폰을 건너뜀(엔진 멈춤 방지).
///
/// [GameManager 연동]
/// - gameManager 필드가 연결되어 있으면, 밤이 시작될 때(OnNightStarted) 그 밤의 쿼터만큼 자동 스폰함.
/// - 스폰된 각 몬스터에는 MonsterKillNotifier가 자동으로 부착되어, 몬스터가 파괴될 때
///   GameManager에 킬을 자동으로 보고함 (몬스터 프리팹 자체는 수정할 필요 없음).
///
/// [멀티플레이]
/// - 몬스터는 호스트만 스폰한다 (네트워크 몬스터 프리팹, 모든 참가자에게 같은 몬스터가 보임).
/// - 스폰 기준점은 몬스터마다 서 있는 플레이어 / 기절한 플레이어 / 트럭 중에서 비중에 따라 고른다.
/// - 동시에 살아 있는 몬스터 수가 maxAliveMonsters를 넘지 않게 기다렸다가 스폰한다.
/// </summary>
public class MonsterSpawner : MonoBehaviour
{
    #region 인스펙터

    [Header("참조")]
    [SerializeField] private Transform player;
    [SerializeField] private GameObject monsterPrefab;

    [Header("게임 매니저 연동")]
    [Tooltip("연결하면 밤이 시작될 때 그 밤의 쿼터만큼 자동으로 스폰합니다.")]
    [SerializeField] private GameManager gameManager;

    [Header("스폰 거리 (플레이어 기준 원형 링)")]
    [Tooltip("이 거리보다 가깝게는 스폰되지 않음 (화면 밖 스폰을 위해 넉넉하게 설정)")]
    [SerializeField] private float minDistance = 15f;
    [Tooltip("이 거리보다 멀게는 스폰되지 않음")]
    [SerializeField] private float maxDistance = 25f;

    [Header("분산 스폰 (최소 간격)")]
    [Tooltip("한 번에 여러 마리를 스폰할 때 몬스터끼리 최소한 이만큼은 떨어지도록 함")]
    [SerializeField] private float minSpacing = 3f;

    [Header("바닥 판정 (레이캐스트)")]
    [Tooltip("이 태그가 붙은 콜라이더에 맞아야 유효한 바닥으로 인정")]
    [SerializeField] private string groundTag = "Ground";
    [Tooltip("후보 좌표의 이 높이 위에서 아래로 레이를 쏨 (맵의 최고 고저차보다 높게 잡을 것)")]
    [SerializeField] private float raycastStartHeight = 50f;
    [Tooltip("레이캐스트 최대 감지 거리 (맵의 최대 낙차보다 크게 잡을 것)")]
    [SerializeField] private float raycastMaxDistance = 200f;
    [Tooltip("유효 스폰 위치 탐색 시도 횟수의 안전 상한. 이 횟수 안에 못 찾으면 경고를 띄우고 해당 몬스터 스폰을 건너뜀 (엔진 멈춤 방지)")]
    [SerializeField] private int maxSearchAttempts = 200;

    [Header("기즈모")]
    [SerializeField] private Color minDistanceColor = Color.yellow;
    [SerializeField] private Color maxDistanceColor = Color.red;
    [SerializeField] private int gizmoCircleSegments = 64;

    [Header("테스트용 자동 스폰 (프로토타입)")]
    [Tooltip("gameManager가 연결되어 있지 않을 때만 동작하는 테스트용 폴백입니다. " +
             "gameManager가 연결되면 이 옵션 대신 밤 시작 이벤트로 스폰됩니다.")]
    [SerializeField] private bool spawnOnStart = true;
    [SerializeField] private int spawnCountOnStart = 5;

    [Header("스폰 시간차")]
    [Tooltip("몬스터 한 마리를 스폰한 뒤 다음 몬스터를 스폰하기까지의 최소 대기 시간(초)")]
    [SerializeField] private float minSpawnInterval = 0.5f;
    [Tooltip("몬스터 한 마리를 스폰한 뒤 다음 몬스터를 스폰하기까지의 최대 대기 시간(초)")]
    [SerializeField] private float maxSpawnInterval = 1.5f;

    [Header("스폰 템포 (한꺼번에 몰려오지 않게)")]
    [Tooltip("밤이 시작되고(스폰 시작 후) 첫 몬스터가 나오기까지 기다리는 시간(초)")]
    [SerializeField] private float firstSpawnDelay = 5f;
    [Tooltip("이 마리 수만큼 나오면 waveRestSeconds 동안 쉬었다가 다음 무리를 내보낸다. 0이면 쉬지 않고 계속 나온다.")]
    [SerializeField] private int waveSize = 4;
    [Tooltip("한 무리(waveSize)를 내보낸 뒤 다음 무리까지 쉬는 시간(초)")]
    [SerializeField] private float waveRestSeconds = 12f;

    [Header("멀티플레이 스폰 기준점 비중 (몬스터마다 기준점을 하나 골라 그 주변 링에 스폰)")]
    [Tooltip("서 있는 플레이어 한 명당 비중")]
    [SerializeField] private float standingPlayerWeight = 1f;
    [Tooltip("기절한 플레이어 한 명당 비중 (살리러 가는 길에 몬스터가 있도록)")]
    [SerializeField] private float downedPlayerWeight = 1f;
    [Tooltip("트럭 비중 (아무도 안 타 있어도 후보. 탄 사람은 트럭으로 합쳐 센다)")]
    [SerializeField] private float truckWeight = 1f;

    [Header("동시 생존 상한 (성능/네트워크 부담 방지)")]
    [Tooltip("살아 있는 몬스터가 이 수 이상이면 줄어들 때까지 다음 스폰을 기다린다. 0이면 제한 없음.")]
    [SerializeField] private int maxAliveMonsters = 30;

    #endregion

    #region 상태

    private Coroutine spawnRoutine;
    private Transform _spawnCenter;
    private readonly List<GameObject> _aliveMonsters = new List<GameObject>();

    #endregion

    #region 생명주기 / GameManager 연동

    private void OnEnable()
    {
        if (gameManager != null)
        {
            gameManager.OnNightStarted += HandleNightStarted;
            gameManager.OnNightEnded += HandleNightEnded;
            gameManager.HostTakenOver += HandleHostTakenOver;
        }
    }

    private void OnDisable()
    {
        if (gameManager != null)
        {
            gameManager.OnNightStarted -= HandleNightStarted;
            gameManager.OnNightEnded -= HandleNightEnded;
            gameManager.HostTakenOver -= HandleHostTakenOver;
        }
    }

    /// <summary>
    /// 멀티플레이 방장 변경: 이 컴퓨터가 새 방장이 됐다. 밤이면 남은 쿼터(쿼터 - 처치 - 살아 있는 몬스터)를 이어서 스폰한다.
    /// 이어받은 몬스터가 모두 생길 때까지 잠깐(실시간) 기다렸다가 센다.
    /// </summary>
    private void HandleHostTakenOver()
    {
        if (!LastTruck.Networking.NetworkMonsterSpawning.CanSpawnMonsters)
            return;
        StartCoroutine(ResumeNightAfterTakeover());
    }

    private IEnumerator ResumeNightAfterTakeover()
    {
        yield return new WaitForSecondsRealtime(2f);

        _aliveMonsters.Clear();
        foreach (LastTruck.Networking.NetworkMonster monster in FindObjectsByType<LastTruck.Networking.NetworkMonster>(FindObjectsSortMode.None))
        {
            if (monster != null && monster.Object != null && monster.Object.IsValid) _aliveMonsters.Add(monster.gameObject);
        }

        GameManager gm = GameManager.Instance;
        if (gm == null || gm.CurrentPhase != GameManager.GamePhase.Night || spawnRoutine != null)
            yield break;

        int remaining = gm.NightMonsterQuota - gm.NightMonstersKilled - CountAliveMonsters();
        if (remaining > 0)
        {
            Debug.Log($"[MonsterSpawner] 방장 변경: 남은 밤 몬스터 {remaining}마리를 이어서 스폰합니다.");
            SpawnMonsters(remaining);
        }
    }

    private void Start()
    {
        // gameManager가 연결되어 있으면 밤 시작 이벤트가 스폰을 트리거하므로,
        // 테스트용 자동 스폰(spawnOnStart)은 gameManager가 없을 때만 동작시킨다.
        if (gameManager == null && spawnOnStart && LastTruck.Networking.NetworkMonsterSpawning.CanSpawnMonsters)
        {
            SpawnMonsters(spawnCountOnStart);
        }
    }

    /// <summary>
    /// GameManager의 밤 시작 이벤트 핸들러. 그 밤의 총 쿼터만큼 스폰을 시작한다.
    /// </summary>
    private void HandleNightStarted(int quota)
    {
        // 멀티플레이 클라이언트는 스폰하지 않는다 (호스트가 스폰한 몬스터가 보인다).
        if (!LastTruck.Networking.NetworkMonsterSpawning.CanSpawnMonsters)
            return;

        // 생존 조건(SurvivalDirector)이 이번 밤의 스폰(웨이브/보스/꾸준히)을 직접 맡는다.
        if (LastTruck.SurvivalDirector.ControlsNight)
            return;

        SpawnMonsters(quota);
    }

    #region 생존 조건(SurvivalDirector)이 쓰는 스폰 창구

    /// <summary>지금 살아 있는 몬스터 수.</summary>
    public int AliveCount => CountAliveMonsters();

    /// <summary>
    /// 몬스터 한 마리를 강함 등급(체력/피해 배율, 몸집, 중간보스 여부)을 정해서 스폰한다.
    /// 위치는 기존 규칙(플레이어/트럭 주변 링, 바닥 위)을 그대로 쓴다. 다 만들어지면 onSpawned(몬스터, 실패 시 null).
    /// </summary>
    public void SpawnTiered(float hpScale, float damageScale, float size, bool boss, System.Action<GameObject> onSpawned)
    {
        if (!LastTruck.Networking.NetworkMonsterSpawning.CanSpawnMonsters) { onSpawned?.Invoke(null); return; }
        StartCoroutine(SpawnTieredRoutine(hpScale, damageScale, size, boss, onSpawned));
    }

    private IEnumerator SpawnTieredRoutine(float hpScale, float damageScale, float size, bool boss, System.Action<GameObject> onSpawned)
    {
        bool network = LastTruck.Networking.NetworkMonsterSpawning.UseNetworkSpawn;
        _spawnCenter = network ? PickNetworkSpawnCenter() : player;
        if (_spawnCenter == null || LastTruck.Networking.NetworkGameState.IsGameOver) { onSpawned?.Invoke(null); yield break; }

        Vector3? spawnPos = null;
        yield return FindValidSpawnPosition(new List<Vector3>(), result => spawnPos = result);
        if (spawnPos == null) { onSpawned?.Invoke(null); yield break; }

        GameObject monster;
        if (network)
        {
            monster = LastTruck.Networking.NetworkMonsterSpawning.Spawn(spawnPos.Value, Quaternion.identity, hpScale, damageScale, size, boss);
        }
        else
        {
            monster = monsterPrefab != null ? Instantiate(monsterPrefab, spawnPos.Value, Quaternion.identity) : null;
            if (monster != null)
            {
                var tier = monster.AddComponent<LastTruck.MonsterTier>();
                tier.IsBoss = boss;
                tier.DamageScale = damageScale;
                var damageable = monster.GetComponent<Combat.Damageable>();
                if (damageable != null && !Mathf.Approximately(hpScale, 1f))
                    damageable.SetMaxHealth(Mathf.RoundToInt(damageable.MaxHealth * hpScale));
                tier.ApplySize(size);
                AttachKillNotifier(monster);
            }
        }

        if (monster != null) _aliveMonsters.Add(monster);
        onSpawned?.Invoke(monster);
    }

    /// <summary>살아 있는 몬스터를 모두 치운다 (생존 조건을 달성해서 아침이 올 때).</summary>
    public void ClearAllMonsters()
    {
        if (spawnRoutine != null) { StopCoroutine(spawnRoutine); spawnRoutine = null; }
        bool network = LastTruck.Networking.NetworkMonsterSpawning.UseNetworkSpawn;
        foreach (GameObject m in _aliveMonsters.ToArray())
        {
            if (m == null) continue;
            if (network) LastTruck.Networking.NetworkMonsterSpawning.Despawn(m);
            else Destroy(m);
        }
        _aliveMonsters.Clear();
    }

    #endregion

    /// <summary>
    /// GameManager의 밤 종료 이벤트 핸들러. 혹시 아직 스폰이 진행 중이라면 중단한다
    /// (쿼터를 다 채워서 밤이 끝났는데도 스폰 코루틴이 남아있는 경우 방지).
    /// </summary>
    private void HandleNightEnded()
    {
        if (spawnRoutine != null)
        {
            StopCoroutine(spawnRoutine);
            spawnRoutine = null;
        }
    }

    /// <summary>
    /// count마리의 몬스터를 시간차를 두고 스폰한다. 서로 minSpacing 이상 떨어지도록 분산 배치됨.
    /// 이미 진행 중인 스폰 코루틴이 있다면 중단하고 새로 시작한다.
    /// </summary>
    #endregion

    #region 스폰

    public void SpawnMonsters(int count)
    {
        _spawnCenter = LastTruck.Networking.NetworkMonsterSpawning.UseNetworkSpawn
            ? LastTruck.Networking.NetworkMonsterSpawning.GetSpawnCenter()
            : player;

        if (_spawnCenter == null)
        {
            Debug.LogError("[MonsterSpawner] 스폰 기준(player / 트럭)이 설정되지 않았습니다.");
            return;
        }

        if (spawnRoutine != null)
        {
            StopCoroutine(spawnRoutine);
        }

        spawnRoutine = StartCoroutine(SpawnMonstersRoutine(count));
    }

    /// <summary>
    /// 몬스터를 한 마리씩 스폰하면서 매번 minSpawnInterval~maxSpawnInterval 사이의 랜덤한 시간만큼 대기한다.
    /// </summary>
    private IEnumerator SpawnMonstersRoutine(int count)
    {
        List<Vector3> spawnedPositions = new List<Vector3>(count);
        int spawnedInWave = 0;

        // 초반 밤 완화: 첫 몬스터가 늦게 나오고, 무리가 작고, 무리 사이가 길고, 동시에 많이 못 나온다
        float pace = GameManager.Instance != null ? GameManager.Instance.EarlyNightPaceMultiplier : 1f;
        bool early = pace > 1.001f;
        // 좀비 수 조절(MonsterBalance): 무리 크기 / 동시 상한 ×2, 간격 ×0.5
        int waveBase = waveSize > 0 ? LastTruck.Networking.MonsterBalance.Count(waveSize) : waveSize;
        int capBase = LastTruck.Networking.MonsterBalance.Cap(maxAliveMonsters);
        int wave = early && waveBase > 0 ? Mathf.Max(2, Mathf.RoundToInt(waveBase / pace)) : waveBase;
        int aliveCap = early && capBase > 0 ? Mathf.Max(4, Mathf.RoundToInt(capBase / (pace * 2f))) : capBase;

        float firstDelay = firstSpawnDelay * pace * (early ? 2f : 1f);
        if (firstDelay > 0f)
            yield return new WaitForSeconds(firstDelay);

        for (int i = 0; i < count; i++)
        {
            // 동시 생존 상한: 줄어들 때까지 기다린다.
            while (aliveCap > 0 && CountAliveMonsters() >= aliveCap)
                yield return new WaitForSeconds(0.5f);

            // 멀티플레이: 몬스터마다 기준점(플레이어들 / 트럭)을 비중에 따라 하나 고른다.
            // (전에 고른 플레이어가 나가서 없어졌어도 여기서 새로 고르므로 스폰이 끊기지 않는다)
            if (LastTruck.Networking.NetworkMonsterSpawning.UseNetworkSpawn)
                _spawnCenter = PickNetworkSpawnCenter();

            if (_spawnCenter == null || LastTruck.Networking.NetworkGameState.IsGameOver)
                break;

            Vector3? spawnPos = null;
            yield return FindValidSpawnPosition(spawnedPositions, result => spawnPos = result);

            if (spawnPos == null)
            {
                // 유효한 위치를 못 찾음 -> 이 몬스터는 건너뛰고 다음으로 진행 (엔진 멈춤 방지)
                continue;
            }

            spawnedPositions.Add(spawnPos.Value);

            GameObject monster = SpawnOne(spawnPos.Value);
            if (monster != null)
            {
                // 멀티플레이 몬스터의 킬 집계는 NetworkMonsterSpawning이 체력 0 시점에 한다.
                if (!LastTruck.Networking.NetworkMonsterSpawning.UseNetworkSpawn)
                    AttachKillNotifier(monster);
                _aliveMonsters.Add(monster);
            }

            // 마지막 몬스터를 스폰한 뒤에는 굳이 대기하지 않음
            if (i < count - 1)
            {
                spawnedInWave++;
                float wait = LastTruck.Networking.MonsterBalance.Interval(Random.Range(minSpawnInterval, maxSpawnInterval)) * pace;
                if (wave > 0 && spawnedInWave >= wave)
                {
                    // 한 무리를 다 내보냈다 → 쉬었다가 다음 무리
                    spawnedInWave = 0;
                    wait = Mathf.Max(wait, LastTruck.Networking.MonsterBalance.Interval(waveRestSeconds) * pace);
                }
                yield return new WaitForSeconds(wait);
            }
        }

        spawnRoutine = null;
    }

    /// <summary>
    /// 몬스터 한 마리 생성. 멀티플레이면 네트워크 몬스터(호스트), 아니면 기존처럼 Instantiate.
    /// </summary>
    private GameObject SpawnOne(Vector3 position)
    {
        if (LastTruck.Networking.NetworkMonsterSpawning.UseNetworkSpawn)
            return LastTruck.Networking.NetworkMonsterSpawning.Spawn(position, Quaternion.identity);

        return monsterPrefab != null ? Instantiate(monsterPrefab, position, Quaternion.identity) : null;
    }

    private Transform PickNetworkSpawnCenter()
    {
        Transform picked = LastTruck.Networking.NetworkMonsterSpawning.PickSpawnCenter(standingPlayerWeight, downedPlayerWeight, truckWeight);
        return picked != null ? picked : _spawnCenter;
    }

    private int CountAliveMonsters()
    {
        _aliveMonsters.RemoveAll(m => m == null);
        return _aliveMonsters.Count;
    }

    /// <summary>
    /// 스폰된 몬스터에 킬카운트 알림 컴포넌트를 부착한다.
    /// 몬스터 프리팹에 이미 붙어 있다면 중복 부착하지 않는다.
    /// </summary>
    private void AttachKillNotifier(GameObject monster)
    {
        if (monster.GetComponent<MonsterKillNotifier>() == null)
        {
            monster.AddComponent<MonsterKillNotifier>();
        }
    }

    #endregion

    #region 스폰 위치 계산

    /// <summary>
    /// 바닥 위 + 기존 스폰 위치들과 최소 간격을 만족하는 위치를 찾을 때까지 매 프레임 한 번씩 시도한다.
    /// 동기 while(true)와 달리 매 시도마다 한 프레임을 양보하므로 엔진이 멈추지 않는다.
    /// maxSearchAttempts 안에 못 찾으면 경고를 띄우고 실패(null)로 종료한다.
    /// </summary>
    private IEnumerator FindValidSpawnPosition(List<Vector3> alreadySpawned, System.Action<Vector3?> onResult)
    {
        int iterations = 0;

        while (maxSearchAttempts <= 0 || iterations < maxSearchAttempts)
        {
            iterations++;

            // 멀티플레이: 고른 기준점 주변에 자리가 없으면(동굴 안 등) 가끔 기준점을 다시 고른다.
            bool network = LastTruck.Networking.NetworkMonsterSpawning.UseNetworkSpawn;
            if (network && (iterations % 25 == 0 || _spawnCenter == null))
                _spawnCenter = PickNetworkSpawnCenter();

            if (_spawnCenter == null)
                break;

            // 안개가 낀 날씨에는 좀비가 더 가까이서 나타난다 (날씨 패널티)
            float distScale = LastTruck.WeatherDirector.SpawnDistanceScale;
            float effMin = minDistance * distScale;
            Vector3 candidateXZ = GetRandomPointInAnnulus(_spawnCenter.position, effMin, Mathf.Max(effMin + 3f, maxDistance * distScale));

            if (TryRaycastGround(candidateXZ, out Vector3 groundPoint) &&
                IsFarEnoughFromOthers(groundPoint, alreadySpawned) &&
                (!network || !LastTruck.Networking.NetworkMonsterSpawning.IsNearAnyPlayer(groundPoint, effMin)))
            {
                onResult(groundPoint);
                yield break;
            }

            // 매 시도마다 한 프레임 양보 -> 실패가 계속되어도 엔진이 멈추지 않음
            yield return null;
        }

        Debug.LogWarning($"[MonsterSpawner] 스폰 위치 탐색이 {iterations}회 시도했지만 실패했습니다. " +
                          $"조건(바닥 태그='{groundTag}', minSpacing={minSpacing})을 만족하는 위치가 " +
                          "부족한 맵일 수 있습니다. 해당 몬스터 스폰을 건너뜁니다.");
        onResult(null);
    }

    /// <summary>
    /// 플레이어 중심, minDistance ~ maxDistance 링 안에서 "면적 기준 균등 분포"로 점을 뽑는다.
    /// 단순히 각도와 반지름을 각각 균등하게 뽑으면 중심(minDistance)쪽 밀도가 높아지므로,
    /// r = sqrt(uniform(minDist^2, maxDist^2)) 공식으로 보정한다.
    /// 반환값은 y=0인 XZ 평면 오프셋이 적용된 월드 좌표(플레이어 y 기준)이며,
    /// 실제 y값은 이후 레이캐스트로 바닥에 맞춰 보정된다.
    /// </summary>
    private Vector3 GetRandomPointInAnnulus(Vector3 center, float rMin, float rMax)
    {
        float angle = Random.Range(0f, Mathf.PI * 2f);

        float rMinSq = rMin * rMin;
        float rMaxSq = rMax * rMax;
        float r = Mathf.Sqrt(Random.Range(rMinSq, rMaxSq));

        float x = center.x + r * Mathf.Cos(angle);
        float z = center.z + r * Mathf.Sin(angle);

        return new Vector3(x, center.y, z);
    }

    /// <summary>
    /// candidateXZ 위치의 상공에서 아래로 레이를 쏴서 groundTag가 붙은 콜라이더를 찾는다.
    /// </summary>
    private bool TryRaycastGround(Vector3 candidateXZ, out Vector3 groundPoint)
    {
        Vector3 rayOrigin = new Vector3(candidateXZ.x, candidateXZ.y + raycastStartHeight, candidateXZ.z);

        if (Physics.Raycast(rayOrigin, Vector3.down, out RaycastHit hit, raycastMaxDistance))
        {
            // 바닥 태그 + 걸을 수 있는 길(NavMesh)이 있어야 한다. 길이 안 구워진 구역(사막/채석장 등)에 나오면 좀비가 제자리에 굳는다
            if (hit.collider.CompareTag(groundTag) &&
                UnityEngine.AI.NavMesh.SamplePosition(hit.point, out UnityEngine.AI.NavMeshHit nav, 2.5f, UnityEngine.AI.NavMesh.AllAreas))
            {
                groundPoint = nav.position;
                return true;
            }
        }

        groundPoint = Vector3.zero;
        return false;
    }

    /// <summary>
    /// 기존에 스폰된 위치들과 minSpacing 이상 떨어져 있는지 확인한다.
    /// </summary>
    private bool IsFarEnoughFromOthers(Vector3 point, List<Vector3> others)
    {
        for (int i = 0; i < others.Count; i++)
        {
            if (Vector3.Distance(point, others[i]) < minSpacing)
            {
                return false;
            }
        }
        return true;
    }

    #endregion

    #region 기즈모

    // Scene 뷰 기즈모: minDistance / maxDistance 원을 항상 표시
    private void OnDrawGizmos()
    {
        Transform center = _spawnCenter != null ? _spawnCenter : player;
        if (center == null) return;

        DrawFlatWireCircle(center.position, minDistance, minDistanceColor);
        DrawFlatWireCircle(center.position, maxDistance, maxDistanceColor);
    }

    private void DrawFlatWireCircle(Vector3 center, float radius, Color color)
    {
        if (radius <= 0f) return;

        Gizmos.color = color;

        Vector3 prevPoint = center + new Vector3(radius, 0f, 0f);
        for (int i = 1; i <= gizmoCircleSegments; i++)
        {
            float angle = (i / (float)gizmoCircleSegments) * Mathf.PI * 2f;
            Vector3 nextPoint = center + new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius);
            Gizmos.DrawLine(prevPoint, nextPoint);
            prevPoint = nextPoint;
        }
    }

    #endregion
}
