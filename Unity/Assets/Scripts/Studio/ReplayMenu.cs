using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.Rendering.Universal;

namespace VRDanceManiax
{
    /// <summary>
    /// The menu of a replay, on the right of the desktop window (F1 hides and shows it): the recording and the timeline,
    /// the view, the avatar and the video render. The settings few people need are under "Advanced", folded away.
    /// Resting the mouse on a setting explains it.
    ///
    /// It shows the same values as the inspector (MotionPlayer, ReplayRender, ReplayCamera), so either can be used. The body
    /// settings are kept per recording (view.json). A built app also remembers the others (replay.json in its settings
    /// folder); in the editor those belong to the scene.
    ///
    /// Drawn in OnGUI, but with the mouse read from the Input System: OnGUI gets no mouse events with that package
    /// alone. Everything is drawn and handled once per frame, top to bottom.
    /// </summary>
    public class ReplayMenu : MonoBehaviour
    {
        public Key toggleKey = Key.F1;
        public bool open = true;

        /// <summary>The mouse is on the menu or drags one of its sliders: the replay camera leaves it alone.</summary>
        public static bool MouseOver { get; private set; }

        MotionPlayer _player;
        ReplayRender _render;
        ReplayCamera _camera;
        CabinetIsolate _isolate;
        bool _advanced, _list;
        List<(string folder, string text)> _recordings;

        void Awake()
        {
            useGUILayout = false;
            _player = GetComponent<MotionPlayer>();
            PlayMenu.DesktopItem = (() => Loc.T($"Watch recordings ({_player.toggleKey})", $"녹화 보기 ({_player.toggleKey})", $"録画を見る ({_player.toggleKey})"),
                                    () => _later = _player.Enter);
        }

        void Start()
        {
            _render = GetComponent<ReplayRender>();
            _camera = GetComponent<ReplayCamera>();
            _isolate = GetComponent<CabinetIsolate>();
            LoadChoices();
        }

        void OnDestroy()
        {
            PlayMenu.DesktopItem = null;
            MouseOver = false;
        }

        void OnDisable()
        {
            MouseOver = false;
            EndName(false);
            SaveChoices();
        }

        // ---- every frame ----

        Action _later;                    // what a button does, run in Update and not in the middle of drawing
        Rect _panel;
        string _held;                     // the slider being dragged
        float _scroll, _contentHeight;
        string _openFolder;
        float _nextSave;

        void Update()
        {
            var act = _later;
            _later = null;
            act?.Invoke();

            NameKeys();
            var kb = Typing.Shortcuts;
            var mouse = Mouse.current;
            if (!_player.Active || !open) _deleting = null;
            if (!_player.Active) { MouseOver = false; _held = null; _openFolder = null; _list = false; return; }
            if (_openFolder == null)
            {
                open = true;               // a replay starts with its menu (moving on to another recording leaves it as it is)
                _waitRelease = true;       // the click that started it is not a click on the menu that came up under the mouse
            }
            if (mouse == null || !mouse.leftButton.isPressed) _waitRelease = false;
            if (kb != null && toggleKey != Key.None && kb[toggleKey].wasPressedThisFrame) open = !open;
            if (_openFolder != _player.Folder)
            {
                _openFolder = _player.Folder;
                // a part picked in another recording means nothing here
                _render.startSeconds = _render.durationSeconds = 0f;
            }
            if (mouse == null || !mouse.leftButton.isPressed) _held = null;
            MouseOver = open && mouse != null && (_held != null || _panel.Contains(MousePoint(mouse)));
            if (MouseOver && _held == null)
            {
                float wheel = mouse.scroll.ReadValue().y;
                if (Mathf.Abs(wheel) > 0.01f) _scroll -= Mathf.Sign(wheel) * 60f * _s;
            }
            if (Time.unscaledTime > _nextSave) { _nextSave = Time.unscaledTime + 2f; SaveChoices(); }
        }

        static Vector2 MousePoint(Mouse mouse)
        {
            var p = mouse.position.ReadValue();
            return new Vector2(p.x, Screen.height - p.y);
        }

        void OnGUI()
        {
            if (Event.current.type != EventType.Repaint || !open || !_player.Active || _render == null || _camera == null) return;
            Styles();
            float w = Mathf.Min(370f * _s, Screen.width * 0.5f);
            float max = Screen.height - 20f * _s;
            _panel = new Rect(Screen.width - w - 10f * _s, 10f * _s, w, Mathf.Min(_contentHeight, max));

            // clicks count once, also when the window is drawn twice in a frame
            var mouse = Mouse.current;
            bool first = _drawnFrame != Time.frameCount;
            _drawnFrame = Time.frameCount;
            _pressed = first && !_waitRelease && _openFolder != null && mouse != null && mouse.leftButton.wasPressedThisFrame;
            _mouse = mouse != null ? MousePoint(mouse) : new Vector2(-1f, -1f);
            _onPanel = _held == null && _panel.Contains(_mouse);
            _tip = null;

            if (_render.Upright) DimSides();
            Fill(_panel, PanelColor);
            _scroll = Mathf.Clamp(_scroll, 0f, Mathf.Max(0f, _contentHeight - max));
            GUI.BeginClip(_panel);
            _mouse -= _panel.position;
            _x = 14f * _s;
            _w = w - 28f * _s;
            _y = 10f * _s - _scroll;
            Contents();
            _contentHeight = _y + _scroll + 10f * _s;
            GUI.EndClip();
            if (_contentHeight > max + 1f)
            {
                float bar = _panel.height * max / _contentHeight;
                Fill(new Rect(_panel.xMax - 4f * _s, _panel.y + (_panel.height - bar) * _scroll / (_contentHeight - max), 4f * _s, bar), Dim);
            }
            Tooltip();
        }

        /// <summary>An upright video or screenshot shows the middle of the window: darkens what is left out.</summary>
        void DimSides()
        {
            float shown = Screen.height * _render.resolution.x / (float)_render.resolution.y, side = (Screen.width - shown) * 0.5f;
            if (side <= 0f) return;
            var dark = new Color(0f, 0f, 0f, 0.6f);
            Fill(new Rect(0f, 0f, side, Screen.height), dark);
            Fill(new Rect(Screen.width - side, 0f, side, Screen.height), dark);
        }

        // ---- what is in it ----

        void Contents()
        {
            var r = Row(26f);
            GUI.Label(r, Loc.T("<b>Replay</b>", "<b>리플레이</b>", "<b>リプレイ</b>"), _title);
            float b = 26f * _s;
            if (Button(new Rect(r.xMax - b, r.y, b, r.height), "×")) _later = _player.Exit;
            Tip(new Rect(r.xMax - b, r.y, b, r.height), Loc.T("End the replay", "리플레이 끝내기", "リプレイを終了"));
            string hide = Loc.T($"Hide ({toggleKey})", $"숨기기 ({toggleKey})", $"隠す ({toggleKey})");
            if (Button(new Rect(r.xMax - b - 106f * _s, r.y, 100f * _s, r.height), hide)) _later = () => open = false;

            if (_render.State != ReplayRender.Phase.Idle) { Rendering(); return; }
            if (_player.HasRecording) Recording(); else NoRecording();
            View();
            if (_player.HasRecording) Avatar();
            Cabinet();
            Render();
            if (!_player.HasRecording) return;
            Gap(8f);
            r = Row(30f);
            if (Button(r, (_advanced ? "▼  " : "▶  ") + Loc.T("Advanced", "고급", "詳細"))) _advanced = !_advanced;
            if (_advanced) Advanced();
        }

        void Rendering()
        {
            Gap(6f);
            Text(_render.Status);
            var r = Row(10f);
            Fill(r, Track);
            Fill(new Rect(r.x, r.y, r.width * _render.Progress, r.height), Accent);
            Gap(4f);
            if (Button(Row(30f), Loc.T("Cancel (Esc)", "취소 (Esc)", "キャンセル (Esc)"))) _render.Toggle();
        }

        /// <summary>In place of the recording's part, when none is open.</summary>
        void NoRecording()
        {
            Gap(6f);
            if (_player.Folder != "") PickRecording();       // one that cannot be read
            Text("<color=#ffd060>" + _player.EmptyReason + "</color>");
            if (_player.DeleteProblem != "") Text("<color=#ffb060>" + _player.DeleteProblem + "</color>");
            if (_player.Folder == "")
                Text(Loc.T("To record, hold the left stick pressed for 1 second while playing (F9 in desktop mode).",
                           "플레이 중에 왼쪽 스틱을 1초 동안 누르면 녹화됩니다(데스크톱 모드에서는 F9).",
                           "プレイ中に左スティックを1秒間押し込むと録画できます (デスクトップモードではF9)。"));
        }

        void PickRecording()
        {
            var r = Row(28f);
            float a = 30f * _s;
            if (Button(new Rect(r.x, r.y, a, r.height), "◀")) _later = () => _player.SwitchRecording(-1);
            Tip(new Rect(r.x, r.y, a, r.height), Loc.T("Older recording (Page Up)", "이전 녹화 (Page Up)", "前の録画 (Page Up)"));
            if (Button(new Rect(r.xMax - a, r.y, a, r.height), "▶")) _later = () => _player.SwitchRecording(1);
            Tip(new Rect(r.xMax - a, r.y, a, r.height), Loc.T("Newer recording (Page Down)", "다음 녹화 (Page Down)", "次の録画 (Page Down)"));
            var mid = new Rect(r.x + a + 4f * _s, r.y, r.width - 2f * a - 8f * _s, r.height);
            if (Button(mid, Title(_player.Folder, _player.recordingAlias) + (_list ? "  ▲" : "  ▼"), _list))
            {
                _list = !_list;
                if (_list) ReadRecordings();
            }
            Tip(mid, Loc.T("Pick a recording", "녹화 고르기", "録画を選ぶ"));
            if (_list && _recordings != null)
            {
                foreach (var (folder, text) in _recordings)
                {
                    bool now = string.Equals(Path.GetFullPath(folder), Path.GetFullPath(_player.Folder), StringComparison.OrdinalIgnoreCase);
                    if (Button(Row(22f, 2f), text, now) && !now) { _later = () => _player.Open(folder); _list = false; }
                }
                Gap(4f);
            }
        }

