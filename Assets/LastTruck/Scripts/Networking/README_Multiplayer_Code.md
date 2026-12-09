# Last Truck 멀티플레이 로비 - 개발자용 코드 설명

기능/규칙 정리는 `README_Multiplayer_Features.md`를 보세요. 이 문서는 코드를 고치거나 이어서 개발할 사람을 위한 설명입니다.

- 엔진: Unity 6000.3.23f1
- 네트워크: Photon Fusion 2 (Assets/Photon, Host 모드 = `GameMode.Host` / `GameMode.Client`)
- UI: uGUI + TextMeshPro, 한글 폰트는 Pretendard (SIL OFL 1.1, 라이선스 파일 동봉)

---

## 1. 처음 세팅하는 법

1. 브랜치를 받고 Unity로 프로젝트를 연다 (컴파일 에러가 없는지 확인).
2. Photon App ID 확인: `Tools > Fusion > Realtime Settings` 에 Fusion App ID가 들어 있어야 한다.
3. 메뉴 **`LastTruck > Multiplayer > Build Menu Scene (UI 자동 생성)`** 실행. 아래가 자동으로 만들어진다.
   - `Assets/Scenes/Menu.unity` (Build Settings 0번으로 등록, Demo_01이 없으면 뒤에 추가)
   - `Assets/LastTruck/Multiplayer/Prefabs/LobbyPlayerEntry.prefab` (네트워크 프리팹)
   - `Assets/LastTruck/Multiplayer/Prefabs/UI/SessionListRow.prefab`, `LobbyPlayerRow.prefab`
   - `Assets/LastTruck/Multiplayer/Fonts/Pretendard-Regular SDF.asset` (한글 TMP 폰트, Dynamic)
   - 아이콘 PNG를 Sprite로 임포트 설정, Photon 리전 `kr` 고정(비어 있을 때만), Fusion 프리팹 테이블 재빌드
4. `Menu` 씬을 열고 Play.

5. 캐릭터 멀티플레이 설치: 메뉴 **`LastTruck > Multiplayer > 0. 캐릭터 멀티플레이 전체 설치 (1~3 한 번에)`** (자세한 내용은 8장).

> 에디터 스크립트(`Networking/Editor/MenuSceneBuilder.cs`)는 UI 생성용 도구일 뿐이라, 생성 후 지워도 게임에는 영향이 없다.
> 다만 다시 실행하면 Menu 씬과 로비 UI 프리팹을 **덮어쓰므로**, 손으로 레이아웃을 다듬기 시작했다면 다시 실행하지 말 것.

### 여러 명 테스트

- 같은 PC: 빌드(.exe)를 하나 만들고 에디터 + 빌드로 실행하거나, ParrelSync로 에디터 복제본을 띄운다.
- 자동 생성 닉네임은 저장하지 않으므로 같은 PC에서 여러 개 띄워도 이름이 서로 다르게 나온다 (직접 바꾼 닉네임은 PlayerPrefs에 저장되어 공유됨).

---

## 2. 파일 구성 (`Assets/LastTruck/Scripts/Networking/`)

| 파일 | 역할 |
|---|---|
| `GameLauncher.cs` | 네트워크 관리자. NetworkRunner 생성/종료, 로비 접속, 방 만들기/참가/나가기, 준비·시작, 호스트 이탈 감지, 씬 전환. `INetworkRunnerCallbacks` 구현. DontDestroyOnLoad 싱글톤 |
| `LobbyUIController.cs` | Menu 씬 화면(방 목록 / 방 만들기 / 비밀번호 / 대기실). GameLauncher 이벤트를 구독해서 그리기만 한다 |
| `SystemUI.cs` | 로딩 패널 + 팝업 큐. DontDestroyOnLoad 싱글톤이라 게임 씬에서도 쓸 수 있다 |
| `LobbyPlayerEntry.cs` | 방 참가자 1명의 네트워크 데이터(닉네임/방장/준비). `NetworkBehaviour` |
| `SessionListRow.cs` | 방 목록 한 줄 UI |
| `LobbyPlayerRow.cs` | 대기실 참가자 한 줄 UI |
| `LobbyRules.cs` | 규칙 상수 모음(인원, 글자 수, 비밀번호 자릿수, 타임아웃, 세션 프로퍼티 키) |
| `PlayerProfile.cs` | 로컬 닉네임 생성/검증/저장 |
| `NetworkInputData.cs` | 인게임 입력 구조체(이동 방향, 버튼). 게임플레이 네트워크 전환 때 사용 |
| `Editor/MenuSceneBuilder.cs` | Menu 씬·UI·프리팹 자동 생성 에디터 도구 |

---

## 3. 전체 구조

```
[Menu 씬]
 ├─ [GameLauncher]  (DontDestroyOnLoad) ── NetworkRunner 오브젝트를 만들고 버림 (러너는 1회용)
 ├─ SystemCanvas    (DontDestroyOnLoad) ── SystemUI: 로딩 / 팝업 큐 (sortingOrder 100)
 ├─ MenuCanvas ─ LobbyUIController ── GameLauncher.Instance 이벤트 구독
 └─ EventSystem, Main Camera

GameLauncher --(StateChanged / SessionListUpdated 이벤트)--> LobbyUIController
LobbyPlayerEntry --(static Changed 이벤트)--> LobbyUIController, GameLauncher(방장 닉네임 캐시)
어디서든 --> SystemUI.ShowLoading / HideLoading / Alert / Confirm (정적 함수)
```

- Menu 씬을 다시 로드하면 씬 안의 `[GameLauncher]`, `SystemCanvas`가 새로 생기지만, `Awake`에서 기존 인스턴스가 있으면 **새로 생긴 쪽이 스스로 파괴**된다.
  그래서 다른 스크립트는 인스펙터로 GameLauncher를 연결하지 말고 **`GameLauncher.Instance`** 로 접근해야 한다.

### 상태 머신 (`LauncherState`)

```
Offline ─(다시 시도)─> ConnectingLobby ─> InLobby ─┬─ CreateSession ─> CreatingSession ─> InRoom
                                                   └─ JoinSession   ─> JoiningSession  ─> InRoom
InRoom ─(호스트 StartGameAsHost / OnSceneLoadStart)─> StartingGame ─(OnSceneLoadDone)─> InGame
InRoom/InGame ─(RequestLeaveSession 또는 연결 끊김)─> Leaving ─> (Menu 씬 로드) ─> ConnectingLobby ...
실패/취소/타임아웃 ─> 방 목록으로 복귀(ConnectingLobby) + 팝업
```

`LobbyUIController.OnLauncherStateChanged`가 상태에 따라 방 목록/대기실 패널을 켜고 끈다.

---

## 4. 핵심 동작 설명

### 4-1. NetworkRunner 수명

- Fusion의 `NetworkRunner`는 **한 번 끊기면 재사용 불가**. 그래서 로비로 돌아갈 때마다 `ShutdownRunnerAsync()` → `CreateRunner()`로 새로 만든다.
- 로비 접속(`JoinSessionLobby(SessionLobby.ClientServer)`)에 쓴 러너로 그대로 `StartGame`을 호출해 방을 만들거나 들어간다 (Fusion 공식 패턴).
- 우리가 의도해서 끄는 러너는 `_runner`를 **먼저 null로 비우고** 끈다. 그래서 `OnShutdown`/`OnDisconnectedFromServer`에서 `runner != _runner`이면 "의도한 종료"로 보고 무시하고, 같으면 "예상치 못한 끊김"으로 처리한다.

### 4-2. 로딩 + 타임아웃 + 취소 (`AwaitWithTimeout`, `_operationId`)

- 모든 요청(로비 접속/방 만들기/방 참가)은 `SystemUI.ShowLoading`으로 화면을 막은 뒤 `AwaitWithTimeout`으로 기다린다.
- `Task.WhenAny(요청, 15초)` 중 타임아웃이 먼저 끝나면 실패 처리 (`LobbyRules.OperationTimeoutSeconds`).
- 작업마다 `BeginOperation()`으로 번호를 올린다. await 이후 번호가 달라져 있으면(취소/다른 작업 시작) 그 결과는 **버린다**. 로딩의 [취소] 버튼은 `CancelCurrentOperation()` → 번호 증가 + 러너 종료 + 로비 복귀.
- 실패 사유(`ShutdownReason`) → 한국어 메시지 변환은 `DescribeFailure()`.

### 4-3. 방 정보(세션 프로퍼티)와 비밀번호

- `SessionName`은 방을 구분하는 **고유 키**라서 GUID를 쓴다. 화면에 보이는 제목은 세션 프로퍼티 `title`로 따로 보낸다.
- 세션 프로퍼티: `title`(string), `pw`(int, 0=공개 1=비공개). 인원은 `SessionInfo.PlayerCount / MaxPlayers` 기본값을 쓴다.
- **비밀번호 자체는 세션 프로퍼티에 넣지 않는다** (로비의 누구나 읽을 수 있음).
  - 참가자: `StartGameArgs.ConnectionToken`에 UTF-8 비밀번호를 실어 보낸다.
  - 호스트: `OnConnectRequest`에서 자기 `_hostPassword`와 비교해 `request.Accept()` / `request.Refuse()`.
  - 거절당한 쪽은 `ShutdownReason.ConnectionRefused`를 받고 "비밀번호가 올바르지 않습니다"로 표시한다 (현재 호스트가 거절하는 이유는 비밀번호뿐).
- 1인 방은 `IsVisible = false`로 만들어 목록에서 숨긴다. 게임 시작 시 `SessionInfo.IsOpen = false`로 닫는다.

