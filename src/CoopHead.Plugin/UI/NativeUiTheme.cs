using System;
using System.Collections.Generic;
using Rewired;
using UnityEngine;
using UnityEngine.UI;

namespace CoopHead.Plugin.UI
{
    public enum HudBadgeMode
    {
        Smart = 0,
        Always = 1,
        Hidden = 2
    }

    /// <summary>
    /// Shared vintage Cuphead-styled uGUI palette, captured runtime menu fonts, procedural 9-sliced
    /// card sprites, menu audio helpers, and controller/keyboard input helpers.
    /// </summary>
    internal static class NativeUiTheme
    {
        public static readonly Color ScrimColor = new Color(0.06f, 0.05f, 0.04f, 0.72f);
        public static readonly Color CardCream = new Color(0.95f, 0.89f, 0.76f, 0.98f);
        public static readonly Color CardBorder = new Color(0.24f, 0.17f, 0.12f, 1f);
        public static readonly Color CardInnerRule = new Color(0.76f, 0.65f, 0.49f, 0.85f);
        public static readonly Color PillDarkBg = new Color(0.09f, 0.07f, 0.06f, 0.88f);
        public static readonly Color PillDarkBorder = new Color(0.84f, 0.75f, 0.58f, 0.55f);

        public static readonly Color InkDark = new Color(0.18f, 0.13f, 0.10f, 1f);
        public static readonly Color InkMuted = new Color(0.45f, 0.36f, 0.28f, 1f);
        public static readonly Color InkSelected = new Color(0.73f, 0.16f, 0.13f, 1f);
        public static readonly Color InkLight = new Color(0.97f, 0.92f, 0.82f, 1f);
        public static readonly Color InkLightMuted = new Color(0.78f, 0.72f, 0.62f, 1f);

        public static readonly Color DotGreen = new Color(0.25f, 0.80f, 0.49f, 1f);
        public static readonly Color DotAmber = new Color(0.95f, 0.75f, 0.30f, 1f);
        public static readonly Color DotGray = new Color(0.68f, 0.64f, 0.59f, 1f);

        private static Font _capturedFont;
        private static Font _fallbackFont;
        private static Sprite _cardSprite;
        private static Sprite _borderSprite;
        private static Sprite _pillSprite;
        private static Sprite _dotSprite;
        private static Sprite _inputBoxSprite;
        private static readonly List<Text> TrackedFontTexts = new List<Text>();

        public static HudBadgeMode HudBadgeMode { get; set; } = HudBadgeMode.Smart;
        private static Action<HudBadgeMode> _saveHudBadgeMode;

        public static void BindConfig(HudBadgeMode initialMode, Action<HudBadgeMode> onSave)
        {
            HudBadgeMode = initialMode;
            _saveHudBadgeMode = onSave;
        }

        public static void SetHudBadgeMode(HudBadgeMode mode)
        {
            HudBadgeMode = mode;
            _saveHudBadgeMode?.Invoke(mode);
        }

        public static HudBadgeMode CycleHudBadgeMode(int delta)
        {
            int next = ((int)HudBadgeMode + delta) % 3;
            if (next < 0)
            {
                next += 3;
            }
            SetHudBadgeMode((HudBadgeMode)next);
            return HudBadgeMode;
        }

        public static string FormatHudBadgeMode(HudBadgeMode mode)
        {
            switch (mode)
            {
                case HudBadgeMode.Smart: return "SMART (MENUS & PING)";
                case HudBadgeMode.Always: return "ALWAYS ON";
                case HudBadgeMode.Hidden: return "HIDDEN";
                default: return "SMART";
            }
        }

        public static Font MenuFont
        {
            get
            {
                if (_capturedFont != null)
                {
                    return _capturedFont;
                }
                if (_fallbackFont == null)
                {
                    _fallbackFont = Resources.GetBuiltinResource<Font>("Arial.ttf");
                }
                return _fallbackFont;
            }
        }

        /// <summary>
        /// Captures Cuphead's real menu font from SlotSelectScreen or LevelPauseGUI and retroactively
        /// upgrades any tracked HUD labels created earlier on startup.
        /// </summary>
        public static void CaptureMenuFont(Font font)
        {
            if (font == null || font == _capturedFont)
            {
                return;
            }
            _capturedFont = font;
            for (int i = TrackedFontTexts.Count - 1; i >= 0; i--)
            {
                Text t = TrackedFontTexts[i];
                if (t == null)
                {
                    TrackedFontTexts.RemoveAt(i);
                    continue;
                }
                t.font = font;
            }
        }

        public static void PlayMoveSound() => TryPlayAudio("level_menu_move");

        public static void PlaySelectSound() => TryPlayAudio("level_menu_select");