        void Recording()
        {
            Gap(6f);
            PickRecording();
            NameField();
            DeleteQuestion();

            double duration = _player.Log.Duration;
            float at = Slider("time", $"{Clock(_player.CurrentTime)} / {Clock(duration)}", "", null, (float)_player.CurrentTime, 0f, (float)duration, 0f);
            if (_held == "time" && Mathf.Abs(at - (float)_player.CurrentTime) > 0.02f && !Mathf.Approximately(at, _seekedTo)) { _seekedTo = at; _later = () => _player.Seek(at); }
            if (_held != "time") _seekedTo = -1f;

            var c = Columns(Row(30f), 5);
            if (Button(c[0], "|◀")) _later = () => _player.Seek(0);
            Tip(c[0], Loc.T("To the start (Home)", "처음으로 (Home)", "最初へ (Home)"));
            if (Button(c[1], Loc.T("-5 s", "-5초", "-5秒"))) _later = () => _player.Seek(_player.CurrentTime - 5);
            Tip(c[1], Loc.T("5 seconds back: Shift+←\n1 second back: ←\nOne frame back: , (comma)", "5초 뒤로: Shift+←\n1초 뒤로: ←\n한 프레임 뒤로: , (쉼표)", "5秒戻る: Shift+←\n1秒戻る: ←\n1フレーム戻る: , (カンマ)"));
            if (Button(c[2], _player.Playing ? "❚❚" : "▶", true)) _later = () => _player.SetPlaying(!_player.Playing);
            Tip(c[2], Loc.T("Play / pause (Space)", "재생 / 정지 (Space)", "再生 / 停止 (Space)"));
            if (Button(c[3], Loc.T("+5 s", "+5초", "+5秒"))) _later = () => _player.Seek(_player.CurrentTime + 5);
            Tip(c[3], Loc.T("5 seconds forward: Shift+→\n1 second forward: →\nOne frame forward: . (period)", "5초 앞으로: Shift+→\n1초 앞으로: →\n한 프레임 앞으로: . (마침표)", "5秒進む: Shift+→\n1秒進む: →\n1フレーム進む: . (ピリオド)"));
            if (Button(c[4], Loc.T("Folder", "폴더", "フォルダー"))) { string f = _player.Folder; _later = () => Explore(f); }
            Tip(c[4], Loc.T("Opens this recording's folder", "이 녹화의 폴더를 엽니다", "この録画のフォルダーを開きます"));

            _player.speed = Slider("speed", Loc.T("Speed", "재생 속도", "再生速度"), $"x{_player.speed:0.00}",
                Loc.T("How fast the replay runs. Renders always run at normal speed.", "재생 속도입니다. 렌더링 영상은 항상 원래 속도로 나옵니다.", "再生の速さです。レンダリングは常に通常の速さです。"),
                _player.speed, 0.1f, 2f, 0.05f, 1f);
            _player.volume = Slider("volume", Loc.T("Volume", "음량", "音量"), $"{_player.volume * 100f:0}%",
                Loc.T("Volume of the recorded game sound while watching. Does not change renders.", "볼 때의 게임 소리 크기입니다. 렌더링 영상에는 영향이 없습니다.", "再生中のゲーム音の大きさです。レンダリングには影響しません。"),
                _player.volume, 0f, 1f, 0.01f, 1f);
        }

        float _seekedTo = -1f;

        // ---- the recording's name ----

        // OnGUI gets no key events (see above), so the text comes from the Input System, with the part an input method
        // (Korean, Japanese) is still putting together kept apart until it is done.
        const int LongestName = 60;
        bool _naming;
        string _name = "", _composing = "", _composedBefore = "";
        Keyboard _nameKeyboard;
        int _caret;                         // where the next letter goes: a place in _name
        float _nameScroll;                  // a long name: how far the box has moved along it
        float _convertedAt;                 // when an input method last had text to convert
        KeyControl _repeating; float _nextRepeat;
        KeyControl _afterLetter; float _afterLetterUntil;   // a caret key that also ended a Hangul letter: goes once the letter is in

        void NameField()
        {
            var r = Row(26f);
            float l = r.width * 0.27f;
            GUI.Label(new Rect(r.x, r.y, l, r.height), Loc.T("Name", "이름", "名前"), _left);
            float bin = 52f * _s;
            var delete = new Rect(r.xMax - bin, r.y, bin, r.height);
            var box = new Rect(r.x + l, r.y, r.width - l - bin - 4f * _s, r.height);
            bool over = Over(box);
            if (_pressed && _naming && !over) EndName(true);            // a click anywhere else is done with it
            else if (_pressed && over && !_naming) BeginName();
            Fill(box, _naming ? Track : over ? Hover : Item);
            if (_naming) Fill(new Rect(box.x, box.yMax - 2f * _s, box.width, 2f * _s), Accent);
            var inside = new Rect(box.x + 8f * _s, box.y, box.width - 16f * _s, box.height);
            bool none = !_naming && string.IsNullOrEmpty(_player.recordingAlias);
            string text = _naming ? _name.Insert(_caret, _composing)
                : none ? Loc.T("Click to give it a name", "눌러서 이름 붙이기", "クリックして名前を付ける") : _player.recordingAlias;
            _plain.normal.textColor = none ? Dim : White;
            var line = new GUIContent(text);
            float room = inside.width, length = _plain.CalcSize(line).x + 4f * _s;
            var whole = new Rect(0f, 0f, Mathf.Max(room, length), inside.height);
            float start = 0f, caret = 0f;                               // of the text being put together, and the caret after it
            if (_naming)
            {
                start = _plain.GetCursorPixelPosition(whole, line, _caret).x;
                caret = _plain.GetCursorPixelPosition(whole, line, _caret + _composing.Length).x;
                // too long: move along just far enough to keep the caret in the box
                _nameScroll = Mathf.Clamp(_nameScroll, caret + 2f * _s - room, caret);
                _nameScroll = Mathf.Clamp(_nameScroll, 0f, whole.width - room);
            }
            GUI.BeginClip(inside);
            GUI.Label(new Rect(_naming ? -_nameScroll : 0f, 0f, whole.width, whole.height), line, _plain);
            if (_naming && (Time.unscaledTime - _caretMovedAt) % 1f < 0.6f)
                Fill(new Rect(caret - _nameScroll, inside.height * 0.18f, Mathf.Max(1f, 1.5f * _s), inside.height * 0.64f), White);
            GUI.EndClip();
            if (Button(delete, Loc.T("Delete", "삭제", "削除"), _deleting != null)) { if (_deleting != null) _deleting = null; else AskDelete(); }
            Tip(delete, Loc.T("Deletes this recording. Asks first.", "이 녹화를 지웁니다. 지우기 전에 한 번 더 묻습니다.", "この録画を削除します。削除する前に確認します。"));
            Tip(new Rect(r.x, r.y, box.xMax - r.x, r.height), Loc.T("A name for this recording, shown in the list. Enter saves it, Esc leaves it as it was.", "목록에 표시할 이 녹화의 이름입니다. Enter로 저장하고, Esc를 누르면 그대로 둡니다.", "一覧に表示する、この録画の名前です。Enterで保存し、Escで元のままにします。"));
            if (!_naming) return;
            // the candidates of an input method open under the text it is converting
            float before = Mathf.Clamp(start - _nameScroll, 0f, inside.width * 0.8f);
            var typed = new Rect(_panel.x + inside.x + before, _panel.y + box.y, inside.width - before, box.height);
            InputMethodWindow.OpenUnder(typed, _nameKeyboard);
        }

        // ---- deleting it ----

        string _deleting, _deleteText;       // the recording the question is about, null when none is asked

        void AskDelete()
        {
            string folder = _player.Folder;
            int Files(string sub, string kind)
            {
                string d = Path.Combine(folder, sub);
                return Directory.Exists(d) ? Directory.GetFiles(d, kind).Length : 0;
            }
            int videos = Files("renders", "*.mp4"), pictures = Files("screenshots", "*.png");
            _deleteText = "<color=#ffb060>" + Loc.T("Send this recording to the recycle bin?", "이 녹화를 휴지통으로 보낼까요?", "この録画をごみ箱に移しますか?") + "</color>\n" + Title(folder, _player.recordingAlias);
            if (videos + pictures > 0)
                _deleteText += "\n" + Loc.T($"What you made from it goes too: {videos} video(s), {pictures} screenshot(s).",
                                            $"이 녹화로 만든 영상 {videos}개와 스크린샷 {pictures}장도 함께 지워집니다.",
                                            $"この録画から作った動画{videos}本とスクリーンショット{pictures}枚も一緒に削除されます。");
            _deleting = folder;
        }

        void DeleteQuestion()
        {
            if (_player.DeleteProblem != "") Text("<color=#ffb060>" + _player.DeleteProblem + "</color>");
            if (_deleting == null) return;
            if (_deleting != _player.Folder) { _deleting = null; return; }
            Text(_deleteText);
            var c = Columns(Row(28f), 2);
            if (Button(c[0], Loc.T("Delete it", "지우기", "削除する"), false, _player.CanDelete)) { _deleting = null; _list = false; _later = _player.DeleteRecording; }
            if (Button(c[1], Loc.T("Cancel", "취소", "キャンセル"))) _deleting = null;
            Gap(4f);
        }

        void BeginName()
        {
            _nameKeyboard = Keyboard.current;
            if (_nameKeyboard == null) return;
            _naming = true;
            _name = _player.recordingAlias ?? "";
            _composing = _composedBefore = "";
            _nameScroll = 0f;
            _repeating = _afterLetter = null;
            PutCaret(_name.Length);
            _convertedAt = -1f;
            Typing.Begin();
            _nameKeyboard.onTextInput += NameInput;
            _nameKeyboard.onIMECompositionChange += NameComposing;
            // not Keyboard.SetIMEEnabled: OnGUI takes that back in every frame without a text field of its own
            Input.imeCompositionMode = IMECompositionMode.On;
        }

