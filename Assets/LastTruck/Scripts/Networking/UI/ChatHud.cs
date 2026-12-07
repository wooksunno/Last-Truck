using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace LastTruck.Networking
{
    /// <summary>채팅 줄의 종류 (색이 다르다).</summary>
    public enum ChatKind
    {
        Player = 0,  // 플레이어 채팅: "닉네임 : 내용" (닉네임 하늘색, 내용 흰색)
        System = 1,  // 시스템 알림: 노란색 (방장 변경, 접속/퇴장 등)
        Warning = 2, // 경고: 주황색 (웨이브 시작, 보스 등장 등)
        Help = 3,    // 게임 도움말: 연두색 (HudToast.Show — 내 화면에만)
    }

    /// <summary>
    /// 마인크래프트식 채팅창 (화면 좌하단).
    ///  - Enter: 입력창 열기 → 입력 후 Enter로 보내기, Esc로 닫기.
    ///  - 메시지는 10초 동안 보였다가 흐려지고, 입력창을 열면 최근 메시지가 다시 모두 보인다.
    ///  - 입력하는 동안은 캐릭터 조작(이동/공격/상호작용 키)을 막는다 (ChatHud.IsTyping).
    ///  - 보내기: NetworkGameState.SendChat → 호스트가 확인 → 모두에게. 시스템 메시지는 호스트가 뿌리거나 각자 띄운다(AddLocal).
    ///  - 개발자 명령 자동완성(방장만): "/"를 치면 입력창 위에 맞는 명령/값 목록이 뜬다. Tab = 고른 것으로 채우기, ↑↓ = 고르기 (마인크래프트처럼).
    /// InGameHud.Ensure가 게임 씬에 만든다. 그 전에 온 메시지는 모아 두었다가 보여 준다.
    /// </summary>
    public class ChatHud : MonoBehaviour
    {
        #region 정적: 메시지 보관 / 조회

        private struct Line
        {
            public string Formatted;
            public float Time;
            public string Help;   // 도움말이면 원래 문구 (같은 문구가 이어서 오면 한 줄로 합친다)
            public int Repeat;
        }

        private const int MaxStored = 60;
        private const int VisibleLines = 10;
        private const float ShowSeconds = 10f;
        private const float FadeSeconds = 1.2f;

        private static readonly List<Line> Lines = new List<Line>();
        private static ChatHud _instance;
        private static int _closedFrame = -1;

        /// <summary>채팅 입력 중인가 (이동/키 입력을 막는 데 쓴다).</summary>
        public static bool IsTyping => _instance != null && _instance._open;

        /// <summary>이번 프레임 Esc는 채팅이 썼다 (ESC 메뉴가 같이 열리지 않게).</summary>
        public static bool ConsumedEscape => IsTyping || _closedFrame == Time.frameCount;

        /// <summary>이 컴퓨터의 채팅창에만 한 줄 추가한다 (네트워크로 보내지 않음).</summary>
        public static void AddLocal(string sender, string text, ChatKind kind)
        {
            if (string.IsNullOrEmpty(text)) return;
            Lines.Add(new Line { Formatted = Format(sender, text, kind), Time = UnityEngine.Time.unscaledTime });
            if (Lines.Count > MaxStored) Lines.RemoveAt(0);
            if (_instance != null) _instance._dirty = true;
        }

        /// <summary>게임 화면에 채팅창이 떠 있는가 (도움말을 채팅창에 보여 줄 수 있는가).</summary>
        public static bool IsReady => _instance != null && _instance.isActiveAndEnabled;

        /// <summary>게임 도움말 한 줄 (내 화면에만). 방금 나온 것과 같은 문구면 새 줄 대신 "×2"로 합친다.</summary>
        public static void AddHelp(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            int last = Lines.Count - 1;
            if (last >= 0 && Lines[last].Help == text && UnityEngine.Time.unscaledTime - Lines[last].Time < ShowSeconds)
            {
                Line line = Lines[last];
                // 0.3초 안에 또 온 것은 같은 안내가 매 프레임 불린 것 → 횟수를 늘리지 않는다
                if (UnityEngine.Time.unscaledTime - line.Time > 0.3f) line.Repeat++;
                line.Time = UnityEngine.Time.unscaledTime;
                line.Formatted = Format(null, line.Repeat > 1 ? text + " ×" + line.Repeat : text, ChatKind.Help);
                Lines[last] = line;
            }
            else
            {
                Lines.Add(new Line { Formatted = Format(null, text, ChatKind.Help), Time = UnityEngine.Time.unscaledTime, Help = text, Repeat = 1 });
                if (Lines.Count > MaxStored) Lines.RemoveAt(0);
            }
            if (_instance != null) _instance._dirty = true;
        }

        /// <summary>리치 텍스트 태그를 못 쓰게 하고 길이를 자른다.</summary>
        public static string Sanitize(string text, int maxLength)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var builder = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (c == '<') builder.Append('\uFF1C');      // 전각 < (태그로 해석되지 않게)
                else if (c == '>') builder.Append('\uFF1E');
                else if (!char.IsControl(c)) builder.Append(c);
            }
            string result = builder.ToString().Trim();
            return result.Length > maxLength ? result.Substring(0, maxLength) : result;
        }

        private static string Format(string sender, string text, ChatKind kind)
        {
            switch (kind)
            {
                case ChatKind.Player:
                    return $"<color=#7FD3FF>{sender}</color> : {text}";
                case ChatKind.Warning:
                    return $"<color=#FF9A4A>[!] {text}</color>";
                case ChatKind.Help:
                    return $"<color=#B9F27C>[도움말] {text}</color>";
                default:
                    return $"<color=#FFD54A>{text}</color>";
            }
        }

        #endregion

        #region 화면 구성

        private RectTransform _lineRoot;
        private readonly TextMeshProUGUI[] _texts = new TextMeshProUGUI[VisibleLines];
        private readonly Image[] _backs = new Image[VisibleLines];
        private GameObject _inputRoot;
        private TMP_InputField _input;
        private bool _open;
        private int _openedFrame;
        private bool _dirty = true;

        private const float Width = 560f;
        private const float LinePadding = 6f;

        private void Awake()
        {
            _instance = this;
            Build();
        }

        private void OnDestroy()
        {
            if (_instance == this)
            {
                SetPlayerSuspended(false);
                _instance = null;
                Lines.Clear(); // 게임에서 나가면 지난 판 채팅은 지운다
            }
        }

        private void Build()
        {
            Canvas canvas = InGameHud.CreateOverlayCanvas(transform, "ChatCanvas", 30);
            CanvasScaler scaler = canvas.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;
            canvas.gameObject.AddComponent<GraphicRaycaster>();

            var root = new GameObject("Chat", typeof(RectTransform)).GetComponent<RectTransform>();
            root.SetParent(canvas.transform, false);
            root.anchorMin = root.anchorMax = root.pivot = Vector2.zero;
            root.anchoredPosition = new Vector2(20f, 20f);
            root.sizeDelta = new Vector2(Width, 400f);

            // 입력창 (맨 아래)
            _inputRoot = new GameObject("Input", typeof(RectTransform), typeof(Image));
            var inputRect = _inputRoot.GetComponent<RectTransform>();
            inputRect.SetParent(root, false);
            inputRect.anchorMin = inputRect.anchorMax = inputRect.pivot = Vector2.zero;
            inputRect.sizeDelta = new Vector2(Width, 38f);
            _inputRoot.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.6f);

            var area = new GameObject("TextArea", typeof(RectTransform), typeof(RectMask2D)).GetComponent<RectTransform>();
            area.SetParent(inputRect, false);
            area.anchorMin = Vector2.zero;
            area.anchorMax = Vector2.one;
            area.offsetMin = new Vector2(10f, 4f);
            area.offsetMax = new Vector2(-10f, -4f);

            TextMeshProUGUI placeholder = NewText(area, "Placeholder", 20f);
            placeholder.text = "메시지 입력 (Enter: 보내기, Esc: 닫기, /: 개발자 명령)";
            placeholder.color = new Color(1f, 1f, 1f, 0.35f);
            Stretch(placeholder.rectTransform);
            TextMeshProUGUI inputText = NewText(area, "Text", 20f);
            Stretch(inputText.rectTransform);

            _input = _inputRoot.AddComponent<TMP_InputField>();
            _input.textViewport = area;
            _input.textComponent = inputText;
            _input.placeholder = placeholder;
            _input.characterLimit = NetworkGameState.ChatMaxLength;
            _input.lineType = TMP_InputField.LineType.SingleLine;
            _input.richText = false;
            if (inputText.font != null) _input.fontAsset = inputText.font;
            _input.onSubmit.AddListener(OnSubmit);
            _input.onValidateInput = (text, index, c) => c == '\t' ? '\0' : c;   // Tab은 자동완성에 쓴다
            _inputRoot.SetActive(false);

            BuildSuggestions(root);

            // 메시지 줄 (아래에서 위로)
            _lineRoot = new GameObject("Lines", typeof(RectTransform)).GetComponent<RectTransform>();
            _lineRoot.SetParent(root, false);
            _lineRoot.anchorMin = _lineRoot.anchorMax = _lineRoot.pivot = Vector2.zero;
            _lineRoot.anchoredPosition = new Vector2(0f, 44f);
            _lineRoot.sizeDelta = new Vector2(Width, 340f);

            for (int i = 0; i < VisibleLines; i++)
            {
                var back = new GameObject($"Line{i}", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
                back.rectTransform.SetParent(_lineRoot, false);
                back.rectTransform.anchorMin = back.rectTransform.anchorMax = back.rectTransform.pivot = Vector2.zero;
                back.color = new Color(0f, 0f, 0f, 0.4f);
                back.raycastTarget = false;
                TextMeshProUGUI text = NewText(back.rectTransform, "Text", 20f);
                text.richText = true;
                text.textWrappingMode = TextWrappingModes.Normal;
                text.alignment = TextAlignmentOptions.Left;
                Stretch(text.rectTransform);
                text.rectTransform.offsetMin = new Vector2(8f, 2f);
                text.rectTransform.offsetMax = new Vector2(-8f, -2f);
                _texts[i] = text;
                _backs[i] = back;
                back.gameObject.SetActive(false);
            }
        }

        private static TextMeshProUGUI NewText(Transform parent, string name, float size)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
            go.transform.SetParent(parent, false);
            var text = go.GetComponent<TextMeshProUGUI>();
            NetworkPrefabRegistry registry = NetworkPrefabRegistry.Instance;
            if (registry != null && registry.tmpFont != null) text.font = registry.tmpFont;
            text.fontSize = size;
            text.color = Color.white;
            text.raycastTarget = false;
            text.outlineWidth = 0.15f;
            text.outlineColor = new Color32(0, 0, 0, 180);
            return text;
        }

        private static void Stretch(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
        }

        #endregion

        #region 입력

        private void Update()
        {
            if (!_open)
            {
                bool enter = KeyBindings.Down(GameAction.Chat) || Input.GetKeyDown(KeyCode.KeypadEnter);   // 채팅 키 (설정 창) / 숫자패드 Enter
                if (enter && _closedFrame != Time.frameCount && CanOpen()) Open();
            }
            else
            {
                if (Input.GetKeyDown(KeyCode.Escape))
                {
                    Close();
                }
                else if (Time.frameCount > _openedFrame + 3 && !_input.isFocused)
                {
                    Close(); // 다른 곳을 클릭해서 입력창에서 벗어났다
                }
                else
                {
                    UpdateSuggestions();
                }
            }

            RefreshLines();
        }

        private static bool CanOpen()
        {
            if (NetworkPause.IsPaused) return false;
            if (SystemUI.Instance != null && SystemUI.Instance.IsPopupVisible) return false;
            return true;
        }

        private void Open()
        {
            _open = true;
            _openedFrame = Time.frameCount;
            _inputRoot.SetActive(true);
            _input.text = string.Empty;
            if (EventSystem.current == null) new GameObject("EventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
            EventSystem.current.SetSelectedGameObject(_inputRoot);
            _input.ActivateInputField();
            if (_suggestRoot != null) _suggestRoot.SetAsLastSibling();   // 자동완성 목록이 채팅 줄 위에 그려지게
            HideSuggestions();
            SetPlayerSuspended(true);
            _dirty = true;
        }

        private void Close()
        {
            _open = false;
            _closedFrame = Time.frameCount;
            _input.DeactivateInputField();
            if (EventSystem.current != null && EventSystem.current.currentSelectedGameObject == _inputRoot) EventSystem.current.SetSelectedGameObject(null);
            _inputRoot.SetActive(false);
            SetPlayerSuspended(false);
            HideSuggestions();
            _dirty = true;
        }

        private void OnSubmit(string text)
        {
            if (!_open) return;
            string message = Sanitize(text, NetworkGameState.ChatMaxLength);
            Close();
            if (!string.IsNullOrEmpty(message)) NetworkGameState.SendChat(message);
        }

        private static void SetPlayerSuspended(bool suspended)
        {
            NetworkPlayer local = NetworkPlayer.Local;
            if (local != null) local.SetChatSuspended(suspended);
        }

        #endregion

        #region 개발자 명령 자동완성

        private const int SuggestRows = 10;
        private const float SuggestRowHeight = 30f;
        private const float SuggestWidth = 520f;

        private RectTransform _suggestRoot;
        private readonly Image[] _suggestBacks = new Image[SuggestRows];
        private readonly TextMeshProUGUI[] _suggestTexts = new TextMeshProUGUI[SuggestRows];
        private List<DebugCommands.Suggestion> _suggestions = new List<DebugCommands.Suggestion>();
        private string _suggestFor;
        private string _usage;
        private int _selected;
        private int _caretFixFrames;

        private void BuildSuggestions(RectTransform root)
        {
            _suggestRoot = new GameObject("Suggestions", typeof(RectTransform)).GetComponent<RectTransform>();
            _suggestRoot.SetParent(root, false);
            _suggestRoot.anchorMin = _suggestRoot.anchorMax = _suggestRoot.pivot = Vector2.zero;
            _suggestRoot.anchoredPosition = new Vector2(0f, 42f);
            _suggestRoot.sizeDelta = new Vector2(SuggestWidth, SuggestRows * SuggestRowHeight);
            for (int i = 0; i < SuggestRows; i++)
            {
                var back = new GameObject($"Suggest{i}", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
                back.rectTransform.SetParent(_suggestRoot, false);
                back.rectTransform.anchorMin = back.rectTransform.anchorMax = back.rectTransform.pivot = Vector2.zero;
                back.rectTransform.sizeDelta = new Vector2(SuggestWidth, SuggestRowHeight);
                back.color = new Color(0f, 0f, 0f, 0.82f);
                back.raycastTarget = false;
                TextMeshProUGUI text = NewText(back.rectTransform, "Text", 20f);
                text.richText = true;
                text.textWrappingMode = TextWrappingModes.NoWrap;
                text.overflowMode = TextOverflowModes.Ellipsis;
                text.alignment = TextAlignmentOptions.Left;
                Stretch(text.rectTransform);
                text.rectTransform.offsetMin = new Vector2(10f, 0f);
                text.rectTransform.offsetMax = new Vector2(-10f, 0f);
                _suggestBacks[i] = back;
                _suggestTexts[i] = text;
                back.gameObject.SetActive(false);
            }
        }

        /// <summary>자동완성을 보여 줄 사람인가 (방장 또는 혼자 오프라인). 다른 사람은 명령을 못 쓰므로 목록도 안 띄운다.</summary>
        private static bool CanUseCommands()
        {
            GameLauncher launcher = GameLauncher.Instance;
            return !GameLauncher.IsOnlineSession || (launcher != null && launcher.IsHost);
        }

        private void UpdateSuggestions()
        {
            string text = _input.text ?? string.Empty;
            if (text != _suggestFor)
            {
                _suggestFor = text;
                _selected = 0;
                _suggestions = CanUseCommands() ? DebugCommands.Suggest(text, out _usage) : new List<DebugCommands.Suggestion>();
                if (!CanUseCommands()) _usage = null;
                // 이미 다 친 한 개짜리 후보는 숨긴다 (예: "/god"까지 쳤으면 god 한 줄은 필요 없음 → 사용법만)
                if (_suggestions.Count == 1 && CurrentToken(text).Equals(_suggestions[0].Text, System.StringComparison.OrdinalIgnoreCase))
                    _suggestions.Clear();
                RenderSuggestions();
            }

            if (_suggestions.Count > 0)
            {
                if (Input.GetKeyDown(KeyCode.Tab))
                {
                    Complete(_suggestions[_selected].Text);
                }
                else if (Input.GetKeyDown(KeyCode.UpArrow))
                {
                    _selected = (_selected - 1 + _suggestions.Count) % _suggestions.Count;
                    RenderSuggestions();
                    _caretFixFrames = 2;
                }
                else if (Input.GetKeyDown(KeyCode.DownArrow))
                {
                    _selected = (_selected + 1) % _suggestions.Count;
                    RenderSuggestions();
                    _caretFixFrames = 2;
                }
            }
        }

        private void LateUpdate()
        {
            // ↑↓를 누르면 입력창이 커서를 맨 앞으로 옮긴다 → 맨 뒤로 되돌린다
            if (_caretFixFrames > 0 && _open)
            {
                _caretFixFrames--;
                int end = _input.text.Length;
                _input.caretPosition = end;
                _input.stringPosition = end;
                _input.selectionAnchorPosition = end;
                _input.selectionFocusPosition = end;
            }
        }

        /// <summary>지금 쓰고 있는 단어 ("/go" → "go", "/tp 도" → "도", 끝이 띄어쓰기면 빈 글자).</summary>
        private static string CurrentToken(string text)
        {
            if (string.IsNullOrEmpty(text) || text.EndsWith(" ")) return string.Empty;
            int space = text.LastIndexOf(' ');
            return space >= 0 ? text.Substring(space + 1) : text.TrimStart('/');
        }

        private void Complete(string word)
        {
            string text = _input.text ?? string.Empty;
            int start = text.EndsWith(" ") ? text.Length : Mathf.Max(1, text.LastIndexOf(' ') + 1);
            bool isCommand = text.IndexOf(' ') < 0;
            string result = text.Substring(0, Mathf.Min(start, text.Length)) + word;
            if (!isCommand || DebugCommands.TakesArguments(word.ToLowerInvariant())) result += " ";
            _input.text = result;
            _caretFixFrames = 2;
            _suggestFor = null;   // 다음 프레임에 새 글자로 다시 찾는다
        }

        private void RenderSuggestions()
        {
            int count = _suggestions.Count;
            bool usageOnly = count == 0 && !string.IsNullOrEmpty(_usage);
            int shown = usageOnly ? 1 : Mathf.Min(SuggestRows, count);
            // 고른 줄이 보이게 목록을 밀어 준다
            int first = count > SuggestRows ? Mathf.Clamp(_selected - SuggestRows / 2, 0, count - SuggestRows) : 0;

            for (int i = 0; i < SuggestRows; i++)
            {
                Image back = _suggestBacks[i];
                if (i >= shown)
                {
                    if (back.gameObject.activeSelf) back.gameObject.SetActive(false);
                    continue;
                }
                if (!back.gameObject.activeSelf) back.gameObject.SetActive(true);
                // 위에서부터 차례로 (맨 아래 줄이 입력창 바로 위)
                back.rectTransform.anchoredPosition = new Vector2(0f, (shown - 1 - i) * SuggestRowHeight);

                if (usageOnly)
                {
                    _suggestTexts[i].text = $"<color=#B8B0A0>{_usage}</color>";
                    continue;
                }

                DebugCommands.Suggestion s = _suggestions[first + i];
                bool selected = first + i == _selected;
                string color = selected ? "#FFE14A" : "#FFFFFF";
                string hint = string.IsNullOrEmpty(s.Hint) ? string.Empty : $"   <color=#9A9488><size=17>{s.Hint}</size></color>";
                bool isCommand = (_suggestFor ?? string.Empty).IndexOf(' ') < 0;
                _suggestTexts[i].text = $"<color={color}>{(isCommand ? "/" : "")}{s.Text}</color>{hint}";
            }
        }

        private void HideSuggestions()
        {
            _suggestions.Clear();
            _suggestFor = null;
            _usage = null;
            if (_suggestBacks[0] == null) return;
            foreach (Image back in _suggestBacks) if (back.gameObject.activeSelf) back.gameObject.SetActive(false);
        }

        #endregion

        #region 줄 표시

        private void RefreshLines()
        {
            float now = Time.unscaledTime;
            int count = Mathf.Min(VisibleLines, Lines.Count);
            float y = 0f;
            for (int slot = 0; slot < VisibleLines; slot++)
            {
                Image back = _backs[slot];
                if (slot >= count)
                {
                    if (back.gameObject.activeSelf) back.gameObject.SetActive(false);
                    continue;
                }

                Line line = Lines[Lines.Count - 1 - slot];
                float age = now - line.Time;
                float alpha = _open ? 1f : Mathf.Clamp01((ShowSeconds - age) / FadeSeconds);
                if (alpha <= 0f)
                {
                    if (back.gameObject.activeSelf) back.gameObject.SetActive(false);
                    continue;
                }

                TextMeshProUGUI text = _texts[slot];
                if (!back.gameObject.activeSelf) back.gameObject.SetActive(true);
                if (_dirty || text.text != line.Formatted) text.text = line.Formatted;

                float height = Mathf.Max(28f, text.GetPreferredValues(line.Formatted, Width - 16f, 0f).y + 8f);
                back.rectTransform.sizeDelta = new Vector2(Width, height);
                back.rectTransform.anchoredPosition = new Vector2(0f, y);
                y += height + 2f;

                back.color = new Color(0f, 0f, 0f, 0.4f * alpha);
                text.alpha = alpha;
            }
            _dirty = false;
        }

        #endregion

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Lines.Clear();
            _instance = null;
            _closedFrame = -1;
        }
    }
}
