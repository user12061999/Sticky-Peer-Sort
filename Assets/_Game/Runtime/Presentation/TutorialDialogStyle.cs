using TMPro;
using UnityEngine;
using UnityEngine.UI;
namespace StickyPeerSort
{
    // Partner Tutorial Dialog v01: one navy 9-slice panel for the Full and Simple dialogs plus an ivory button.
    // The comp is 720 wide and the game Canvas is 1080 wide (width-matched), so every comp value is scaled by 1.5.
    // Each dialog is a face-sized wrapper; the padded Image child extends past it by the sprite's transparent margin (shadow).
    public static class TutorialDialogStyle
    {
        public const float Scale = 1080f / 720f;
        static readonly Color TitleColor = new Color32(0xFF, 0xE2, 0xA4, 0xFF);
        static readonly Color BodyColor = new Color32(0xFF, 0xFA, 0xF2, 0xFF);
        static readonly Color ButtonTextColor = new Color32(0x30, 0x45, 0x5C, 0xFF);
        // Transparent padding around the visible face in source pixels: left, bottom, right, top.
        static readonly Vector4 PanelPadding = new Vector4(16, 32, 16, 16), ButtonPadding = new Vector4(16, 18, 16, 14);
        // Full: 624 x 300 face for four body lines; it grows upward from a fixed bottom edge, one 34 px line at a time.
        const float FullWidth = 624, FullHeight = 300, FullLines = 4, FullAdvance = 34;
        // Baselines measured on the partner's reconstruction: title 50 px and first body line 102 px below the face top.
        const float TitleLeft = 30, TitleBaseline = 50, TitleSize = 34, BodyBaseline = 102.2f, BodySize = 28, BodyWidth = 564;
        // SKIP face 146 x 51 at (455, 230) from the Full face's top-left: 23 px from its right edge, 19 px from its bottom.
        const float ButtonWidth = 146, ButtonHeight = 51, ButtonRight = 23, ButtonBottom = 19, ButtonSize = 25;
        // Simple: 604 x 124 face for two lines, top edge fixed, 38 px line advance.
        const float SimpleWidth = 604, SimpleHeight = 124, SimpleAdvance = 38, SimpleSize = 31, SimpleInset = 16;

        // Own Canvas layer above stickers, which fly and peel on override Canvases of their own (partner 23/11: nothing may cover the dialog).
        public const int SortingAboveStickers = 30000;
        public static void DrawOnTop(GameObject go, bool interactive)
        {
            var canvas = go.GetComponent<Canvas>(); if (canvas == null) canvas = go.AddComponent<Canvas>();
            canvas.overrideSorting = true; canvas.sortingOrder = SortingAboveStickers;
            if (interactive && go.GetComponent<GraphicRaycaster>() == null) go.AddComponent<GraphicRaycaster>();
        }
        public static float FullFaceHalfHeight => FullHeight * Scale * .5f;
        public static bool Ready(GameplayUITheme theme) => theme != null && theme.Nunito && theme.tutorialDialogPanel != null && theme.tutorialDialogButton != null;
        // Face rect of a Full dialog whose bottom sits where a full-height card centred on y would put it.
        public static Rect FullRect(float centreY, float height) { float w = FullWidth * Scale; return new Rect(-w * .5f, centreY - FullFaceHalfHeight, w, height); }

        public static RectTransform Full(Transform parent, GameplayUITheme theme, string title, string body, string buttonLabel, out Button button)
        {
            int lines = Mathf.Clamp(body.Split('\n').Length, 1, (int)FullLines);
            var face = UIFactory.Rect("Tutorial dialog (Full)", parent, new Vector2(FullWidth, FullHeight - (FullLines - lines) * FullAdvance) * Scale, Vector2.zero);
            face.pivot = new Vector2(.5f, 0);
            DrawOnTop(face.gameObject, true);
            Panel(face, theme.tutorialDialogPanel);
            var heading = Label("Tutorial title TMP", face, title, theme, true, TitleSize, TitleColor, 0);
            TopLeft(heading, TitleLeft, TitleBaseline, BodyWidth);
            var text = Label("Tutorial explanation TMP", face, body, theme, false, BodySize, BodyColor, FullAdvance);
            TopLeft(text, TitleLeft, BodyBaseline, BodyWidth, lines);
            button = Button("Dismiss tutorial", face, buttonLabel, theme);
            var r = (RectTransform)button.transform;
            r.anchorMin = r.anchorMax = r.pivot = new Vector2(1, 0);
            r.anchoredPosition = new Vector2(-ButtonRight, ButtonBottom) * Scale;
            return face;
        }