        void EndName(bool save)
        {
            if (!_naming) return;
            _naming = false;
            Typing.End();
            _nameKeyboard.onTextInput -= NameInput;
            _nameKeyboard.onIMECompositionChange -= NameComposing;
            Input.imeCompositionMode = IMECompositionMode.Auto;
            if (!save || !_player.HasRecording) return;
            _player.Rename(Short(_name.Insert(_caret, _composing)).Trim());
            if (_list) ReadRecordings();
        }

        void NameInput(char c)
        {
            if (char.IsControl(c) || _name.Length + (char.IsHighSurrogate(c) ? 2 : 1) > LongestName) return;
            if (char.IsLowSurrogate(c) && (_caret == 0 || !char.IsHighSurrogate(_name[_caret - 1]))) return;     // its first half did not fit
            _name = _name.Insert(_caret, c.ToString());
            PutCaret(_caret + 1);
        }

        void NameComposing(UnityEngine.InputSystem.LowLevel.IMECompositionString s) => _composing = s.ToString();

        static string Short(string s) => s.Length <= LongestName ? s : s.Substring(0, char.IsHighSurrogate(s[LongestName - 1]) ? LongestName - 1 : LongestName);

        /// <summary>Text an input method will still convert. Not Hangul: that is what it says already, so Enter can save it.</summary>
        static bool Converts(string composing)
        {
            foreach (char c in composing)
                if (!(c >= '\uAC00' && c <= '\uD7A3' || c >= '\u3131' && c <= '\u318E' || c >= '\u1100' && c <= '\u11FF')) return true;
            return false;
        }

        /// <summary>The keys that are not text. While the input method puts a letter together, Backspace is its own.</summary>
        void NameKeys()
        {
            if (!_naming) return;
            var kb = _nameKeyboard;
            if (!_player.Active || !open || _render.State != ReplayRender.Phase.Idle || _openFolder != _player.Folder) { EndName(false); return; }
            // a press counts from here even when it goes to the input method: still held when that is done, it must not go on as a
            // key held for long and take letters of the name with it
            foreach (var key in new[] { kb.leftArrowKey, kb.rightArrowKey, kb.backspaceKey, kb.deleteKey })
                if (key.wasPressedThisFrame) { _repeating = key; _nextRepeat = Time.unscaledTime + 0.4f; }
            bool composing = _composing != "" || _composedBefore != "";
            _composedBefore = _composing;
            // Japanese and Chinese: Enter takes the converted text and Esc drops it, and the typing goes on. The text
            // can be gone a moment before the key arrives here.
            if (Converts(_composing)) _convertedAt = Time.unscaledTime;
            if (Time.unscaledTime - _convertedAt < 0.1f) return;
            if (kb.escapeKey.wasPressedThisFrame) { EndName(false); return; }
            if (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame) { EndName(true); return; }
            if (kb.ctrlKey.isPressed && kb.vKey.wasPressedThisFrame)
                foreach (char c in GUIUtility.systemCopyBuffer ?? "") NameInput(c);
            if (composing)
            {
                foreach (var key in new[] { kb.leftArrowKey, kb.rightArrowKey, kb.homeKey, kb.endKey })
                    if (key.wasPressedThisFrame) { _afterLetter = key; _afterLetterUntil = Time.unscaledTime + 0.3f; }
                return;
            }
            var late = Time.unscaledTime < _afterLetterUntil ? _afterLetter : null;
            _afterLetter = null;
            if (Repeats(kb.leftArrowKey) || late == kb.leftArrowKey) PutCaret(Before(_caret));
            if (Repeats(kb.rightArrowKey) || late == kb.rightArrowKey) PutCaret(After(_caret));
            if (kb.homeKey.wasPressedThisFrame || late == kb.homeKey) PutCaret(0);
            if (kb.endKey.wasPressedThisFrame || late == kb.endKey) PutCaret(_name.Length);
            if (Repeats(kb.backspaceKey)) { int from = Before(_caret); _name = _name.Remove(from, _caret - from); PutCaret(from); }
            if (Repeats(kb.deleteKey)) { _name = _name.Remove(_caret, After(_caret) - _caret); PutCaret(_caret); }
        }

        float _caretMovedAt;

        void PutCaret(int at) { _caret = Mathf.Clamp(at, 0, _name.Length); _caretMovedAt = Time.unscaledTime; }

        // one letter to either side; some (emoji) are two chars
        int Before(int at) => Mathf.Max(0, at - (at > 1 && char.IsLowSurrogate(_name[at - 1]) ? 2 : 1));
        int After(int at) => Mathf.Min(_name.Length, at + (at + 1 < _name.Length && char.IsHighSurrogate(_name[at]) ? 2 : 1));

        /// <summary>Pressed, and again and again while it is held.</summary>
        bool Repeats(KeyControl key)
        {
            if (key.wasPressedThisFrame) return true;
            if (_repeating != key || !key.isPressed || Time.unscaledTime < _nextRepeat) return false;
            _nextRepeat = Time.unscaledTime + 0.04f;
            return true;
        }

        void View()
        {
            Head(Loc.T("Camera", "카메라", "カメラ"));
            var c = Columns(Row(28f), 9);
            for (int i = 0; i < 9; i++)
            {
                int n = i;
                if (Button(c[i], (i + 1).ToString(), _camera.Angle == i, i < _camera.presets.Count)) _later = () => _camera.ShowAngle(n);
                Tip(c[i], Loc.T($"Angle {i + 1}. Right-drag turns around, the wheel zooms. Shift+{i + 1} keeps the current view here, 0 goes back to the normal view.",
                                $"앵글 {i + 1}. 오른쪽 드래그로 돌리고 휠로 확대/축소합니다. Shift+{i + 1}을 누르면 지금 시점을 여기에 저장하고, 0을 누르면 기본 시점으로 돌아갑니다.",
                                $"アングル {i + 1}。右ドラッグで回り、ホイールでズームします。Shift+{i + 1} で今の視点をここに保存し、0 で通常の視点に戻ります。"));
            }
            c = Columns(Row(28f), 2);
            if (Button(c[0], Loc.T("Free camera", "자유 시점", "フリーカメラ"), _camera.Showing && _camera.Free && !_camera.FirstPersonOn)) _later = _camera.ToggleFree;
            Tip(c[0], Loc.T("Fly around: hold the right mouse button to look, and W A S D, Q E to move (Tab).",
                            "자유롭게 이동합니다. 오른쪽 버튼을 누른 채 둘러보고 W A S D, Q E로 움직입니다 (Tab).",
                            "自由に移動します。右ボタンを押しながら見回し、W A S D、Q E で動きます (Tab)。"));
            if (Button(c[1], Loc.T("First person", "1인칭", "一人称"), _camera.FirstPersonOn, _player.HasRecording)) _later = _camera.ToggleFirstPerson;
            Tip(c[1], Loc.T($"Through the avatar's eyes ({_camera.firstPersonKey}). The wheel tilts the view.", $"아바타의 눈으로 봅니다 ({_camera.firstPersonKey}). 휠로 시선을 위아래로 기울입니다.", $"アバターの目線です ({_camera.firstPersonKey})。ホイールで視線を上下に傾けます。"));
            if (_camera.FirstPersonOn)
                _camera.firstPersonPitch = Slider("fppitch", Loc.T("Look down / up", "시선 위아래", "視線の上下"), $"{-_camera.firstPersonPitch:+0;-0;0}°",
                    Loc.T("Tilts the first-person view: left is down, right is up. The mouse wheel does the same.", "1인칭 시선을 기울입니다. 왼쪽이 아래, 오른쪽이 위입니다. 마우스 휠로도 됩니다.", "一人称の視線を傾けます。左が下、右が上です。マウスホイールでも動きます。"),
                    -_camera.firstPersonPitch, -45f, 30f, 1f, 0f) * -1f;

            // how it looks, for this session only (not kept per recording)
            if (!_player.HasRecording) return;
            _player.handDisplay = (MotionPlayer.HandDisplay)Choice(Loc.T("Your hands", "실제 손", "実際の手"),
                Loc.T("Your real hands in blue, where the controllers were (raised with the cabinet, so they meet the sensors as they did). Hands and arms: as you saw them while playing.",
                      "컨트롤러가 있던 실제 손 위치에 파란 손을 보여 줍니다. 기기를 올린 만큼 함께 올라가서 플레이할 때처럼 센서와 맞습니다. 손과 팔은 플레이할 때 보이던 모습 그대로입니다.",
                      "コントローラーがあった実際の手の位置に青い手を表示します。筐体を上げた分だけ一緒に上がり、プレイ時と同じようにセンサーに合います。手と腕はプレイ時に見えていた姿のままです。"),
                (int)_player.handDisplay, Loc.T("Off", "끄기", "オフ"), Loc.T("Hands", "손만", "手だけ"), Loc.T("Hands and arms", "손과 팔", "手と腕"));
            _player.showAvatar = Toggle(Loc.T("Show the avatar", "아바타 표시", "アバターを表示"),
                Loc.T("Off: only the cabinet, and your hands if they are shown.", "끄면 기기와 (켜 둔 경우) 실제 손만 보입니다.", "オフにすると筐体と (表示している場合) 実際の手だけになります。"), _player.showAvatar);
        }

        void Avatar()
        {
            if (!_player.OwnBody) return;                 // a recorded pose: its settings are in the inspector
            Head(Loc.T("Avatar", "아바타", "アバター"));
            AvatarPicker();
        }

