using UnityEngine;
using UnityEngine.UI;

namespace StickyPeerSort
{
    // Ad footage rig (Facebook CPI creatives, 4:5 = 1440 x 1800). Drop it into a copy of the Game scene:
    // - puts GameController in capture mode (fixed level, separate save, no tutorial / tips / booster popups),
    // - hides the standard GUI (level / coin capsules, settings, boosters) and re-frames books + board to fill the 4:5 frame,
    // - draws a finger cursor at the mouse with a press ripple, so the input and its result read clearly on video.
    // Keys: R = replay the level from the start, F = toggle the finger, Q = show / hide the end card (AdEndCard) by hand.
    // Order 100: Awake still runs before GameController.Start; LateUpdate runs after PortraitSafeArea re-fits the layout.
    [DefaultExecutionOrder(100)]
    public sealed class AdCaptureRig : MonoBehaviour
    {
        [Header("Level")]
        [Tooltip("Displayed level number to record (1 = first level). Change before entering Play, or press R in Play to reload.")]
        [Min(1)] public int level = 3;

        [Header("GUI")]
        public bool hideHud = true;
        public bool hideBoosters = true;
        [Tooltip("The holding slots are part of the gameplay layout; hide them only for shots that never use them.")]
        public bool hideHoldingSlots;

        [Header("Framing (4:5)")]
        [Tooltip("Share of the frame height the books + board take.")]
        [Range(.6f, 1f)] public float fill = .95f;
        [Tooltip("Extra zoom on top of the automatic fit.")]
        [Range(.8f, 1.4f)] public float zoom = 1f;
        [Tooltip("Moves the framed content up (+) or down (-), in canvas units.")]
        public float verticalOffset;

        [Header("Finger cursor")]
        public bool showFinger = true;
        [Tooltip("Falls back to the tutorial hand of the UI theme.")]
        public Sprite finger;
        [Tooltip("Height of the hand in canvas units (the canvas is 1080 wide).")]
        public float fingerSize = 230;
        [Tooltip("Fingertip position inside the hand sprite (0..1). Matches the tutorial hand.")]
        public Vector2 fingertip = new Vector2(.22f, .82f);
        public Color rippleColor = new Color(1, 1, 1, .85f);

        [Header("Book complete burst (ad only)")]
        [Tooltip("Size of the burst when a sticker book is completed, x the game's size. 1 = as in the game.")]
        [Range(1, 4)] public float bookBurstSize = 2.2f;
        [Tooltip("Playback speed of that burst. Above 1 = a quicker pop.")]
        [Range(.5f, 3)] public float bookBurstSpeed = 1.4f;

        GameController controller;
        GameplayUI ui;
        RectTransform layout, canvasRect, hand, ripple;
        Canvas canvas;
        Image rippleImage;
        Vector2 layoutBase;
        float press, rippleTime = 1, handAspect = 1;
        GameObject[] hidden = new GameObject[0];
        AdEndCard endCard;

        [Header("End card")]
        [Tooltip("End card prefab shown on Q. Empty = " + AdEndCard.PrefabPath + " in the Editor, or a code-built card.")]
        public AdEndCard endCardPrefab;

        [Tooltip("Seconds between the level being cleared (last sticker landed) and the end card. The COLLECTION COMPLETE popup is skipped.")]
        [Min(0)] public float endCardDelaySeconds = 1;
        float endCardAt = -1;   // game time the end card is due, -1 = not scheduled

        // For ad-only gameplay on the same object (AdBookFill): R was pressed / end the take with the shared end card.
        public event System.Action Replayed;
        public bool EndCardShowing => endCard != null && endCard.IsShowing;
        // Auto play (AdDragDrop): while scripted, the finger follows this screen point and press instead of the mouse.
        [System.NonSerialized] public bool pointerScripted, scriptedDown;
        [System.NonSerialized] public Vector2 scriptedPointer;
        bool fingerWasDown;
        public void RequestEndCard() { if (!EndCardShowing && endCardAt < 0) endCardAt = Time.time + endCardDelaySeconds; }

