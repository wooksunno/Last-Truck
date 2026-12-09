using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Fusion;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LastTruck.Networking
{
    /// <summary>
    /// GameLauncher 중 "방 관리" 부분.
    ///
    /// 게임이 끝난 뒤 방으로 돌아가기
    ///  - 게임 오버 / 탈출 성공 창: [방 나가기] [방으로 돌아가기].
    ///  - 방장이 [방으로 돌아가기]를 누르면 모두에게 알리고(로딩 창), 게임 오브젝트를 정리한 뒤 같은 세션 그대로 메뉴 씬을 불러온다.
    ///    → 모두 게임 시작 전과 같은 대기실 화면으로 (준비 상태는 풀린다).
    ///  - 참가자가 먼저 누르면 방장이 돌아가기를 기다린다. 방장이 방을 나가면 방 목록으로.
    ///
    /// 방장 메뉴 (대기실에서 참가자를 우클릭)
    ///  - 추방: 그 사람에게 알린 뒤 연결을 끊고, 기기 ID를 막아 다시 들어오지 못하게 한다.
    ///  - 방장으로 설정: Fusion은 정해진 사람에게 방장을 넘기는 기능이 없어서, 새 방장이 같은 이름/코드/비밀번호로
    ///    방을 다시 만들고 나머지는 그 방으로 옮겨 간다 (잠깐 로딩). 추방 목록도 같이 넘긴다.
    /// </summary>
    public partial class GameLauncher
    {
        #region 게임 끝 → 방으로 돌아가기

        /// <summary>게임 오버/엔딩 창의 SystemUI 대체 팝업 이름 (방으로 돌아갈 때 닫는다).</summary>
        public const string GameEndPopupTag = "GameEnd";

        private bool _returningToRoom;        // 방장이 "방으로 돌아가기"를 알렸고 메뉴 씬을 기다리는 중
        private bool _waitingReturnToRoom;    // 참가자: 내가 먼저 눌러서 방장을 기다리는 중

        /// <summary>게임 오버 / 탈출 성공 창: [방 나가기] [방으로 돌아가기].</summary>
        public static void ShowGameEndPopup(string title, string body, bool success)
        {
            Action leave = () =>
            {
                GameLauncher current = Instance;
                if (current != null) current.LeaveAfterGameOver();
            };
            Action back = () =>
            {
                GameLauncher current = Instance;
                if (current != null) current.ReturnToRoomAfterGame();
            };
            if (!SettingsMenu.ShowChoice(title, body, "방 나가기", leave, "방으로 돌아가기", back, success))
                SystemUI.Confirm(title, body, back, leave, "방으로 돌아가기", "방 나가기", GameEndPopupTag);
        }

        /// <summary>[방으로 돌아가기]: 방장은 모두를 대기실로 데려가고, 참가자는 방장을 기다린다.</summary>
        public void ReturnToRoomAfterGame()
        {
            if (_state != LauncherState.InGame || !IsRunnerAlive()) return;
            if (!_gameOver && !NetworkGameState.IsGameOver) return;
            if (_returningToRoom) return;

            if (!IsHost)
            {
                _waitingReturnToRoom = true;
                SystemUI.ShowLoading("방장이 방으로 돌아가기를 기다리는 중...\n(방장이 방을 나가면 방 목록으로 돌아가요)", () =>
                {
                    _waitingReturnToRoom = false;
                    SystemUI.HideLoading();
                    LeaveAfterGameOver();
                });
                return;
            }

            int menuIndex = FindBuildIndex(menuSceneName);
            if (menuIndex < 0)
            {
                SystemUI.Alert("방으로 돌아가기", $"'{menuSceneName}' 씬이 Build Settings에 등록되어 있지 않습니다.");
                return;
            }

            LogSession("방장: 방으로 돌아가기");
            LobbyPlayerEntry hostEntry = LobbyPlayerEntry.Local;
            if (hostEntry != null && hostEntry.IsAlive) hostEntry.RPC_ReturningToRoom();   // 나 자신에게도 온다
            else OnReturningToRoomAnnounced();
            StartCoroutine(ReturnToRoomRoutine(_runner, menuIndex));
        }

        /// <summary>모두: 방장이 방으로 돌아간다고 알렸다 (LobbyPlayerEntry.RPC_ReturningToRoom).</summary>
        public void OnReturningToRoomAnnounced()
        {
            if (_state != LauncherState.InGame) return;
            _returningToRoom = true;
            _waitingReturnToRoom = false;
            SettingsMenu.CloseAlert();
            SystemUI.Dismiss(GameEndPopupTag);
            SystemUI.Dismiss(LeaveGamePopupTag);
            SystemUI.ShowLoading("방으로 돌아가는 중...");
        }

        /// <summary>방장: 알림이 닿을 시간을 준 뒤 게임 오브젝트를 정리하고 메뉴 씬을 불러온다 (참가자도 따라온다).</summary>
        private System.Collections.IEnumerator ReturnToRoomRoutine(NetworkRunner runner, int menuIndex)
        {
            yield return new WaitForSecondsRealtime(StartAnnounceDelaySeconds);
            if (runner != _runner || !IsRunnerAlive() || _state != LauncherState.InGame) yield break;

            // 대기실 엔트리(LobbyPlayerEntry)만 남기고 게임 중에 만든 네트워크 오브젝트(캐릭터/몬스터/게임 상태/트럭 등)는 없앤다
            List<NetworkObject> all = runner.GetAllNetworkObjects().ToList();
            foreach (NetworkObject no in all)
            {
                if (no == null || !no.IsValid) continue;
                if (no.GetComponent<LobbyPlayerEntry>() != null) continue;
                if (no.NetworkTypeId.IsSceneObject) continue;   // 씬 오브젝트는 씬과 함께 사라진다
                try { runner.Despawn(no); }
                catch (Exception e) { Debug.LogException(e); }
            }
            _characterObjects.Clear();

            // 준비 상태와 "게임 시작" 표시를 풀고, 방 목록에도 다시 "대기 중"으로 보이게 한다
            foreach (LobbyPlayerEntry entry in LobbyPlayerEntry.All)
            {
                if (entry == null || !entry.IsAlive) continue;
                entry.IsReady = false;
                entry.GameStarting = false;
            }
            try
            {
                runner.SessionInfo.UpdateCustomProperties(new Dictionary<string, SessionProperty>
                {
                    [LobbyRules.PropInGame] = 0,
                });
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            NetworkPause.EndAll();
            runner.LoadScene(SceneRef.FromIndex(menuIndex), LoadSceneMode.Single);
        }

        /// <summary>OnSceneLoadDone: 메뉴 씬이 다 불러와졌으면 대기실 상태로 (방으로 돌아가기 마무리). 처리했으면 true.</summary>
        private bool TryFinishReturnToRoom()
        {
            if (SceneManager.GetActiveScene().name != menuSceneName) return false;
            if (!_returningToRoom && _state != LauncherState.InGame) return false;

            _returningToRoom = false;
            _waitingReturnToRoom = false;
            _gameOver = false;
            SettingsMenu.CloseAlert();   // 방장 알림을 못 받았던 사람의 게임 오버 창도 닫는다
            SystemUI.Dismiss(GameEndPopupTag);
            NetworkPlayer.ClearLoadedPlayers();
            PlayerSpawnArea.Clear();
            NetworkPause.EndAll();
            MarkLeftGame(false);
            SetState(LauncherState.InRoom);
            SystemUI.HideLoading();
            LogSession("방으로 돌아옴");
            return true;
        }

        #endregion

        #region 추방 (방장)

        private readonly HashSet<string> _bannedDevices = new HashSet<string>();
        private readonly HashSet<string> _kickedFromSessions = new HashSet<string>();
        private bool _kickedByHost;   // 참가자: 방장이 나를 내보낸다는 알림을 받았다 (곧 연결이 끊긴다)

        /// <summary>방장: 대기실에서 이 참가자를 내보내고 다시 못 들어오게 막는다.</summary>
        public void KickPlayer(PlayerRef player)
        {
            if (!IsHost || _state != LauncherState.InRoom || player == _runner.LocalPlayer) return;
            LobbyPlayerEntry entry = LobbyPlayerEntry.Find(player);
            string name = entry != null && entry.IsAlive ? entry.DisplayName : player.ToString();

            string device = DeviceIdOf(_runner, player);
            if (!string.IsNullOrEmpty(device)) _bannedDevices.Add(device);

            if (entry != null && entry.IsAlive) entry.RPC_NotifyKicked();
            StartCoroutine(DisconnectAfter(_runner, player, 0.3f));   // 알림이 먼저 닿도록 잠깐 뒤에 끊는다
            LogSession($"추방: {name}");
        }

        private System.Collections.IEnumerator DisconnectAfter(NetworkRunner runner, PlayerRef player, float seconds)
        {
            yield return new WaitForSecondsRealtime(seconds);
            if (runner != _runner || !IsRunnerAlive()) yield break;
            if (!runner.ActivePlayers.Contains(player)) yield break;
            runner.Disconnect(player);
        }

        /// <summary>참가자: 방장이 나를 내보냈다 (LobbyPlayerEntry.RPC_NotifyKicked). 곧 연결이 끊기면 안내한다.</summary>
        public void OnKickedByHost()
        {
            _kickedByHost = true;
            if (_runner != null && _runner.SessionInfo != null && !string.IsNullOrEmpty(_runner.SessionInfo.Name))
                _kickedFromSessions.Add(_runner.SessionInfo.Name);
        }

        /// <summary>OnConnectRequest: 추방한 기기인가.</summary>
        private bool IsBanned(string deviceId) => !string.IsNullOrEmpty(deviceId) && _bannedDevices.Contains(deviceId);

        /// <summary>JoinSessionByName 실패 문구: 추방당한 방이면 그렇게 알린다.</summary>
        private bool WasKickedFrom(string sessionName) => !string.IsNullOrEmpty(sessionName) && _kickedFromSessions.Contains(sessionName);

        /// <summary>HandleUnexpectedDisconnect: 추방으로 끊겼으면 안내하고 방 목록으로. 처리했으면 true.</summary>
        private bool HandleKickedDisconnect()
        {
            if (!_kickedByHost) return false;
            _kickedByHost = false;
            MarkLeftGame(false);
            BeginOperation();
            SetState(LauncherState.Leaving);
            SystemUI.Alert("추방", "방장이 방에서 내보냈어요.\n이 방에는 다시 들어갈 수 없어요.");
            _ = ReturnToLobbyAsync();
            return true;
        }

        #endregion

        #region 방장으로 설정 (방장 넘기기)

        private const float TransferJoinSeconds = 25f;   // 새 방장의 방이 생길 때까지 기다리는 최대 시간
        private const int MaxTransferBans = 4;            // RPC 크기 제한 때문에 추방 목록은 최근 몇 개만 넘긴다

        /// <summary>방장: 이 참가자를 새 방장으로 (방을 새 방장이 다시 만들고 모두 옮겨 간다).</summary>
        public void TransferHostTo(PlayerRef player)
        {
            if (!IsHost || _state != LauncherState.InRoom || player == _runner.LocalPlayer) return;
            LobbyPlayerEntry target = LobbyPlayerEntry.Find(player);
            LobbyPlayerEntry me = LobbyPlayerEntry.Local;
            if (target == null || !target.IsAlive || me == null || !me.IsAlive) return;

            string sessionName = Guid.NewGuid().ToString("N");
            string title = _roomTitle ?? string.Empty;
            bool isPrivate = _roomIsPrivate;
            string password = isPrivate ? (_hostPassword ?? string.Empty) : string.Empty;
            string code = RoomCode;
            int maxPlayers = Mathf.Max(LobbyRules.MinPlayers, RoomMaxPlayers);
            string bans = string.Join(",", _bannedDevices.Take(MaxTransferBans));

            LogSession($"방장 넘기기 → {target.DisplayName}");
            me.RPC_HostTransfer(player, sessionName, title, isPrivate, password, code, maxPlayers, bans);
            // 나는 알림이 모두에게 닿을 시간을 준 뒤 나가서 새 방으로 들어간다
            TransferJoin(sessionName, title, isPrivate, password, target.DisplayName, 1f);
        }

        /// <summary>참가자: 방장이 방장을 넘긴다고 알렸다 (LobbyPlayerEntry.RPC_HostTransfer).</summary>
        public void OnHostTransferAnnounced(PlayerRef newHost, string sessionName, string title, bool isPrivate,
            string password, string code, int maxPlayers, string bans)
        {
            if (IsHost || _state != LauncherState.InRoom || _runner == null) return;
            if (newHost == _runner.LocalPlayer)
            {
                BecomeTransferredHost(sessionName, title, isPrivate, password, code, maxPlayers, bans);
            }
            else
            {
                LobbyPlayerEntry target = LobbyPlayerEntry.Find(newHost);
                TransferJoin(sessionName, title, isPrivate, password, target != null && target.IsAlive ? target.DisplayName : null, 0f);
            }
        }

        /// <summary>새 방장: 같은 이름/코드/비밀번호/인원으로 방을 다시 만든다.</summary>
        private async void BecomeTransferredHost(string sessionName, string title, bool isPrivate, string password,
            string code, int maxPlayers, string bans)
        {
            int op = BeginOperation();
            SetState(LauncherState.CreatingSession);
            SystemUI.ShowLoading("방장이 되는 중...");
            await ShutdownRunnerAsync();
            if (op != _operationId || !CanContinue()) return;

            maxPlayers = Mathf.Clamp(maxPlayers, LobbyRules.MinPlayers, LobbyRules.MaxPlayersLimit);
            _roomTitle = title;
            _roomIsPrivate = isPrivate;
            _hostPassword = isPrivate ? password : null;
            _cachedHostNickname = PlayerProfile.Nickname;
            _roomCode = string.IsNullOrEmpty(code) ? GenerateRoomCode() : code;
            _bannedDevices.Clear();
            if (!string.IsNullOrEmpty(bans))
                foreach (string id in bans.Split(','))
                    if (!string.IsNullOrEmpty(id) && id != SessionTicket.DeviceId) _bannedDevices.Add(id);

            _runner = CreateRunner();
            var args = new StartGameArgs
            {
                GameMode = GameMode.Host,
                SessionName = sessionName,
                PlayerCount = maxPlayers,
                IsOpen = true,
                IsVisible = maxPlayers > 1,
                SessionProperties = new Dictionary<string, SessionProperty>
                {
                    [LobbyRules.PropTitle] = title,
                    [LobbyRules.PropHasPassword] = isPrivate ? 1 : 0,
                    [LobbyRules.PropVersion] = SessionTicket.GameVersion,
                    [LobbyRules.PropInGame] = 0,
                    [LobbyRules.PropSeed] = 0,
                    [LobbyRules.PropCode] = _roomCode,
                },
                ConnectionToken = SessionTicket.Build(isPrivate ? password : null),
                SceneManager = _runner.GetComponent<NetworkSceneManagerDefault>(),
            };

            OperationResult result = await AwaitWithTimeout(_runner.StartGame(args));
            if (op != _operationId) return;
            if (result.Ok && !IsRunnerAlive()) result = new OperationResult(false, "방을 다시 만드는 중 서버와의 연결이 끊어졌습니다.");

            if (!result.Ok)
            {
                _hostPassword = null;
                SystemUI.Alert("방장 변경 실패", result.Message);
                await ReturnToLobbyAsync();
                return;
            }

            RememberSession(_runner.SessionInfo != null ? _runner.SessionInfo.Name : sessionName, title, isPrivate, isPrivate ? password : null);
            _wasHostInSession = true;
            SetState(LauncherState.InRoom);
            SystemUI.HideLoading();
            LogSession("방장이 됨 (방 다시 만들기 완료)");
        }

        /// <summary>새 방장이 다시 만든 방으로 옮겨 간다 (방이 생길 때까지 몇 번 다시 시도).</summary>
        private async void TransferJoin(string sessionName, string title, bool isPrivate, string password, string newHostName, float delaySeconds)
        {
            int op = BeginOperation();
            SetState(LauncherState.JoiningSession);
            string who = string.IsNullOrEmpty(newHostName) ? "새 방장" : Plain(newHostName);
            SystemUI.ShowLoading($"방장이 {who}님으로 바뀌는 중...\n잠시만 기다려 주세요.");

            if (delaySeconds > 0f) await Task.Delay(TimeSpan.FromSeconds(delaySeconds));
            if (op != _operationId || !CanContinue()) return;
            await ShutdownRunnerAsync();

            float deadline = Time.realtimeSinceStartup + TransferJoinSeconds;
            int attempt = 0;
            while (true)
            {
                if (op != _operationId || !CanContinue()) return;
                attempt++;

                _roomTitle = title;
                _roomIsPrivate = isPrivate;
                _hostPassword = null;
                _roomCode = null;
                _cachedHostNickname = newHostName ?? string.Empty;

                _runner = CreateRunner();
                var args = new StartGameArgs
                {
                    GameMode = GameMode.Client,
                    SessionName = sessionName,
                    ConnectionToken = SessionTicket.Build(isPrivate ? password : null),
                    SceneManager = _runner.GetComponent<NetworkSceneManagerDefault>(),
                };
                OperationResult result = await AwaitWithTimeout(_runner.StartGame(args));
                if (op != _operationId) return;

                if (result.Ok && IsRunnerAlive())
                {
                    RememberSession(sessionName, title, isPrivate, isPrivate ? password : null);
                    _wasHostInSession = false;
                    SetState(LauncherState.InRoom);
                    SystemUI.HideLoading();
                    LogSession($"새 방장의 방으로 옮김 ({attempt}번째 시도)");
                    return;
                }

                await ShutdownRunnerAsync();
                if (op != _operationId || !CanContinue()) return;
                if (Time.realtimeSinceStartup >= deadline) break;
                await Task.Delay(1500);   // 새 방장이 아직 방을 만드는 중일 수 있다
            }

            LogSession("새 방장의 방을 찾지 못함");
            SystemUI.Alert("방장 변경 실패", "새 방장의 방을 찾지 못해 방 목록으로 돌아왔어요.");
            await ReturnToLobbyAsync();
        }

        private static string Plain(string value) => LobbyRules.SafeText(value);

        #endregion
    }
}