        void Cabinet()
        {
            Head(Loc.T("Cabinet", "기기", "筐体"));
            _player.cabinetLights = Toggle(Loc.T("Cabinet lights", "기기 조명", "筐体の照明"),
                Loc.T("The lights the game turns on: sensor rings, spotlights and buttons. Kept per recording; the setting for playing stays as it is.", "게임이 켜는 조명입니다 (센서 링, 스포트라이트, 버튼). 녹화마다 저장되며, 플레이할 때의 설정은 바뀌지 않습니다.", "ゲームが点ける照明です (センサーリング、スポットライト、ボタン)。録画ごとに保存され、プレイ時の設定は変わりません。"), _player.cabinetLights);
            if (_isolate != null)
                _isolate.isolate = Toggle(Loc.T("Only buttons and sensors", "버튼과 센서만 보이기", "ボタンとセンサーのみ表示"),
                    Loc.T($"Hides the rest of the cabinet, to film the avatar from the front ({_isolate.toggleKey}).", $"기기의 나머지를 숨깁니다. 정면에서 아바타를 찍을 때 씁니다 ({_isolate.toggleKey}).", $"筐体の残りを隠します。正面からアバターを撮るときに使います ({_isolate.toggleKey})。"), _isolate.isolate);
            _player.showZones = Toggle(Loc.T("Sensor ranges", "센서 인식 범위 표시", "センサーの認識範囲を表示"),
                Loc.T("Shows the ranges under the sensors at the thickness you played with. They light up when the recorded input was on. Kept per recording; the setting for playing stays as it is.", "센서 아래의 인식 범위를 플레이할 때의 두께로 보여 줍니다. 녹화된 입력이 있던 순간에 켜집니다. 녹화마다 저장되며, 플레이할 때의 설정은 바뀌지 않습니다.", "センサーの下の認識範囲を、プレイ時の太さで表示します。録画された入力があった瞬間に光ります。録画ごとに保存され、プレイ時の設定は変わりません。"), _player.showZones);
        }

        bool _avatarList;
        List<string> _avatars;
        float _nextAvatars;

        string NameOf(string avatar) => !string.IsNullOrEmpty(avatar) ? AvatarFile.Label(avatar)
            : _player.OwnAvatar != null ? _player.OwnAvatar.name : AvatarFile.Label(AvatarFile.BuiltIn);

        Rect Choice(string avatar)
        {
            var r = Row(22f, 2f);
            if (Button(r, NameOf(avatar), string.Equals(avatar, _player.avatarFile, StringComparison.OrdinalIgnoreCase)))
            {
                _later = () => _player.UseAvatarFile(avatar);
                _avatarList = false;
            }
            return r;
        }

        List<string> _builtIns;

        void AvatarPicker()
        {
            var r = Row(28f);
            if (Button(r, NameOf(_player.avatarFile) + (_avatarList ? "  ▲" : "  ▼"), _avatarList)) { _avatarList = !_avatarList; _nextAvatars = 0f; }
            Tip(r, Loc.T("Pick another avatar (a .vrm file). Kept per recording; a new recording starts with the one used last.", "다른 아바타(.vrm 파일) 고르기. 녹화마다 저장되며, 새 녹화는 마지막에 쓴 아바타로 시작합니다.", "別のアバター (.vrmファイル) を選びます。録画ごとに保存され、新しい録画は最後に使ったアバターで始まります。"));
            if (_avatarList)
            {
                if (Time.unscaledTime >= _nextAvatars) { _nextAvatars = Time.unscaledTime + 2f; _avatars = AvatarFile.All(); }     // files just put in show up
                _builtIns ??= AvatarFile.BuiltIns();
                if (_player.OwnAvatar != null) Choice("");
                foreach (string b in _builtIns) Choice(b);
                Choice(AvatarFile.ArmModel);
                foreach (string file in _avatars)
                {
                    r = Choice(file);
                    Tip(r, file);
                }
                if (_avatars.Count == 0)
                    Text(Loc.T("Put .vrm files into the Avatars folder and they are listed here.", ".vrm 파일을 Avatars 폴더에 넣으면 여기에 나옵니다.", ".vrmファイルをAvatarsフォルダーに入れると、ここに表示されます。"));
                r = Row(26f);
                if (Button(r, Loc.T("Open the Avatars folder", "Avatars 폴더 열기", "Avatarsフォルダーを開く"))) _later = () => { Directory.CreateDirectory(AvatarFile.Root); Explore(AvatarFile.Root); };
                Tip(r, Loc.T("Put .vrm files there. Check the avatar's license before you publish a video.", "여기에 .vrm 파일을 넣으세요. 영상을 공개하기 전에 아바타의 이용 조건을 확인하세요.", "ここに.vrmファイルを入れます。動画を公開する前にアバターの利用条件を確認してください。"));
                Gap(4f);
            }
            if (_player.AvatarStatus != "") Text(_player.AvatarStatus);
        }

        static readonly (string name, int w, int h)[] Sizes = { ("720p", 1280, 720), ("1080p", 1920, 1080), ("1440p", 2560, 1440), ("4K", 3840, 2160) };
        static readonly int[] Rates = { 30, 60 };
        static bool IsSize(int w, int h, int x, int y) => (w == x && h == y) || (w == y && h == x);     // wide or tall
        bool _hasFfmpeg;
        float _nextLook;

        void Render()
        {
            Head(Loc.T("Video and screenshots", "영상과 스크린샷", "動画とスクリーンショット"));
            bool upright = _render.Upright;
            int size = Array.FindIndex(Sizes, z => IsSize(z.w, z.h, _render.resolution.x, _render.resolution.y));
            int pick = Choice(Loc.T("Size", "해상도", "解像度"), Loc.T("Size of the video and of screenshots. A larger video takes longer.", "영상과 스크린샷의 크기입니다. 영상은 클수록 오래 걸립니다.", "動画とスクリーンショットの大きさです。動画は大きいほど時間がかかります。"), size, "720p", "1080p", "1440p", "4K");
            if (pick != size) _render.resolution = upright ? new Vector2Int(Sizes[pick].h, Sizes[pick].w) : new Vector2Int(Sizes[pick].w, Sizes[pick].h);
            pick = Choice(Loc.T("Shape", "화면 방향", "画面の向き"), Loc.T("Tall is for phones. The parts left out are darkened on the screen while this menu is open.", "세로는 휴대폰용 영상에 맞습니다. 메뉴가 열려 있는 동안 찍히지 않는 양옆이 어둡게 보입니다.", "縦はスマートフォン向けです。メニューが開いている間、映らない両側が暗く表示されます。"),
                upright ? 1 : 0, Loc.T("Wide", "가로", "横"), Loc.T("Tall", "세로", "縦"));
            if (pick == 1 != upright) _render.resolution = new Vector2Int(_render.resolution.y, _render.resolution.x);
            if (_player.HasRecording) RenderVideo();

            var c = Columns(Row(32f), 2);
            if (Button(c[0], Loc.T($"Screenshot ({_render.shotKey})", $"스크린샷 ({_render.shotKey})", $"スクリーンショット ({_render.shotKey})"))) _render.Shoot();
            Tip(c[0], Loc.T("Saves this view as a picture, without the menu, in the size chosen above. It is saved under screenshots in the recording's folder, or in Recordings when none is open.",
                            "지금 화면을 메뉴 없이 위에서 고른 해상도의 사진으로 저장합니다. 녹화 폴더의 screenshots에 저장되고, 열린 녹화가 없으면 Recordings의 screenshots에 저장됩니다.",
                            "今の画面をメニューなしで、上で選んだ解像度の画像として保存します。録画フォルダーのscreenshotsに保存されます。録画を開いていないときはRecordingsのscreenshotsに保存されます。"));
            string shots = ReplayRender.ShotFolder(_player.Folder);
            if (Button(c[1], Loc.T("Open screenshots", "스크린샷 폴더 열기", "画像フォルダー"), false, _player.HasRecording || Directory.Exists(shots))) _later = () => Explore(Directory.Exists(shots) ? shots : _player.Folder);
            if (_render.ShotStatus != "") Text(_render.ShotStatus);
        }

