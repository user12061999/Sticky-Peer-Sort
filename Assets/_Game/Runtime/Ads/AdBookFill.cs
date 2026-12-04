using System;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace StickyPeerSort
{
    // Ad V3 "Completing Books One After Another". Sits on the AdCaptureRig object and covers the game layout (the table
    // background, theme, sounds and VFX stay the game's). Same rules as the game: category books on top, a finished book is
    // replaced by the next one, stickers whose book is not open yet wait in the holding slots and fly in when it opens.
    // Ad-only: bigger books with more stickers, and one slider at the bottom with every sticker. Drag it sideways to look
    // around, tap a sticker and it flies straight to its place (no peel). R (rig) restarts.
    // Motion uses Time.deltaTime so it stays right in the video when Recorder slows the Editor down.
    [RequireComponent(typeof(AdCaptureRig))]
    [DefaultExecutionOrder(110)]   // after AdCaptureRig
    public sealed class AdBookFill : MonoBehaviour
    {
        [Serializable]
        public sealed class Book
        {
            public string title = "FOOD";
            [Tooltip("Slots fill the page left to right, top to bottom in this order.")]
            public StickerDefinition[] stickers = new StickerDefinition[0];
        }

        [Tooltip("Opened in this order; as many as Lanes are open at once.")]
        public Book[] books = new Book[0];

        [Header("Books (canvas units, the 4:5 frame is 1080 x 1350)")]
        [Range(1, 3)] public int lanes = 2;
        [Min(1)] public int bookColumns = 3;
        public Vector2 cardSize = new Vector2(516, 900);
        public float cardGap = 14;
        public float cardY = 205;
        [Range(.5f, 1)] public float slotFill = .9f;
        [Tooltip("Slots are tilted a little, up to this many degrees, like stickers stuck by hand.")]
        [Range(0, 15)] public float tilt = 5;

        [Header("Holding slots")]
        [Range(0, 6)] public int holdingSlots = 4;
        public float holdingSize = 122, holdingPitch = 142, holdingY = -325;

        [Header("Sticker slider")]
        public Vector2 sliderSize = new Vector2(1140, 268);
        public float sliderY = -545;
        public float stickerSize = 172, stickerPitch = 200;
        [Tooltip("Order of the stickers along the slider. Change the number for another order.")]
        public int sliderSeed = 7;
        [Tooltip("0 = stickers of later books are mixed in from the start (more waiting in the holding slots), 1 = they come after the open books' stickers.")]
        [Range(0, 1)] public float laterBooksLast = .75f;

        [Header("Timing (seconds)")]
        public float flightTime = .34f;
        [Tooltip("How long a finished book stays before the next one.")]
        public float completeHold = .6f;
        public float bookSlide = .38f;

        sealed class Slot { public StickerDefinition sticker; public RectTransform cell; public Image image; }
        sealed class Page
        {
            public int book; public float x; public RectTransform rect; public TextMeshProUGUI counter;
            public readonly List<Slot> slots = new List<Slot>(); public int filled; public bool open;
        }
        sealed class Piece { public StickerDefinition sticker; public int book, slot, waiting = -1; public RectTransform rect; public Vector2 size; public float nudge; }

        AdCaptureRig rig;
        GameController controller;
        GameplayUI ui;
        GameplayUITheme theme;
        ImportedVfxPlayer vfx;
        RectTransform stage, pagesLayer, holdingLayer, strip, barHandle, flights;
        readonly List<Page> pages = new List<Page>();
        readonly List<Piece> queue = new List<Piece>();   // along the slider, left to right
        Piece[] waiting = new Piece[0];
        Image[] waitingSlots = new Image[0];
        readonly HashSet<Piece> landed = new HashSet<Piece>();   // waiting pieces that have reached their holding slot
        int nextBook, finishedBooks;
        // slider
        float scroll, velocity, pressScroll, pressX, lastX;
        bool pressed, dragging;
        Piece pressedPiece;
        const float DragThreshold = 18;

        void Start()
        {
            rig = GetComponent<AdCaptureRig>();
            controller = FindAnyObjectByType<GameController>();
            ui = controller != null ? controller.ui : null; theme = ui != null ? ui.theme : null;
            var canvas = ui != null ? ui.GetComponentInParent<Canvas>() : null;
            if (canvas == null || theme == null || books.Length == 0) { Debug.LogError("[AdBookFill] Needs the game UI, its theme and at least one book."); enabled = false; return; }

            // the game board underneath: invisible and untouchable, only its table background stays
            var group = ui.safeArea.GetComponent<CanvasGroup>(); if (group == null) group = ui.safeArea.gameObject.AddComponent<CanvasGroup>();
            group.alpha = 0; group.interactable = false; group.blocksRaycasts = false;

            stage = UIFactory.Rect("Ad book stage", canvas.rootCanvas.transform, new Vector2(1080, 1350), Vector2.zero);
            var layer = stage.gameObject.AddComponent<Canvas>(); layer.overrideSorting = true; layer.sortingOrder = 500;   // under the end card (900) and the finger (1000)
            pagesLayer = UIFactory.Rect("Books", stage, new Vector2(1080, 1350), Vector2.zero);
            holdingLayer = UIFactory.Rect("Holding slots", stage, new Vector2(1080, 1350), Vector2.zero);
            var surface = Sliced(UIFactory.Panel("Sticker slider", stage, sliderSize, new Vector2(0, sliderY), Color.white, theme.stickerSurface), 1);
            SoftShadow(surface, 9, .14f);
            strip = UIFactory.Rect("Stickers", surface.transform, sliderSize, new Vector2(0, 16));
            float barWidth = 1000, barY = -sliderSize.y * .5f + 30;
            Sliced(UIFactory.Panel("Scroll bar", surface.transform, new Vector2(barWidth, 16), new Vector2(0, barY), new Color(theme.scrapbookRim.r, theme.scrapbookRim.g, theme.scrapbookRim.b, .45f), theme.pillBase), 10);
            barHandle = Sliced(UIFactory.Panel("Scroll handle", surface.transform, new Vector2(200, 16), new Vector2(0, barY), theme.scrapbookRim, theme.pillBase), 10).rectTransform;
            flights = UIFactory.Rect("Flights", stage, new Vector2(1080, 1350), Vector2.zero);
            var vfxLayer = UIFactory.Rect("VFX", stage, new Vector2(1080, 1350), Vector2.zero);
            vfx = gameObject.AddComponent<ImportedVfxPlayer>(); vfx.Initialize(vfxLayer);
            rig.Replayed += Restart;
            Restart();
        }

        void OnDestroy() { if (rig != null) rig.Replayed -= Restart; }

        void Restart()
        {
            if (stage == null) return;
            StopAllCoroutines(); vfx.Clear();
            UIFactory.Clear(flights); UIFactory.Clear(pagesLayer); UIFactory.Clear(holdingLayer); UIFactory.Clear(strip);
            pages.Clear(); queue.Clear(); landed.Clear();
            scroll = velocity = 0; pressed = dragging = false; pressedPiece = null;
            nextBook = finishedBooks = 0;

            waiting = new Piece[holdingSlots]; waitingSlots = new Image[holdingSlots];
            for (int i = 0; i < holdingSlots; i++)
            {
                waitingSlots[i] = Sliced(UIFactory.Panel("Holding slot " + i, holdingLayer, Vector2.one * holdingSize, new Vector2((i - (holdingSlots - 1) * .5f) * holdingPitch, holdingY), Color.white, theme.holdingSlot), 1.82f * 211 / holdingSize);
                SoftShadow(waitingSlots[i], 5, .14f);
            }
            int open = Mathf.Min(lanes, books.Length);
            for (int i = 0; i < open; i++) { var page = BuildPage(nextBook++, (i - (open - 1) * .5f) * (cardSize.x + cardGap)); page.open = true; }
            BuildSlider();
        }

        // ---------- books ----------
        const float HeaderHeight = 98, PillHeight = 68;
        // Card corners: the sheet's rounded corner stays tight and the header sits far enough in that its own rounded
        // corners never cross the cream rim (higher multiplier = smaller corner radius).
        internal const float RimCorner = 1.5f, SheetCorner = 1.6f, HeaderInset = 22;
        Vector2 CellSize(Book data)
        {
            int rows = Mathf.Max(1, Mathf.CeilToInt((float)data.stickers.Length / bookColumns));
            return new Vector2((cardSize.x - 36) / bookColumns, (cardSize.y - HeaderHeight - PillHeight - 72) / rows);
        }

        Page BuildPage(int index, float x)
        {
            var data = books[index]; var tint = theme.HasHeaderPalette ? theme.HeaderTintAt(index) : theme.accent;
            var page = new Page { book = index, x = x }; pages.Add(page);
            var rim = Sliced(UIFactory.Panel("Book " + data.title, pagesLayer, cardSize, new Vector2(x, cardY), theme.scrapbookRim, theme.sheetBase), RimCorner);
            SoftShadow(rim, 13, .18f);
            var root = page.rect = rim.rectTransform;
            Sliced(UIFactory.Panel("Sheet", root, cardSize - new Vector2(14, 14), Vector2.zero, Color.white, theme.sheetBase), SheetCorner);
            float headerY = cardSize.y * .5f - HeaderHeight * .5f - HeaderInset, pillY = -cardSize.y * .5f + PillHeight * .5f + 18;
            var header = Sliced(UIFactory.Panel("Header", root, new Vector2(cardSize.x - 2 * HeaderInset, HeaderHeight), new Vector2(0, headerY), tint, theme.headerBase), 1.33f * 95 / HeaderHeight);
            SoftShadow(header, 6, .22f);
            var title = UIFactory.Text("Title", root, data.title, 64, new Vector2(cardSize.x - 2 * HeaderInset, HeaderHeight), new Vector2(0, headerY), Color.white);
            theme.Type(title, false, 64, Color.white, 40, underlay: true, margin: 20);
            var pill = Sliced(UIFactory.Panel("Count pill", root, new Vector2(220, PillHeight), new Vector2(0, pillY), theme.scrapbookPill, theme.pillBase), 2.6f * 66 / PillHeight);
            SoftShadow(pill, 5, .2f);
            page.counter = UIFactory.Text("Count", root, "", 48, new Vector2(220, PillHeight), new Vector2(0, pillY), theme.scrapbookInk);
            theme.Type(page.counter, true, 48, theme.scrapbookInk);

            float top = headerY - HeaderHeight * .5f - 14; int count = data.stickers.Length; var cellSize = CellSize(data);
            for (int i = 0; i < count; i++)
            {
                var def = data.stickers[i];
                var slot = new Slot { sticker = def }; page.slots.Add(slot);
                if (def == null) continue;
                int row = i / bookColumns, inRow = Mathf.Min(bookColumns, count - row * bookColumns);
                slot.cell = UIFactory.Rect("Slot " + def.name, root, cellSize, new Vector2((i % bookColumns - (inRow - 1) * .5f) * cellSize.x, top - (row + .5f) * cellSize.y));
                slot.cell.localRotation = Quaternion.Euler(0, 0, tilt * Mathf.Sin(i * 2.4f + index));
                slot.image = Artwork(slot.cell, def, cellSize * slotFill);
                if (def.targetSilhouette != null) slot.image.sprite = def.targetSilhouette;   // the empty slot is the sticker's own outline
                slot.image.material = theme.silhouetteMaterial; slot.image.color = theme.silhouetteColor;
            }
            UpdateCounter(page);
            return page;
        }

        static int Count(Book book) { int n = 0; foreach (var s in book.stickers) if (s != null) n++; return n; }
        void UpdateCounter(Page page) { page.counter.text = page.filled + " / " + Count(books[page.book]); }
        Page OpenPage(int book) { foreach (var p in pages) if (p.book == book && p.open) return p; return null; }

        // Artwork centred in its parent by what is really drawn (transparent margins left out), fitted into `bounds`.
        internal static Image Artwork(Transform parent, StickerDefinition def, Vector2 bounds)
        {
            var source = def.SourceRect; var uv = def.ArtUVRect;
            float fit = Mathf.Min(bounds.x / Mathf.Max(1, source.width * uv.width), bounds.y / Mathf.Max(1, source.height * uv.height));
            var size = new Vector2(source.width, source.height) * fit;
            var image = UIFactory.Panel("Art", parent, size, new Vector2((.5f - uv.center.x) * size.x, (.5f - uv.center.y) * size.y), Color.white);
            StickerVisuals.Apply(image, def);
            return image;
        }

        // ---------- slider ----------
        void BuildSlider()
        {
            var random = new System.Random(sliderSeed);
            var order = new List<KeyValuePair<double, Piece>>();
            for (int b = 0; b < books.Length; b++)
            {
                var size = CellSize(books[b]) * slotFill; int wave = Mathf.Max(0, b - Mathf.Min(lanes, books.Length) + 1);
                for (int i = 0; i < books[b].stickers.Length; i++)
                    if (books[b].stickers[i] != null)
                        order.Add(new KeyValuePair<double, Piece>(random.NextDouble() + wave * laterBooksLast, new Piece { sticker = books[b].stickers[i], book = b, slot = i, size = size }));
            }
            order.Sort((x, y) => x.Key.CompareTo(y.Key));
            foreach (var entry in order)
            {
                var piece = entry.Value;
                piece.rect = UIFactory.Rect("Sticker " + piece.sticker.name, strip, piece.size, Vector2.zero);
                Artwork(piece.rect, piece.sticker, piece.size);
                queue.Add(piece);
            }
            for (int i = 0; i < queue.Count; i++) { queue[i].rect.anchoredPosition = new Vector2(ItemX(i), 0); queue[i].rect.localScale = Vector3.one * SliderScale(queue[i]); }
            UpdateBar();
        }

        float SliderScale(Piece piece) { return stickerSize / Mathf.Max(piece.size.x, piece.size.y); }
        float ViewWidth { get { return 1080; } }
        float MaxScroll { get { return Mathf.Max(0, queue.Count * stickerPitch + 20 - ViewWidth); } }
        float ItemX(int i) { return -ViewWidth * .5f + 10 + (i + .5f) * stickerPitch - scroll; }

        void UpdateBar()
        {
            float content = Mathf.Max(1, queue.Count * stickerPitch + 20), ratio = Mathf.Clamp(ViewWidth / content, .12f, 1);
            barHandle.sizeDelta = new Vector2(1000 * ratio, 16);
            float t = MaxScroll > 0 ? Mathf.Clamp01(scroll / MaxScroll) : 0;
            barHandle.anchoredPosition = new Vector2(Mathf.Lerp(-500 + 500 * ratio, 500 - 500 * ratio, t), barHandle.anchoredPosition.y);
        }

        void Update()
        {
            if (stage == null) return;
            var frame = ((RectTransform)stage.parent).rect.size;
            if (frame.x > 0 && frame.y > 0) stage.localScale = Vector3.one * Mathf.Min(frame.x / 1080, frame.y / 1350);
            UpdateInput();

            // stickers left in the slider close the gap
            float ease = 1 - Mathf.Exp(-18 * Time.deltaTime);
            for (int i = 0; i < queue.Count; i++)
            {
                var piece = queue[i]; float target = ItemX(i);
                piece.nudge = Mathf.Lerp(piece.nudge, 0, ease);
                piece.rect.anchoredPosition = new Vector2(target + piece.nudge, 0);
                float press = piece == pressedPiece && !dragging ? 1.1f : 1;
                piece.rect.localScale = Vector3.Lerp(piece.rect.localScale, Vector3.one * (SliderScale(piece) * press), ease);
            }
            UpdateBar();
        }

        void UpdateInput()
        {
            float dt = Mathf.Max(.0001f, Time.deltaTime);
            var pointer = Pointer();
            bool down = Input.GetMouseButton(0);
            if (!pressed && Input.GetMouseButtonDown(0) && !rig.EndCardShowing && Mathf.Abs(pointer.y - sliderY) <= sliderSize.y * .5f)
            {
                pressed = true; dragging = false; velocity = 0; pressX = lastX = pointer.x; pressScroll = scroll; pressedPiece = PieceAt(pointer.x);
            }
            if (pressed)
            {
                if (!dragging && Mathf.Abs(pointer.x - pressX) > DragThreshold) { dragging = true; pressX = pointer.x; pressScroll = scroll; lastX = pointer.x; }
                if (dragging)
                {
                    float wanted = pressScroll - (pointer.x - pressX), max = MaxScroll;
                    // rubber band past the ends
                    scroll = wanted < 0 ? wanted * .35f : wanted > max ? max + (wanted - max) * .35f : wanted;
                    velocity = Mathf.Lerp(velocity, -(pointer.x - lastX) / dt, .35f);
                }
                lastX = pointer.x;
                if (!down)
                {
                    if (!dragging && pressedPiece != null) Tap(pressedPiece);
                    if (!dragging) velocity = 0;
                    pressed = dragging = false; pressedPiece = null;
                }
            }
            else
            {
                scroll += velocity * Time.deltaTime; velocity *= Mathf.Exp(-4.5f * Time.deltaTime);
                float inside = Mathf.Clamp(scroll, 0, MaxScroll);
                if (!Mathf.Approximately(inside, scroll)) { scroll = Mathf.Lerp(scroll, inside, 1 - Mathf.Exp(-14 * Time.deltaTime)); velocity = 0; }
            }
        }

        Vector2 Pointer()
        {
            RectTransformUtility.ScreenPointToLocalPointInRectangle(flights, Input.mousePosition, null, out var point);   // overlay canvas
            return point;
        }

        Piece PieceAt(float x)
        {
            for (int i = 0; i < queue.Count; i++) if (Mathf.Abs(queue[i].rect.anchoredPosition.x - x) <= stickerPitch * .5f) return queue[i];
            return null;
        }

        // ---------- rules ----------
        void Tap(Piece piece)
        {
            var page = OpenPage(piece.book);
            int wait = -1;
            if (page == null)
            {
                wait = Array.IndexOf(waiting, null);
                if (wait < 0) { StartCoroutine(Reject(piece)); return; }   // every holding slot is taken
                waiting[wait] = piece; piece.waiting = wait;
            }
            int index = queue.IndexOf(piece); queue.RemoveAt(index);
            for (int i = index; i < queue.Count; i++) queue[i].nudge += stickerPitch;   // slide in from where they were
            piece.rect.SetParent(flights, true);
            if (ui.AudioFeedback != null) ui.AudioFeedback.Click();
            StartCoroutine(page != null ? FlyToBook(piece, page) : FlyToHolding(piece, wait));
        }

        IEnumerator FlyToBook(Piece piece, Page page)
        {
            var slot = page.slots[piece.slot];
            yield return Fly(piece, slot.cell, 1);
            Destroy(piece.rect.gameObject);
            page.filled++; UpdateCounter(page);
            slot.image.material = null; StickerVisuals.Apply(slot.image, slot.sticker);
            Play(PuzzleEventKind.Collected); vfx.Land(slot.cell.position);
            StartCoroutine(Pop(slot.cell, .16f, .14f));
            StartCoroutine(Pop(page.counter.rectTransform, .16f, .18f));
            if (page.filled == Count(books[page.book])) StartCoroutine(Complete(page));
        }

        IEnumerator FlyToHolding(Piece piece, int index)
        {
            var slot = waitingSlots[index].rectTransform;
            yield return Fly(piece, slot, holdingSize * .78f / Mathf.Max(piece.size.x, piece.size.y));
            Play(PuzzleEventKind.Buffered);
            StartCoroutine(Pop(slot, .16f, .1f));
            landed.Add(piece);
            var page = OpenPage(piece.book);   // its book opened while it was in the air
            if (page != null) Release(piece, page);
        }

        void Release(Piece piece, Page page)
        {
            if (!landed.Remove(piece)) return;
            waiting[piece.waiting] = null; piece.waiting = -1;
            StartCoroutine(FlyToBook(piece, page));
        }

        IEnumerator Fly(Piece piece, RectTransform target, float endScale)
        {
            var rect = piece.rect; var startRotation = rect.localRotation;
            Vector2 from = rect.anchoredPosition, to = flights.InverseTransformPoint(target.position);
            float startScale = rect.localScale.x, time = 0, arc = Mathf.Clamp((to - from).magnitude * .12f, 20, 90);
            float side = to.x >= from.x ? -1 : 1;
            rect.SetAsLastSibling();
            while (time < flightTime)
            {
                time += Time.deltaTime; float f = Mathf.Clamp01(time / Mathf.Max(.01f, flightTime)), e = f * f * (3 - 2 * f);
                rect.anchoredPosition = Vector2.Lerp(from, to, e) + new Vector2(side * Mathf.Sin(f * Mathf.PI) * arc, 0);
                rect.localScale = Vector3.one * (Mathf.Lerp(startScale, endScale, e) + Mathf.Sin(f * Mathf.PI) * .12f);
                rect.localRotation = Quaternion.Slerp(startRotation, target.localRotation, e);
                yield return null;
            }
        }

        IEnumerator Reject(Piece piece)
        {
            if (ui.AudioFeedback != null) ui.AudioFeedback.Reject();
            float time = 0; const float duration = .35f;
            while (time < duration)
            {
                time += Time.deltaTime; float f = Mathf.Clamp01(time / duration);
                piece.nudge = Mathf.Sin(f * Mathf.PI * 6) * 14 * (1 - f);
                foreach (var slot in waitingSlots) if (slot != null) slot.color = Color.Lerp(new Color(1, .55f, .5f), Color.white, f);
                yield return null;
            }
        }

        IEnumerator Complete(Page page)
        {
            page.open = false;
            yield return Wait(.15f);
            Play(PuzzleEventKind.CategoryCompleted); vfx.Collection(page.rect.position);
            StartCoroutine(Pop(page.rect, .3f, .04f));
            // the finished stickers hop in a wave across the page
            for (int i = 0; i < page.slots.Count; i++) if (page.slots[i].cell != null) StartCoroutine(Pop(page.slots[i].cell, .22f, .16f, i * .025f));
            yield return Wait(completeHold);

            finishedBooks++;
            Page next = nextBook < books.Length ? BuildPage(nextBook++, page.x) : null;
            bool last = finishedBooks == books.Length;
            if (last) { Play(PuzzleEventKind.Win); vfx.Win(stage.TransformPoint(new Vector3(0, 320))); rig.RequestEndCard(); }
            else if (next != null) Play(PuzzleEventKind.CategoryActivated);
            page.rect.SetAsLastSibling();
            float time = 0;
            while (time < bookSlide)   // the finished book leaves upwards, the next one drops into the same place
            {
                time += Time.deltaTime; float f = Mathf.Clamp01(time / Mathf.Max(.01f, bookSlide)), e = 1 - (1 - f) * (1 - f) * (1 - f);
                page.rect.anchoredPosition = new Vector2(page.x, cardY + 1150 * f * f);
                if (next != null) next.rect.anchoredPosition = new Vector2(page.x, cardY + 1000 * (1 - e));
                yield return null;
            }
            pages.Remove(page); Destroy(page.rect.gameObject);
            if (next == null) yield break;
            next.open = true;
            // stickers that were waiting for this book fly in, one after another
            foreach (var piece in waiting)
                if (piece != null && piece.book == next.book && landed.Contains(piece)) { Release(piece, next); yield return Wait(.1f); }
        }

        IEnumerator Pop(RectTransform target, float duration, float amount, float delay = 0)
        {
            if (delay > 0) yield return Wait(delay);
            float time = 0;
            while (time < duration && target != null)
            {
                time += Time.deltaTime;
                target.localScale = Vector3.one * (1 + Mathf.Sin(Mathf.Clamp01(time / duration) * Mathf.PI) * amount);
                yield return null;
            }
            if (target != null) target.localScale = Vector3.one;
        }

        internal static IEnumerator Wait(float seconds) { for (float t = 0; t < seconds; t += Time.deltaTime) yield return null; }

        void Play(PuzzleEventKind kind) { if (ui.AudioFeedback != null) ui.AudioFeedback.Play(kind); }

        internal static Image Sliced(Image image, float multiplier)
        { image.type = Image.Type.Sliced; image.fillCenter = true; image.pixelsPerUnitMultiplier = multiplier; return image; }

        internal static void SoftShadow(Graphic graphic, float distance, float alpha)
        {
            var near = graphic.gameObject.AddComponent<Shadow>(); near.effectColor = new Color(.24f, .32f, .42f, alpha); near.effectDistance = new Vector2(0, -distance * .45f);
            var far = graphic.gameObject.AddComponent<Shadow>(); far.effectColor = new Color(.24f, .32f, .42f, alpha * .55f); far.effectDistance = new Vector2(0, -distance);
        }
    }
}