        public static void PlaceMenuItemBelow(Text anchor, Text inserted, Text[] items)
        {
            Transform parent = anchor.transform.parent;
            if (parent != null && parent.GetComponent<LayoutGroup>() != null)
            {
                inserted.transform.SetSiblingIndex(anchor.transform.GetSiblingIndex() + 1);
                return;
            }

            RectTransform anchorRt = anchor.rectTransform;
            Vector2 step = new Vector2(0f, -Mathf.Max(anchorRt.rect.height, 36f));
            float closestBelow = float.MinValue;
            for (int i = 0; i < items.Length; i++)
            {
                Text item = items[i];
                if (item == null || item == anchor)
                {
                    continue;
                }
                float y = item.rectTransform.anchoredPosition.y;
                if (y < anchorRt.anchoredPosition.y - 1f && y > closestBelow)
                {
                    closestBelow = y;
                    step = item.rectTransform.anchoredPosition - anchorRt.anchoredPosition;
                }
            }

            inserted.rectTransform.anchoredPosition = anchorRt.anchoredPosition + step;
            for (int i = 0; i < items.Length; i++)
            {
                Text item = items[i];
                if (item != null && item != anchor && item.rectTransform.anchoredPosition.y < anchorRt.anchoredPosition.y - 1f)
                {
                    item.rectTransform.anchoredPosition += step;
                }
            }
        }

        private static void TryPlayAudio(string key)
        {
            try
            {
                AudioManager.Play(key);
            }
            catch
            {
                // AudioManager may not be initialized during very early boot frames.
            }
        }

        public static Canvas CreateOverlayCanvas(string name, int sortingOrder, bool raycast)
        {
            GameObject go = new GameObject(name);
            Canvas canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = sortingOrder;

            CanvasScaler scaler = go.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280f, 720f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            if (raycast)
            {
                go.AddComponent<GraphicRaycaster>();
            }
            return canvas;
        }

        public static RectTransform CreateRect(string name, Transform parent)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            return go.AddComponent<RectTransform>();
        }

        public static Image AddImage(RectTransform rt, Sprite sprite, Color color, Image.Type type = Image.Type.Simple)
        {
            Image img = rt.gameObject.AddComponent<Image>();
            img.sprite = sprite;
            img.color = color;
            img.type = type;
            return img;
        }

        public static Text AddText(
            Transform parent,
            string name,
            string content,
            int fontSize,
            Color color,
            TextAnchor alignment = TextAnchor.MiddleCenter,
            FontStyle style = FontStyle.Bold,
            bool trackFont = true,
            bool addShadow = false)
        {
            RectTransform rt = CreateRect(name, parent);
            Text text = rt.gameObject.AddComponent<Text>();
            text.font = MenuFont;
            text.text = content ?? string.Empty;
            text.fontSize = fontSize;
            text.color = color;
            text.alignment = alignment;
            text.fontStyle = style;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.supportRichText = true;
            if (addShadow)
            {
                Shadow sh = rt.gameObject.AddComponent<Shadow>();
                sh.effectColor = new Color(0.10f, 0.06f, 0.04f, 0.25f);
                sh.effectDistance = new Vector2(1.5f, -1.5f);
            }
            if (trackFont)
            {
                TrackedFontTexts.Add(text);
            }
            return text;
        }

        public static Sprite CardSprite => _cardSprite ?? (_cardSprite = CreateRoundedFrameSprite(32, 8, 3, Color.white, Color.white));
        public static Sprite BorderSprite => _borderSprite ?? (_borderSprite = CreateBorderOnlySprite(32, 8, 3));
        public static Sprite PillSprite => _pillSprite ?? (_pillSprite = CreateRoundedFrameSprite(24, 9, 1, Color.white, Color.white));
        public static Sprite InputBoxSprite => _inputBoxSprite ?? (_inputBoxSprite = CreateRoundedFrameSprite(24, 5, 2, new Color(1f, 0.97f, 0.90f, 1f), Color.white));
        public static Sprite DotSprite => _dotSprite ?? (_dotSprite = CreateCircleSprite(16));

