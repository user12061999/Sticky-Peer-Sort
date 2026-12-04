using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace StickyPeerSort
{
    // Ad V4 "Incorrect Drag-and-Drop Placement". Sits on the AdCaptureRig object and covers the game layout (the table
    // background, theme, sounds and VFX stay the game's). Many small books with sticker-shaped empty slots, and a short
    // tray of stickers at the bottom. Ad-only controls: press a sticker, drag it and drop it on a slot (no peel, no
    // automatic collection). The right slot takes it; anywhere on a wrong slot or book shows a red X with the reject
    // sound and the sticker flies back to its place in the tray. Dropped on empty table it just flies back.
    // End card: Q on the rig, or by itself after `endCardAfterMistakes` wrong drops. R (rig) restarts.
    // Auto Play: the finger runs `autoMoves` by itself (pick, drag, wrong drop, next) and ends on the end card.
    // Motion uses Time.deltaTime so it stays right in the video when Recorder slows the Editor down.
    [RequireComponent(typeof(AdCaptureRig))]
    [DefaultExecutionOrder(110)]   // after AdCaptureRig
    public sealed class AdDragDrop : MonoBehaviour
    {
        [Serializable]
        public sealed class Book
        {
            public string title = "HATS";
            [Tooltip("Slots fill the page left to right, top to bottom in this order.")]
            public StickerDefinition[] stickers = new StickerDefinition[0];
            [Tooltip("This many of the first slots start already stuck, so the books look half done.")]
            [Min(0)] public int prefilled = 1;
        }

        public Book[] books = new Book[0];
        [Tooltip("Stickers in the tray at the start, left to right.")]
        public StickerDefinition[] tray = new StickerDefinition[0];
        [Tooltip("When a sticker goes into its right slot, the next one from here takes its place in the tray.")]
        public StickerDefinition[] reserve = new StickerDefinition[0];

        [Header("Books (canvas units, the 4:5 frame is 1080 x 1350)")]
        [Min(1)] public int bookColumns = 3;
        [Min(1)] public int slotColumns = 2;
        public Vector2 cardSize = new Vector2(340, 440);
        public Vector2 cardGap = new Vector2(12, 14);
        public float booksY = 180;
        [Range(.5f, 1)] public float slotFill = .88f;
        [Range(0, 15)] public float tilt = 4;

        [Header("Tray")]
        public Vector2 traySize = new Vector2(1040, 250);
        public float trayY = -535;
        public float trayStickerSize = 170, trayPitch = 200;

        [Header("Drag")]
        [Tooltip("The sticker is held this far above the fingertip so the finger does not hide it.")]
        public float holdAbove = 70;
        [Tooltip("Size while dragged, relative to its slot (1 = exactly the slot's size, easy to compare shapes).")]
        [Range(.8f, 1.6f)] public float dragScale = 1.05f;

        [Header("Wrong drop")]
        public Color crossColor = new Color(.93f, .16f, .18f);
        public float crossSize = 150;
        [Tooltip("How long the sticker stays on the wrong place with the X before it flies back.")]
        public float wrongHold = .55f;
        public float returnTime = .32f;
        [Tooltip("Show the end card by itself after this many wrong drops. 0 = only with Q.")]
        [Min(0)] public int endCardAfterMistakes;

        [Header("Right drop")]
        public bool allowCorrect = true;

        [Serializable]
        public sealed class AutoMove
        {
            [Tooltip("Tray place of the sticker to pick (0 = leftmost).")] public int tray;
            [Tooltip("Book to drop it on (0 = top left, reading order).")] public int book;
            [Tooltip("Slot in that book (0 = top left). -1 = on the book but beside the slots.")] public int slot;
        }

        [Header("Auto Play (hands-free take: press Play or Start Recording and let it run)")]
        [Tooltip("The finger plays the moves below by itself; the mouse is ignored. R replays, Q still works.")]
        public bool autoPlay = true;
        public AutoMove[] autoMoves =
        {
            new AutoMove { tray = 0, book = 0, slot = 2 }, new AutoMove { tray = 1, book = 1, slot = 3 },
            new AutoMove { tray = 2, book = 2, slot = 2 }, new AutoMove { tray = 3, book = 5, slot = 3 },
            new AutoMove { tray = 4, book = 3, slot = 1 }, new AutoMove { tray = 0, book = 4, slot = 2 },
            new AutoMove { tray = 2, book = 3, slot = 3 }, new AutoMove { tray = 3, book = 1, slot = 1 },
            new AutoMove { tray = 4, book = 5, slot = 1 }, new AutoMove { tray = 1, book = 0, slot = 3 },
            new AutoMove { tray = 0, book = 3, slot = 2 }, new AutoMove { tray = 4, book = 2, slot = 3 },
        };
        [Tooltip("Length of the take in seconds: the moves repeat from the top until it is reached, then the end card shows. 0 = play the list once.")]
        [Min(0)] public float autoTakeLength = 32;
        [Tooltip("Still frame before the first move, so the books and the tray can be read.")]
        public float autoIntro = 1.2f;
        [Tooltip("Finger travel to the next sticker / drag to the drop place.")]
        public float autoReach = .45f, autoDrag = .75f;
        [Tooltip("Pause between a sticker flying back and the next pick.")]
        public float autoGap = .15f;
        [Tooltip("Show the end card at the end of the take.")]
        public bool autoEndCard = true;
        [Tooltip("Where the finger rests at the start and the end (canvas units).")]
        public Vector2 autoRest = new Vector2(330, -300);

        sealed class Slot { public StickerDefinition sticker; public RectTransform cell; public Image image; public bool filled; public Color baseColor; }
        sealed class Page { public RectTransform rect; public Image rim; public readonly List<Slot> slots = new List<Slot>(); }
        sealed class Piece { public StickerDefinition sticker; public int home; public RectTransform rect; public float slotScale; public bool busy; }

        AdCaptureRig rig;
        GameController controller;
        GameplayUI ui;
        GameplayUITheme theme;
        ImportedVfxPlayer vfx;
        RectTransform stage, pagesLayer, trayLayer, flights, marks;
        readonly List<Page> pages = new List<Page>();
        Piece[] slots = new Piece[0];   // tray places
        int nextReserve, mistakes;
        Piece held;
        Vector2 heldVelocity;
        Slot hovered;
        Vector2 autoPointer; bool autoDown, autoWasDown;

        void Start()
        {
            rig = GetComponent<AdCaptureRig>();
            controller = FindAnyObjectByType<GameController>();
            ui = controller != null ? controller.ui : null; theme = ui != null ? ui.theme : null;
            var canvas = ui != null ? ui.GetComponentInParent<Canvas>() : null;
            if (canvas == null || theme == null || books.Length == 0 || tray.Length == 0) { Debug.LogError("[AdDragDrop] Needs the game UI, its theme, books and tray stickers."); enabled = false; return; }

            var group = ui.safeArea.GetComponent<CanvasGroup>(); if (group == null) group = ui.safeArea.gameObject.AddComponent<CanvasGroup>();
            group.alpha = 0; group.interactable = false; group.blocksRaycasts = false;

            stage = UIFactory.Rect("Ad drag stage", canvas.rootCanvas.transform, new Vector2(1080, 1350), Vector2.zero);
            var layer = stage.gameObject.AddComponent<Canvas>(); layer.overrideSorting = true; layer.sortingOrder = 500;   // under the end card (900) and the finger (1000)
            pagesLayer = UIFactory.Rect("Books", stage, new Vector2(1080, 1350), Vector2.zero);
            var surface = AdBookFill.Sliced(UIFactory.Panel("Sticker tray", stage, traySize, new Vector2(0, trayY), Color.white, theme.stickerSurface), 1);
            AdBookFill.SoftShadow(surface, 9, .14f);
            trayLayer = UIFactory.Rect("Stickers", stage, new Vector2(1080, 1350), Vector2.zero);
            var vfxLayer = UIFactory.Rect("VFX", stage, new Vector2(1080, 1350), Vector2.zero);
            marks = UIFactory.Rect("Marks", stage, new Vector2(1080, 1350), Vector2.zero);
            flights = UIFactory.Rect("Dragged", stage, new Vector2(1080, 1350), Vector2.zero);
            vfx = gameObject.AddComponent<ImportedVfxPlayer>(); vfx.Initialize(vfxLayer);
            rig.Replayed += Restart;
            Restart();
        }

        void OnDestroy() { if (rig != null) { rig.Replayed -= Restart; rig.pointerScripted = false; } }

        void Restart()
        {
            if (stage == null) return;
            StopAllCoroutines(); vfx.Clear();
            UIFactory.Clear(pagesLayer); UIFactory.Clear(trayLayer); UIFactory.Clear(flights); UIFactory.Clear(marks);
            pages.Clear(); held = null; hovered = null; nextReserve = mistakes = 0;

            int rows = Mathf.CeilToInt((float)books.Length / bookColumns);
            for (int i = 0; i < books.Length; i++)
            {
                int row = i / bookColumns, inRow = Mathf.Min(bookColumns, books.Length - row * bookColumns);
                var position = new Vector2((i % bookColumns - (inRow - 1) * .5f) * (cardSize.x + cardGap.x), booksY + ((rows - 1) * .5f - row) * (cardSize.y + cardGap.y));
                BuildPage(i, position);
            }
            slots = new Piece[tray.Length];
            for (int i = 0; i < tray.Length; i++) if (tray[i] != null) slots[i] = NewPiece(tray[i], i);
            autoPointer = autoRest; autoDown = autoWasDown = false;
            rig.pointerScripted = autoPlay;
            if (autoPlay) { ScriptPointer(); StartCoroutine(AutoPlay()); }
        }

        // ---------- books ----------
        const float HeaderHeight = 74;

        Vector2 CellSize(Book data)
        {
            int rows = Mathf.Max(1, Mathf.CeilToInt((float)data.stickers.Length / slotColumns));
            return new Vector2((cardSize.x - 30) / slotColumns, (cardSize.y - HeaderHeight - 46) / rows);
        }

        void BuildPage(int index, Vector2 position)
        {
            var data = books[index]; var tint = theme.HasHeaderPalette ? theme.HeaderTintAt(index) : theme.accent;
            var page = new Page(); pages.Add(page);
            page.rim = AdBookFill.Sliced(UIFactory.Panel("Book " + data.title, pagesLayer, cardSize, position, theme.scrapbookRim, theme.sheetBase), AdBookFill.RimCorner);
            AdBookFill.SoftShadow(page.rim, 11, .18f);
            var root = page.rect = page.rim.rectTransform;
            AdBookFill.Sliced(UIFactory.Panel("Sheet", root, cardSize - new Vector2(12, 12), Vector2.zero, Color.white, theme.sheetBase), AdBookFill.SheetCorner);
            float headerY = cardSize.y * .5f - HeaderHeight * .5f - AdBookFill.HeaderInset;
            var header = AdBookFill.Sliced(UIFactory.Panel("Header", root, new Vector2(cardSize.x - 2 * AdBookFill.HeaderInset, HeaderHeight), new Vector2(0, headerY), tint, theme.headerBase), 1.33f * 95 / HeaderHeight);
            AdBookFill.SoftShadow(header, 5, .22f);
            var title = UIFactory.Text("Title", root, data.title, 48, new Vector2(cardSize.x - 2 * AdBookFill.HeaderInset, HeaderHeight), new Vector2(0, headerY), Color.white);
            theme.Type(title, false, 48, Color.white, 30, underlay: true, margin: 14);

            float top = headerY - HeaderHeight * .5f - 12; int count = data.stickers.Length; var cellSize = CellSize(data);
            for (int i = 0; i < count; i++)
            {
                var def = data.stickers[i];
                if (def == null) continue;
                var slot = new Slot { sticker = def, filled = i < data.prefilled }; page.slots.Add(slot);
                int row = i / slotColumns, inRow = Mathf.Min(slotColumns, count - row * slotColumns);
                slot.cell = UIFactory.Rect("Slot " + def.name, root, cellSize, new Vector2((i % slotColumns - (inRow - 1) * .5f) * cellSize.x, top - (row + .5f) * cellSize.y));
                slot.cell.localRotation = Quaternion.Euler(0, 0, tilt * Mathf.Sin(i * 2.4f + index * 1.7f));
                slot.image = AdBookFill.Artwork(slot.cell, def, cellSize * slotFill);
                if (!slot.filled)
                {
                    if (def.targetSilhouette != null) slot.image.sprite = def.targetSilhouette;   // the empty slot is the sticker's own outline
                    slot.image.material = theme.silhouetteMaterial; slot.image.color = theme.silhouetteColor;
                }
                slot.baseColor = slot.image.color;
            }
        }

        Vector2 SlotSizeOf(StickerDefinition def)
        {
            foreach (var book in books) if (Array.IndexOf(book.stickers, def) >= 0) return CellSize(book) * slotFill;
            return CellSize(books[0]) * slotFill;
        }

        // ---------- tray ----------
        Vector2 Home(int index) { return new Vector2((index - (tray.Length - 1) * .5f) * trayPitch, trayY + 8); }

        Piece NewPiece(StickerDefinition def, int home)
        {
            var size = SlotSizeOf(def);
            var piece = new Piece { sticker = def, home = home };
            piece.rect = UIFactory.Rect("Sticker " + def.name, trayLayer, size, Home(home));
            AdBookFill.Artwork(piece.rect, def, size);
            piece.slotScale = trayStickerSize / Mathf.Max(size.x, size.y);
            piece.rect.localScale = Vector3.one * piece.slotScale;
            return piece;
        }

        // ---------- input ----------
        void Update()
        {
            if (stage == null) return;
            var frame = ((RectTransform)stage.parent).rect.size;
            if (frame.x > 0 && frame.y > 0) stage.localScale = Vector3.one * Mathf.Min(frame.x / 1080, frame.y / 1350);

            if (rig.pointerScripted != autoPlay) Restart();   // switched in the Inspector during Play
            var pointer = autoPlay ? autoPointer : Pointer();
            bool down = autoPlay ? autoDown : Input.GetMouseButton(0), pressedNow = autoPlay ? autoDown && !autoWasDown : Input.GetMouseButtonDown(0);
            autoWasDown = autoDown;
            if (autoPlay) ScriptPointer();
            if (held == null && pressedNow && !rig.EndCardShowing)
            {
                var piece = PieceAt(pointer);
                if (piece != null) PickUp(piece);
            }
            if (held != null)
            {
                float ease = 1 - Mathf.Exp(-22 * Time.deltaTime);
                Vector2 target = pointer + new Vector2(0, holdAbove), before = held.rect.anchoredPosition;
                held.rect.anchoredPosition = Vector2.Lerp(before, target, ease);
                heldVelocity = (held.rect.anchoredPosition - before) / Mathf.Max(.0001f, Time.deltaTime);
                held.rect.localScale = Vector3.Lerp(held.rect.localScale, Vector3.one * dragScale, ease);
                held.rect.localRotation = Quaternion.Slerp(held.rect.localRotation, Quaternion.Euler(0, 0, Mathf.Clamp(-heldVelocity.x * .012f, -14, 14)), ease);
                Hover(SlotAt(held.rect.anchoredPosition, out _));
                if (!down) Drop(held);
            }
            else Hover(null);
        }

        // ---------- auto play ----------
        void ScriptPointer()
        {
            rig.scriptedPointer = RectTransformUtility.WorldToScreenPoint(null, flights.TransformPoint(autoPointer));   // overlay canvas
            rig.scriptedDown = autoDown;
        }

        IEnumerator AutoPlay()
        {
            float start = Time.time, longest = 0;   // game time: right in the video under Recorder
            yield return AdBookFill.Wait(autoIntro);
            for (int n = 0; autoMoves.Length > 0; n++)
            {
                if (autoTakeLength <= 0 ? n >= autoMoves.Length : Time.time - start + longest > autoTakeLength) break;   // no room for another move
                float moveStart = Time.time;
                var move = autoMoves[n % autoMoves.Length];
                if (move == null || move.tray < 0 || move.tray >= slots.Length || move.book < 0 || move.book >= pages.Count || slots[move.tray] == null) { yield return null; continue; }
                while (slots[move.tray] != null && slots[move.tray].busy) yield return null;   // still flying back
                var piece = slots[move.tray];
                if (piece == null) continue;
                yield return Glide(piece.rect.anchoredPosition, autoReach, 40);
                autoDown = true; yield return AdBookFill.Wait(.14f);   // press: the sticker lifts
                var page = pages[move.book];
                Vector2 target = move.slot >= 0 && move.slot < page.slots.Count ? Local(page.slots[move.slot].cell) : Local(page.rect) + new Vector2(0, -cardSize.y * .3f);
                yield return Glide(target - new Vector2(0, holdAbove), autoDrag, 70);
                yield return AdBookFill.Wait(.12f);   // the sticker settles over the slot
                autoDown = false;
                yield return null; yield return null;
                while (piece.rect != null && piece.busy) yield return null;   // X, sound, fly back (gone if it was the right slot)
                yield return AdBookFill.Wait(autoGap);
                longest = Mathf.Max(longest, Time.time - moveStart);
            }
            yield return Glide(autoRest, autoReach, 30);
            while (Time.time - start < autoTakeLength - rig.endCardDelaySeconds) yield return null;   // the end card lands right on the take length
            if (autoEndCard) rig.RequestEndCard();
        }

        // Moves the scripted finger along a soft arc, easing in and out.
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

        Vector2 Pointer()
        {
            RectTransformUtility.ScreenPointToLocalPointInRectangle(flights, Input.mousePosition, null, out var point);   // overlay canvas
            return point;
        }

        Piece PieceAt(Vector2 point)
        {
            Piece best = null; float bestDistance = trayPitch * .55f;
            foreach (var piece in slots)
            {
                if (piece == null || piece.busy) continue;
                float distance = (piece.rect.anchoredPosition - point).magnitude;
                if (distance < bestDistance) { best = piece; bestDistance = distance; }
            }
            return best;
        }

        Vector2 Local(Transform target) { return flights.InverseTransformPoint(target.position); }

        // The slot under `point`, and the book it is on (or just the book, when the point is on a page but not on a slot).
        Slot SlotAt(Vector2 point, out Page onPage)
        {
            onPage = null;
            foreach (var page in pages)
            {
                var d = point - Local(page.rect);
                if (Mathf.Abs(d.x) > cardSize.x * .5f || Mathf.Abs(d.y) > cardSize.y * .5f) continue;
                onPage = page;
                Slot best = null; float bestDistance = float.MaxValue;
                foreach (var slot in page.slots)
                {
                    var s = point - Local(slot.cell); var half = slot.cell.rect.size * .5f;
                    if (Mathf.Abs(s.x) > half.x || Mathf.Abs(s.y) > half.y) continue;
                    if (s.sqrMagnitude < bestDistance) { best = slot; bestDistance = s.sqrMagnitude; }
                }
                return best;
            }
            return null;
        }

        void Hover(Slot slot)
        {
            if (slot == hovered) return;
            if (hovered != null) hovered.cell.localScale = Vector3.one;
            hovered = slot;
            if (hovered != null) hovered.cell.localScale = Vector3.one * 1.08f;
        }

        void PickUp(Piece piece)
        {
            held = piece; piece.busy = true; heldVelocity = Vector2.zero;
            piece.rect.SetParent(flights, true); piece.rect.SetAsLastSibling();
            Play(PuzzleEventKind.Peel);
        }

        void Drop(Piece piece)
        {
            held = null;
            var point = piece.rect.anchoredPosition;
            var slot = SlotAt(point, out var page);
            Hover(null);
            if (slot != null && !slot.filled && slot.sticker == piece.sticker && allowCorrect) { StartCoroutine(Correct(piece, slot)); return; }
            if (slot != null || page != null) { StartCoroutine(Wrong(piece, slot, page)); return; }
            StartCoroutine(Return(piece));
        }

        // ---------- results ----------
        IEnumerator Correct(Piece piece, Slot slot)
        {
            slots[piece.home] = null;
            yield return Move(piece, Local(slot.cell), slot.cell.localRotation, 1, .14f);
            Destroy(piece.rect.gameObject);
            slot.filled = true;
            slot.image.material = null; StickerVisuals.Apply(slot.image, slot.sticker); slot.baseColor = slot.image.color;
            Play(PuzzleEventKind.Collected); vfx.Land(slot.cell.position);
            StartCoroutine(Pop(slot.cell, .18f, .16f));
            if (nextReserve < reserve.Length && reserve[nextReserve] != null)
            {
                var next = slots[piece.home] = NewPiece(reserve[nextReserve++], piece.home);
                StartCoroutine(Pop(next.rect, .22f, .25f, 0, next.slotScale));
            }
        }

        IEnumerator Wrong(Piece piece, Slot slot, Page page)
        {
            var at = slot != null ? Local(slot.cell) : piece.rect.anchoredPosition;
            if (slot != null) yield return Move(piece, at, slot.cell.localRotation, 1, .1f);   // it really sits on the wrong slot for a moment
            if (ui.AudioFeedback != null) ui.AudioFeedback.Reject();
            var cross = Cross(at + new Vector2(0, 6));
            StartCoroutine(Flash(slot, page));
            StartCoroutine(Shake(piece.rect, .32f));
            float time = 0;
            while (time < wrongHold)   // the X pops in with an overshoot
            {
                time += Time.deltaTime; float f = Mathf.Clamp01(time / .22f);
                cross.localScale = Vector3.one * (f < 1 ? Mathf.Sin(f * Mathf.PI * .5f) * (1 + .35f * Mathf.Sin(f * Mathf.PI)) : 1);
                yield return null;
            }
            StartCoroutine(FadeAndDestroy(cross, .22f));
            mistakes++;
            yield return Return(piece);
            if (endCardAfterMistakes > 0 && mistakes >= endCardAfterMistakes) rig.RequestEndCard();
        }

        IEnumerator Return(Piece piece)
        {
            yield return Move(piece, Home(piece.home), Quaternion.identity, piece.slotScale, returnTime);
            piece.rect.SetParent(trayLayer, true);
            piece.busy = false;
            StartCoroutine(Pop(piece.rect, .14f, .1f, 0, piece.slotScale));
        }

        IEnumerator Move(Piece piece, Vector2 to, Quaternion rotation, float endScale, float duration)
        {
            var rect = piece.rect; Vector2 from = rect.anchoredPosition; var startRotation = rect.localRotation;
            float startScale = rect.localScale.x, time = 0, arc = Mathf.Clamp((to - from).magnitude * .1f, 0, 70);
            while (time < duration)
            {
                time += Time.deltaTime; float f = Mathf.Clamp01(time / Mathf.Max(.01f, duration)), e = f * f * (3 - 2 * f);
                rect.anchoredPosition = Vector2.Lerp(from, to, e) + new Vector2(0, Mathf.Sin(f * Mathf.PI) * arc);
                rect.localScale = Vector3.one * Mathf.Lerp(startScale, endScale, e);
                rect.localRotation = Quaternion.Slerp(startRotation, rotation, e);
                yield return null;
            }
            rect.anchoredPosition = to; rect.localScale = Vector3.one * endScale; rect.localRotation = rotation;
        }

        // A thick red X with a white rim, drawn from two rounded bars.
        RectTransform Cross(Vector2 position)
        {
            var root = UIFactory.Rect("Wrong X", marks, Vector2.one * crossSize, position);
            for (int i = 0; i < 2; i++)
            {
                var bar = AdBookFill.Sliced(UIFactory.Panel("Bar", root, new Vector2(crossSize, crossSize * .24f), Vector2.zero, crossColor, theme.pillBase), 1.2f);
                bar.rectTransform.localRotation = Quaternion.Euler(0, 0, i == 0 ? 45 : -45);
                var rim = bar.gameObject.AddComponent<Outline>(); rim.effectColor = Color.white; rim.effectDistance = new Vector2(6, -6);
                var rim2 = bar.gameObject.AddComponent<Outline>(); rim2.effectColor = Color.white; rim2.effectDistance = new Vector2(-6, 6);
                var shadow = bar.gameObject.AddComponent<Shadow>(); shadow.effectColor = new Color(.24f, .1f, .1f, .35f); shadow.effectDistance = new Vector2(0, -9);
            }
            root.localScale = Vector3.zero;
            return root;
        }

        IEnumerator Flash(Slot slot, Page page)
        {
            var red = new Color(1, .45f, .42f);
            Color rimColor = theme.scrapbookRim;
            float time = 0; const float duration = .6f;
            while (time < duration)
            {
                time += Time.deltaTime; float f = Mathf.Clamp01(time / duration), k = Mathf.Abs(Mathf.Sin(f * Mathf.PI * 2)) * (1 - f);
                if (slot != null) slot.image.color = Color.Lerp(slot.baseColor, red * slot.baseColor, k);
                if (page != null) page.rim.color = Color.Lerp(rimColor, crossColor, k);
                yield return null;
            }
            if (slot != null) slot.image.color = slot.baseColor;
            if (page != null) page.rim.color = rimColor;
        }

        IEnumerator Shake(RectTransform target, float duration)
        {
            var start = target.anchoredPosition; float time = 0;
            while (time < duration && target != null)
            {
                time += Time.deltaTime; float f = Mathf.Clamp01(time / duration);
                target.anchoredPosition = start + new Vector2(Mathf.Sin(f * Mathf.PI * 7) * 16 * (1 - f), 0);
                yield return null;
            }
            if (target != null) target.anchoredPosition = start;
        }

        IEnumerator FadeAndDestroy(RectTransform target, float duration)
        {
            var graphics = target.GetComponentsInChildren<Graphic>(); float time = 0;
            while (time < duration)
            {
                time += Time.deltaTime; float a = 1 - Mathf.Clamp01(time / duration);
                foreach (var g in graphics) { var c = g.color; c.a = a; g.color = c; }
                target.localScale = Vector3.one * (1 + .15f * (1 - a));
                yield return null;
            }
            Destroy(target.gameObject);
        }

        IEnumerator Pop(RectTransform target, float duration, float amount, float delay = 0, float baseScale = 1)
        {
            if (delay > 0) yield return AdBookFill.Wait(delay);
            float time = 0;
            while (time < duration && target != null)
            {
                time += Time.deltaTime;
                target.localScale = Vector3.one * baseScale * (1 + Mathf.Sin(Mathf.Clamp01(time / duration) * Mathf.PI) * amount);
                yield return null;
            }
            if (target != null) target.localScale = Vector3.one * baseScale;
        }

        void Play(PuzzleEventKind kind) { if (ui.AudioFeedback != null) ui.AudioFeedback.Play(kind); }
    }
}