        void RenderVideo()
        {
            int rate = Array.IndexOf(Rates, _render.frameRate);
            int pick = Choice(Loc.T("Frames/s", "초당 프레임", "フレーム/秒"), Loc.T("Frames per second. The game itself runs at about 60.", "초당 프레임 수입니다. 게임 자체는 약 60입니다.", "1秒あたりのフレーム数です。ゲーム自体は約60です。"), rate, "30", "60");
            if (pick != rate) _render.frameRate = Rates[pick];
            _render.motionBlur = (ReplayRender.Blur)Choice(Loc.T("Motion blur", "모션블러", "ブラー"),
                Loc.T("Blurs what moves fast, in videos only. Rendering takes several times longer.", "빠르게 움직이는 부분을 흐리게 합니다. 영상에만 적용되고, 렌더링이 몇 배 오래 걸립니다.", "速く動く部分をぼかします。動画だけに使われ、レンダリングに数倍の時間がかかります。"),
                (int)_render.motionBlur, Loc.T("Off", "끔", "なし"), Loc.T("Light", "약하게", "弱"), Loc.T("Strong", "강하게", "強"));

            float now = (float)_player.CurrentTime, all = (float)_player.Log.Duration;
            float from = Mathf.Min(_render.startSeconds, all);
            float to = _render.durationSeconds > 0f ? Mathf.Min(all, from + _render.durationSeconds) : all;
            Text(Loc.T("Part: ", "구간: ", "範囲: ") + $"{Clock(from)} ~ {Clock(to)}  ({to - from:0.0} s)");
            var c = Columns(Row(26f), 3);
            if (Button(c[0], Loc.T("Start here", "여기부터", "ここから")))
            {
                _render.startSeconds = now;
                _render.durationSeconds = to >= all - 0.01f || to <= now ? 0f : to - now;
            }
            Tip(c[0], Loc.T("The video starts at the moment shown now", "지금 보이는 순간부터 렌더링합니다", "今表示している瞬間から始めます"));
            if (Button(c[1], Loc.T("End here", "여기까지", "ここまで"), false, now > from + 0.1f)) _render.durationSeconds = now - from;
            Tip(c[1], Loc.T("The video ends at the moment shown now", "지금 보이는 순간까지 렌더링합니다", "今表示している瞬間で終わります"));
            if (Button(c[2], Loc.T("All of it", "전체", "全体"))) { _render.startSeconds = 0f; _render.durationSeconds = 0f; }
            Tip(c[2], Loc.T("The whole recording", "녹화 전체를 렌더링합니다", "録画全体です"));

            if (!_hasFfmpeg && Time.unscaledTime > _nextLook) { _nextLook = Time.unscaledTime + 5f; _hasFfmpeg = _render.FindsFfmpeg(); }
            if (!_hasFfmpeg)
            {
                Text(Loc.T("<color=#ffd060>Rendering needs ffmpeg.</color>\nPut <b>ffmpeg.exe</b> from the zip's <b>bin</b> folder next to VRDMX.exe.",
                           "<color=#ffd060>렌더링하려면 ffmpeg가 필요합니다.</color>\n받은 zip의 <b>bin</b> 폴더에 있는 <b>ffmpeg.exe</b>를 VRDMX.exe 옆에 넣으세요.",
                           "<color=#ffd060>レンダリングにはffmpegが必要です。</color>\nzipの<b>bin</b>フォルダーにある<b>ffmpeg.exe</b>を、VRDMX.exeと同じ場所に入れてください。"));
                c = Columns(Row(26f), 2);
                if (Button(c[0], Loc.T("Download ffmpeg", "ffmpeg 다운로드", "ffmpegをダウンロード"))) _later = () => Application.OpenURL(FfmpegZip);
                Tip(c[0], Loc.T("Opens the download in your web browser (gyan.dev, linked from ffmpeg.org)", "웹 브라우저로 다운로드합니다 (ffmpeg.org에서 안내하는 gyan.dev)", "ウェブブラウザーでダウンロードします (ffmpeg.orgで案内されているgyan.dev)"));
                if (Button(c[1], Loc.T("Open the app's folder", "앱 폴더 열기", "アプリのフォルダー"))) _later = () => Explore(ReplayRender.AppFolder);
            }
            c = Columns(Row(32f), 2);
            if (Button(c[0], Loc.T($"Render ({_render.renderKey})", $"렌더링 시작 ({_render.renderKey})", $"レンダリング開始 ({_render.renderKey})"), _hasFfmpeg, _hasFfmpeg)) _render.Toggle();
            Tip(c[0], Loc.T("Makes a video of this view, frame by frame, with the game's sound. It is saved in the recording's folder under renders.",
                            "지금 시점으로 게임 소리가 들어간 영상을 한 프레임씩 만듭니다. 녹화 폴더의 renders에 저장됩니다.",
                            "今の視点でゲーム音付きの動画を1フレームずつ作ります。録画フォルダーのrendersに保存されます。"));
            string renders = Path.Combine(_player.Folder, "renders");
            if (Button(c[1], Loc.T("Open videos", "영상 폴더 열기", "動画フォルダー"))) _later = () => Explore(Directory.Exists(renders) ? renders : _player.Folder);
            if (_render.Status != "") Text(_render.Status);
        }

        void Advanced()
        {
            if (_player.OwnBody) AdvancedBody();

            Head(Loc.T("Camera", "카메라", "カメラ"));
            _camera.followAvatar = Slider("follow", Loc.T("Follow the avatar", "아바타 따라가기", "アバターを追う"), $"{_camera.followAvatar * 100f:0}%",
                Loc.T("How far the angles 1-9 move along with the avatar. 0%: they stay on the spot in front of the cabinet.", "앵글 1-9가 아바타를 따라 움직이는 정도입니다. 0%면 기기 앞 자리에 고정됩니다.", "アングル1-9がアバターと一緒に動く度合いです。0%なら筐体の前に固定されます。"),
                _camera.followAvatar, 0f, 1f, 0.05f, 0f);
            _camera.firstPersonFov = Slider("fpfov", Loc.T("First person: view angle", "1인칭 시야각", "一人称の視野角"), $"{_camera.firstPersonFov:0}°",
                Loc.T("How wide the first-person view is.", "1인칭 화면이 얼마나 넓게 보이는지입니다.", "一人称視点の広さです。"), _camera.firstPersonFov, 40f, 110f, 1f, 80f);
            _camera.AvatarEyeShift = Mathf.Round(200f * Slider("fpeyes", Loc.T("First person: eye position", "1인칭 눈 위치", "一人称の目の位置"), $"{_camera.AvatarEyeShift * 100f:+0.#;-0.#;0} cm",
                Loc.T("Moves the view forward or back. For avatars whose neck or shoulders fill the view. Kept for each avatar.", "시점을 앞뒤로 옮깁니다. 목이나 어깨가 시야를 가리는 아바타에 쓰세요. 아바타마다 따로 저장됩니다.", "視点を前後に動かします。首や肩が視界をふさぐアバターに使います。アバターごとに保存されます。"),
                _camera.AvatarEyeShift, -0.1f, 0.15f, 0.005f, 0f)) / 200f;
            _camera.firstPersonSmoothing = Slider("fpsmooth", Loc.T("First person: steadiness", "1인칭 흔들림", "一人称の揺れ"), $"{_camera.firstPersonSmoothing:0}",
                Loc.T("Lower is steadier; higher follows every head movement.", "낮으면 흔들림이 줄고, 높으면 고개 움직임을 그대로 따라갑니다.", "低いほど安定し、高いほど頭の動きをそのまま追います。"), _camera.firstPersonSmoothing, 2f, 30f, 1f, 12f);

            Head(Loc.T("Sync", "싱크", "同期"));
            _player.videoOffset = Slider("offset", Loc.T("Game picture shift", "게임 화면 시간 보정", "ゲーム画面の時間補正"), $"{_player.videoOffset * 1000f:+0;-0;0} ms",
                Loc.T("Shifts the game's picture and sound against the motion. Normally 0: they are lined up by themselves.", "움직임에 대해 게임 화면과 소리를 앞뒤로 옮깁니다. 자동으로 맞으니 보통은 0입니다.", "動きに対してゲームの画面と音をずらします。自動で合うので通常は0です。"),
                _player.videoOffset, -0.5f, 0.5f, 0.005f, 0f);

            AdvancedRender();
        }