        private static Sprite CreateRoundedFrameSprite(int size, int radius, int border, Color fill, Color outline)
        {
            Texture2D tex = new Texture2D(size, size, TextureFormat.ARGB32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear
            };
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dist = RoundedRectSignedDistance(x + 0.5f, y + 0.5f, size, size, radius);
                    float alpha = Mathf.Clamp01(0.5f - dist);
                    bool isBorder = dist > -border;
                    Color c = isBorder ? outline : fill;
                    c.a *= alpha;
                    tex.SetPixel(x, y, c);
                }
            }
            tex.Apply();
            Vector4 borderVec = new Vector4(radius + 2, radius + 2, radius + 2, radius + 2);
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0u, SpriteMeshType.FullRect, borderVec);
        }

        private static Sprite CreateBorderOnlySprite(int size, int radius, int thickness)
        {
            Texture2D tex = new Texture2D(size, size, TextureFormat.ARGB32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear
            };
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dist = RoundedRectSignedDistance(x + 0.5f, y + 0.5f, size, size, radius);
                    float outer = Mathf.Clamp01(0.5f - dist);
                    float inner = Mathf.Clamp01(dist + thickness + 0.5f);
                    float a = Mathf.Min(outer, inner);
                    tex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
                }
            }
            tex.Apply();
            Vector4 borderVec = new Vector4(radius + 2, radius + 2, radius + 2, radius + 2);
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0u, SpriteMeshType.FullRect, borderVec);
        }

        private static Sprite CreateCircleSprite(int size)
        {
            Texture2D tex = new Texture2D(size, size, TextureFormat.ARGB32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear
            };
            float half = size * 0.5f;
            float r = half - 1.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = x + 0.5f - half;
                    float dy = y + 0.5f - half;
                    float d = Mathf.Sqrt(dx * dx + dy * dy) - r;
                    tex.SetPixel(x, y, new Color(1f, 1f, 1f, Mathf.Clamp01(0.5f - d)));
                }
            }
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
        }

        private static float RoundedRectSignedDistance(float px, float py, float w, float h, float r)
        {
            float hx = w * 0.5f - r;
            float hy = h * 0.5f - r;
            float dx = Mathf.Abs(px - w * 0.5f) - hx;
            float dy = Mathf.Abs(py - h * 0.5f) - hy;
            float outDist = Mathf.Sqrt(Mathf.Max(dx, 0f) * Mathf.Max(dx, 0f) + Mathf.Max(dy, 0f) * Mathf.Max(dy, 0f));
            return outDist + Mathf.Min(Mathf.Max(dx, dy), 0f) - r;
        }
    }

    /// <summary>
    /// Reads Cuphead's mapped controller/keyboard UI buttons safely across title, pause, and boot screens
    /// using Time.unscaledDeltaTime (so hold-repeat still works while paused at timeScale = 0).
    /// </summary>
    internal sealed class NativeMenuInput
    {
        private const float RepeatDelay = 0.16f;
        private CupheadInput.AnyPlayerInput _cupheadInput;
        private float _repeatTimer = RepeatDelay;

        private bool EnsureCupheadInput()
        {
            if (!ReInput.isReady)
            {
                return false;
            }
            if (_cupheadInput == null)
            {
                _cupheadInput = new CupheadInput.AnyPlayerInput(false);
            }
            return true;
        }

        public void TickRepeat()
        {
            _repeatTimer += Time.unscaledDeltaTime;
        }

        public bool ConsumeUp()
        {
            bool down = (EnsureCupheadInput() && _cupheadInput.GetButtonDown(CupheadButton.MenuUp))
                || Input.GetKeyDown(KeyCode.UpArrow);
            bool held = _repeatTimer >= RepeatDelay && ((EnsureCupheadInput() && _cupheadInput.GetButton(CupheadButton.MenuUp)) || Input.GetKey(KeyCode.UpArrow));
            if (!down && !held)
            {
                return false;
            }
            _repeatTimer = 0f;
            return true;
        }

        public bool ConsumeDown()
        {
            bool down = (EnsureCupheadInput() && _cupheadInput.GetButtonDown(CupheadButton.MenuDown))
                || Input.GetKeyDown(KeyCode.DownArrow);
            bool held = _repeatTimer >= RepeatDelay && ((EnsureCupheadInput() && _cupheadInput.GetButton(CupheadButton.MenuDown)) || Input.GetKey(KeyCode.DownArrow));
            if (!down && !held)
            {
                return false;
            }
            _repeatTimer = 0f;
            return true;
        }

        public bool ConsumeLeft()
        {
            return (EnsureCupheadInput() && _cupheadInput.GetButtonDown(CupheadButton.MenuLeft))
                || Input.GetKeyDown(KeyCode.LeftArrow);
        }

        public bool ConsumeRight()
        {
            return (EnsureCupheadInput() && _cupheadInput.GetButtonDown(CupheadButton.MenuRight))
                || Input.GetKeyDown(KeyCode.RightArrow);
        }

        public bool ConsumeAccept(bool allowReturn = true)
        {
            return (EnsureCupheadInput() && _cupheadInput.GetButtonDown(CupheadButton.Accept))
                || (allowReturn && (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)));
        }

        public bool ConsumeCancel()
        {
            return (EnsureCupheadInput() && (_cupheadInput.GetButtonDown(CupheadButton.Cancel) || _cupheadInput.GetButtonDown(CupheadButton.Pause)))
                || Input.GetKeyDown(KeyCode.Escape);
        }
    }
}
