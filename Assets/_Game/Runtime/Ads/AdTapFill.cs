using System;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace StickyPeerSort
{
    // Ad V5 "Fill a Large Book with Repeated Taps". Sits on the AdCaptureRig object and covers the game layout (the table
    // background, theme, sounds and VFX stay the game's). One big ad-only book of a single category with a sticker-shaped
    // slot for every sticker, and a short queue of the next stickers at the bottom. No drag, no peel: every tap sends the
    // front sticker straight into its own slot. Full book: celebration, then the shared end card. R (rig) restarts.
    // Auto Play: the finger taps the queue by itself, faster and faster, until the book is full.
    // Motion uses Time.deltaTime so it stays right in the video when Recorder slows the Editor down.
    [RequireComponent(typeof(AdCaptureRig))]
    [DefaultExecutionOrder(110)]   // after AdCaptureRig
    public sealed class AdTapFill : MonoBehaviour
    {
        public string title = "ANIMALS";
        [Tooltip("One slot per sticker, filling the page left to right, top to bottom in this order.")]
        public StickerDefinition[] stickers = new StickerDefinition[0];

        [Header("Book (canvas units, the 4:5 frame is 1080 x 1350)")]
        [Min(1)] public int columns = 6;
        public Vector2 cardSize = new Vector2(1010, 1020);
        public float cardY = 150;
        [Range(.5f, 1)] public float slotFill = .9f;
        [Range(0, 15)] public float tilt = 5;

        [Header("Queue")]
        [Tooltip("Order the stickers come in. Off = shuffled with Seed, so the book fills here and there by shape.")]
        public bool fillInOrder;
        public int seed = 5;
        public Vector2 queueSize = new Vector2(1040, 250);
        public float queueY = -545;
        [Tooltip("Front sticker (the one a tap sends), x in the queue panel, and its size.")]
        public float frontX = -360, frontSize = 200;
        [Min(0)] public int followers = 4;
        public float followerSize = 140, followerPitch = 165;

        [Header("Timing (seconds)")]
        public float flightTime = .32f;

        [Header("Auto Play (hands-free take: press Play or Start Recording and let it run)")]
        public bool autoPlay = true;
        public float autoIntro = 1.2f;
        [Tooltip("Seconds between taps at the start and at the end: the rhythm speeds up as the book fills.")]
        public float tapIntervalStart = .75f, tapIntervalEnd = .38f;
        [Tooltip("Where the finger rests before the first tap and after the last (canvas units).")]
        public Vector2 autoRest = new Vector2(330, -330);

        sealed class Slot { public StickerDefinition sticker; public RectTransform cell; public Image image; }

        AdCaptureRig rig;
        GameController controller;
        GameplayUI ui;
        GameplayUITheme theme;
        ImportedVfxPlayer vfx;
        RectTransform stage, bookLayer, queueLayer, flights, book;
        TextMeshProUGUI counter;
        readonly List<Slot> slots = new List<Slot>();
        readonly List<int> order = new List<int>();   // slot indices, in the order the stickers come
        readonly List<RectTransform> shown = new List<RectTransform>();   // queue visuals, front first
        int sent, filled;
        Vector2 autoPointer; bool autoDown, autoWasDown;

        void Start()
        {
            rig = GetComponent<AdCaptureRig>();
            controller = FindAnyObjectByType<GameController>();
            ui = controller != null ? controller.ui : null; theme = ui != null ? ui.theme : null;
            var canvas = ui != null ? ui.GetComponentInParent<Canvas>() : null;
            if (canvas == null || theme == null || stickers.Length == 0) { Debug.LogError("[AdTapFill] Needs the game UI, its theme and stickers."); enabled = false; return; }

            var group = ui.safeArea.GetComponent<CanvasGroup>(); if (group == null) group = ui.safeArea.gameObject.AddComponent<CanvasGroup>();
            group.alpha = 0; group.interactable = false; group.blocksRaycasts = false;

            stage = UIFactory.Rect("Ad tap stage", canvas.rootCanvas.transform, new Vector2(1080, 1350), Vector2.zero);
            var layer = stage.gameObject.AddComponent<Canvas>(); layer.overrideSorting = true; layer.sortingOrder = 500;   // under the end card (900) and the finger (1000)
            bookLayer = UIFactory.Rect("Book", stage, new Vector2(1080, 1350), Vector2.zero);
            var surface = AdBookFill.Sliced(UIFactory.Panel("Sticker queue", stage, queueSize, new Vector2(0, queueY), Color.white, theme.stickerSurface), 1);
            AdBookFill.SoftShadow(surface, 9, .14f);
            queueLayer = UIFactory.Rect("Queue", stage, new Vector2(1080, 1350), Vector2.zero);
            flights = UIFactory.Rect("Flights", stage, new Vector2(1080, 1350), Vector2.zero);
            var vfxLayer = UIFactory.Rect("VFX", stage, new Vector2(1080, 1350), Vector2.zero);
            vfx = gameObject.AddComponent<ImportedVfxPlayer>(); vfx.Initialize(vfxLayer);
            rig.Replayed += Restart;
            Restart();
        }

        void OnDestroy() { if (rig != null) { rig.Replayed -= Restart; rig.pointerScripted = false; } }

        void Restart()
        {
            if (stage == null) return;
            StopAllCoroutines(); vfx.Clear();
            UIFactory.Clear(bookLayer); UIFactory.Clear(queueLayer); UIFactory.Clear(flights);
            slots.Clear(); order.Clear(); shown.Clear(); sent = filled = 0;
            BuildBook();
            for (int i = 0; i < slots.Count; i++) if (slots[i].sticker != null) order.Add(i);
            if (!fillInOrder)
            {
                var random = new System.Random(seed);
                for (int i = order.Count - 1; i > 0; i--) { int j = random.Next(i + 1); (order[i], order[j]) = (order[j], order[i]); }
            }
            for (int i = 0; i <= followers && i < order.Count; i++) shown.Add(QueueSticker(order[i], i));
            autoPointer = autoRest; autoDown = autoWasDown = false;
            rig.pointerScripted = autoPlay;
            if (autoPlay) { ScriptPointer(); StartCoroutine(AutoPlay()); }
        }

        // ---------- book ----------
        const float HeaderHeight = 98, PillHeight = 68;

        void BuildBook()
        {
            var tint = theme.HasHeaderPalette ? theme.HeaderTintAt(0) : theme.accent;
            var rim = AdBookFill.Sliced(UIFactory.Panel("Book " + title, bookLayer, cardSize, new Vector2(0, cardY), theme.scrapbookRim, theme.sheetBase), AdBookFill.RimCorner);
            AdBookFill.SoftShadow(rim, 13, .18f);
            book = rim.rectTransform;
            AdBookFill.Sliced(UIFactory.Panel("Sheet", book, cardSize - new Vector2(14, 14), Vector2.zero, Color.white, theme.sheetBase), AdBookFill.SheetCorner);
            float inset = AdBookFill.HeaderInset, headerY = cardSize.y * .5f - HeaderHeight * .5f - inset, pillY = -cardSize.y * .5f + PillHeight * .5f + 18;
            var header = AdBookFill.Sliced(UIFactory.Panel("Header", book, new Vector2(cardSize.x - 2 * inset, HeaderHeight), new Vector2(0, headerY), tint, theme.headerBase), 1.33f * 95 / HeaderHeight);
            AdBookFill.SoftShadow(header, 6, .22f);
            var label = UIFactory.Text("Title", book, title, 64, new Vector2(cardSize.x - 2 * inset, HeaderHeight), new Vector2(0, headerY), Color.white);
            theme.Type(label, false, 64, Color.white, 40, underlay: true, margin: 20);
            var pill = AdBookFill.Sliced(UIFactory.Panel("Count pill", book, new Vector2(240, PillHeight), new Vector2(0, pillY), theme.scrapbookPill, theme.pillBase), 2.6f * 66 / PillHeight);
            AdBookFill.SoftShadow(pill, 5, .2f);
            counter = UIFactory.Text("Count", book, "", 48, new Vector2(240, PillHeight), new Vector2(0, pillY), theme.scrapbookInk);
            theme.Type(counter, true, 48, theme.scrapbookInk);

            int count = stickers.Length, rows = Mathf.Max(1, Mathf.CeilToInt((float)count / columns));
            float top = headerY - HeaderHeight * .5f - 12, bottom = pillY + PillHeight * .5f + 10;
            var cellSize = new Vector2((cardSize.x - 40) / columns, (top - bottom) / rows);
            for (int i = 0; i < count; i++)
            {
                var def = stickers[i]; var slot = new Slot { sticker = def }; slots.Add(slot);
                if (def == null) continue;
                int row = i / columns, inRow = Mathf.Min(columns, count - row * columns);
                slot.cell = UIFactory.Rect("Slot " + def.name, book, cellSize, new Vector2((i % columns - (inRow - 1) * .5f) * cellSize.x, top - (row + .5f) * cellSize.y));
                slot.cell.localRotation = Quaternion.Euler(0, 0, tilt * Mathf.Sin(i * 2.4f));
                slot.image = AdBookFill.Artwork(slot.cell, def, cellSize * slotFill);
                if (def.targetSilhouette != null) slot.image.sprite = def.targetSilhouette;   // the empty slot is the sticker's own outline
                slot.image.material = theme.silhouetteMaterial; slot.image.color = theme.silhouetteColor;
            }
            UpdateCounter();
        }

        int Total { get { return order.Count > 0 ? order.Count : stickers.Length; } }
        void UpdateCounter() { counter.text = filled + " / " + Total; }

        // ---------- queue ----------
        Vector2 QueuePosition(int place) { return new Vector2(place == 0 ? frontX : frontX + (frontSize + followerSize) * .5f + 30 + (place - 1) * followerPitch, queueY + 10); }
        float QueueSize(int place) { return place == 0 ? frontSize : followerSize; }

        RectTransform QueueSticker(int slot, int place)
        {
            var def = slots[slot].sticker; var size = slots[slot].cell.rect.size * slotFill;
            var rect = UIFactory.Rect("Sticker " + def.name, queueLayer, size, QueuePosition(place) + new Vector2(120, 0));
            AdBookFill.Artwork(rect, def, size);
            rect.localScale = Vector3.zero;
            return rect;
        }

        static float Fit(RectTransform rect, float size) { return size / Mathf.Max(1, Mathf.Max(rect.sizeDelta.x, rect.sizeDelta.y)); }

        // ---------- input ----------
        void Update()
        {
            if (stage == null) return;
            var frame = ((RectTransform)stage.parent).rect.size;
            if (frame.x > 0 && frame.y > 0) stage.localScale = Vector3.one * Mathf.Min(frame.x / 1080, frame.y / 1350);
            if (rig.pointerScripted != autoPlay) Restart();   // switched in the Inspector during Play

            bool pressedNow = autoPlay ? autoDown && !autoWasDown : Input.GetMouseButtonDown(0);
            autoWasDown = autoDown;
            if (autoPlay) ScriptPointer();
            if (pressedNow && !rig.EndCardShowing) Tap();

            // the queue slides along: front sticker big, the next ones smaller behind it
            float ease = 1 - Mathf.Exp(-16 * Time.deltaTime);
            for (int i = 0; i < shown.Count; i++)
            {
                var rect = shown[i];
                rect.anchoredPosition = Vector2.Lerp(rect.anchoredPosition, QueuePosition(i), ease);
                rect.localScale = Vector3.Lerp(rect.localScale, Vector3.one * Fit(rect, QueueSize(i)), ease);
            }
        }

        void Tap()
        {
            if (sent >= order.Count || shown.Count == 0) return;
            var rect = shown[0]; shown.RemoveAt(0);
            int slot = order[sent++];
            int next = sent + shown.Count;
            if (next < order.Count) shown.Add(QueueSticker(order[next], shown.Count));
            rect.SetParent(flights, true);
            StartCoroutine(Fly(rect, slots[slot]));
        }

        IEnumerator Fly(RectTransform rect, Slot slot)
        {
            var target = slot.cell; var startRotation = rect.localRotation;
            Vector2 from = rect.anchoredPosition, to = flights.InverseTransformPoint(target.position);
            float startScale = rect.localScale.x, time = 0, arc = Mathf.Clamp((to - from).magnitude * .12f, 20, 90), side = to.x >= from.x ? -1 : 1;
            while (time < flightTime)
            {
                time += Time.deltaTime; float f = Mathf.Clamp01(time / Mathf.Max(.01f, flightTime)), e = f * f * (3 - 2 * f);
                rect.anchoredPosition = Vector2.Lerp(from, to, e) + new Vector2(side * Mathf.Sin(f * Mathf.PI) * arc, 0);
                rect.localScale = Vector3.one * (Mathf.Lerp(startScale, 1, e) + Mathf.Sin(f * Mathf.PI) * .15f);
                rect.localRotation = Quaternion.Slerp(startRotation, target.localRotation, e);
                yield return null;
            }
            Destroy(rect.gameObject);
            slot.image.material = null; StickerVisuals.Apply(slot.image, slot.sticker);
            filled++; UpdateCounter();
            Play(PuzzleEventKind.Collected); vfx.Land(slot.cell.position);
            StartCoroutine(Pop(slot.cell, .16f, .18f));
            StartCoroutine(Pop(counter.rectTransform, .16f, .2f));
            if (filled == Total) StartCoroutine(Complete());
        }

        IEnumerator Complete()
        {
            yield return AdBookFill.Wait(.15f);
            vfx.collectionSizeMultiplier = rig.bookBurstSize; vfx.collectionSpeedMultiplier = rig.bookBurstSpeed;   // the big ad burst, like V1 / V2
            Play(PuzzleEventKind.CategoryCompleted); vfx.Collection(book.position);
            StartCoroutine(Pop(book, .3f, .04f));
            for (int i = 0; i < slots.Count; i++) if (slots[i].cell != null) StartCoroutine(Pop(slots[i].cell, .22f, .18f, i * .02f));
            yield return AdBookFill.Wait(.6f);
            Play(PuzzleEventKind.Win); vfx.Win(stage.TransformPoint(new Vector3(0, 320)));
            rig.RequestEndCard();
        }

        // ---------- auto play ----------
        void ScriptPointer()
        {
            rig.scriptedPointer = RectTransformUtility.WorldToScreenPoint(null, flights.TransformPoint(autoPointer));   // overlay canvas
            rig.scriptedDown = autoDown;
        }

        IEnumerator AutoPlay()
        {
            yield return AdBookFill.Wait(autoIntro);
            var tapAt = QueuePosition(0) + new Vector2(10, -25);
            yield return Glide(tapAt, .45f, 40);
            for (int n = 0; sent < order.Count; n++)
            {
                float f = order.Count > 1 ? (float)n / (order.Count - 1) : 1, interval = Mathf.Lerp(tapIntervalStart, tapIntervalEnd, f * (2 - f));
                autoDown = true; yield return AdBookFill.Wait(Mathf.Min(.1f, interval * .4f));
                autoDown = false; yield return AdBookFill.Wait(Mathf.Max(.02f, interval - Mathf.Min(.1f, interval * .4f)));
            }
            yield return AdBookFill.Wait(.3f);
            yield return Glide(autoRest, .5f, 30);
        }

        IEnumerator Glide(Vector2 to, float duration, float arc)
        {
            Vector2 from = autoPointer; float time = 0, side = to.x >= from.x ? 1 : -1;
            var normal = new Vector2(-(to - from).y, (to - from).x).normalized * side;
            while (time < duration)
            {
                time += Time.deltaTime; float f = Mathf.Clamp01(time / Mathf.Max(.01f, duration)), e = f * f * (3 - 2 * f);
                autoPointer = Vector2.Lerp(from, to, e) + normal * Mathf.Sin(f * Mathf.PI) * arc;
                yield return null;
            }
            autoPointer = to;
        }

        IEnumerator Pop(RectTransform target, float duration, float amount, float delay = 0)
        {
            if (delay > 0) yield return AdBookFill.Wait(delay);
            float time = 0;
            while (time < duration && target != null)
            {
                time += Time.deltaTime;
                target.localScale = Vector3.one * (1 + Mathf.Sin(Mathf.Clamp01(time / duration) * Mathf.PI) * amount);
                yield return null;
            }
            if (target != null) target.localScale = Vector3.one;
        }

        void Play(PuzzleEventKind kind) { if (ui.AudioFeedback != null) ui.AudioFeedback.Play(kind); }
    }
}