        void Awake()
        {
            controller = FindAnyObjectByType<GameController>();
            if (controller == null) { Debug.LogError("[AdCapture] No GameController in the scene."); enabled = false; return; }
            controller.CaptureMode = true; controller.CaptureLevel = level;
            // Never call AudioSettings.Reset here: Unity Recorder starts its AudioRenderer as Play begins, and a reset
            // breaks it ("AudioRender.Render() called while system was not recording" every frame, stutter, no audio track).
        }

        // Prints what the audio system is doing (also on the A key) so a silent take can be diagnosed from the Console.
        void LogAudio(string when)
        {
            var c = AudioSettings.GetConfiguration();
            int playing = 0, total = 0;
            foreach (var s in FindObjectsByType<AudioSource>(FindObjectsSortMode.None)) { total++; if (s.isPlaying) playing++; }
            var listeners = FindObjectsByType<AudioListener>(FindObjectsSortMode.None);
            bool editorMute = false;
#if UNITY_EDITOR
            editorMute = UnityEditor.EditorUtility.audioMasterMute;
#endif
            Debug.Log($"[AdCapture] Audio ({when}): outputRate={AudioSettings.outputSampleRate} configRate={c.sampleRate} speaker={c.speakerMode} " +
                      $"driver={AudioSettings.driverCapabilities} dsp={c.dspBufferSize} listeners={listeners.Length}" +
                      $"(enabled={(listeners.Length > 0 && listeners[0].enabled)}) listenerVolume={AudioListener.volume} paused={AudioListener.pause} " +
                      $"editorMute={editorMute} sources playing={playing}/{total} gameMuted={controller.SoundMuted}");
        }

        void Start()
        {
            ui = controller.ui;
            layout = ui.safeArea != null && ui.safeArea.childCount > 0 ? ui.safeArea.GetChild(0) as RectTransform : null;
            if (layout != null) layoutBase = layout.anchoredPosition;
            canvas = ui.GetComponentInParent<Canvas>(); if (canvas != null) canvas = canvas.rootCanvas;
            canvasRect = canvas != null ? (RectTransform)canvas.transform : null;
            CollectHidden();
            BuildFinger();
#if UNITY_EDITOR
            if (UnityEditor.EditorUtility.audioMasterMute)
            {
                UnityEditor.EditorUtility.audioMasterMute = false;
                Debug.LogWarning("[AdCapture] Game view 'Mute Audio' was on; turned it off so the take has sound.");
            }
#endif
            Invoke(nameof(LogAudioAfterStart), .5f);
        }
        void LogAudioAfterStart() { LogAudio("after start"); }

        void CollectHidden()
        {
            var list = new System.Collections.Generic.List<GameObject>();
            // never the modal: the level-clear popup lives there (and the sound switch sits inside it, shown only on PAUSED)
            var modal = ui.modal;
            void Add(Component c) { var top = TopChild(c); if (top != null && top != modal && !list.Contains(top)) list.Add(top); }
            if (hideHud) { Add(ui.levelLabel); Add(ui.coins); Add(ui.settings); Add(ui.restart); }
            if (hideBoosters)
            {
                Add(ui.undo); Add(ui.hint); Add(ui.extra); Add(ui.shuffle);
                var dock = layout != null ? layout.Find("Booster dock") : null; if (dock != null) list.Add(dock.gameObject);
            }
            if (hideHoldingSlots) Add(ui.buffer);
            hidden = list.ToArray();
        }

        // The direct child of the portrait layout that holds this element (e.g. the level label -> "Level capsule rim").
        GameObject TopChild(Component c)
        {
            if (c == null || layout == null) return null;
            var t = c.transform;
            while (t.parent != null && t.parent != layout) t = t.parent;
            return t.parent == layout ? t.gameObject : null;
        }