### 4-4. 대기실 참가자 목록 (`LobbyPlayerEntry`)

- 호스트가 `OnPlayerJoined`(호스트 자신 포함)마다 `LobbyPlayerEntry` 프리팹을 스폰한다. Input Authority = 해당 플레이어.
- `[Networked]` 값 `Nickname(NetworkString<_32>)`, `IsHost`, `IsReady`는 **호스트만 쓴다**. 클라이언트는 RPC로 요청한다.
  - `RPC_SetNickname(string)`: 스폰 직후 본인이 호출
  - `RPC_SetReady(NetworkBool)`: 준비 버튼
- 값이 바뀌면 `[OnChangedRender]` → 정적 이벤트 `LobbyPlayerEntry.Changed` → UI 갱신. 혹시 이벤트를 놓쳐도 대기실은 0.5초마다 다시 그린다.
- `Spawned()`에서 `Runner.MakeDontDestroyOnLoad`를 호출해 **게임 씬으로 넘어가도 유지**된다 (인게임에서 방장 닉네임 등을 쓰기 위함).
- 시작 버튼 조건: `GameLauncher.AreAllPlayersReady()` = 엔트리 수 ≥ 접속 인원 && 방장 외 전원 `IsReady`. 호스트가 누르는 순간 한 번 더 검사한다.

### 4-5. 게임 시작 / 씬 전환

- 호스트: `IsOpen = false` → `Runner.LoadScene(SceneRef.FromIndex(Demo_01), LoadSceneMode.Single)`.
- 모든 참가자에서 `OnSceneLoadStart` → 로딩 표시, `OnSceneLoadDone` → 활성 씬이 Demo_01이면 `InGame` + 로딩 해제.
- 씬 이름은 `[GameLauncher]` 인스펙터의 `menuSceneName`, `gameSceneName`으로 바꿀 수 있다 (Build Settings에 있어야 함).

### 4-6. 호스트 이탈 / 연결 끊김

- 클라이언트는 호스트가 사라지면 `OnDisconnectedFromServer` 또는 `OnShutdown`을 받는다 → `HandleUnexpectedDisconnect`.
- 끊긴 뒤에는 네트워크 오브젝트가 전부 사라져 방장 닉네임을 읽을 수 없으므로, **방에 있는 동안 `LobbyPlayerEntry.Changed`에서 방장 닉네임을 미리 캐시**해 둔다 (`CachedHostNickname`).
- 메시지: 참가자였으면 `호스트 접속 끊김: {닉네임}`, 방장 자신이 끊겼거나 로비에서 끊기면 `서버와의 연결이 끊어졌습니다.`
- 게임 씬에 있었다면 `SceneManager.LoadSceneAsync(Menu)` 후 로비에 재접속한다. 팝업은 SystemUI가 씬 전환에도 살아 있어서 그대로 보인다.
- `OnApplicationQuit`에서 러너를 정상 종료해, 방장이 창을 닫으면 참가자들이 바로 끊김을 알 수 있게 했다.

### 4-7. 팝업 큐 (`SystemUI`)

- `SystemUI.Alert(title, message, onClosed, confirmLabel)` / `SystemUI.Confirm(title, message, onYes, onNo, yesLabel, noLabel)`
- 요청은 `Queue`에 쌓이고 하나 닫히면 다음 것을 보여준다. 팝업 패널은 로딩 패널보다 뒤(위)에 있어서 항상 위에 보인다.
- `SystemUI.ShowLoading(message, onCancel)` - onCancel을 넘기면 취소 버튼이 보인다. `SystemUI.HideLoading()`.
- SystemUI가 없는 씬에서 호출해도 에러 없이 로그만 남는다.

---

## 5. 자주 할 작업

- **규칙 값 바꾸기**: `LobbyRules.cs` (최대 인원, 글자 수, 비밀번호 자릿수, 타임아웃 등).
- **인게임 "나가기" 버튼 만들기**: 버튼 OnClick에서 `GameLauncher.Instance.RequestLeaveSession()` 호출. 방장이면 확인 팝업이 자동으로 뜬다.
- **인게임에서 팝업/로딩 쓰기**: `SystemUI.Alert(...)`, `SystemUI.ShowLoading(...)`.
- **UI 모양 바꾸기**: Menu 씬/프리팹을 직접 수정하면 된다. 단, 그 뒤에 에디터 메뉴를 다시 실행하면 덮어써지니 주의.
- **캐릭터 추가**: 8-4 참고 (데이터 에셋 만들고 목록에 넣고 메뉴 1, 2 실행).

---

## 6. 현재 한계 / 다음 작업

- **인게임 동기화 1단계만 적용**: 플레이어 스폰/이동/회전/이동 애니메이션/카메라, 맵 시드. 전투·몬스터·낮밤·인벤토리·트럭은 아직 각자 로컬 (8-6 참고).
- 재호스팅(방장 넘기기), Photon Host Migration은 미구현. 지금은 방장이 나가면 전원 방 목록으로.
- `ConnectionRefused` = 비밀번호 틀림으로 표시하는데, 나중에 다른 거절 사유(강퇴 등)를 추가하면 메시지를 구분하는 방법(예: 입장 후 RPC로 사유 전달)이 필요하다.

---

## 7. 문제 해결

| 증상 | 원인 / 해결 |
|---|---|
| 한글이 □로 보임 | 한글 폰트 에셋 생성 실패. `Assets/LastTruck/Multiplayer/Fonts/Pretendard-Regular.ttf`가 있는지 확인 후 메뉴 재실행 |
| 서로의 방이 목록에 안 보임 | 리전이 다름(`Tools > Fusion > Realtime Settings`의 Fixed Region이 모두 `kr`인지), 또는 App Version이 다른 빌드끼리 |
| 방 만들 때 "lobbyPlayerEntryPrefab이 비어 있습니다" | 메뉴 재실행, 또는 `[GameLauncher]` 인스펙터에 `LobbyPlayerEntry.prefab` 연결 |
| 스폰 시 프리팹을 못 찾는다는 Fusion 에러 | `Tools > Fusion > Rebuild Prefab Table` 실행 |
| 게임 시작 시 "Build Settings에 등록되어 있지 않습니다" | `File > Build Profiles`의 씬 목록에 Menu, Demo_01이 있는지 확인 |
| Demo_01에서 바로 Play하면 로비가 없음 | 정상. 멀티플레이는 Menu 씬에서 시작해야 한다 |
| 게임 씬에 들어갔는데 캐릭터가 안 나옴 | 메뉴 `1. 네트워크 프리팹 생성` 실행 여부, `Assets/LastTruck/Multiplayer/Resources/CharacterCatalog.asset`의 캐릭터마다 networkPrefab이 연결됐는지, `Tools > Fusion > Rebuild Prefab Table` |
| 캐릭터 선택 창의 초상화가 비어 있음 | 메뉴 `2. 캐릭터 초상화 촬영`에서 [전체 촬영] |
| 초상화 구도가 이상함 (너무 멀다/잘린다) | 촬영 창에서 화각/아래로 담는 범위/머리 위 여백/구도 상하 이동을 바꾸고 다시 촬영 |
| 캐릭터가 땅에 파묻히거나 떠 있음 | `NetworkPlayer_Base.prefab`의 CharacterController Center/Height 조정 (모든 캐릭터에 적용됨) |

---

## 8. 캐릭터 선택 + 인게임 멀티플레이 1단계

### 8-1. 에디터 메뉴 (`LastTruck > Multiplayer`)

| 메뉴 | 하는 일 | 다시 실행하면 |
|---|---|---|
| **0. 캐릭터 멀티플레이 전체 설치** | 아래 1 → 2(전체 촬영) → 3을 한 번에 | 1은 빠진 것만, 2·3은 새로 |
| **1. 네트워크 프리팹 생성 (캐릭터/몬스터/게임 상태)** | `Resources/CharacterCatalog.asset` 생성(비어 있으면 모든 CharacterStatsData 등록), 캐릭터마다 원본 프리팹(modelPrefab) 자동 연결, `Prefabs/Characters/NetworkPlayer_Base.prefab` + 캐릭터별 Variant 생성, networkPrefab 연결, Fusion 프리팹 테이블 재빌드 | "빠진 것만 만들기" / "모두 다시 만들기" 선택 |
| **2. 캐릭터 초상화 촬영** | 원본 프리팹을 임시 씬에서 Idle 자세로 세워 정면 얼굴~어깨를 찍고 `Multiplayer/Portraits/*.png`(투명 배경) 저장 → portrait 연결. 구도/조명 값은 창에서 조절(이 PC에 저장) | 덮어씀 |
| **3. 캐릭터 선택 UI 설치 (Menu 씬)** | 기존 Menu 씬은 그대로 두고 `RoomPanel/MyCharacter`, `MenuCanvas/CharacterSelect`만 추가, `CharacterPortraitSlot.prefab` 생성, `LobbyPlayerRow.prefab`에 초상화/캐릭터 이름 추가 | 이 도구가 만든 것만 지우고 새로 만듦 |

### 8-2. 새 파일