        void AdvancedBody()
        {
            var s = _player.trackerBodySettings;
            var d = Default();
            string Pct(float v) => $"{v * 100f:0}%";
            string Ms(float v) => $"{v * 1000f:0} ms";

            Text(Loc.T("These settings correct for the body differences between you and the avatar, so the video looks natural.", "아바타와 사용자의 체형 차이를 보정해 자연스러운 영상을 만들기 위한 설정입니다.", "アバターとユーザーの体型の違いを補正し、自然な映像にするための設定です。"));

            Head(Loc.T("Size and height", "크기와 높이", "大きさと高さ"));
            s.height = Slider("height", Loc.T("Avatar size", "아바타 크기", "アバターの大きさ"), $"{s.height * 100f:0}%" + OriginalSize(),
                Loc.T("Size against you. 100%: its eyes are as high as yours were. In brackets: against the avatar's original size. The settings from here on are kept per recording, for each avatar.", "사용자와 비교한 크기입니다. 100%면 아바타의 눈높이가 사용자의 눈높이와 같습니다. 괄호 안은 아바타의 원래 크기와 비교한 값입니다. 여기부터의 설정은 녹화마다, 아바타별로 저장됩니다.", "あなたに対する大きさです。100%で目の高さが同じになります。かっこ内はアバターの元の大きさとの比較です。ここからの設定は録画ごと、アバターごとに保存されます。"),
                s.height, 0.8f, 1.25f, 0.01f, d.height);
            _player.headPitch = Slider("pitch", Loc.T("Head tilt", "고개 각도", "頭の角度"), $"{_player.headPitch:+0;-0;0}°",
                Loc.T("Raises (+) or lowers (-) the face, when the headset sat tilted on your head.", "얼굴을 위(+)나 아래(-)로 돌립니다. 헤드셋이 기울어져 있었을 때 맞추세요.", "顔を上 (+) か下 (-) に向けます。ヘッドセットが傾いていたときに合わせます。"),
                _player.headPitch, -30f, 30f, 1f, 0f);
            s.autoLift = Toggle(Loc.T("Cabinet height: automatic", "기기 높이 자동", "筐体の高さ: 自動"),
                Loc.T("Finds the cabinet height at which the avatar's hands are at the sensors that were pressed.", "눌렀던 센서에 아바타의 손이 닿는 높이로 기기를 맞춥니다.", "押したセンサーにアバターの手が届く高さに筐体を合わせます。"), s.autoLift);
            s.cabinetLift = Slider("lift", Loc.T("Cabinet height", "기기 높이", "筐体の高さ"),
                // in the value's place: a line of its own would move the sliders below while one is dragged
                (_player.LiftSearching ? Loc.T("working out…  ", "계산 중…  ", "計算中…  ") : "") + $"+{s.cabinetLift * 100f:0.0} cm",
                Loc.T("Raises the cabinet in this replay. Moving it switches automatic off.", "이 리플레이에서 기기를 올립니다. 직접 움직이면 자동이 꺼집니다.", "このリプレイで筐体を上げます。動かすと自動がオフになります。"),
                s.cabinetLift, 0f, 0.3f, 0.005f);
            if (s.autoLift && !_player.LiftFound)
                Text(Loc.T("Too few sensor presses to work out a suitable cabinet height.", "센서 입력이 적어 적정 기기 높이를 계산하지 못했습니다.", "センサーの入力が少ないため、適切な筐体の高さを計算できませんでした。"));

            Head(Loc.T("Hands and arms", "손과 팔", "手と腕"));
            s.handSmoothing = Slider("handSmoothing", Loc.T("Calm the hands", "손 떨림 줄이기", "手の揺れを抑える"), Ms(s.handSmoothing),
                Loc.T("Averages quick small movements of the hands. Higher is calmer, but sharp moves get softer.", "손의 작고 빠른 움직임을 평균 냅니다. 높으면 차분해지지만 날카로운 동작이 무뎌집니다.", "手の細かく速い動きをならします。高いほど落ち着きますが、鋭い動きは鈍くなります。"), s.handSmoothing, 0f, 0.2f, 0.01f, d.handSmoothing);
            s.handReach = Slider("handReach", Loc.T("Hand reach", "손 뻗는 정도", "手の伸び"), Pct(s.handReach),
                Loc.T("100%: the avatar's hands go exactly where yours were, so an avatar with short arms often has them straight. 0%: how far your elbows were bent comes first.", "100%면 아바타의 손이 실제 위치까지 가서, 팔이 짧은 아바타는 팔이 자주 펴집니다. 0%면 사용자의 팔 굽힘 정도를 우선하여 표현합니다.", "100%でアバターの手が実際の位置まで届き、腕の短いアバターは腕が伸びがちです。0%ではユーザーの肘の曲がり具合を優先します。"), s.handReach, 0f, 1f, 0.05f, d.handReach);
            s.sideReach = Slider("sideReach", Loc.T("Keep side and front distance", "손의 옆·앞 거리 유지", "手の横と前の距離を保つ"), Pct(s.sideReach),
                Loc.T("With Hand reach below 100%, an avatar with short arms has its hands pulled toward the shoulders. Higher: they are pulled in less sideways and to the front, so they stay clear of the body. No effect when Hand reach is 100%.", "손 뻗는 정도가 100%보다 낮으면 팔이 짧은 아바타의 손은 어깨 쪽으로 당겨집니다. 이 값이 높으면 옆과 앞으로는 덜 당겨져서 손이 몸에 붙지 않습니다. 손 뻗는 정도가 100%면 영향이 없습니다.", "手の伸びが100%未満だと、腕の短いアバターの手は肩の方へ引き寄せられます。高いほど横と前には引き寄せられにくくなり、手が体に近づきすぎません。手の伸びが100%なら影響しません。"), s.sideReach, 0f, 1f, 0.05f, d.sideReach);
            s.clearArms = Toggle(Loc.T("Keep whole arms out of the body", "팔 전체가 몸을 뚫지 않게", "腕全体を体に入れない"),
                Loc.T("Moves the elbows and, if needed, the hands so the arms do not pass through the body.", "팔이 몸을 뚫지 않도록 팔꿈치를, 필요하면 손도 옮깁니다.", "腕が体を突き抜けないよう、肘と必要なら手も動かします。"), s.clearArms);
            s.armThickness = Slider("armThickness", Loc.T("Distance from the body", "몸과의 간격", "体との間隔"), $"{s.armThickness * 100f:0.0} cm",
                Loc.T("How far arms and hands stay out of the body.", "팔과 손을 몸에서 얼마나 떨어뜨릴지입니다.", "腕と手を体からどれだけ離すかです。"), s.armThickness, 0f, 0.1f, 0.005f, d.armThickness);
            s.armOverlap = Slider("armOverlap", Loc.T("Allowed overlap", "겹침 허용", "重なりの許容"), $"{s.armOverlap * 100f:0.0} cm",
                Loc.T("With Keep whole arms out of the body: how deep an arm may sink into the body (clothes included) before it is moved out. Some overlap keeps relaxed arms where yours were, such as hands resting on a skirt.", "팔 전체가 몸을 뚫지 않게를 켰을 때, 팔이 몸(옷 포함)에 이만큼 겹치는 것은 그대로 둡니다. 어느 정도 허용하면 치마 위에 얹은 손처럼 편하게 내린 팔이 실제 위치에 가깝게 남습니다.", "腕全体を体に入れないがオンのとき、腕が体(服を含む)にこの深さまで重なるのはそのままにします。ある程度許すと、スカートに添えた手のように楽に下ろした腕が実際の位置に近く残ります。"), s.armOverlap, 0f, 0.1f, 0.005f, d.armOverlap);

            Head(Loc.T("Shoulders, chest and head", "어깨, 가슴, 머리", "肩・胸・頭"));
            s.shoulderFollow = Slider("shoulderFollow", Loc.T("Shoulders follow the hands", "어깨가 손을 따라가기", "肩が手を追う"), Pct(s.shoulderFollow),
                Loc.T("How far the shoulders move with a reaching hand.", "손을 뻗을 때 어깨가 함께 움직이는 정도입니다.", "手を伸ばしたときに肩が一緒に動く度合いです。"), s.shoulderFollow, 0f, 1f, 0.05f, d.shoulderFollow);
            s.shoulderRaise = Slider("shoulderRaise", Loc.T("Shoulder height", "어깨 높이", "肩の高さ"), $"{s.shoulderRaise:+0;-0;0}°",
                Loc.T("Raises (+) or lowers (-) both shoulders.", "양쪽 어깨를 올리거나(+) 내립니다(-).", "両肩を上げ (+) 下げ (-) します。"), s.shoulderRaise, -15f, 20f, 1f, d.shoulderRaise);
            s.chestTurn = Slider("chestTurn", Loc.T("Chest turns with the hands", "가슴이 손을 따라 돌기", "胸が手と一緒に回る"), Pct(s.chestTurn),
                Loc.T("How much the chest turns with the hands.", "손의 움직임에 따라 가슴이 돌아가는 정도입니다.", "手の動きに合わせて胸が回る度合いです。"), s.chestTurn, 0f, 1f, 0.05f, d.chestTurn);
            s.headReach = Slider("headReach", Loc.T("Head to the headset's place", "머리를 헤드셋 위치로", "頭をヘッドセットの位置へ"), Pct(s.headReach),
                Loc.T("100%: the eyes go exactly where the headset was, which can crane the neck. 0%: the body leans at the angle you did.", "100%면 눈이 헤드셋이 있던 자리에 정확히 가지만 목이 빠져 보일 수 있습니다. 0%면 사용자가 기울인 각도대로 몸이 기웁니다.", "100%で目がヘッドセットの位置に正確に来ますが、首が伸びて見えることがあります。0%ではあなたの傾きどおりに体が傾きます。"), s.headReach, 0f, 1f, 0.05f, d.headReach);

            Head(Loc.T("Hips and legs", "골반과 다리", "腰と脚"));
            s.kneeBend = Slider("kneeBend", Loc.T("Knee bend", "무릎 굽힘", "膝の曲げ"), $"{s.kneeBend:0}°",
                Loc.T("How far the knees are bent in your usual stance. Below about 20 the legs snap between straight and bent.", "평소 서 있을 때 무릎을 굽힌 정도입니다. 20보다 낮으면 다리가 펴졌다 굽었다 하며 튈 수 있습니다.", "普段の立ち姿での膝の曲がりです。20より低いと脚が伸びたり曲がったりして跳ねることがあります。"), s.kneeBend, 5f, 60f, 1f, d.kneeBend);
            s.hipsMotion = Slider("hipsMotion", Loc.T("Hips up and down", "골반 위아래 움직임", "腰の上下"), Pct(s.hipsMotion),
                Loc.T("How much of your own up and down the hips make. Less keeps the knees calmer.", "사용자 몸의 위아래 움직임을 골반이 따라 하는 정도입니다. 낮으면 무릎이 차분해집니다.", "体の上下の動きを腰がどれだけまねるかです。低いほど膝が落ち着きます。"), s.hipsMotion, 0f, 1f, 0.05f, d.hipsMotion);
            s.hipsFollowHead = Slider("hipsFollowHead", Loc.T("Hips follow the head", "골반이 머리 따라가기", "腰が頭を追う"), Pct(s.hipsFollowHead),
                Loc.T("Raise it when knee bends you made look too small. The hips then go down with the head. When it is high, the knees bend at a mere nod too.", "무릎을 굽히는 동작이 작게 보이면 올리세요. 머리가 내려갈 때 골반도 함께 내려갑니다. 높으면 고개만 숙여도 무릎이 굽습니다.", "膝を曲げる動きが小さく見えるときに上げます。頭が下がると腰も一緒に下がります。高いと、うなずくだけでも膝が曲がります。"), s.hipsFollowHead, 0f, 1f, 0.05f, d.hipsFollowHead);
            if (!_player.Guessing)
                s.smoothing = Slider("smoothing", Loc.T("Calm the trackers", "트래커 떨림 줄이기", "トラッカーの揺れを抑える"), Ms(s.smoothing),
                    Loc.T("Averages the waist and foot trackers.", "허리와 발 트래커의 움직임을 평균 냅니다.", "腰と足のトラッカーの動きをならします。"), s.smoothing, 0f, 0.15f, 0.01f, d.smoothing);
            var r = Row(28f);
            if (Button(r, Loc.T("Reset the avatar settings", "아바타 설정 기본값으로", "アバターの設定を初期値に"))) _later = () => { _player.ResetBody(); _defaults = null; };
            Tip(r, Loc.T("Puts every setting of this avatar in this recording back: Size and height, Hands and arms, Shoulders, chest and head, Hips and legs.", "이 녹화에서 지금 아바타의 설정(크기와 높이, 손과 팔, 어깨·가슴·머리, 골반과 다리)을 모두 되돌립니다.", "この録画での今のアバターの設定 (大きさと高さ、手と腕、肩・胸・頭、腰と脚) をすべて元に戻します。"));
        }

        static readonly ReplayRender.Codec[] Codecs = { ReplayRender.Codec.H264, ReplayRender.Codec.H264Nvenc, ReplayRender.Codec.HevcNvenc };
        static readonly string[] CodecNames = { "H.264 CPU", "H.264 NVENC", "HEVC NVENC" };