        void Update()
        {
            if (Input.GetKeyDown(KeyCode.R))
            {
                if (endCard != null) endCard.Hide();
                endCardAt = -1;
                controller.CaptureLevel = level; controller.ReloadCaptureLevel();
                Replayed?.Invoke();
            }
            if (Input.GetKeyDown(KeyCode.Q))
            {
                endCardAt = -1;
                if (endCard == null) endCard = AdEndCard.Spawn(ui, endCardPrefab);
                if (endCard != null) endCard.Toggle(controller.audioConfig);
            }
            // game time, not wall time: the delay stays right in the video when Recorder slows the Editor down
            if (endCardAt >= 0 && Time.time >= endCardAt)
            {
                endCardAt = -1;
                if (endCard == null) endCard = AdEndCard.Spawn(ui, endCardPrefab);
                if (endCard != null && !endCard.IsShowing) endCard.Show(controller.audioConfig);
            }
            if (Input.GetKeyDown(KeyCode.F)) showFinger = !showFinger;
            if (Input.GetKeyDown(KeyCode.A)) LogAudio("A key");
            if (vfx == null) vfx = controller.GetComponent<ImportedVfxPlayer>();   // added by GameCelebration in Start
            if (vfx != null) { vfx.collectionSizeMultiplier = bookBurstSize; vfx.collectionSpeedMultiplier = bookBurstSpeed; }   // live-tweakable
        }
        ImportedVfxPlayer vfx;

        void LateUpdate()
        {
            foreach (var go in hidden) if (go != null && go.activeSelf) go.SetActive(false);
            if (ui != null && ui.instruction != null) ui.instruction.enabled = false;   // toasts / hints are standard GUI too
            SkipLevelClearPopup();
            Frame();
            if (hand != null) UpdateFinger();   // late, so a scripted pointer set this frame is drawn this frame
        }

        // The game's "COLLECTION COMPLETE!" popup opens once the last sticker has landed. It is closed before it is drawn,
        // and the end card is scheduled instead. No popup stays on screen under the end card either.
        void SkipLevelClearPopup()
        {
            if (ui == null || ui.modal == null || !ui.modal.activeSelf) return;
            bool endCardUp = endCard != null && endCard.IsShowing;
            bool win = controller.Session != null && controller.Session.State == GameplayState.Win;
            if (!win && !endCardUp) return;
            ui.modal.SetActive(false);
            if (win && !endCardUp && endCardAt < 0) endCardAt = Time.time + endCardDelaySeconds;
        }

        // Scales the whole portrait layout so the books (top) down to the board (bottom, where the boosters began) fill the 4:5 frame.
        // Everything moves as one block, so flights, peel and hit testing stay consistent.
        void Frame()
        {
            if (layout == null || ui.categories == null) return;
            var area = ((RectTransform)layout.parent).rect.size;
            if (area.x <= 0 || area.y <= 0) return;
            float top = Edge(ui.categories, true) + 24;   // container rect only: cards sliding in/out must not shake the frame
            float bottom = ui.undo != null ? Edge((RectTransform)ui.undo.transform, true) : -layout.rect.height * .5f + 280;
            float height = Mathf.Max(100, top - bottom), centre = (top + bottom) * .5f;
            float s = Mathf.Min(area.y * fill / height, area.x / 1090f) * zoom;
            layout.localScale = new Vector3(s, s, 1);
            layout.anchoredPosition = layoutBase + new Vector2(0, -centre * s + verticalOffset);
        }

        // Top (or bottom) edge of a rect in layout space, ignoring its children.
        float Edge(RectTransform rect, bool topEdge)
        {
            var corners = new Vector3[4]; rect.GetWorldCorners(corners);
            float a = layout.InverseTransformPoint(corners[0]).y, b = layout.InverseTransformPoint(corners[1]).y;
            return topEdge ? Mathf.Max(a, b) : Mathf.Min(a, b);
        }