| 파일 | 역할 |
|---|---|
| `Characters/CharacterCatalog.cs` | 캐릭터 목록 (ScriptableObject, Resources). **목록 순서 = 캐릭터 번호**, 네트워크로는 번호만 보낸다 |
| `Characters/CharacterSelectUI.cs` | 대기실 내 캐릭터 위젯 + 전체 화면 선택 창 (미리보기 → [변경] 확정 → `LobbyPlayerEntry.RPC_SetCharacter`) |
| `Characters/CharacterPortraitSlot.cs` | 선택 창의 초상화 버튼 하나 |
| `Gameplay/NetworkPlayer.cs` | 캐릭터의 신분증(닉네임/캐릭터 번호, `Local`, `All`). 스폰 시 내 캐릭터면 `LocalPlayerBinder` 실행, 남의 캐릭터면 입력 읽는 스크립트(PlayerInteract/PlayerInventory/WeaponController/PlayerAttack 등) 끄기 |
| `Gameplay/NetworkPlayerMovement.cs` | Fusion `NetworkCharacterController`로 이동, 이동 애니메이션(isRun/isWalk) |
| `Gameplay/LocalPlayerBinder.cs` | 내 캐릭터에 카메라(Cinemachine/CameraFollow), HP바, 인벤토리·제작·미니맵 UI(`CraftingSceneBootstrap.SetupLocalPlayer`), (임시) 몬스터 스포너 연결 |
| `Gameplay/PlayerSpawnArea.cs` | 스폰 위치 (씬에 놓인 싱글플레이 캐릭터 자리 주변 원 위, 바닥 높이 레이캐스트) |
| `Gameplay/NetworkMapSeed.cs` | 호스트가 정한 맵 시드 읽기 |
| `Editor/LobbyEditorUI.cs`, `NetworkCharacterBuilder.cs`, `CharacterPortraitCapture.cs`, `CharacterSelectInstaller.cs`, `MultiplayerCharacterSetup.cs` | 위 에디터 메뉴들 |

### 8-3. 고친 기존 파일 (최소한만)

| 파일 | 변경 |
|---|---|
| `CharacterStatsData.cs` | 필드 추가: `portrait`, `description`, `modelPrefab`, `networkPrefab`, 프로퍼티 `DisplayName` (기존 값은 그대로) |
| `PlayerMove.cs` | 네트워크 캐릭터(NetworkPlayerMovement가 붙은 경우)면 입력/물리를 건너뛰고 창구 역할만. `SetFacing()`(조준 방향 동기화용) 추가. **싱글플레이 동작은 그대로** |
| `CameraFollow.cs` | target이 비어 있으면 건너뜀, `LateUpdate`로 변경 |
| `CraftingSceneBootstrap.cs` | 멀티플레이면: 씬의 싱글플레이 캐릭터 제거(그 자리를 스폰 위치로), 플레이어 관련 연결은 `SetupLocalPlayer()`로 미룸, 연습용 허수아비 생성 안 함 |
| `MapGenerator.cs` | 멀티플레이면 호스트 시드로 난수 생성 (모두 같은 맵) |
| `WeaponController.cs` | 조준 회전 한 줄을 `PlayerMove.SetFacing()`으로 (멀티에서도 방향 동기화) |
| `TruckInteractable.cs` | 멀티플레이에서는 탑승을 막고 안내 팝업 (트럭 단계에서 교체) |
| `GameLauncher.cs` | 캐릭터 스폰(고른 캐릭터/닉네임, 한 프레임 뒤), 입력에 조준 방향 추가, 게임 시작 시 맵 시드 설정, `IsOnlineSession` |
| `LobbyPlayerEntry.cs` | `CharacterIndex`, `MapSeed`, `RPC_SetCharacter`, `Find()` |
| `LobbyPlayerRow.cs`, `LobbyUIController.cs`, `PlayerProfile.cs`, `NetworkInputData.cs` | 초상화 표시, 캐릭터 번호 저장, `FaceDirection` 입력 |

### 8-4. 캐릭터 추가하는 법 (15명까지 계획)

1. 캐릭터 원본 프리팹을 만든다 (모델 + Animator + `Character` 컴포넌트, stats에 새 CharacterStatsData 연결). 기존 캐릭터와 같은 애니메이터 파라미터(isRun/isWalk/doAttack/doHit/doDie)를 쓸 것.
2. `Assets/LastTruck/Multiplayer/Resources/CharacterCatalog.asset`의 목록 **맨 뒤에** 새 데이터를 넣는다 (중간에 끼우면 기존 번호가 밀린다).
3. 데이터의 `playerName`(표시 이름), `description`(설명)을 채운다.
4. 메뉴 `1. 네트워크 프리팹 생성`(빠진 것만) → `2. 캐릭터 초상화 촬영`.
   선택 창과 스폰은 목록을 읽어서 자동으로 반영된다 (UI 수정 필요 없음).

### 8-5. 인게임 흐름

1. 호스트 [게임 시작] → `LobbyPlayerEntry.MapSeed` 설정 → 씬 로드.
2. 모든 PC에서 Demo_01 로드 → `CraftingSceneBootstrap.Awake`(순서 -100)가 멀티플레이 감지: 씬의 싱글플레이 캐릭터(Army) 비활성+삭제, 그 위치를 `PlayerSpawnArea`에 기록, 월드만 준비.
   `MapGenerator.Start`가 같은 시드로 같은 맵 생성.
3. 호스트 `OnSceneLoadDone` → 한 프레임 뒤 참가자마다 `CharacterCatalog`에서 고른 캐릭터 프리팹 스폰 (Input Authority = 그 참가자, onBeforeSpawned에서 닉네임/번호 설정).
4. 각 PC에서 `NetworkPlayer.Spawned`: 내 캐릭터면 `LocalPlayerBinder`, 남의 캐릭터면 입력 스크립트 끄기.
5. 매 틱 `GameLauncher.OnInput`이 카메라 기준 이동 방향 + 걷기 + 조준 방향을 보내고, `NetworkPlayerMovement.FixedUpdateNetwork`가 호스트(와 본인 예측)에서 이동, `Render`에서 애니메이션.

### 8-6. 코드 스타일

- 길고 기능이 여러 개인 스크립트는 `#region`으로 비슷한 기능끼리 묶었다 (IDE에서 접어서 볼 수 있음).
- 한글이 깨져 있던 `PlayerStats.cs`는 수정하면서 UTF-8로 바꿨다.

---

## 9. 인게임 2단계: 전투 / 몬스터 / 낮밤 / 게임 오버

### 9-1. 에디터 메뉴 1번이 추가로 만드는 것

| 에셋 | 내용 |
|---|---|
| `Multiplayer/Prefabs/NetworkGameState.prefab` | NetworkObject + `NetworkGameState` |
| `Multiplayer/Prefabs/Monsters/Monster_Network.prefab` | `Mr.No/Monster/Monster.prefab`의 **Variant** + NetworkObject + NetworkTransform + `NetworkHealth` + `NetworkMonster` (원본 몬스터를 고치면 따라온다) |
| `Multiplayer/Resources/NetworkPrefabRegistry.asset` | 위 두 프리팹 연결 (GameLauncher/MonsterSpawner가 읽음) |
| `NetworkPlayer_Base.prefab` | 이미 있으면 새로 만들지 않고 `NetworkHealth`(플레이어, 사망 3초 뒤 사라짐)만 추가 |

### 9-2. 새 파일

| 파일 | 역할 |
|---|---|
| `Combat/NetworkHealth.cs` | 동기화 체력. 클라이언트는 `RPC_RequestDamage`로 요청 → 호스트가 적용 → `RPC_PlayHit`으로 모두에게 피격 연출. 팀킬 금지, 사망 시 `IsDead` + 몇 초 뒤 Despawn. `DiedOnHost`(킬 집계), `Died`(연출) |
| `Combat/INetworkHealthListener.cs` | 체력 변화를 화면에 반영하는 쪽 (PlayerStats, Damageable)이 구현 |
| `Game/NetworkGameState.cs` | 로딩 대기(모두 준비 or 30초) → `GameManager.BeginNetworkGame`, 낮/밤 값 복사(클라이언트는 `ApplyNetworkState`), 인원수 → `GameManager.PlayerCount`, 트럭 내구도 동기화, 게임 오버 판정/팝업 |
| `Game/NetworkPrefabRegistry.cs` | 게임 씬 네트워크 프리팹 목록 (Resources) |
| `Monsters/NetworkMonster.cs` | 호스트 전용 AI: 트럭 기본 추적, 인식 범위 안 가장 가까운 플레이어로 전환(히스테리시스), 공격. NavMeshAgent는 경로만 계산하고 위치는 네트워크 틱에서 옮긴다(NetworkTransform과 충돌 방지). 클라이언트에서는 에이전트/기존 MonsterAI 끔 |
| `Monsters/NetworkMonsterSpawning.cs` | MonsterSpawner용 창구: 호스트만 스폰, 네트워크 몬스터 Spawn, 스폰 기준 = 트럭, 킬 집계 연결 |
| `Editor/NetworkGamePrefabBuilder.cs` | 9-1의 에셋 생성 |

### 9-3. 고친 기존 파일

| 파일 | 변경 |
|---|---|
| `Combat/Damageable.cs` | `INetworkHealthListener` 구현. 멀티에서는 `TakeDamage`가 호스트에 요청만 하고, 빨간색 깜빡임/데미지 숫자는 `OnNetworkHit`에서 모두에게 |
| `PlayerStats.cs` | 같은 방식 + 팀킬 무시, HP바는 동기화 값으로. UTF-8 변환 |
| `GameManager.cs` | 멀티: 준비될 때까지 대기(`BeginNetworkGame`), 클라이언트는 미러(`SetNetworkMirror`/`ApplyNetworkState`로 같은 이벤트 발생), 인원 배율 `quotaMultiplierByPlayerCount`, 게임 오버 후 정지 |
| `MonsterSpawner.cs` | 멀티: 호스트만 스폰, 트럭 기준, `maxAliveMonsters`(기본 30), 네트워크 몬스터 사용 |
| `TruckInformation.cs` | `CurrentDurability`/`MaxDurability`/`IsBroken`, 클라이언트용 `ApplyNetworkDurability` |
| `NetworkPlayer.cs` | 로딩 완료 RPC, 사망 시 조작 스크립트 끄기, `IsAlive`/`Health` |
| `NetworkPlayerMovement.cs` | 사망/시작 전/게임 오버면 이동 불가 |
| `GameLauncher.cs` | 대기 화면, 게임 상태 스폰, 게임 오버 처리(방장이 먼저 나가도 "호스트 끊김" 팝업 안 띄움) |
| `LocalPlayerBinder.cs` | 임시 몬스터 스포너 연결 제거 (이제 호스트가 트럭 기준으로 스폰) |

