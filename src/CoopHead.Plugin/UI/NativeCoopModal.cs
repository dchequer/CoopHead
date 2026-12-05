using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace CoopHead.Plugin.UI
{
    /// <summary>
    /// Reusable controller/keyboard/mouse-capable vintage parchment card modal rendered in native uGUI.
    /// Used by the Title MULTIPLAYER menu, the Pause CO-OP menu, the F9 quick drawer, and UpdatePrompt.
    /// </summary>
    internal sealed class NativeCoopModal : MonoBehaviour
    {
        private static readonly HashSet<NativeCoopModal> OpenModals = new HashSet<NativeCoopModal>();
        public static bool AnyOpen => OpenModals.Count > 0;
        public static bool UsedMouseRecently { get; private set; }

        public sealed class RowSpec
        {
            public string Label;
            public string ValueText;
            public Action OnAccept;
            public Action<int> OnAdjust;
            public bool IsTextInput;
            public Action<string> OnTextChanged;
            public bool Disabled { get; set; }
        }

        private sealed class BuiltRow
        {
            public RowSpec Spec;
            public RectTransform Rect;
            public Text PointerText;
            public Text LabelText;
            public Text ValueText;
            public Image InputBox;
        }

        private Canvas _canvas;
        private GameObject _root;
        private Text _titleText;
        private Text _subtitleText;
        private Text _noticeText;
        private Text _footerText;
        private RectTransform _rowsParent;
        private RectTransform _cardRect;

        private readonly List<BuiltRow> _rows = new List<BuiltRow>();
        private readonly NativeMenuInput _input = new NativeMenuInput();

        private Func<List<RowSpec>> _rowBuilder;
        private Func<string> _subtitleBuilder;
        private Func<string> _footerBuilder;
        private Action _onClose;

        private int _selection;
        private int _openedFrame = -10;
        private int _closedFrame = -10;
        private string _noticeMessage = string.Empty;
        private float _noticeUntil;
        private float _nextRefreshAt;
        private Vector3 _lastMousePos;
        private string _inputBuffer = string.Empty;
        private bool _typingFocused;

        public bool IsOpen { get; private set; }
        public bool IsActiveOrJustClosed => IsOpen || Time.frameCount - _closedFrame <= 1;

        public void Initialize(int sortingOrder = 1200)
        {
            _canvas = NativeUiTheme.CreateOverlayCanvas("CoopHead_ModalCanvas", sortingOrder, raycast: true);
            _canvas.transform.SetParent(transform, false);
            CanvasGroup modalGroup = _canvas.gameObject.AddComponent<CanvasGroup>();
            modalGroup.ignoreParentGroups = true;

            _root = new GameObject("ModalRoot");
            _root.transform.SetParent(_canvas.transform, false);
            RectTransform rootRt = _root.AddComponent<RectTransform>();
            StretchFull(rootRt);

            Image scrim = NativeUiTheme.AddImage(rootRt, null, NativeUiTheme.ScrimColor);
            scrim.raycastTarget = true;

            // Drop shadow behind the card.
            RectTransform shadowRt = NativeUiTheme.CreateRect("CardShadow", rootRt);
            shadowRt.sizeDelta = new Vector2(540f, 380f);
            shadowRt.anchoredPosition = new Vector2(6f, -8f);
            NativeUiTheme.AddImage(shadowRt, NativeUiTheme.CardSprite, new Color(0f, 0f, 0f, 0.42f), Image.Type.Sliced);

            _cardRect = NativeUiTheme.CreateRect("Card", rootRt);
            _cardRect.sizeDelta = new Vector2(540f, 380f);
            NativeUiTheme.AddImage(_cardRect, NativeUiTheme.CardSprite, NativeUiTheme.CardCream, Image.Type.Sliced);

            RectTransform borderRt = NativeUiTheme.CreateRect("Border", _cardRect);
            StretchFull(borderRt);
            NativeUiTheme.AddImage(borderRt, NativeUiTheme.BorderSprite, NativeUiTheme.CardBorder, Image.Type.Sliced);

            RectTransform innerBorderRt = NativeUiTheme.CreateRect("InnerRule", _cardRect);
            StretchWithPadding(innerBorderRt, 10f);
            NativeUiTheme.AddImage(innerBorderRt, NativeUiTheme.BorderSprite, NativeUiTheme.CardInnerRule, Image.Type.Sliced);

            RectTransform contentRt = NativeUiTheme.CreateRect("Content", _cardRect);
            StretchWithPadding(contentRt, 28f);
            VerticalLayoutGroup vlg = contentRt.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.spacing = 10f;
            vlg.childAlignment = TextAnchor.UpperCenter;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            _titleText = NativeUiTheme.AddText(contentRt, "Title", "MULTIPLAYER", 28, NativeUiTheme.InkDark, TextAnchor.MiddleCenter, FontStyle.Bold, addShadow: true);
            LayoutElement titleLe = _titleText.gameObject.AddComponent<LayoutElement>();
            titleLe.preferredHeight = 36f;

            _subtitleText = NativeUiTheme.AddText(contentRt, "Subtitle", string.Empty, 15, NativeUiTheme.InkMuted, TextAnchor.MiddleCenter, FontStyle.Normal);
            LayoutElement subLe = _subtitleText.gameObject.AddComponent<LayoutElement>();
            subLe.preferredHeight = 42f;

            // Thin vintage divider.
            RectTransform ruleRt = NativeUiTheme.CreateRect("Divider", contentRt);
            LayoutElement ruleLe = ruleRt.gameObject.AddComponent<LayoutElement>();
            ruleLe.preferredHeight = 2f;
            NativeUiTheme.AddImage(ruleRt, null, NativeUiTheme.CardInnerRule);

            _rowsParent = NativeUiTheme.CreateRect("Rows", contentRt);
            VerticalLayoutGroup rowsVlg = _rowsParent.gameObject.AddComponent<VerticalLayoutGroup>();
            rowsVlg.spacing = 6f;
            rowsVlg.padding = new RectOffset(8, 8, 4, 4);
            rowsVlg.childAlignment = TextAnchor.UpperCenter;
            rowsVlg.childControlWidth = true;
            rowsVlg.childControlHeight = true;
            rowsVlg.childForceExpandWidth = true;
            rowsVlg.childForceExpandHeight = false;

            _noticeText = NativeUiTheme.AddText(contentRt, "Notice", string.Empty, 14, NativeUiTheme.InkSelected, TextAnchor.MiddleCenter, FontStyle.Bold);
            LayoutElement noticeLe = _noticeText.gameObject.AddComponent<LayoutElement>();
            noticeLe.preferredHeight = 22f;

            _footerText = NativeUiTheme.AddText(contentRt, "Footer", "ENTER / A: SELECT     ESC / B: BACK", 12, NativeUiTheme.InkMuted, TextAnchor.MiddleCenter, FontStyle.Bold);
            LayoutElement footerLe = _footerText.gameObject.AddComponent<LayoutElement>();
            footerLe.preferredHeight = 20f;

            _root.SetActive(false);
        }

        public void Open(
            string title,
            Func<string> subtitleBuilder,
            Func<List<RowSpec>> rowBuilder,
            Func<string> footerBuilder = null,
            Action onClose = null,
            string initialInput = "",
            float width = 560f)
        {
            _titleText.text = title ?? string.Empty;
            _subtitleBuilder = subtitleBuilder;
            _rowBuilder = rowBuilder;
            _footerBuilder = footerBuilder;
            _onClose = onClose;
            _inputBuffer = initialInput ?? string.Empty;
            _typingFocused = false;
            _selection = 0;
            _noticeMessage = string.Empty;
            _lastMousePos = Input.mousePosition;
            UsedMouseRecently = false;

            _cardRect.sizeDelta = new Vector2(width, _cardRect.sizeDelta.y);
            Transform shadow = _root.transform.Find("CardShadow");
            if (shadow is RectTransform shadowRt)
            {
                shadowRt.sizeDelta = _cardRect.sizeDelta;
            }

            IsOpen = true;
            _openedFrame = Time.frameCount;
            OpenModals.Add(this);
            _root.SetActive(true);
            RebuildRows();
            RefreshDynamicText();
        }

        public void Close(bool playSound = false)
        {
            if (!IsOpen)
            {
                return;
            }
            if (playSound)
            {
                NativeUiTheme.PlaySelectSound();
            }
            IsOpen = false;
            _typingFocused = false;
            _closedFrame = Time.frameCount;
            OpenModals.Remove(this);
            if (_root != null)
            {
                _root.SetActive(false);
            }
            _onClose?.Invoke();
        }

        public void ShowNotice(string message, float seconds = 2.5f)
        {
            _noticeMessage = message ?? string.Empty;
            _noticeUntil = Time.unscaledTime + seconds;
            if (_noticeText != null)
            {
                _noticeText.text = _noticeMessage;
            }
        }

        public void SetInputBuffer(string text)
        {
            _inputBuffer = SanitizeLobbyInput(text);
            UpdateSelectionVisuals();
        }

        public string InputBuffer => _inputBuffer;

        public void RequestRebuild()
        {
            if (IsOpen)
            {
                RebuildRows();
                RefreshDynamicText();
            }
        }

        private void RebuildRows()
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                if (_rows[i].Rect != null)
                {
                    Destroy(_rows[i].Rect.gameObject);
                }
            }
            _rows.Clear();
            _typingFocused = false;

            List<RowSpec> specs = _rowBuilder != null ? _rowBuilder() : new List<RowSpec>();
            for (int i = 0; i < specs.Count; i++)
            {
                RowSpec spec = specs[i];
                RectTransform rowRt = NativeUiTheme.CreateRect("Row_" + i, _rowsParent);
                LayoutElement le = rowRt.gameObject.AddComponent<LayoutElement>();
                le.preferredHeight = spec.IsTextInput ? 38f : 32f;

                BuiltRow built = new BuiltRow { Spec = spec, Rect = rowRt };
                if (spec.IsTextInput)
                {
                    HorizontalLayoutGroup hlg = rowRt.gameObject.AddComponent<HorizontalLayoutGroup>();
                    hlg.spacing = 10f;
                    hlg.childAlignment = TextAnchor.MiddleLeft;
                    hlg.childControlWidth = true;
                    hlg.childControlHeight = true;
                    hlg.childForceExpandWidth = false;
                    hlg.childForceExpandHeight = false;

                    built.PointerText = NativeUiTheme.AddText(rowRt, "Ptr", "▶", 18, NativeUiTheme.InkSelected, TextAnchor.MiddleCenter);
                    built.PointerText.gameObject.AddComponent<LayoutElement>().preferredWidth = 20f;

                    built.LabelText = NativeUiTheme.AddText(rowRt, "Label", spec.Label, 18, NativeUiTheme.InkDark, TextAnchor.MiddleLeft);
                    built.LabelText.gameObject.AddComponent<LayoutElement>().preferredWidth = 110f;

                    RectTransform boxRt = NativeUiTheme.CreateRect("InputBox", rowRt);
                    LayoutElement boxLe = boxRt.gameObject.AddComponent<LayoutElement>();
                    boxLe.flexibleWidth = 1f;
                    boxLe.preferredHeight = 32f;
                    built.InputBox = NativeUiTheme.AddImage(boxRt, NativeUiTheme.InputBoxSprite, Color.white, Image.Type.Sliced);

                    built.ValueText = NativeUiTheme.AddText(boxRt, "InputText", _inputBuffer, 16, NativeUiTheme.InkDark, TextAnchor.MiddleLeft, FontStyle.Bold);
                    StretchWithPadding(built.ValueText.rectTransform, 10f, 4f);
                }
                else
                {
                    HorizontalLayoutGroup hlg = rowRt.gameObject.AddComponent<HorizontalLayoutGroup>();
                    hlg.spacing = 6f;
                    hlg.childAlignment = TextAnchor.MiddleCenter;
                    hlg.childControlWidth = true;
                    hlg.childControlHeight = true;
                    hlg.childForceExpandWidth = false;
                    hlg.childForceExpandHeight = false;

                    built.PointerText = NativeUiTheme.AddText(rowRt, "Ptr", "▶", 18, NativeUiTheme.InkSelected, TextAnchor.MiddleCenter);
                    built.PointerText.gameObject.AddComponent<LayoutElement>().preferredWidth = 22f;

                    TextAnchor labelAlign = string.IsNullOrEmpty(spec.ValueText) ? TextAnchor.MiddleCenter : TextAnchor.MiddleLeft;
                    built.LabelText = NativeUiTheme.AddText(rowRt, "Label", spec.Label, 20, NativeUiTheme.InkDark, labelAlign, FontStyle.Bold, addShadow: true);
                    LayoutElement labelLe = built.LabelText.gameObject.AddComponent<LayoutElement>();
                    labelLe.flexibleWidth = 1f;

                    if (!string.IsNullOrEmpty(spec.ValueText))
                    {
                        built.ValueText = NativeUiTheme.AddText(rowRt, "Value", spec.ValueText, 18, NativeUiTheme.InkDark, TextAnchor.MiddleRight, FontStyle.Bold);
                        LayoutElement valLe = built.ValueText.gameObject.AddComponent<LayoutElement>();
                        valLe.preferredWidth = 210f;
                    }

                    // Keep centering balanced when there is no value column.
                    if (string.IsNullOrEmpty(spec.ValueText))
                    {
                        Text spacer = NativeUiTheme.AddText(rowRt, "Spacer", string.Empty, 18, Color.clear);
                        spacer.gameObject.AddComponent<LayoutElement>().preferredWidth = 22f;
                    }
                }
                _rows.Add(built);
            }

            if (_rows.Count > 0)
            {
                _selection = Mathf.Clamp(_selection, 0, _rows.Count - 1);
                EnsureSelectable(1);
            }

            ResizeCardToFit();
            UpdateSelectionVisuals();
        }

        private void ResizeCardToFit()
        {
            float rowHeight = 0f;
            for (int i = 0; i < _rows.Count; i++)
            {
                rowHeight += (_rows[i].Spec.IsTextInput ? 38f : 32f) + 6f;
            }
            float totalHeight = Mathf.Clamp(220f + rowHeight, 250f, 620f);
            _cardRect.sizeDelta = new Vector2(_cardRect.sizeDelta.x, totalHeight);
            Transform shadow = _root.transform.Find("CardShadow");
            if (shadow is RectTransform shadowRt)
            {
                shadowRt.sizeDelta = _cardRect.sizeDelta;
            }
        }

        private void Update()
        {
            if (!IsOpen || Time.frameCount <= _openedFrame)
            {
                return;
            }

            _input.TickRepeat();

            Vector3 mouseDelta = Input.mousePosition - _lastMousePos;
            _lastMousePos = Input.mousePosition;
            if (mouseDelta.sqrMagnitude > 4f)
            {
                UsedMouseRecently = true;
            }

            if (Time.unscaledTime >= _nextRefreshAt)
            {
                _nextRefreshAt = Time.unscaledTime + 0.25f;
                RefreshDynamicText();
            }

            if (HandleMouse())
            {
                return;
            }

            if (_rows.Count == 0)
            {
                if (_input.ConsumeCancel())
                {
                    Close(playSound: true);
                }
                return;
            }

            BuiltRow current = _rows[_selection];
            if (current.Spec.IsTextInput && _typingFocused)
            {
                if (HandleTextTyping(current))
                {
                    return;
                }
            }

            if (_input.ConsumeUp())
            {
                UsedMouseRecently = false;
                MoveSelection(-1);
                return;
            }
            if (_input.ConsumeDown())
            {
                UsedMouseRecently = false;
                MoveSelection(1);
                return;
            }

            if (current.Spec.OnAdjust != null)
            {
                if (_input.ConsumeLeft())
                {
                    UsedMouseRecently = false;
                    NativeUiTheme.PlayMoveSound();
                    current.Spec.OnAdjust(-1);
                    RefreshAfterAction();
                    return;
                }
                if (_input.ConsumeRight())
                {
                    UsedMouseRecently = false;
                    NativeUiTheme.PlayMoveSound();
                    current.Spec.OnAdjust(1);
                    RefreshAfterAction();
                    return;
                }
            }

            if (_input.ConsumeAccept(allowReturn: true))
            {
                UsedMouseRecently = false;
                ActivateCurrent();
                return;
            }

            if (_input.ConsumeCancel())
            {
                UsedMouseRecently = false;
                Close(playSound: true);
            }
        }

        private bool HandleMouse()
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                BuiltRow row = _rows[i];
                if (row.Spec.Disabled || row.Rect == null)
                {
                    continue;
                }
                if (RectTransformUtility.RectangleContainsScreenPoint(row.Rect, Input.mousePosition, null))
                {
                    if (UsedMouseRecently && _selection != i)
                    {
                        _selection = i;
                        _typingFocused = row.Spec.IsTextInput;
                        UpdateSelectionVisuals();
                    }
                    if (Input.GetMouseButtonDown(0))
                    {
                        _selection = i;
                        ActivateCurrent();
                        return true;
                    }
                }
            }
            return false;
        }

        private bool HandleTextTyping(BuiltRow row)
        {
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                _typingFocused = false;
                UpdateSelectionVisuals();
                return true;
            }

            if ((Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) && Input.GetKeyDown(KeyCode.V))
            {
                string clip = SanitizeLobbyInput(GUIUtility.systemCopyBuffer);
                if (!string.IsNullOrEmpty(clip))
                {
                    _inputBuffer = clip;
                    row.Spec.OnTextChanged?.Invoke(_inputBuffer);
                    UpdateSelectionVisuals();
                }
                return true;
            }

            string chars = Input.inputString;
            bool changed = false;
            if (!string.IsNullOrEmpty(chars))
            {
                for (int i = 0; i < chars.Length; i++)
                {
                    char c = chars[i];
                    if (c == '\b')
                    {
                        if (_inputBuffer.Length > 0)
                        {
                            _inputBuffer = _inputBuffer.Substring(0, _inputBuffer.Length - 1);
                            changed = true;
                        }
                    }
                    else if (c == '\r' || c == '\n')
                    {
                        NativeUiTheme.PlaySelectSound();
                        row.Spec.OnAccept?.Invoke();
                        return true;
                    }
                    else if (c >= '0' && c <= '9' && _inputBuffer.Length < 24)
                    {
                        _inputBuffer += c;
                        changed = true;
                    }
                }
            }

            if (changed)
            {
                row.Spec.OnTextChanged?.Invoke(_inputBuffer);
                UpdateSelectionVisuals();
            }

            // Allow arrow keys to move out of the input row or submit with Accept.
            if (Input.GetKeyDown(KeyCode.UpArrow))
            {
                MoveSelection(-1);
                return true;
            }
            if (Input.GetKeyDown(KeyCode.DownArrow))
            {
                MoveSelection(1);
                return true;
            }
            return false;
        }

        private void ActivateCurrent()
        {
            if (_selection < 0 || _selection >= _rows.Count)
            {
                return;
            }
            BuiltRow row = _rows[_selection];
            if (row.Spec.Disabled)
            {
                return;
            }
            if (row.Spec.IsTextInput)
            {
                _typingFocused = !_typingFocused;
                NativeUiTheme.PlaySelectSound();
                UpdateSelectionVisuals();
                return;
            }
            NativeUiTheme.PlaySelectSound();
            if (row.Spec.OnAccept != null)
            {
                row.Spec.OnAccept();
                RefreshAfterAction();
            }
            else if (row.Spec.OnAdjust != null)
            {
                row.Spec.OnAdjust(1);
                RefreshAfterAction();
            }
        }

        private void RefreshAfterAction()
        {
            if (!IsOpen)
            {
                return;
            }
            RebuildRows();
            RefreshDynamicText();
        }

        private void MoveSelection(int dir)
        {
            if (_rows.Count == 0)
            {
                return;
            }
            _selection = (_selection + dir + _rows.Count) % _rows.Count;
            EnsureSelectable(dir);
            _typingFocused = _rows[_selection].Spec.IsTextInput;
            NativeUiTheme.PlayMoveSound();
            UpdateSelectionVisuals();
        }

        private void EnsureSelectable(int dir)
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                if (!_rows[_selection].Spec.Disabled)
                {
                    return;
                }
                _selection = (_selection + (dir >= 0 ? 1 : -1) + _rows.Count) % _rows.Count;
            }
        }

        private void UpdateSelectionVisuals()
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                BuiltRow row = _rows[i];
                bool selected = i == _selection && !row.Spec.Disabled;
                if (row.PointerText != null)
                {
                    row.PointerText.color = selected ? NativeUiTheme.InkSelected : Color.clear;
                }
                if (row.LabelText != null)
                {
                    row.LabelText.color = row.Spec.Disabled
                        ? NativeUiTheme.InkMuted
                        : (selected ? NativeUiTheme.InkSelected : NativeUiTheme.InkDark);
                }
                if (row.ValueText != null)
                {
                    if (row.Spec.IsTextInput)
                    {
                        bool showCursor = selected && _typingFocused;
                        string display = string.IsNullOrEmpty(_inputBuffer)
                            ? (showCursor ? "|" : "<color=#735C47>TYPE OR PASTE CODE...</color>")
                            : _inputBuffer + (showCursor ? "|" : string.Empty);
                        row.ValueText.text = display;
                        if (row.InputBox != null)
                        {
                            row.InputBox.color = showCursor
                                ? new Color(1f, 0.99f, 0.94f, 1f)
                                : new Color(0.96f, 0.92f, 0.84f, 1f);
                        }
                    }
                    else
                    {
                        row.ValueText.color = selected ? NativeUiTheme.InkSelected : NativeUiTheme.InkMuted;
                    }
                }
            }
        }

        private void RefreshDynamicText()
        {
            if (_subtitleBuilder != null && _subtitleText != null)
            {
                _subtitleText.text = _subtitleBuilder() ?? string.Empty;
            }
            if (_footerBuilder != null && _footerText != null)
            {
                _footerText.text = _footerBuilder() ?? string.Empty;
            }
            if (_noticeText != null)
            {
                _noticeText.text = (!string.IsNullOrEmpty(_noticeMessage) && Time.unscaledTime < _noticeUntil)
                    ? _noticeMessage
                    : string.Empty;
            }
        }

        private static string SanitizeLobbyInput(string raw)
        {
            if (string.IsNullOrEmpty(raw))
            {
                return string.Empty;
            }
            char[] digits = new char[Mathf.Min(raw.Length, 24)];
            int n = 0;
            for (int i = 0; i < raw.Length && n < digits.Length; i++)
            {
                if (raw[i] >= '0' && raw[i] <= '9')
                {
                    digits[n++] = raw[i];
                }
            }
            return new string(digits, 0, n);
        }

        private static void StretchFull(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        private static void StretchWithPadding(RectTransform rt, float pad) => StretchWithPadding(rt, pad, pad);

        private static void StretchWithPadding(RectTransform rt, float padX, float padY)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(padX, padY);
            rt.offsetMax = new Vector2(-padX, -padY);
        }

        private void OnDestroy()
        {
            OpenModals.Remove(this);
        }
    }
}