        void BuildFinger()
        {
            if (canvasRect == null) return;
            var sprite = finger != null ? finger : ui.theme != null ? ui.theme.tutorialHand : null;
            if (sprite == null) { Debug.LogWarning("[AdCapture] No finger sprite (theme.tutorialHand is empty); assign one on the rig."); return; }
            var root = new GameObject("Ad finger cursor", typeof(RectTransform)).GetComponent<RectTransform>();
            root.SetParent(canvasRect, false); root.SetAsLastSibling();
            root.anchorMin = Vector2.zero; root.anchorMax = Vector2.one; root.offsetMin = root.offsetMax = Vector2.zero;
            var layer = root.gameObject.AddComponent<Canvas>(); layer.overrideSorting = true; layer.sortingOrder = 1000;   // above modals and flights

            ripple = new GameObject("Ripple", typeof(RectTransform)).GetComponent<RectTransform>(); ripple.SetParent(root, false);
            rippleImage = ripple.gameObject.AddComponent<Image>(); rippleImage.sprite = RingSprite(); rippleImage.raycastTarget = false;
            rippleImage.color = Color.clear;

            hand = new GameObject("Finger", typeof(RectTransform)).GetComponent<RectTransform>(); hand.SetParent(root, false);
            var image = hand.gameObject.AddComponent<Image>(); image.sprite = sprite; image.preserveAspect = true; image.raycastTarget = false;
            handAspect = sprite.rect.width / Mathf.Max(1, sprite.rect.height);
            ripple.anchorMin = ripple.anchorMax = hand.anchorMin = hand.anchorMax = new Vector2(.5f, .5f);
            Cursor.visible = false;
        }

        void UpdateFinger()
        {
            hand.gameObject.SetActive(showFinger); ripple.gameObject.SetActive(showFinger);
            if (!showFinger) return;
            var cam = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            RectTransformUtility.ScreenPointToLocalPointInRectangle((RectTransform)hand.parent, pointerScripted ? (Vector3)scriptedPointer : Input.mousePosition, cam, out var point);
            hand.anchoredPosition = point;
            bool down = pointerScripted ? scriptedDown : Input.GetMouseButton(0);
            if (down && !fingerWasDown) { rippleTime = 0; ripple.anchoredPosition = point; }
            fingerWasDown = down;
            press = Mathf.MoveTowards(press, down ? 1 : 0, Time.unscaledDeltaTime / .08f);
            hand.localScale = Vector3.one * Mathf.Lerp(1, .88f, press);
            hand.localRotation = Quaternion.Euler(0, 0, Mathf.Lerp(0, 6, press));
            hand.sizeDelta = new Vector2(fingerSize * handAspect, fingerSize); hand.pivot = fingertip;   // live-tweakable in the Inspector
            rippleTime += Time.unscaledDeltaTime / .4f;
            float t = Mathf.Clamp01(rippleTime);
            ripple.sizeDelta = Vector2.one * Mathf.Lerp(40, 150, 1 - (1 - t) * (1 - t));
            rippleImage.color = new Color(rippleColor.r, rippleColor.g, rippleColor.b, rippleColor.a * (1 - t));
        }

        void OnDisable() { Cursor.visible = true; }

        static Sprite ring;
        static Sprite RingSprite()
        {
            if (ring != null) return ring;
            const int size = 128; var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            var pixels = new Color32[size * size]; float c = (size - 1) * .5f;
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float d = Mathf.Sqrt((x - c) * (x - c) + (y - c) * (y - c)) / c;   // 0 centre .. 1 edge
                    float a = Mathf.Clamp01(1 - Mathf.Abs(d - .86f) / .1f) + Mathf.Clamp01(1 - d) * .18f;   // ring + faint fill
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)(Mathf.Clamp01(a) * 255));
                }
            texture.SetPixels32(pixels); texture.Apply();
            return ring = Sprite.Create(texture, new Rect(0, 0, size, size), Vector2.one * .5f);
        }
    }
}