### 9-4. 조절할 값 (인스펙터)

- `Monster_Network.prefab` > NetworkMonster: 인식 범위 12 / 포기 거리 15 / 사거리 1.5 / 플레이어 피해 10 / 트럭 피해 10 / 쿨다운 1.2
- `Monster_Network.prefab` > NetworkHealth: 사라지는 시간 0.3 (체력은 원본 Damageable의 maxHealth)
- `NetworkPlayer_Base.prefab` > NetworkHealth: 사망 후 사라지는 시간 3 (체력은 캐릭터 스탯 maxHealth)
- Demo_01 `GameManager` > 인원별 쿼터 배율, `MonsterSpawner` > 동시 생존 상한
- `NetworkGameState.prefab` > 로딩 대기 최대 시간 30

### 9-5. 아직 로컬 (다음 단계)

- 무기 연출(들고 있는 무기 모델, 조준 자세, 총구/화염/화살 궤적)은 쏜 사람 화면에만 보인다. **피해와 피격 연출은 동기화됨.**
- 채집/개인 인벤토리/시설 가공, 트럭 운전/탑승(멀티에서 막아 둠)/수리.

## 10. 인게임 3단계: 트럭 인벤토리 동기화 / UI 폰트 / 몬스터 버그 수정

### 10-1. 트럭 인벤토리 동기화
- `Game/NetworkTruckInventory.cs` (NetworkGameState 프리팹에 같이 붙음, 메뉴 1번이 추가)
  - 호스트: `TruckInventory.Changed` → 슬롯 목록(카탈로그 아이템 번호 + 개수, 최대 64칸)을 `[Networked]` 배열에 쓰고 `Revision++`.
  - 클라이언트: `Revision`이 바뀌면 `ItemStackInventory.ReplaceAll`로 통째로 덮어씀 → `Changed` → 열린 트럭 창 다시 그림.
  - 요청 RPC(클라 → 호스트): 넣기 / 꺼내기 / 제작 / 원재료+10. 결과 아이템은 `[RpcTarget]` RPC로 요청한 사람에게만 준다.
- `TruckInventorySync` (같은 파일): UI가 부르는 창구. 싱글/호스트는 바로 처리, 클라이언트는 요청만.
  - `MoveItems` / `AddAndCount`: `AddItem`이 공간 부족 시 일부만 넣고 false를 돌려주는 문제로 생기던 복사 버그 방지.
- `ItemIndexLookup`: 아이템/레시피 ↔ `ItemCatalog` 순서 번호.
- 고친 팀 파일: `GameUIController` (트럭 관련 넣기/꺼내기/제작 → `TruckInventorySync`, 트럭 창 자동 갱신 `LateUpdate`),
  `TruckInventory` (클라이언트는 기본 지급 안 함), `ItemStackInventory` (`ReplaceAll` 추가).

### 10-2. UI 폰트
- `UI/InGameFonts.cs`: 씬 로드 시 유니티 기본 폰트(Arial/LegacyRuntime)를 쓰는 legacy `Text`만 Pretendard로 교체.
  `GameUIController`가 코드로 만드는 글자도 같은 폰트. 폰트는 `NetworkPrefabRegistry.uiFont` (메뉴 1번이 연결 + Hinted Smooth 설정).

### 10-3. 몬스터가 안 보이는데 트럭이 파괴되던 버그
- 원인: 트럭의 `WheelCollider`는 `Collider.ClosestPoint`를 지원하지 않아 입력 좌표를 그대로 돌려줌 → 거리 0 →
  몬스터가 스폰 위치(트럭에서 15~25m, 화면 밖)에서 움직이지 않고 트럭을 공격.
- 수정: `NetworkMonster.ClosestPointOnTruck`에서 바퀴/트리거 제외, 지원 안 되는 콜라이더는 `bounds`로 계산,
  몸체 콜라이더가 없으면 렌더러 범위 사용. 스폰 시 위치/내비메시 로그(`logSpawn`).

## 11. 인게임 4단계: 트럭 / 무기 연출 / 특산물 채집 / 나가기 메뉴 / 동료 표시

메뉴 `LastTruck > Multiplayer > 1. 네트워크 프리팹 생성`을 다시 실행해야 아래 컴포넌트가 프리팹에 붙는다.
- NetworkGameState 프리팹: `NetworkTruck`, `NetworkGathering` 추가 / 플레이어 Base 프리팹: `NetworkWeaponVisuals` 추가
- NetworkPrefabRegistry: `tmpFont`(Pretendard SDF) 연결

### 11-1. 트럭 (`Truck/NetworkTruck.cs`)
- 씬의 기존 트럭을 그대로 쓴다 (트럭에 NetworkObject를 붙이지 않음). 좌석 `[Networked] NetworkArray<PlayerRef>(4)`, 0 = 운전석.
- 탑승: `TruckInteractable.Interact` → `NetworkTruck.RequestBoard()` → 호스트가 거리 확인 후 좌석 배정. 내리기/라이트/운전석 이동도 요청 RPC.
- 운전: `GameLauncher.OnInput`이 운전석이면 `TruckThrottle/TruckSteer/TruckBrake`를 보냄 → 호스트가
  `Runner.TryGetInputForPlayer`로 읽어 `TruckMove.SetExternalInput` (TruckMove에 `useExternalInput` 추가, 키보드 직접 읽기 끔).
- 위치: 호스트가 매 틱 `TruckPosition/Rotation` 기록(호스트 Rigidbody 보간 켬) → 클라이언트는 Rigidbody kinematic + 스냅샷 보간 + 한 번 더 스무딩, 바퀴 모델은 움직인 거리만큼 굴림.
- 탄 캐릭터: `NetworkPlayerMovement`가 이동 대신 좌석으로 Teleport(호스트), `CharacterController.detectCollisions = false`.
  `NetworkPlayer.Render`가 모델/콜라이더를 숨기고 내 캐릭터면 입력 스크립트를 끔(내리면 끈 것만 복구). 몬스터는 탄 사람을 무시.
- 죽거나 나간 사람 좌석은 호스트가 비움(죽은 캐릭터는 트럭 밖으로 옮김). 운전자가 내리면 라이트 끔.

### 11-2. 무기 연출 (`Combat/NetworkWeaponVisuals.cs`)
- `WeaponController`에 이벤트(HeldWeaponChanged/ChargingChanged/FlameChanged/ShotFired/ImpactSpawned/ArrowFired)와
  "보여주기 전용" 모드(`SetRemoteView`) 추가. 복제본은 입력을 읽지 않고 받은 상태로 활 장착/조준 자세/불꽃을 그린다.
- 상태(든 무기/차징/화염)는 `[Networked]`, 순간 이펙트(궤적/맞은 곳/화살)는 `RpcTargets.All, InvokeLocal = false` RPC.
- 복제 화살은 `ArrowProjectile.LaunchVisual`(피해 없음). `NetworkPlayer`는 복제본의 WeaponController를 끄지 않는다.

### 11-3. 특산물 채집 (`Game/NetworkGathering.cs`)
- `SpecialResourceNode.Interact` → `NetworkGathering.TryHandleGather`: 게임 시작 후 + 가방 공간(보너스 아이템 포함) 확인 → 호스트 요청.
- 호스트 `TryTakeHit`(보너스 굴림/횟수 차감/고갈) → 결과를 요청자에게만 `[RpcTarget]` RPC. 고갈/재생성은 전원에게 RPC.
- 노드는 위치로 찾는다 (같은 시드 → 같은 위치). `SpecialResourceNode.AllNodes`, `DepletionChanged` 추가.

### 11-4. 화면 (`UI/`)
- `InGameHud.Ensure()` (NetworkGameState.Spawned): `InGameMenu`(ESC → `GameLauncher.RequestLeaveFromGame`),
  `TeammateNameplates`(화면 캔버스 이름표 + NetworkHealth HP바), `MinimapTeammateMarkers`(MinimapUI에 공개 속성 추가).

\r\n
## 12. 팀 클라이언트(CSJ/feat(v3))와 머지 (`NDH/feat(v2)`)

팀원 클라이언트 위에 네트워킹을 합친 브랜치. 팀 기능 중 "다른 사람에게 영향이 있는 것"은 호스트를 거치게 바꿨다.

### 12-1. 팀 API 변경 대응
- `CharacterStatsData`: `basicStats`/`utilityStats` 구조 + `uniqueAbility`. 우리 필드(초상화/설명/모델/네트워크 프리팹)는 유지, `DisplayName` = `PlayerName`.
- `Character.statsData`는 private → 빌더는 SerializedObject("statsData")로 설정. 이동 속도는 `Character.CurrentMoveSpeed` → `StatsData.ScaledMoveSpeed` 순.
- `Gameplay/LocalPlayerLookup.cs` (새 파일): 온라인이면 `NetworkPlayer.Local`의 컴포넌트, 오프라인이면 씬에서 찾기.
  팀 코드의 `FindObjectOfType<CharacterAbilityController/PlayerInventory>`(멀티에서 남의 캐릭터를 잡음)를 이것으로 교체.