        // Simple dialog: pivot on its top edge. Returns the text so the caller can swap messages; call Fit after each change.
        public static RectTransform Simple(Transform parent, GameplayUITheme theme, out TextMeshProUGUI text)
        {
            var face = UIFactory.Rect("Tutorial tip (Simple)", parent, new Vector2(SimpleWidth, SimpleHeight) * Scale, Vector2.zero);
            face.pivot = new Vector2(.5f, 1);
            DrawOnTop(face.gameObject, false);
            Panel(face, theme.tutorialDialogPanel);
            text = Label("Tip text", face, "", theme, true, SimpleSize, BodyColor, SimpleAdvance);
            text.alignment = TextAlignmentOptions.Top;
            return face;
        }
        // Grows the Simple face by one 38 px line per extra line (a one-line tip keeps the two-line face). The text block is centred
        // vertically on its ink: cap top of the first line to baseline of the last line, equal space above and below (partner 23/11).
        public static void Fit(RectTransform face, TextMeshProUGUI text)
        {
            float width = (SimpleWidth - 2 * SimpleInset) * Scale;
            text.rectTransform.sizeDelta = new Vector2(width, 0);
            text.ForceMeshUpdate();
            int lines = Mathf.Max(1, text.textInfo.lineCount);
            face.sizeDelta = new Vector2(SimpleWidth, SimpleHeight + Mathf.Max(0, lines - 2) * SimpleAdvance) * Scale;
            var f = text.font.faceInfo;
            float cap = f.capLine / f.pointSize * text.fontSize, advance = SimpleAdvance * Scale;
            float baseline = (face.sizeDelta.y + cap - (lines - 1) * advance) * .5f;
            var r = text.rectTransform;
            r.anchorMin = r.anchorMax = r.pivot = new Vector2(.5f, 1);
            r.anchoredPosition = new Vector2(0, -(baseline - Ascender(text)));
            r.sizeDelta = new Vector2(width, face.sizeDelta.y);
        }

        static Button Button(string name, Transform parent, string label, GameplayUITheme theme)
        {
            var face = UIFactory.Rect(name, parent, new Vector2(ButtonWidth, ButtonHeight) * Scale, Vector2.zero);
            var image = Padded("Button image", face, theme.tutorialDialogButton, ButtonPadding);
            image.type = Image.Type.Simple; image.preserveAspect = true; image.raycastTarget = true;
            var button = face.gameObject.AddComponent<Button>(); button.targetGraphic = image;
            var text = Label("Label", face, label, theme, true, ButtonSize, ButtonTextColor, 0);
            text.alignment = TextAlignmentOptions.Center; text.textWrappingMode = TextWrappingModes.NoWrap;
            var r = text.rectTransform; r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one; r.offsetMin = r.offsetMax = Vector2.zero;
            return button;
        }
        static Image Panel(RectTransform face, Sprite sprite)
        {
            var image = Padded("Tutorial dialog panel", face, sprite, PanelPadding);
            // Sprite PPU 100 on a Reference PPU 100 Canvas: multiplier 2/3 scales the fixed Border regions by the same 1.5.
            image.type = Image.Type.Sliced; image.fillCenter = true; image.pixelsPerUnitMultiplier = 1f / Scale;
            return image;
        }
        static Image Padded(string name, RectTransform face, Sprite sprite, Vector4 padding)
        {
            var r = UIFactory.Rect(name, face, Vector2.zero, Vector2.zero);
            r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one;
            r.offsetMin = new Vector2(-padding.x, -padding.y) * Scale; r.offsetMax = new Vector2(padding.z, padding.w) * Scale;
            r.SetAsFirstSibling();
            var image = r.gameObject.AddComponent<Image>();
            image.sprite = sprite; image.color = Color.white; image.raycastTarget = false;
            return image;
        }
        // Static Nunito face, Regular weight, Auto Size off, plain face material, explicit line breaks kept.
        static TextMeshProUGUI Label(string name, Transform parent, string value, GameplayUITheme theme, bool black, float compSize, Color color, float compAdvance)
        {
            var t = UIFactory.Text(name, parent, value, compSize * Scale, Vector2.zero, Vector2.zero, color);
            theme.Face(t, black);
            t.fontSize = compSize * Scale; t.color = color; t.enableVertexGradient = false; t.enableAutoSizing = false;
            t.textWrappingMode = TextWrappingModes.Normal; t.overflowMode = TextOverflowModes.Overflow;
            t.characterSpacing = 0; t.wordSpacing = 0; t.paragraphSpacing = 0; t.margin = Vector4.zero;
            // TMP Line Spacing is in 1/100 em on top of the font's own line height; solve it for the comp's line advance.
            var face = t.font.faceInfo;
            t.lineSpacing = compAdvance > 0 ? (compAdvance / compSize - face.lineHeight / face.pointSize) * 100f : 0;
            return t;
        }
        // Top-left text whose first baseline lands compBaseline below the face top.
        static void TopLeft(TextMeshProUGUI t, float compLeft, float compBaseline, float compWidth, int lines = 1)
        {
            t.alignment = TextAlignmentOptions.TopLeft;
            var r = t.rectTransform; r.anchorMin = r.anchorMax = r.pivot = new Vector2(0, 1);
            r.anchoredPosition = new Vector2(compLeft * Scale, -(compBaseline * Scale - Ascender(t)));
            r.sizeDelta = new Vector2(compWidth * Scale, t.fontSize * 1.4f * lines);
        }
        static float Ascender(TMP_Text t) { var f = t.font.faceInfo; return f.ascentLine / f.pointSize * t.fontSize; }
    }
}