        /// <summary>All the codecs; those that do not work here are greyed out and say why when pointed at.</summary>
        void CodecChoice()
        {
            // the NVIDIA ones are tried in the background: null until that is done
            var works = Array.ConvertAll(Codecs, k => _hasFfmpeg ? _render.CanEncode(k) : false);
            int chosen = Array.IndexOf(Codecs, _render.codec);
            if (_hasFfmpeg && (chosen < 0 || works[chosen] == false)) _render.codec = Codecs[chosen = 0];
            var r = Row(26f);
            float l = r.width * 0.21f;      // the names are long
            GUI.Label(new Rect(r.x, r.y, l, r.height), Loc.T("Codec", "코덱", "コーデック"), _left);
            var c = Columns(new Rect(r.x + l, r.y, r.width - l, r.height), Codecs.Length);
            FitColumns(c, CodecNames);
            for (int i = 0; i < Codecs.Length; i++)
            {
                if (Button(c[i], CodecNames[i], i == chosen, works[i] == true)) _render.codec = Codecs[i];
                Tip(c[i], !_hasFfmpeg ? Loc.T("Requires ffmpeg to be installed.", "ffmpeg 설치가 필요합니다.", "ffmpegのインストールが必要です。")
                    : works[i] == null ? Loc.T("Checking availability.", "사용 가능 여부를 확인하고 있습니다.", "使用できるか確認しています。")
                    : works[i] == false ? Loc.T("Not available on this PC. The graphics card may not be supported, or its driver may need an update.",
                        "이 PC에서는 사용할 수 없습니다. 지원하지 않는 그래픽 카드이거나, 그래픽 드라이버 업데이트가 필요할 수 있습니다.",
                        "このPCでは使用できません。対応していないグラフィックカードか、ドライバーの更新が必要な可能性があります。")
                    : Codecs[i] == ReplayRender.Codec.H264 ? Loc.T("Encodes the video on the CPU. Works on every PC.",
                        "CPU로 영상을 인코딩합니다. 모든 PC에서 사용할 수 있습니다.", "CPUで動画をエンコードします。すべてのPCで使用できます。")
                    : Codecs[i] == ReplayRender.Codec.H264Nvenc ? Loc.T("Encodes the video on the GPU. Requires an NVIDIA graphics card and is faster than the CPU.",
                        "GPU로 영상을 인코딩합니다. NVIDIA 그래픽 카드가 필요하며, CPU보다 빠릅니다.",
                        "GPUで動画をエンコードします。NVIDIA製グラフィックカードが必要で、CPUより高速です。")
                    : Loc.T("Encodes the video on the GPU. Requires an NVIDIA graphics card and makes smaller files than H.264. Some devices and programs may not play it.",
                        "GPU로 영상을 인코딩합니다. NVIDIA 그래픽 카드가 필요하며, H.264보다 파일 크기가 작습니다. 일부 기기나 프로그램에서는 재생되지 않을 수 있습니다.",
                        "GPUで動画をエンコードします。NVIDIA製グラフィックカードが必要で、H.264よりファイルサイズが小さくなります。一部の機器やソフトでは再生できない場合があります。"));
            }
        }
        static readonly AntialiasingMode[] Edges = { AntialiasingMode.None, AntialiasingMode.FastApproximateAntialiasing, AntialiasingMode.SubpixelMorphologicalAntiAliasing, AntialiasingMode.TemporalAntiAliasing };

        void AdvancedRender()
        {
            var v = _render;
            Head(Loc.T("Video render", "영상 렌더링", "動画レンダリング"));
            CodecChoice();
            v.h264Crf = Mathf.RoundToInt(Slider("crf", Loc.T("Compression", "압축 정도", "圧縮の強さ"), $"{v.h264Crf}",
                Loc.T("Lower looks better and makes larger files. 14-20 looks clean.", "낮을수록 깨끗하고 파일이 커집니다. 14~20이면 충분히 깨끗합니다.", "低いほどきれいで、ファイルは大きくなります。14~20で十分きれいです。"), v.h264Crf, 0f, 30f, 1f, 16f));
            v.includeSound = Toggle(Loc.T("Game sound", "게임 소리 넣기", "ゲーム音を入れる"), Loc.T("Puts the recorded game sound into the video.", "녹화한 게임 소리를 영상에 넣습니다.", "録画したゲーム音を動画に入れます。"), v.includeSound);
            v.supersample = 1 + Choice(Loc.T("Detail", "정밀도", "精細さ"), Loc.T("Draws the picture this many times larger and scales it down: cleaner edges, slower.", "화면을 이 배수만큼 크게 그린 뒤 줄입니다. 윤곽이 깨끗해지지만 느려집니다.", "この倍率で大きく描いてから縮小します。輪郭がきれいになりますが遅くなります。"), v.supersample - 1, "x1", "x2", "x3");
            int i = Array.IndexOf(Edges, v.antialiasing);
            int pick = Choice(Loc.T("Edges", "윤곽 다듬기", "輪郭"), Loc.T("Smooths jagged edges. SMAA is recommended; TAA can smear fast movement.", "계단처럼 보이는 윤곽을 다듬습니다. SMAA를 추천합니다. TAA는 빠른 동작이 번질 수 있습니다.", "ギザギザの輪郭をなめらかにします。SMAAがおすすめです。TAAは速い動きがにじむことがあります。"), i, Loc.T("Off", "끔", "なし"), "FXAA", "SMAA", "TAA");
            if (pick != i) v.antialiasing = Edges[pick];
        }

        // ---- helpers ----

        TrackerBodySolver.Settings _defaults;
        bool _defaultsGuess;

        TrackerBodySolver.Settings Default()
        {
            if (_defaults == null || _defaultsGuess != _player.Guessing) { _defaults = _player.DefaultBody(); _defaultsGuess = _player.Guessing; }
            return _defaults;
        }

        static string Clock(double s) => $"{(int)s / 60}:{(int)s % 60:00}.{(int)(s * 10) % 10}";

        /// <summary>"2026-12-20 23:17  name" from a folder named by date and time.</summary>
        static string Title(string folder, string alias)
        {
            string name = Path.GetFileName(folder);
            if (DateTime.TryParseExact(name, "yyyyMMdd_HHmmss", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var t))
                name = t.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            return string.IsNullOrEmpty(alias) ? name : name + "  " + alias;
        }

        void ReadRecordings()
        {
            _recordings = new List<(string, string)>();
            var all = MotionPlayer.AllRecordings();
            for (int i = all.Count - 1; i >= 0; i--) _recordings.Add((all[i], Title(all[i], MotionPlayer.AliasOf(all[i]))));
        }

        const string FfmpegZip = "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip";

        static void Explore(string folder)
        {
            try { System.Diagnostics.Process.Start("explorer.exe", "\"" + Path.GetFullPath(folder) + "\""); }
            catch (Exception e) { Debug.LogWarning("REPLAY cannot open the folder: " + e.Message); }
        }

        // ---- remembered by a built app ----

        [Serializable] class Choices
        {
            public bool advanced;
            public float volume;
            public int width, height, frameRate, codec, crf, supersample, antialiasing, motionBlur;
            public string avatar;
            public bool sound;
            public float followAvatar, firstPersonFov, firstPersonSmoothing;
            public List<ReplayCamera.EyeShift> eyeShifts;
        }

        static string ChoicesPath => Path.Combine(Application.persistentDataPath, "replay.json");
        string _savedChoices;

        string ChoicesNow() => JsonUtility.ToJson(new Choices
        {
            advanced = _advanced, volume = _player.volume,
            width = _render.resolution.x, height = _render.resolution.y, frameRate = _render.frameRate, codec = (int)_render.codec,
            crf = _render.h264Crf, supersample = _render.supersample, antialiasing = (int)_render.antialiasing, motionBlur = (int)_render.motionBlur,
            avatar = _player.avatarFile, sound = _render.includeSound,
            followAvatar = _camera.followAvatar,
            firstPersonFov = _camera.firstPersonFov, firstPersonSmoothing = _camera.firstPersonSmoothing,
            eyeShifts = _camera.eyeShifts,
        }, true);

        void LoadChoices()
        {
            if (Application.isEditor) return;
            // the NVIDIA encoder only where there is one
            if (SystemInfo.graphicsDeviceVendorID != 0x10DE) _render.codec = ReplayRender.Codec.H264;
            try
            {
                if (File.Exists(ChoicesPath))
                {
                    var c = JsonUtility.FromJson<Choices>(File.ReadAllText(ChoicesPath));
                    if (AvatarFile.Exists(c.avatar)) _player.avatarFile = c.avatar;
                    _advanced = c.advanced; _player.volume = Mathf.Clamp01(c.volume);
                    if (Array.Exists(Sizes, z => IsSize(z.w, z.h, c.width, c.height))) _render.resolution = new Vector2Int(c.width, c.height);
                    if (Array.IndexOf(Rates, c.frameRate) >= 0) _render.frameRate = c.frameRate;
                    if (Enum.IsDefined(typeof(ReplayRender.Codec), c.codec)) _render.codec = (ReplayRender.Codec)c.codec;
                    if (Array.IndexOf(Edges, (AntialiasingMode)c.antialiasing) >= 0) _render.antialiasing = (AntialiasingMode)c.antialiasing;
                    _render.h264Crf = Mathf.Clamp(c.crf, 0, 30); _render.supersample = Mathf.Clamp(c.supersample, 1, 3);
                    if (Enum.IsDefined(typeof(ReplayRender.Blur), c.motionBlur)) _render.motionBlur = (ReplayRender.Blur)c.motionBlur;
                    _render.includeSound = c.sound;
                    _camera.followAvatar = Mathf.Clamp01(c.followAvatar);
                    _camera.firstPersonFov = Mathf.Clamp(c.firstPersonFov, 40f, 110f);
                    _camera.firstPersonSmoothing = Mathf.Clamp(c.firstPersonSmoothing, 2f, 30f);
                    if (c.eyeShifts != null) _camera.eyeShifts = c.eyeShifts.FindAll(e => Mathf.Abs(e.forward) <= 0.15f);
                }
            }
            catch (Exception e) { Debug.LogWarning("REPLAY replay.json: " + e.Message); }
            _savedChoices = ChoicesNow();
        }