### 12-2. 팀 기능 동기화
| 팀 기능 | 처리 |
|---|---|
| 능력(Army/Police 피해 배율, 광부 보너스, 대장장이 제작 할인) | 받는 사람/요청한 사람의 능력으로 호스트가 계산 (`NetworkGathering.GiveToInventory`, `RPC_RequestCraft`) |
| 경찰 표식 / 속박(Root) | `Damageable`에 합침, 속박된 몬스터는 `NetworkMonster`가 멈춤 |
| 채집 소품 `GatherableProp` | `NetworkGathering.TryHandleProp` → 호스트가 확인 후 모두에게서 제거 |
| 덫 `TrapController`/`TrapPlaced` | `NetworkGathering.TryPlaceTrap` → 호스트가 진짜 덫, 클라는 보여주기용(VisualOnly). 발동도 RPC |
| 트럭 수리 `TruckRepair` | `NetworkTruck.RequestRepair` (호스트가 내구도 회복) |
| 트럭 가공 | `TruckInventorySync.ConsumeIngredients` → 호스트가 재료 차감 후 결과 콜백 |
| 치트 버튼 | `TruckInventorySync.GrantRaw` |
| 무기(근접/총/소총/수류탄/화염/공격 애니) | `NetworkWeaponVisuals`에 이벤트 추가 (`RPC_HitEffect/Bullet/Grenade/AttackAnim/GunFired`), 수류탄은 `GrenadeProjectile.LaunchVisual`(피해 없음) |
| 이동 잠금/속도 배율(차징, 공격) | `NetworkInputData.SpeedMultiplier`, `PlayerMove.IsMovementBlocked` |
| 카메라 `CameraTargetSmoother` | `LocalPlayerBinder`가 내 캐릭터로 지정 |

### 12-3. 네트워크 캐릭터 프리팹
- `NetworkCharacterBuilder.CollectGameplayComponentTypes`: 기본 목록 + **원본 캐릭터 프리팹에 붙은 모든 스크립트**를 Base에 복사.
  팀원이 캐릭터에 새 스크립트를 붙이면 메뉴 1을 다시 실행하면 따라온다 (기존 Base에도 빠진 것만 추가).
- 입력 스크립트(Eat/Trap/Pouch 등)는 `NetworkPlayer.DefaultLocalOnlyTypes`로 남의 캐릭터에서 꺼진다.

### 12-4. 게임 씬 = MiningMapTest
- (도구는 실행 후 삭제됨) 게임 씬 설정: Build Settings(Menu → MiningMapTest, Demo_01 제외), Menu 씬 GameLauncher.gameSceneName,
  하이어라키를 `--- Managers --- / --- Camera & Light --- / --- Gameplay --- / Map / UI`로 묶음(빈 구분선 삭제), Map에 NavMeshSurface(자식 콜라이더 기준).
- NavMesh: 몬스터 길찾기용 NavMesh를 `Assets/Scenes/MiningMapTest/NavMesh-Map.asset`에 저장. 맵을 고치면 다시 굽는다.
- 씬의 싱글플레이용 캐릭터(활성화된 첫 캐릭터)가 멀티 스폰 위치가 된다.

### 12-5. 머지 후 추가 수정
- 트럭 가공 대기열: `Game/NetworkTruckProcessing.cs` (NetworkGameState). 호스트가 대기열 하나(레시피/대기/완성/TickTimer)를 관리,
  넣기(`RPC_RequestProcess`: 재료 차감 + 대기열) / 받기(`RPC_RequestClaim`: 가방에 들어가는 만큼) / 못 받은 만큼 되돌림. GameUIController는 `CurrentTruckJob()`으로 표시.
- 먹기: 멀티에서는 테스트용 시작 피해(EatController.startingDamage)를 주지 않음 (호스트 체력과 어긋나 음식만 사라지던 문제).
- 덫 피해 보너스: `Damageable.TakeDamage(amount, point, attackerAbility)` 추가, 덫은 설치자의 능력으로 계산.
- 남이 쏜 화살은 내 카메라를 흔들지 않음. 빌더가 [RequireComponent] 순서대로 스크립트를 지워 "Can't remove" 에러 없음.

### 12-6. 몬스터 스폰 / 애니메이션 / 에디터 도구 정리
- MiningMapTest 바닥 타일(01_Terrain의 Terrain/Terrain_Stone/ForestGroundTiles, 산·고원·호수·물·동굴 제외)에 `Ground` 태그 → MonsterSpawner 레이캐스트 스폰.
  (트럭 주변 15~25m에서 레이 1번당 약 35% 성공 → 200번 시도 안에 충분히 찾음). 맵에 바닥 타일을 추가하면 Ground 태그를 붙일 것.
- `Mr.No/Monster/Monster Animator`: 파라미터 `Speed`(float, 0.15 기준 Idle↔Walk), `Attack`(trigger, Any State → Attack → Idle).
  `Monster Attack` 클립은 루프 끔, 이벤트 OnAttackStart(0) / OnAttackHit(0.083) / OnAttackEnd(0.333).
- `NetworkMonster`: 호스트가 `[Networked] MoveSpeed`를 보내 모든 화면이 Speed에 반영, 공격은 `RPC_PlayAttack`으로 트리거.
  피해는 OnAttackHit 이벤트 순간(호스트)에 사거리+0.5m 안이면 들어감, 이벤트가 안 오면 클립에서 읽은 타격 시간 뒤 대신 처리.
  공격 애니메이션 동안은 제자리, 쿨다운은 클립 길이 이상. 싱글플레이 MonsterAI도 Speed를 넣는다.
- 지운 에디터 도구: 초상화 촬영, 캐릭터 선택 UI 설치, 0번 전체 설치, 게임 씬 설정/NavMesh 굽기(NavMesh는 Map의 NavMeshSurface 인스펙터 Bake로).
  남은 메뉴: `LastTruck > Multiplayer > 1. 네트워크 프리팹 생성`.

### 12-7. 기절/부활, 피격 연출, 점프, 스폰 포인트, 몬스터 경직
- **기절** (`NetworkHealth.IsDead` = 플레이어는 기절): 플레이어는 Despawn 안 함. `Revive(fraction)`(호스트), 이벤트 `Revived` / `DamagedOnHost(float)`,
  `INetworkReviveListener.OnNetworkRevived`. `NetworkPlayer`: `[Networked] Reviver/ReviveTimer`, 인스펙터 reviveSeconds 5 / reviveHealthFraction 0.3 / reviveRange 2.5 / grayscaleWhenDowned.
  기절 시 로컬 조작 스크립트를 끄고 부활 때 되돌림(`ReenableWhenAble`). 탑승 중 기절 → 트럭 옆으로.
- `Gameplay/PlayerReviver.cs` (런타임 추가, 로컬만): 가까운 기절 동료 찾기 → E 누르는 동안 `RequestRevive(true)`(0.25초마다 재전송), 그동안 PlayerInteract 끔. 호스트가 거리/상태를 확인하고 타이머 만료 시 부활.
- `UI/PlayerStatusHud.cs`: 피격 비네트 + 저체력 글로우, 기절 패널(부활 진행도, 싱글은 R 재시작), 부활 안내, 흑백 Volume(URP ColorAdjustments -100).
  `PlayerStatusHud.PlayLocalHit()` = 비네트 + `CameraShake.Shake(0.08)`, `ShowDamageNumber()` = 머리 위 DamagePopup. PlayerStats가 호출 (숫자는 모두, 비네트/흔들림은 본인만).
- 동료 표시: 이름표 "(기절)" 빨강 + 부활 진행도, 미니맵 빨간 점. 게임 오버 문구 "모든 플레이어가 기절했습니다."
- **점프**: `NetworkInputButton.Jump`(Space), `NetworkPlayerMovement`가 `PreviousButtons`로 WasPressed + Grounded일 때 `Jump()` (jumpImpulse 6), `JumpCount`로 "Jumping Up" 애니. 싱글 PlayerMove도 Space.
- **ESC 확인창**: `SystemUI` 팝업에 Tag, `SystemUI.Dismiss("LeaveGame")`를 게임 오버/호스트 끊김 때 호출.
- **스폰 포인트** (`Multiplayer/Prefabs/SpawnPoints/`): `PlayerSpawnPoint`(size/minSpacing 상자 안 랜덤 + 바닥 스냅, 게임 시작 후 삭제), `TruckSpawnPoint`(Awake에 트럭 이동 후 삭제). 기즈모로 범위 표시. `PlayerSpawnArea`가 우선 사용.
- **몬스터 스폰 기준점**: `MonsterSpawner` standingPlayerWeight / downedPlayerWeight / truckWeight, 몬스터마다 기준점 선택, 플레이어 minDistance 안 제외 (`NetworkMonsterSpawning.PickSpawnCenter/IsNearAnyPlayer`).
- **새 몬스터** `LastTruck/Monster/Prefab/Base mesh MonsterMutant7 skin2` + `Monster Animator2` (Speed/Attack/Hit/Dead, idle3·walk4·attack3·gethit1·death1).
  FBX 클립 이름이 전부 "Take 001"이라 `MonsterAnimationSet` 컴포넌트에 클립을 직접 연결 (attackHitTiming 0.45, stunImmunitySeconds 1, corpseLingerSeconds 0.5).
  경직: 호스트 `DamagedOnHost` → 공격 취소 + `RPC_PlayHit`, 사망: `Dead` + 콜라이더 끔, DespawnDelay = 사망 클립 + 0.5초. 싱글 MonsterAI도 Damageable `Damaged/Died` 이벤트로 동일.
  메뉴 1이 원본에 콜라이더가 없으면 CapsuleCollider를 맞춰 추가하고, 원본이 바뀌면 Monster_Network를 다시 만든다.

