using System.Collections;
using UnityEngine;
using UnityEngine.UI;

namespace StickyPeerSort
{
    // Ad version of the "COLLECTION COMPLETE!" popup. Sits on the root of Assets/_Game/Ads/Prefabs/AdLevelClear.prefab,
    // which is baked from the game's own popup (Tools > Sticker Category Game > Ads > Create Level Clear Prefab) and edited there.
    // AdCaptureRig shows it instead of the game popup when a level is cleared, and hides it when the end card comes in (Q).
    // The animation drives the CanvasGroup alpha and the Panel's scale: lay the panel out with position and size, not scale.
    public sealed class AdLevelClear : MonoBehaviour
    {
        public const string PrefabPath = "Assets/_Game/Ads/Prefabs/AdLevelClear.prefab";

        [Header("Animated parts")]
        [Tooltip("Fades the whole screen in.")]
        public CanvasGroup group;
        [Tooltip("Pops in after the fade (the popup frame).")]
        public RectTransform panel;

        [Header("Timing (seconds)")]
        public float fadeIn = .2f;
        public float popDelay = .05f, popDuration = .35f;

        [Header("Sound (optional; the game already plays its win sound)")]
        public AudioClip showSound;
        [Range(0, 1)] public float showVolume = 1;

        public bool IsShowing => gameObject.activeSelf;

        AudioSource audioSource;

        public static AdLevelClear Spawn(GameplayUI ui, AdLevelClear prefab)
        {
#if UNITY_EDITOR
            if (prefab == null) prefab = UnityEditor.AssetDatabase.LoadAssetAtPath<AdLevelClear>(PrefabPath);
#endif
            var parentCanvas = ui != null ? ui.GetComponentInParent<Canvas>() : null;
            if (prefab == null || parentCanvas == null) return null;
            var card = Instantiate(prefab, parentCanvas.rootCanvas.transform, false);
            card.name = "Ad level clear";
            var root = (RectTransform)card.transform;
            root.SetAsLastSibling();
            root.anchorMin = Vector2.zero; root.anchorMax = Vector2.one; root.offsetMin = root.offsetMax = Vector2.zero;
            root.localScale = Vector3.one; root.anchoredPosition = Vector2.zero;
            // above the game (under the end card 900 and the finger 1000); swallows clicks so the board cannot be played
            if (!card.TryGetComponent<Canvas>(out var canvas)) canvas = card.gameObject.AddComponent<Canvas>();
            canvas.overrideSorting = true; canvas.sortingOrder = 800;
            if (!card.TryGetComponent<GraphicRaycaster>(out _)) card.gameObject.AddComponent<GraphicRaycaster>();
            if (card.group == null && !card.TryGetComponent(out card.group)) card.group = card.gameObject.AddComponent<CanvasGroup>();
            card.gameObject.SetActive(false);
            return card;
        }

        public void Show()
        {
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
            if (showSound != null)
            {
                if (audioSource == null && !TryGetComponent(out audioSource)) audioSource = gameObject.AddComponent<AudioSource>();
                audioSource.playOnAwake = false; audioSource.spatialBlend = 0; audioSource.PlayOneShot(showSound, showVolume);
            }
            float t = 0, end = Mathf.Max(fadeIn, popDelay + popDuration);
            while (true)
            {
                t += Time.unscaledDeltaTime;
                if (group != null) group.alpha = Mathf.Clamp01(t / Mathf.Max(.01f, fadeIn));
                if (panel != null) panel.localScale = Vector3.one * Pop(t - popDelay, popDuration);
                if (t >= end) yield break;
                yield return null;
            }
        }

        // 0 -> overshoot -> 1 over `duration`
        static float Pop(float t, float duration)
        {
            if (t <= 0) return 0;
            float x = Mathf.Clamp01(t / Mathf.Max(.01f, duration)) - 1;
            const float s = 1.8f;
            return 1 + x * x * ((s + 1) * x + s);
        }
    }
}