        void SaveChoices()
        {
            if (Application.isEditor || _savedChoices == null || _render == null || _camera == null) return;
            string now = ChoicesNow();
            if (now == _savedChoices) return;
            try { File.WriteAllText(ChoicesPath, now); _savedChoices = now; }
            catch (Exception e) { Debug.LogWarning("REPLAY replay.json: " + e.Message); _savedChoices = now; }
        }

        // ---- drawing ----

        static readonly Color PanelColor = new Color(0.04f, 0.06f, 0.09f, 0.92f);
        static readonly Color Item = new Color(0.14f, 0.18f, 0.25f, 1f);
        static readonly Color Hover = new Color(0.20f, 0.30f, 0.40f, 1f);
        static readonly Color Off = new Color(0.08f, 0.10f, 0.13f, 1f);
        static readonly Color Track = new Color(0.16f, 0.20f, 0.27f, 1f);
        static readonly Color Accent = new Color(0.25f, 0.80f, 1f, 1f);
        static readonly Color White = new Color(0.92f, 0.95f, 1f, 1f);
        static readonly Color Dim = new Color(0.60f, 0.66f, 0.74f, 1f);

        float _s = 1f;                    // interface scale: 1 up to a 1080 high window, then with its height
        float _x, _y, _w;
        Vector2 _mouse;
        bool _pressed, _onPanel, _waitRelease;
        int _drawnFrame = -1;
        string _tip, _tipShown;
        float _tipY, _tipSince;
        GUIStyle _title, _head, _left, _right, _center, _wrap, _plain;
        int _styledFor;

        void Styles()
        {
            _s = Mathf.Clamp(Screen.height / 1080f, 1f, 2.5f);
            int size = Mathf.RoundToInt(13f * _s);
            if (_left != null && _styledFor == size) return;
            _styledFor = size;
            GUIStyle Make(TextAnchor anchor, int font, Color color, bool wrap = false) => new GUIStyle
            {
                font = GUI.skin.font, fontSize = font, alignment = anchor, wordWrap = wrap, richText = true,
                clipping = wrap ? TextClipping.Overflow : TextClipping.Clip, normal = { textColor = color },
            };
            _title = Make(TextAnchor.MiddleLeft, Mathf.RoundToInt(17f * _s), White);
            _head = Make(TextAnchor.LowerLeft, size, Accent);
            _left = Make(TextAnchor.MiddleLeft, size, White);
            _right = Make(TextAnchor.MiddleRight, size, White);
            _center = Make(TextAnchor.MiddleCenter, size, Color.white);
            _wrap = Make(TextAnchor.UpperLeft, size, White, true);
            _plain = Make(TextAnchor.MiddleLeft, size, White);
            _plain.richText = false;
        }

        static void Fill(Rect r, Color c) => GUI.DrawTexture(r, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, c, 0f, 0f);

        Rect Row(float height, float gap = 5f)
        {
            var r = new Rect(_x, _y, _w, height * _s);
            _y += (height + gap) * _s;
            return r;
        }

        void Gap(float height) => _y += height * _s;

        Rect[] Columns(Rect r, int n)
        {
            float gap = 4f * _s, w = (r.width - gap * (n - 1)) / n;
            var all = new Rect[n];
            for (int i = 0; i < n; i++) all[i] = new Rect(r.x + i * (w + gap), r.y, w, r.height);
            return all;
        }

        /// <summary>When a text is wider than its column: the same row, shared out by the width of the texts.</summary>
        void FitColumns(Rect[] c, string[] texts)
        {
            float pad = 8f * _s, sum = 0f;
            bool tight = false;
            var need = new float[c.Length];
            for (int i = 0; i < c.Length; i++)
            {
                need[i] = _center.CalcSize(new GUIContent(texts[i])).x + pad;
                sum += need[i];
                tight |= need[i] > c[i].width;
            }
            if (!tight) return;
            float x = c[0].x, gap = 4f * _s, extra = (c[c.Length - 1].xMax - x - gap * (c.Length - 1) - sum) / c.Length;
            for (int i = 0; i < c.Length; i++)
            {
                c[i].x = x;
                c[i].width = need[i] + extra;
                x = c[i].xMax + gap;
            }
        }

        bool Over(Rect r) => _onPanel && r.Contains(_mouse);

        void Head(string text)
        {
            Gap(6f);
            GUI.Label(Row(20f, 1f), "<b>" + text + "</b>", _head);
            Fill(Row(1f), Track);
        }

        void Text(string text)
        {
            var content = new GUIContent(text);
            float h = _wrap.CalcHeight(content, _w);
            GUI.Label(new Rect(_x, _y, _w, h), content, _wrap);
            _y += h + 6f * _s;
        }

        bool Button(Rect r, string text, bool on = false, bool enabled = true)
        {
            bool over = enabled && Over(r);
            Fill(r, !enabled ? Off : on ? Accent : over ? Hover : Item);
            GUI.contentColor = !enabled ? Dim : on ? Color.black : White;
            GUI.Label(r, text, _center);
            GUI.contentColor = Color.white;
            return over && _pressed;
        }

        bool Toggle(string label, string tip, bool value)
        {
            var r = Row(24f, 3f);
            bool over = Over(r);
            float b = 16f * _s;
            var box = new Rect(r.x, r.y + (r.height - b) * 0.5f, b, b);
            Fill(box, over ? Hover : Track);
            if (value) Fill(new Rect(box.x + 3f * _s, box.y + 3f * _s, b - 6f * _s, b - 6f * _s), Accent);
            GUI.Label(new Rect(box.xMax + 8f * _s, r.y, r.width - b - 8f * _s, r.height), label, _left);
            Tip(r, tip);
            return over && _pressed ? !value : value;
        }

        /// <summary>A row of buttons, one of them on. Returns the chosen one (index as given when nothing was pressed).</summary>
        int Choice(string label, string tip, int index, params string[] options)
        {
            var r = Row(26f);
            float l = r.width * 0.27f;
            GUI.Label(new Rect(r.x, r.y, l, r.height), label, _left);
            var c = Columns(new Rect(r.x + l, r.y, r.width - l, r.height), options.Length);
            FitColumns(c, options);
            for (int i = 0; i < options.Length; i++)
                if (Button(c[i], options[i], i == index)) index = i;
            Tip(r, tip);
            return index;
        }

        /// <summary>How big the avatar is against its file, next to Avatar size. Empty while no body is worked out.</summary>
        string OriginalSize()
        {
            var body = _player.trackerBody;
            if (!body.Applied || body.Solver == null) return "";
            string percent = $"{body.Solver.Scale * 100f:0}%";
            return Loc.T($" ({percent} of original)", $" (원래의 {percent})", $" (元の{percent})");
        }

        /// <summary>Label, value and a slider under them. With a default, a click on the arrow at its right goes back to it.</summary>
        float Slider(string id, string label, string text, string tip, float value, float min, float max, float step, float standard = float.NaN)
        {
            var r = Row(38f, 2f);
            var line = new Rect(r.x, r.y, r.width, 20f * _s);
            var bar = new Rect(r.x, r.y + 20f * _s, r.width, 16f * _s);
            bool changed = !float.IsNaN(standard) && Mathf.Abs(value - standard) > Mathf.Max(step * 0.5f, 1e-4f);
            var back = new Rect(line.xMax - 20f * _s, line.y, 20f * _s, line.height);
            GUI.Label(line, label, _left);
            GUI.Label(new Rect(line.x, line.y, line.width - (float.IsNaN(standard) ? 0f : 24f * _s), line.height), text, _right);
            if (changed)
            {
                if (Over(back)) Fill(back, Hover);
                GUI.Label(back, "↺", _center);
                if (Over(back) && _pressed) return standard;
            }
            if (_pressed && Over(bar)) { _held = id; _onPanel = false; _pressed = false; }
            bool held = _held == id;
            if (held)
            {
                value = Mathf.Lerp(min, max, Mathf.InverseLerp(bar.x, bar.xMax, _mouse.x));
                if (step > 0f) value = Mathf.Clamp(Mathf.Round(value / step) * step, min, max);
            }
            float t = Mathf.InverseLerp(min, max, value), th = 4f * _s, k = 8f * _s;
            float x = Mathf.Lerp(bar.x, bar.xMax - k, t);
            Fill(new Rect(bar.x, bar.center.y - th * 0.5f, bar.width, th), Track);
            Fill(new Rect(bar.x, bar.center.y - th * 0.5f, x - bar.x, th), Accent);
            Fill(new Rect(x, bar.y + 1f * _s, k, bar.height - 2f * _s), held || Over(bar) ? Accent : White);
            if (changed && Over(back)) Tip(back, Loc.T("Back to the default", "기본값으로 되돌리기", "初期値に戻す"));
            else Tip(r, tip);
            return value;
        }

        void Tip(Rect r, string text)
        {
            if (string.IsNullOrEmpty(text) || !Over(r)) return;
            _tip = text;
            _tipY = r.y + _panel.y;
        }

        /// <summary>What the mouse rests on, explained in a box left of the panel.</summary>
        void Tooltip()
        {
            if (_tip != _tipShown) { _tipShown = _tip; _tipSince = Time.unscaledTime; }
            if (_tip == null || Time.unscaledTime - _tipSince < 0.3f) return;
            var content = new GUIContent(_tip);
            float pad = 9f * _s, w = Mathf.Min(290f * _s, _panel.x - 20f * _s);
            float h = _wrap.CalcHeight(content, w - 2f * pad) + 2f * pad;
            var r = new Rect(_panel.x - w - 6f * _s, Mathf.Clamp(_tipY, 4f, Mathf.Max(4f, Screen.height - h - 4f)), w, h);
            Fill(r, new Color(0.10f, 0.14f, 0.20f, 0.97f));
            Fill(new Rect(r.xMax - 2f * _s, r.y, 2f * _s, r.height), Accent);
            GUI.Label(new Rect(r.x + pad, r.y + pad, w - 2f * pad, h - 2f * pad), content, _wrap);
        }
    }
}