## 13. 서버 안정화: 방장 변경(호스트 마이그레이션) / 재접속 / 검증 / AOI / F3 (`NDH/feat(v3)`)

### 13-1. 설정 (`Photon/Fusion/Resources/NetworkProjectConfig.fusion`)
- `HostMigration.EnableAutoUpdate = true`, `UpdateDelay = 5` (5초마다 스냅샷 → 방장이 나가면 최대 5초 전 상태로 이어감).
- `Simulation.ReplicationFeatures = 2` (Interest Management, AOI). 몬스터만 AOI, 나머지는 Global.
- Fusion은 실제 시간으로 돌아서(`SimulationTimeMode` Unscaled) `Time.timeScale = 0` 일시정지 중에도 재연결은 계속된다.

### 13-2. 새 파일
| 파일 | 역할 |
|---|---|
| `GameLauncher.Session.cs` (partial) | 재접속 정보, `OnHostMigration`, `HostMigrationResume`, 돌아온 사람 캐릭터 붙이기, `LogSession`/`RecentLog` |
| `Session/SessionTicket.cs` | 접속 토큰 `LT1\n버전\n기기ID\n비번`, `GameVersion`(`Application.version/n프로토콜`), `DeviceId`(PlayerPrefs GUID) |
| `Session/NetworkPause.cs` | 게임 전체 멈춤. 이유(reason)별 Begin/End/EndAll. timeScale 0, 소리, EventSystem, 로딩 문구 |
| `Session/RpcGuard.cs` | 요청 RPC 검증: `Allow`(초당 횟수), `Near`(거리) |
| `Game/NetworkInterest.cs` | AOI 켜짐 확인, 스폰 직전 `ObjectInterest` 지정 |
| `UI/NetworkStatsHud.cs` | F3 네트워크 상태 창 (OnGUI) |

### 13-3. 방장 변경 흐름
1. 클라이언트 `OnHostMigration` → 게임 중이 아니면 방 목록. 게임 중이면 `NetworkPause.Begin(migration)`, 내 가방을 `NetworkPlayer.PendingLocalBag`에 저장,
   화면의 네트워크 오브젝트는 남겨 두고(멈춘 모습) 내 옛 캐릭터 입력 스크립트를 끈 뒤 `Shutdown(false, HostMigration)`.
2. 새 러너 `StartGame(HostMigrationToken, HostMigrationResume)`. 씬은 이어받음(`IsSceneTakeOverEnabled`), 씬 오브젝트는 자동 복원.
3. 새 방장 `HostMigrationResume`: 스냅샷의 프리팹 오브젝트를 `Spawn + CopyStateFrom`(LobbyPlayerEntry, 씬 오브젝트 제외).
   캐릭터는 주인 없음 + `HostBeginClaimWait(20초)`, 트럭 좌석은 PlayerRef가 바뀌므로 전원 하차. 들어온 사람은 기기ID로 원래 캐릭터를 되찾음.
4. `NetworkGameState`(IsResume) → `GameManager.TakeOverAsHost()` → `HostTakenOver` → `MonsterSpawner`가 2초 뒤 남은 몬스터 목록 재구성 + 부족분 스폰.
5. 새 방장의 `NetworkGameState.Held` = 되찾기 대기 캐릭터가 있음 → 모든 컴퓨터 `NetworkPause(hold)`. 몬스터 `FixedUpdateNetwork`, 피해, 이동 입력(`AllowPlayerControl`)이 멈춘다.
6. 내 캐릭터를 다시 받으면(최대 15초) 남겨 둔 옛 오브젝트 삭제 + `NetworkPause.End(migration)`. 실패 → 방 목록 + 알림.

### 13-4. 나간 사람 / 재접속 (3분)
- 방은 게임 중에도 열림, 세션 속성 `ing=1`. 방 목록은 `재접속 가능`(내가 있던 방, 3분 안) / `게임 중`으로 표시, 재접속만 허용.
- `OnPlayerLeft`(게임 중) → `NetworkPlayer.HostMarkDeparted(180초)`: 트럭 하차, 입력 권한 None, 캐릭터 숨김(렌더러/콜라이더), `All`에서 빠짐(몬스터/게임 오버/HUD 제외).
- 가방은 주인이 0.4초 간격으로 `RPC_ReportBag` → 호스트 `[Networked]` 배열에 보관. 돌아오면 `HostReattach` → `RestoreBag` → 주인 컴퓨터가 가방 복원.
- 3분 지나면 `HostExpireDeparted`: 가방을 트럭 인벤토리로 옮기고 Despawn.
- `OnConnectRequest`: 버전 다름 / 비번 틀림 / 게임 중 + 기다리는 캐릭터 없음 → 거절.

### 13-5. 검증 (`RpcGuard`)
- 클라이언트 → 호스트 요청 RPC 전부에 `RpcInfo` + 초당 횟수 제한(기본 15, 트럭 인벤토리 60, 가공/채집 30, 터렛 조준 60, 피해 80). 넘친 요청은 버리고 F3 기록에 남김.
- 피해 요청: 기존 `maxDamagePerHit` 상한 + 보낸 사람과 대상 거리 120m 이내.

### 13-6. AOI / F3 / 시간 제한
- `NetworkGameState.HostUpdateInterest`: 매 틱 플레이어(탑승 중이면 트럭) 위치에 `AddPlayerAreaOfInterest(반경 interestRadius=60m, 인스펙터)`. 0이면 끔.
- 몬스터 스폰 `onBeforeSpawned`에서 AreaOfInterest, 캐릭터/복원 오브젝트는 Global.
- F3: 버전, 방, 역할, 핑, 틱, 접속/캐릭터 수, 보이는 몬스터 수, AOI, 일시정지, 최근 기록 8줄.
- 게임 씬 불러오기 60초 초과 → 방 목록 + 알림. `NetworkGameState.HostName`으로 새 방장 닉네임 공유.

### 13-7. 그 외
- 로비 버그: 방 만들기 창을 다시 열 때 토글은 `SetIsOnWithoutNotify`라 "공개/비공개" 글자가 안 바뀌던 문제 → `RefreshPasswordFieldState`에서 글자도 갱신.
- 트럭 클라이언트 운전자 예측: 호스트가 `TruckVelocity/AngularVelocity`를 올리고, 운전자 화면만 RTT+2틱(최대 0.35초)만큼 앞당겨 그림.

### 13-8. 2PC 테스트 후 수정
- 새 방장이 자기 캐릭터를 못 붙이던 문제: 복원 콜백 시점엔 내 플레이어가 아직 방에 없음 → `StartGame` 완료 직후 `HostAttachReturningPlayer(LocalPlayer)` 한 번 더. 기기 ID로 못 찾으면 닉네임으로.
- 한 사람에게 캐릭터 2개가 붙어 같이 움직이던 문제: 이미 캐릭터가 있는 플레이어에게는 다시 붙이지 않음.
- 같은 PC에서 여러 개 실행(에디터+빌드, ParrelSync)하면 PlayerPrefs가 같아 기기 ID가 겹침 → 이름 있는 Mutex로 실행 슬롯 번호를 붙여 구분 (`SessionTicket.AcquireInstanceSlot`).
- 카메라: `LocalPlayerBinder`가 다른 네트워크 캐릭터를 보고 있던 카메라도 새 내 캐릭터로 바꿈.
- 접속 거절 문구: 공개 방/재접속이면 "비밀번호" 대신 실제 상황에 맞는 문구.
- 새 방장 화면에서 내 캐릭터가 사라지고 "캐릭터를 찾지 못했습니다"가 뜨던 문제: Fusion은 `IInputAuthorityGained/Lost`를 **클라이언트가 복제 받을 때만** 부르고,
  호스트가 자기 캐릭터에 `AssignInputAuthority`하면 부르지 않는다 → `NetworkPlayer.HostSetInputAuthority`가 로컬 플레이어면 직접 `OnLocalAuthorityGained/Lost` 호출 (카메라/HUD/입력 다시 연결).
- 복원 직후 주인 없는 캐릭터에 되찾기 대기가 안 걸리는 경우 대비: `StartGame` 완료 뒤 `HostEnsureClaimWait`.
- 재접속한 사람이 게임 위에 대기실 화면이 뜬 채 멈추던 문제: 게임 중인 방에 들어가면 접속이 끝나기 전에 씬 로딩이 시작됨 → `OnSceneLoadStart`에서 JoiningSession도 StartingGame으로, `JoinSessionByName` 성공 후 게임 씬이면 InRoom으로 돌리지 않음.
- 재접속자 화면에 대기실이 남던 문제(2차): 방장 변경 뒤 방에 들어가면 게임 씬이 메뉴 위에 덧붙여 불러와짐 → `OnSceneLoadDone`이 게임 씬을 활성화하고 메뉴 씬을 내림.
- 방장 변경 시간 단축: 지금 방에 있는 모두가 캐릭터를 받으면 남은 주인 없는 캐릭터(나간 방장)는 바로 자리 비움 → 멈춤 즉시 해제 (`NetworkGameState.HostResolveReclaiming`).
  되찾기 대기 20→10초, 스냅샷 주기 5→2초, 방장이 ESC로 나갈 땐 `PushHostMigrationSnapshot()`으로 직전 상태를 올리고 나감(최대 2초).
