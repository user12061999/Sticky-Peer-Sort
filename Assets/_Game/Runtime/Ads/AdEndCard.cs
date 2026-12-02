using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace StickyPeerSort
{
    // Shared ad end card (brief: ~3 s, app icon + title logo + animated PLAY NOW button), shown by AdCaptureRig on Q.
    // This component sits on the root of the end card prefab (Assets/_Game/Ads/Prefabs/AdEndCard.prefab): edit the look there.
    // The prefab is baked once with Tools > Sticker Category Game > Ads > Create End Card Prefab; without it the card is built in code.
    // The animation drives the scale of Icon / Logo / Button (pops from 0) and the icon's rotation, so lay them out with
    // position and size, not scale. Everything else in the prefab (sprites, colours, fonts, extra decorations) is free to edit.
    public sealed class AdEndCard : MonoBehaviour
    {
        public const string PrefabPath = "Assets/_Game/Ads/Prefabs/AdEndCard.prefab";

        [Header("Animated parts")]
        [Tooltip("Fades the whole card in.")]
        public CanvasGroup group;
        [Tooltip("Pops in first and sways gently.")]
        public RectTransform icon;
        [Tooltip("Pops in second.")]
        public RectTransform logo;
        [Tooltip("Pops in last, then breathes.")]
        public RectTransform button;
        [Tooltip("Optional light bar that sweeps across the button (child of the button, which has a Mask).")]
        public RectTransform shine;

        [Header("Timing (seconds)")]
        public float fadeIn = .25f;
        public float iconDelay = .10f, logoDelay = .28f, buttonDelay = .50f, popDuration = .40f;

        [Header("Sound")]
        [Tooltip("Plays when the card appears. Empty = silent (the game already plays its win sound on level clear).")]
        public AudioClip showSound;
        [Range(0, 1)] public float showVolume = 1;
        [Tooltip("Plays when the button pops in. Empty = the game's button sound.")]
        public AudioClip buttonSound;
        [Range(0, 1)] public float buttonVolume = .8f;

        [Header("Art (only used to build the card in code / bake the prefab)")]
        public Texture2D appIcon;
        [Tooltip("Optional title logo image. Empty = the title is drawn as text.")]
        public Texture2D titleLogo;
        public string title = "Sticky\nPeer Sort";
        public string buttonText = "PLAY NOW";
        public Color backdrop = new Color(.09f, .07f, .16f, .78f);
        public Color buttonColor = new Color32(0x3F, 0xC4, 0x5B, 255);
        public Color titleColor = new Color32(0xFF, 0xC9, 0x3C, 255);
        public Color titleOutline = new Color32(0x5A, 0x2A, 0x0E, 255);

        public bool IsShowing => gameObject.activeSelf;

        AudioSource audioSource;

        // Puts a card over the game UI: an instance of `prefab` (in the Editor, the default prefab when none is given),
        // otherwise a card built in code. Returns it hidden.
        public static AdEndCard Spawn(GameplayUI ui, AdEndCard prefab)
        {
            var parentCanvas = ui != null ? ui.GetComponentInParent<Canvas>() : null;
            if (parentCanvas == null) { Debug.LogError("[AdEndCard] No UI canvas found."); return null; }
            var parent = parentCanvas.rootCanvas.transform;
#if UNITY_EDITOR
            if (prefab == null) prefab = UnityEditor.AssetDatabase.LoadAssetAtPath<AdEndCard>(PrefabPath);
#endif
            AdEndCard card;
            if (prefab != null) card = Instantiate(prefab, parent, false);
            else
            {
                var go = new GameObject("Ad end card", typeof(RectTransform));
                go.transform.SetParent(parent, false);
                card = go.AddComponent<AdEndCard>();
                card.BuildContents(ui.theme);
            }
            card.name = "Ad end card";
            var root = (RectTransform)card.transform;
            root.SetAsLastSibling(); Stretch(root); root.localScale = Vector3.one;
            // own sorting above the game UI (under the finger, 1000); the raycaster swallows clicks so the board cannot be played
            if (!card.TryGetComponent<Canvas>(out var canvas)) canvas = card.gameObject.AddComponent<Canvas>();
            canvas.overrideSorting = true; canvas.sortingOrder = 900;
            if (!card.TryGetComponent<GraphicRaycaster>(out _)) card.gameObject.AddComponent<GraphicRaycaster>();
            if (card.group == null && !card.TryGetComponent(out card.group)) card.group = card.gameObject.AddComponent<CanvasGroup>();
            card.gameObject.SetActive(false);
            return card;
        }

        public void Toggle(GameAudioConfig fallback = null) { if (IsShowing) Hide(); else Show(fallback); }

        public void Show(GameAudioConfig fallback = null)
        {
            if (fallback != null)
            {
                if (buttonSound == null) buttonSound = fallback.button;
            }
            gameObject.SetActive(true);
            StopAllCoroutines();
            StartCoroutine(Play());
        }

        public void Hide()
        {
            StopAllCoroutines();
            gameObject.SetActive(false);
        }

        IEnumerator Play()
        {
            Sound(showSound, showVolume);
            if (icon != null) icon.localScale = Vector3.zero;
            if (logo != null) logo.localScale = Vector3.zero;
            if (button != null) button.localScale = Vector3.zero;
            float sweepHalf = button != null ? button.rect.width * .5f + 120 : 420;
            float t = 0, pulseStart = buttonDelay + popDuration + .05f;
            bool buttonPopped = false;
            while (true)
            {
                t += Time.unscaledDeltaTime;
                if (group != null) group.alpha = Mathf.Clamp01(t / Mathf.Max(.01f, fadeIn));
                if (icon != null)
                {
                    icon.localScale = Vector3.one * Pop(t - iconDelay, popDuration);
                    icon.localRotation = Quaternion.Euler(0, 0, Mathf.Sin(t * 2.2f) * 3f);
                }
                if (logo != null) logo.localScale = Vector3.one * Pop(t - logoDelay, popDuration);
                if (!buttonPopped && t >= buttonDelay) { buttonPopped = true; Sound(buttonSound, buttonVolume); }
                // after the pop the button keeps breathing to draw the tap
                float pulse = t > pulseStart ? 1 + Mathf.Sin((t - pulseStart) * Mathf.PI * 2 / .9f) * .06f : 1;
                if (button != null) button.localScale = Vector3.one * Pop(t - buttonDelay, popDuration) * pulse;
                // a light sweep crosses the button every 1.4 s
                if (shine != null)
                {
                    float sweep = Mathf.Repeat(t - 1.0f, 1.4f) / .55f;
                    shine.anchoredPosition = new Vector2(Mathf.Lerp(-sweepHalf, sweepHalf, sweep), shine.anchoredPosition.y);
                    shine.gameObject.SetActive(t > 1.0f && sweep <= 1);
                }
                yield return null;
            }
        }

        // 0 -> overshoot -> 1 over `duration`
        static float Pop(float t, float duration)
        {
            if (t <= 0) return 0;
            float x = Mathf.Clamp01(t / Mathf.Max(.01f, duration)) - 1;
            const float s = 2.2f;
            return 1 + x * x * ((s + 1) * x + s);
        }

        void Sound(AudioClip clip, float volume)
        {
            if (clip == null) return;
            if (audioSource == null && !TryGetComponent(out audioSource)) audioSource = gameObject.AddComponent<AudioSource>();
            audioSource.playOnAwake = false; audioSource.spatialBlend = 0; audioSource.priority = 0; audioSource.ignoreListenerPause = true;
            audioSource.PlayOneShot(clip, volume);
        }

        // Builds the card's children under this object from the Art fields (code fallback, and the source of the baked prefab).
        // TMP texts get their own material instances (outline / underlay); the bake tool saves them as assets.
        public void BuildContents(GameplayUITheme theme)
        {
            var root = (RectTransform)transform;
#if UNITY_EDITOR
            if (appIcon == null) appIcon = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/_Game/Art/AppIcon/AppIcon_Square.png");
#endif
            if (group == null && !TryGetComponent(out group)) group = gameObject.AddComponent<CanvasGroup>();

            var dim = new GameObject("Backdrop", typeof(RectTransform)).AddComponent<Image>();
            dim.transform.SetParent(root, false); Stretch(dim.rectTransform); dim.color = backdrop;

            // app icon on a rounded white tile
            var tile = new GameObject("App icon", typeof(RectTransform)).AddComponent<Image>();
            tile.transform.SetParent(root, false); icon = tile.rectTransform;
            icon.sizeDelta = Vector2.one * 330; icon.anchoredPosition = new Vector2(0, 330);
            tile.sprite = theme != null ? (theme.roundedPanel != null ? theme.roundedPanel : theme.sheetBase) : null;
            tile.type = tile.sprite != null ? Image.Type.Sliced : Image.Type.Simple; tile.color = Color.white; tile.raycastTarget = false;
            tile.gameObject.AddComponent<Mask>().showMaskGraphic = true;
            var shadow = tile.gameObject.AddComponent<Shadow>(); shadow.effectColor = new Color(0, 0, 0, .35f); shadow.effectDistance = new Vector2(0, -10);
            if (appIcon != null)
            {
                var art = new GameObject("Icon art", typeof(RectTransform)).AddComponent<RawImage>();
                art.transform.SetParent(icon, false); Stretch(art.rectTransform); art.texture = appIcon; art.raycastTarget = false;
            }

            // title: logo image if given, otherwise chunky outlined text
            if (titleLogo != null)
            {
                var art = new GameObject("Title logo", typeof(RectTransform)).AddComponent<RawImage>();
                art.transform.SetParent(root, false); logo = art.rectTransform; art.texture = titleLogo; art.raycastTarget = false;
                float h = 300, w = h * titleLogo.width / Mathf.Max(1f, titleLogo.height);
                if (w > 960) { h *= 960 / w; w = 960; }
                logo.sizeDelta = new Vector2(w, h);
            }
            else
            {
                var text = new GameObject("Title", typeof(RectTransform)).AddComponent<TextMeshProUGUI>();
                text.transform.SetParent(root, false); logo = text.rectTransform; logo.sizeDelta = new Vector2(1000, 320);
                if (theme != null && (theme.fontBlack != null || theme.font != null)) text.font = theme.fontBlack != null ? theme.fontBlack : theme.font;
                text.text = title; text.fontSize = 132; text.lineSpacing = -22; text.alignment = TextAlignmentOptions.Center;
                text.textWrappingMode = TextWrappingModes.NoWrap; text.color = titleColor; text.raycastTarget = false;
                var material = new Material(text.fontSharedMaterial) { name = "AdEndCard Title" };   // own material: the outline must not leak into the game's text
                material.EnableKeyword("OUTLINE_ON");
                material.SetFloat("_OutlineWidth", .28f); material.SetColor("_OutlineColor", titleOutline);
                material.EnableKeyword("UNDERLAY_ON");
                material.SetColor("_UnderlayColor", new Color(0, 0, 0, .45f));
                material.SetFloat("_UnderlayOffsetY", -1.1f); material.SetFloat("_UnderlaySoftness", .2f);
                text.fontSharedMaterial = material;
            }
            logo.anchoredPosition = new Vector2(0, -15);

            // PLAY NOW button
            var plate = new GameObject("Play now", typeof(RectTransform)).AddComponent<Image>();
            plate.transform.SetParent(root, false); button = plate.rectTransform;
            button.sizeDelta = new Vector2(620, 180); button.anchoredPosition = new Vector2(0, -330);
            plate.sprite = theme != null ? (theme.pillBase != null ? theme.pillBase : theme.primaryButton) : null;
            plate.type = plate.sprite != null ? Image.Type.Sliced : Image.Type.Simple; plate.color = buttonColor; plate.raycastTarget = false;
            var drop = plate.gameObject.AddComponent<Shadow>(); drop.effectColor = new Color(.05f, .3f, .1f, .9f); drop.effectDistance = new Vector2(0, -12);
            plate.gameObject.AddComponent<Mask>().showMaskGraphic = true;   // clips the shine to the button shape
            shine = new GameObject("Shine", typeof(RectTransform)).GetComponent<RectTransform>();
            shine.SetParent(button, false); shine.sizeDelta = new Vector2(90, 320); shine.localRotation = Quaternion.Euler(0, 0, -20);
            var glow = shine.gameObject.AddComponent<Image>(); glow.color = new Color(1, 1, 1, .35f); glow.raycastTarget = false;
            var label = new GameObject("Label", typeof(RectTransform)).AddComponent<TextMeshProUGUI>();
            label.transform.SetParent(button, false); Stretch(label.rectTransform);
            if (theme != null && (theme.fontBlack != null || theme.font != null)) label.font = theme.fontBlack != null ? theme.fontBlack : theme.font;
            label.text = buttonText; label.fontSize = 84; label.alignment = TextAlignmentOptions.Center; label.color = Color.white; label.raycastTarget = false;
            var labelMaterial = new Material(label.fontSharedMaterial) { name = "AdEndCard Button" };
            labelMaterial.EnableKeyword("OUTLINE_ON");
            labelMaterial.SetFloat("_OutlineWidth", .22f); labelMaterial.SetColor("_OutlineColor", new Color32(0x1E, 0x6B, 0x2E, 255));
            label.fontSharedMaterial = labelMaterial;
        }

        static void Stretch(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero; rect.anchorMax = Vector2.one; rect.offsetMin = rect.offsetMax = Vector2.zero;
        }
    }
}