- 재접속자가 여전히 대기실에 남던 진짜 원인(3차): 방장이 바뀐 뒤 새 방장의 **네트워크 씬 목록이 비어** 있어서 재접속자가 게임 씬을 아예 불러오지 않음
  (네트워크 오브젝트만 메뉴 씬에 생김). → `EnsureGameSceneRegistered`: 새 방장이 떠 있는 게임 씬을 `LoadScene(Additive)` + 씬 이어받기로 목록에 올림(다시 불러오지 않음, Single은 런타임 오브젝트를 지우므로 금지).
  재접속자는 Additive로 받으므로 `OnSceneLoadDone`이 게임 씬 활성화 + 메뉴 씬 내림. 이미 게임 중이면 `OnSceneLoadStart` 로딩 화면 생략.
- 멈춤 안내 UI: `UI/NetworkPauseOverlay.cs` (반투명 배경 + 카드 + 회전 로딩 점 + 경과 시간, unscaled 시간, sortingOrder 90). `NetworkPause.Begin(reason, message, title)`.
- 참고(Fusion 소스 확인): `Shutdown`은 `destroyGameObject=false`여도 네트워크 오브젝트를 모두 파괴한다. `GetResumeSnapshotNetworkObjects`는 씬 오브젝트를 돌려주지 않는다(씬 오브젝트는 `GetResumeSnapshotNetworkSceneObjects`). 게임 시스템은 모두 NetworkGameState 프리팹에 있어 영향 없음.

## 14. 몬스터 종류 / 웨이브 / 채팅 / 배너

### 14-1. 몬스터 종류 (`Monsters/MonsterCatalog.cs`, `NetworkMonster.cs`)
- 프리팹은 그대로 1개(Monster_Network, 원본 `LastTruck/Monster/Prefab/Zombie.prefab` = Synty City Zombies). 종류는 `[Networked] KindValue`(MonsterKind 번호)로 구분하고 수치/모습은 표에서 읽는다.
- 표: `Resources/MonsterCatalog.asset` (메뉴 `LastTruck > Multiplayer > 2. 몬스터 종류·웨이브 표 만들기`). 에셋이 없으면 코드 기본값(기획표)을 쓴다.
- 기획표 → 코드: 이동 속도 값 × `speedScale`(0.2) = m/s, 공격 속도는 "초당 횟수" (쿨다운 = 1/값), 밤마다 체력 +12% / 공격력 +8% (`healthPerNight`, `damagePerNight`).
- 스폰: `NetworkMonsterSpawning.Spawn` → `MonsterWaveDirector.HostPickKind()`(이번 밤 비율, 보스 수) → onBeforeSpawned에서 `NetworkMonster.InitializeBeforeSpawn(kind, night)` (체력은 `NetworkHealth.SpawnMaxOverride`).
- 모습: `ZombieVariant.ApplyNames`(종류별 몸 메시 목록에서 NetworkId로 선택 → 모든 화면 같음), 크기, 색(_BaseColor 곱), 애니메이션 속도.

| 종류 | 체력 | 공격 | 공격/초 | 속도 | 범위 / 특징 | Synty 몸 |
|---|---|---|---|---|---|---|
| 워커 | 50 | 8 | 0.7 | 10 | 단일 | 일반 시민들 |
| 탱커 | 200 | 15 | 1.0 | 15 | 앞쪽 반원 2.4m, 크기 1.3 | Footballer, RiotCop, Firefighter |
| 붐버 | 30 | 30 | - | 20 | 플레이어를 본 뒤(14m) 6초 후 4.5m 원 폭발(트럭 ×1.5), 깜빡임 | HotDogSuit, Roadworker, FastfoodWorker |
| 버서커 | 90 | 14 | 1.3 | 20 | 단일, 인식 16m, 붉은색 | Military, Gangster, Punk, Prisoner |
| 빅 보이 | 400 | 40 | 1.6 | 25 | 앞쪽 반원 4m, 크기 1.8, 웨이브 bossCount | Biker, Jock |
| 스나이퍼 | 40 | 12 | 0.8 | 13 | 13m에서 투사체(떨어진 곳 1.1m 안이면 맞음) | Police, Diver |
| 타겟터 | 60 | 14 | 0.8 | 15 | 12m, 트럭 우선 | Bellboy, Clown, Cheerleader |
| 오염체 | 70 | 5 | 0.5 | 10 | 9m 포물선 → 오염 지대 3초(반경 2.2m, 1초마다 5) | BioHazardSuit, Patient, Paramedic |

- 원거리/오염/폭발 연출은 `MonsterEffects`(코드로 만든 구슬·바닥 원·폭발, Sprites/Default 셰이더), RPC로 모두에게. 피해 판정은 호스트.

### 14-1b. 종류별 프리팹 (`Monster_{종류}.prefab`)
- 위치: `Assets/LastTruck/Multiplayer/Prefabs/Monsters/Monster_Walker.prefab` … `Monster_Polluter.prefab` (8개, `Monster_Network.prefab`의 Variant).
- 만드는 법: 메뉴 `LastTruck > Multiplayer > 3. 몬스터 종류별 프리팹 만들기` (메뉴 1도 없는 것만 자동 생성). `NetworkPrefabRegistry.monsterKindPrefabs`에 종류 순서대로 연결, Fusion 프리팹 테이블 재빌드.
- 프리팹에서 고치는 것: 루트 Scale(크기), `MonsterAppearance`(종류/색/애니메이션 속도), `ZombieVariant.Allowed Bodies`(Synty 몸 메시 목록). 모델을 통째로 바꿔도 된다.
- 수치(체력/공격/속도/사거리/특수 공격)는 계속 `MonsterCatalog`에서 종류로 읽는다. 표의 모습 값(scale/tint/bodies/animationSpeed)은 프리팹을 처음 만들 때 기본값으로만 쓴다.
- 스폰: `NetworkMonsterSpawning.Spawn` → `registry.GetMonsterPrefab(kind)` (비어 있으면 기본 프리팹 + 표 모습 값).
- 주의: 메뉴 1이 원본 변경으로 `Monster_Network`를 다시 만들면 Variant 부모가 끊긴다 → 메뉴 3에서 다시 만들 것.

### 14-2. 웨이브 (구조만, `MonsterWaveData`)
- `fromNight` 이상인 밤 중 가장 큰 항목을 쓴다: 제목, 설명, 종류별 비율(weights), 보스 수(bossCount).
- 기본: 1밤 워커만 / 2밤 탱커·붐버 / 3밤 원거리 + 빅 보이 1 / 4밤 오염체·버서커 / 5밤~ 전부 + 빅 보이 1.
- 밤 시작: `WaveAnnouncer`가 각 컴퓨터에서 배너 + 채팅 경고 (GameManager.OnNightStarted는 클라이언트도 불림 → 네트워크 불필요).
- 빅 보이 등장: 호스트 `NetworkGameState.HostAnnounce` → 모두에게 배너 + 경고.

### 14-3. 채팅 (`UI/ChatHud.cs`, `NetworkGameState` RPC)
- 좌하단, Enter로 열고 Enter 보내기 / Esc 닫기. 10초 뒤 흐려지고 열면 다시 보임. 최대 80자, `<`/`>`는 전각으로 바꿔 리치 텍스트 막음.
- 보내기: `RPC_SendChat`(호스트, 초당 3회 제한) → `RPC_Chat(보낸 사람, 내용, 종류)` → 모두. 색: 플레이어 닉네임 하늘색 + 흰 글자 / 시스템 노랑 / 경고 주황.
- 시스템 메시지: 나감(3분 재접속), 다시 들어옴, 3분 지나 가방 → 트럭, 새 방장(멈춤이 풀린 뒤 `TakePendingAnnouncement`), 방장 나감(각자), 밤/아침.
- 입력 중 조작 막기: `GameLauncher.OnInput`이 빈 입력, 내 캐릭터의 키 읽는 스크립트를 잠시 끔(`NetworkPlayer.SetChatSuspended`), ESC 메뉴/트럭 키/부활/WorldClickInteractor(Esc·Tab·클릭)에 `ChatHud.IsTyping` 확인.

### 14-3b. 테스트 명령 (`Game/DebugCommands.cs`)
- 채팅에 `/`로 시작하는 글을 보내면 호스트가 실행하고 결과를 모두에게 알린다 (누가 했는지 표시).
- `/giveall [개수]`: ItemCatalog의 모든 아이템을 트럭에 (도구/무기는 1개씩 최대 내구도, 나머지는 한 묶음 최대치 또는 [개수]). `/cleartruck`: 트럭 비우기.
- `/night [회차]`: 바로 밤 시작 (`GameManager.DebugStartNight`, 회차를 주면 그 밤의 웨이브/쿼터). `/killall`: 몬스터 모두 처치. `/help`.
- 트럭 인벤토리 네트워크 칸 64 → 128 (아이템 104종이 다 들어가도록), `NetProtocol` 13.

### 14-4. 배너 (`UI/WaveBanner.cs`)
- 화면 가운데 위쪽(+230), 제목 60 / 설명 28, 0.35초 나타남 → 4초 → 0.6초 사라짐 (실제 시간).

## 15. 메뉴 화면 새 디자인 / 설정 / 키 설정 (`NDH/feat(v5)`)

CSJ/feat(v5)의 UI Toolkit 로비(Kenney 스킨)를 새 디자인(녹슨 금속 + 해저드 테이프 + 스텐실)으로 교체했다. 캐릭터 선택 기능은 그대로.

### 15-1. 파일
- `UI/LobbyToolkitView.cs` (공통 + 배경 5겹/먼지/로고 빛) + `.Title` / `.Sessions` / `.Room` / `.Settings` / `.Character` (partial).
  `LobbyUIController.Awake → LobbyToolkitView.TryCreate()` 그대로. PanelSettings는 `LastTruckHudPanelSettings` 복사본(1920x1080, Expand).
- `Resources/UI/LastTruckMenu.uss` (예전 `LastTruckLobby.uss`는 더 안 씀), `Resources/UI/Menu/*` (배경 5겹, 판/버튼/테이프/볼트, 아이콘), `Resources/UI/Fonts/*` (Pretendard Bold/ExtraBold, Black Ops One, OFL 라이선스 파일 포함).
- `GameLauncher.Menu.cs`: 방 코드(`code` 프로퍼티, 6자리, 0/O/1/I 없음, `FindSessionByCode`), 방 이름 바꾸기(`RenameRoom` → `title` 프로퍼티 갱신, 참가자는 `RoomTitle`이 프로퍼티를 따라감), `RoomPassword`(방장=정한 값, 참가자=입력한 값), 재접속 `HasReconnect`/`ReconnectSecondsLeft`/`AbandonReconnect`, 타이틀에서 조용히 로비 접속(`EnterLobbyQuietly`, `MenuControlsLobbyConnect`).
- `Scripts/Settings/KeyBindings.cs` (전역): `GameAction` 18개, `Held/Down/Up`, `Horizontal/Vertical(+Smooth)`, `Assign`(겹치면 맞바꿈), PlayerPrefs `LastTruck.Key.*`.
- `Scripts/Settings/GameSettings.cs` + `AudioChannel.cs`: 전체/효과음/배경음, 해상도/화면 모드/품질/FPS/VSync. `GameLauncher.Start`의 `Screen.SetResolution(800,800)` 대신 `GameSettings.ApplyAll()` (저장값 없으면 800x800 창 모드 그대로).

### 15-2. 키 설정으로 바꾼 곳 (기본값 = 예전 키)
- 이동 축: `GameLauncher.OnInput`, `PlayerMove`, `PlayerStamina`, `TruckMove` (방향키는 다른 행동에 안 쓰이면 계속 동작).
- 달리기 `PlayerStamina` / 점프·브레이크 `PlayerMove`, `TruckMove`, `GameLauncher` / 상호작용 `PlayerInteract`, `PlayerReviver`, `PouchController`, `TrapController`, `NetworkTruck`, `TruckInteractable`, `GameLauncher`
- 인벤토리(Tab) `WorldClickInteractor`, `TruckRadialMenu` / 채팅 `ChatHud` / 라이트 `NetworkTruck`, `TruckLight` / 운전석 F, 포탑 T `NetworkTruck`, `TruckInteractable` / 재장전 `TruckTurret` / 퀵슬롯 `PlayerInventory`
- 공격(마우스 왼쪽, 고정): `WeaponController`, `PlayerAttack`, `EatController`, `FishingController`, `TruckTurret`, `GameLauncher`
- 안내 글자도 바뀐 키 이름으로: `NetworkTruck` 좌석 안내, `TruckTurret`, `TruckInteractable`, `PlayerStatusHud` 부활, `LastTruckHud` 키 안내(메뉴에서는 숨김), 트럭 거점 안내.
- 그대로인 키: ESC, F3, Q(버리기)/Shift, Left Alt(커서), J/K(임무), F4~F11·Ctrl+A(디버그), 마우스 오른쪽(조준/취소).

### 15-3. 새 키 추가하는 법
1. `GameAction`에 항목 + `Infos`에 (이름, 기본 키) 추가 (설정 창 순서 = 배열 순서, 9개째부터 오른쪽 열).
2. 쓰는 곳에서 `KeyBindings.Down(GameAction.X)`.

### 15-4. 화면 메모
- 처음 실행(저장된 닉네임 없음)이면 타이틀에서 닉네임 창. 닉네임 2~12자(`LobbyRules.NicknameMaxLength` 16 → 12).
- 게임 후 메뉴로 돌아오면 타이틀을 건너뛰고 방 목록. 재접속 가능하면 그 방이 맨 위(초록) + 남은 시간 띠, 다른 방/방 만들기/코드 참가는 막히고 [다시 들어가기] / [재접속 포기].
- 새로고침 = 로비 다시 접속(목록을 새로 받음).

## 16. 방 관리 / 게임 후 방으로 / 조작 개선 (`HYH/feat(v3)` 위)

### 16-1. 파일
- `GameLauncher.Room.cs` (새 파일): 게임 후 방으로 돌아가기, 추방(+기기 ID 차단), 방장으로 설정(방 다시 만들기).
- `LobbyPlayerEntry`: RPC `RPC_NotifyKicked`(→ 그 사람), `RPC_HostTransfer`(→ 모두), `RPC_ReturningToRoom`(→ 모두). `SessionTicket.NetProtocol` 14 → 15.
- `SystemUI`: `ISystemUIView` 추가. `SystemUI.SetView/ClearView`로 등록된 화면이 있으면 uGUI 패널 대신 그 화면이 팝업/로딩을 그린다(큐/콜백은 그대로 SystemUI).
- `UI/LobbyToolkitView.System.cs` (새 파일): 메뉴에서 ISystemUIView 구현(모달 + 로딩 판, Enter/Esc). `LobbyToolkitView.Room.cs`: 참가자 칸 우클릭 메뉴.
- `SettingsMenu.ShowChoice / CloseAlert`: 게임 오버·엔딩 창 버튼 2개. `GameLauncher.ShowGameEndPopup`이 부른다(`NetworkGameState`, `StoryDirector`).

### 16-2. 방으로 돌아가기 흐름
1. 방장 [방으로 돌아가기] → `RPC_ReturningToRoom`(모두 로딩 창, 알림 창 닫기).
2. 0.4초 뒤 방장: LobbyPlayerEntry를 뺀 네트워크 오브젝트 Despawn, 엔트리 `IsReady/GameStarting = false`, 세션 `PropInGame = 0`, `runner.LoadScene(Menu)`.
3. 모두 `OnSceneLoadDone` → `TryFinishReturnToRoom()` → `InRoom`. 메뉴의 LobbyToolkitView는 상태가 InRoom이 되면 대기실 화면.
- 참가자가 먼저 누르면 `_waitingReturnToRoom`(로딩 + [취소]=나가기). 방장이 나가면 `HandleUnexpectedDisconnect`의 게임 오버 분기에서 "방 닫힘" 알림.

### 16-3. 추방 / 방장으로 설정
- 추방: `DeviceIdOf` → `_bannedDevices`, `RPC_NotifyKicked` 뒤 0.3초 후 `runner.Disconnect`. `OnConnectRequest`에서 차단 기기 거절. 참가자는 `_kickedByHost`로 끊김 안내를 바꾸고, 다시 들어가려 하면 "방장이 내보낸 방".
- 방장으로 설정: Fusion은 정한 사람에게 방장을 넘길 수 없다 → 방장이 새 세션 이름(GUID)과 제목/공개/비밀번호/코드/인원/추방 목록(최근 4개)을 `RPC_HostTransfer`로 알린다.
  새 방장 = `BecomeTransferredHost`(러너 종료 → 같은 설정으로 Host 시작), 나머지(옛 방장은 1초 뒤) = `TransferJoin`(최대 25초 동안 1.5초마다 Client로 접속 시도). 실패하면 알림 후 방 목록.
- 대기실 상태에서만 (게임 중 방장 변경은 기존 Host Migration).

### 16-4. 그 밖의 수정
- `/hp [이름] 숫자` (`DebugCommands.SetHp` → `NetworkHealth.HostSetHealth`: 0 = 기절, 기절 중 >0 = 그 체력으로 일어남).
- 기절 중 채팅: `DownedUiHider`가 ChatHud 캔버스는 숨기지 않음.
- 기절한 몸이 밀리지 않게: `NetworkPlayerMovement.FixedUpdateNetwork`에서 기절 + 땅 위면 `Move`를 부르지 않음(CharacterController.Move가 겹친 좀비에게서 몸을 빼내며 밀려났음).
- 바닥 아이템 5분: `DroppedItem.DespawnSeconds = 300` (각자 화면의 로컬 오브젝트, Spawn 시각 기준).
- 먹기 연속: `EatController` 다 먹은 뒤 `_pressVetoed = kit`(키트만 다시 눌러야 함).
- 휠: `CameraWheelZoom.ZoomEnabled = false`(거리 고정, Cinemachine 휠 입력은 계속 끔), `PlayerInventory.UpdateWheel`(커서 잠김 + 창 없음일 때, 0.06초 안 같은 방향은 한 칸).
- 공격 중 이동: `WeaponController.LockMovement`는 아무것도 안 함. 채집/수리 중 이동 막기: `PlayerMove.IsMovementBlocked`에 `PlayerInteract.IsHolding` 포함(멀티 입력에도 반영).
- 트럭 창 닫은 뒤 커서: `PlayerMove.IsUIOpen`이 false가 되면 0.5초 동안 LateUpdate에서 잠금을 다시 확인(에디터에서 ESC가 잠금을 푸는 문제).
- 음악 볼륨: `GameSettings`의 bgm/sfx는 `BgmDirector.Volume`/`Sfx.Volume`과 같은 값(읽기/적용/미리듣기 취소). 라벨 "배경음" → "음악".
- 에디터 도구 `LastTruck > Character > 손에 든 아이템 미리보기`: 씬 (1000,0,1000)에 Explorer를 아이템 수만큼 세우고 Temp/HeldPreview에 앞/옆 사진 저장(들고 있는 방향 확인용, 저장하지 않으면 씬에 안 남음).
